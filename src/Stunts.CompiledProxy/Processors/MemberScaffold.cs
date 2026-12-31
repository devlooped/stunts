using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Stunts.CodeAnalysis;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Stunts.Processors
{
    /// <summary>
    /// Fills the blank stunt class with constructors, interface implementations, and
    /// overrides. Replaces the AdhocWorkspace code-fix scaffold.
    /// </summary>
    /// <remarks>
    /// Virtual members call <c>base</c>. Abstract and interface members throw
    /// <see cref="System.NotImplementedException"/>. <see cref="CSharpRewrite"/> turns
    /// both shapes into pipeline invocations that run that body for the stunt and the
    /// same member on any other target.
    /// </remarks>
    public class MemberScaffold : ISyntaxProcessor
    {
        internal static readonly SymbolDisplayFormat TypeFormat = new SymbolDisplayFormat(
            globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Included,
            typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
            genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
            miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

        /// <inheritdoc/>
        public ProcessorPhase Phase => ProcessorPhase.Scaffold;

        /// <inheritdoc/>
        public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
        {
            var model = context.Compilation.GetSemanticModel(syntax.SyntaxTree);
            // The stunt is the type with the base list. Enclosing partials, used so a
            // private nested type can be inherited, have no base list.
            var declaration = syntax.DescendantNodes().OfType<TypeDeclarationSyntax>()
                .FirstOrDefault(type => type.BaseList != null && type is ClassDeclarationSyntax or RecordDeclarationSyntax);
            if (model == null || declaration == null)
                return syntax;

            if (model.GetDeclaredSymbol(declaration, context.CancellationToken) is not INamedTypeSymbol symbol)
                return syntax;

            var languageVersion = (context.ParseOptions as CSharpParseOptions)?.LanguageVersion ?? LanguageVersion.Default;
            var original = declaration;
            if (ProxiedType(declaration, model) is INamedTypeSymbol proxied)
            {
                var copied = AttributeReplication.Replicate(proxied, AttributeTargets.Class, symbol.ContainingAssembly, includeInherited: proxied.TypeKind == TypeKind.Interface);
                if (copied.Count > 0)
                    declaration = declaration.WithAttributeLists(declaration.AttributeLists.AddRange(copied));
            }

            var members = new List<MemberDeclarationSyntax>();
            members.AddRange(Constructors(symbol, languageVersion));

            var refStructHolders = RefStructHolders.Supported(context.Compilation, context.ParseOptions ?? syntax.SyntaxTree.Options);
            var generated = new Dictionary<string, ISymbol>();
            SeedBaseMembers(generated, symbol.BaseType, symbol.ContainingAssembly);
            foreach (var member in symbol.GetOverridableMembers(context.CancellationToken))
            {
                if (!refStructHolders && RefStructHolders.IsSkippableVirtual(member))
                    continue;
                var key = ParameterSignature(member);
                if (generated.ContainsKey(key))
                    continue;
                generated.Add(key, member);
                ClaimName(generated, member);
                members.Add(Stub(member, isOverride: true, explicitInterface: null, stunt: symbol, assembly: symbol.ContainingAssembly, languageVersion: languageVersion));
            }

            members.AddRange(InterfaceStubs(symbol, generated, context.CancellationToken, languageVersion));

            // An added interface whose member C# would map to a base member the stunt cannot override
            // is implemented explicitly, so calls through the interface reach the pipeline.
            foreach (var (member, provider) in symbol.GetInterfaceMembersOverBase(context.CancellationToken))
            {
                ExpressionSyntax? instance = null;
                if (provider != null)
                {
                    var resolved = DefaultImplementation.ConcreteProvider(provider, symbol.AllInterfaces);
                    context.DefaultImplementations.Add(resolved);
                    instance = DefaultInstance(context, resolved, member.ContainingType);
                }

                members.Add(Stub(member, false, member.ContainingType, instance, symbol, symbol.ContainingAssembly, languageVersion));
            }

            foreach (var (member, provider) in symbol.GetDefaultImplementedInterfaceMembers(context.CancellationToken))
            {
                var resolved = DefaultImplementation.ConcreteProvider(provider, symbol.AllInterfaces);
                context.DefaultImplementations.Add(resolved);
                var instance = DefaultInstance(context, resolved, member.ContainingType);
                members.Add(Stub(member, false, Collides(member, generated), instance, symbol, symbol.ContainingAssembly, languageVersion));
            }

            members.AddRange(DelegateScaffold.Members(declaration, model, languageVersion));

            return syntax.ReplaceNode(original, declaration.AddMembers(members.ToArray()));
        }

        // The first base is the class, or the primary interface when the stunt has no class base.
        static INamedTypeSymbol? ProxiedType(TypeDeclarationSyntax declaration, SemanticModel model)
        {
            var first = declaration.BaseList?.Types.FirstOrDefault();
            if (first == null)
                return null;
            return model.GetTypeInfo(first.Type).Type as INamedTypeSymbol;
        }

        /// <summary>
        /// Members of the interfaces the <paramref name="symbol"/> has not implemented yet, 
        /// throwing <see cref="System.NotImplementedException"/>.
        /// </summary>
        internal static IEnumerable<MemberDeclarationSyntax> InterfaceStubs(INamedTypeSymbol symbol, Dictionary<string, ISymbol> generated, CancellationToken cancellationToken, LanguageVersion languageVersion = LanguageVersion.Default)
        {
            var assembly = symbol.ContainingAssembly;
            foreach (var member in symbol.GetUnimplementedInterfaceMembers(cancellationToken))
                yield return Stub(member, isOverride: false, explicitInterface: Collides(member, generated), assembly: assembly, languageVersion: languageVersion);
        }

        // Implicit interface implementations in C# must be public (CS0737). Any non-public
        // abstract interface member (or property/event with a non-public abstract accessor)
        // must therefore be implemented explicitly.
        static bool RequiresExplicitImplementation(ISymbol member) => member switch
        {
            IMethodSymbol { IsStatic: false, IsAbstract: true, DeclaredAccessibility: not Accessibility.Public } => true,
            IPropertySymbol property =>
                property.GetMethod is { IsAbstract: true, DeclaredAccessibility: not Accessibility.Public } ||
                property.SetMethod is { IsAbstract: true, DeclaredAccessibility: not Accessibility.Public },
            IEventSymbol ev =>
                ev.AddMethod is { IsAbstract: true, DeclaredAccessibility: not Accessibility.Public } ||
                ev.RemoveMethod is { IsAbstract: true, DeclaredAccessibility: not Accessibility.Public } ||
                (ev.IsAbstract && ev.DeclaredAccessibility != Accessibility.Public),
            _ => false,
        };

        // Same parameters, different return type: IEnumerable.GetEnumerator vs IEnumerable<T>.GetEnumerator.
        // The first one stays public, the rest are implemented explicitly.
        static INamedTypeSymbol? Collides(ISymbol member, Dictionary<string, ISymbol> generated)
            => ExplicitInterface(member, ParameterSignature(member), generated);

        internal static INamedTypeSymbol? ExplicitInterface(ISymbol member, string key, Dictionary<string, ISymbol> generated)
        {
            if (RequiresExplicitImplementation(member))
                return member.ContainingType;

            if (member is IMethodSymbol { IsGenericMethod: true } method && NeedsInheritedConstraints(method))
                return member.ContainingType;

            if (generated.ContainsKey(key) || CollidesByName(generated, member))
                return member.ContainingType;

            generated.Add(key, member);
            ClaimName(generated, member);
            return null;
        }

        // Closing ISet<TEntity> can turn "class, TEntity" into "class, Entity" (CS0450).
        // Dropping "class" changes the contract (CS0425). Inherit it instead, also when
        // substitution introduces a sealed type or a base class after another constraint.
        static bool NeedsInheritedConstraints(IMethodSymbol method)
        {
            foreach (var parameter in method.TypeParameters)
            {
                var types = parameter.ConstraintTypes;
                for (var i = 0; i < types.Length; i++)
                {
                    var type = types[i];
                    if (type.TypeKind is TypeKind.Interface or TypeKind.TypeParameter)
                        continue;

                    if (i != 0 || type.TypeKind != TypeKind.Class || type.IsSealed)
                        return true;

                    var allowed = type.SpecialType switch
                    {
                        SpecialType.System_Object or SpecialType.System_Array or SpecialType.System_ValueType => false,
                        SpecialType.System_Enum => true,
                        SpecialType.System_Delegate or SpecialType.System_MulticastDelegate => !parameter.HasValueTypeConstraint,
                        _ => !parameter.HasReferenceTypeConstraint && !parameter.HasValueTypeConstraint,
                    };
                    if (!allowed)
                        return true;
                }
            }

            return false;
        }

        // Names claimed by implicit members are tracked in the same dictionary under reserved keys, since
        // C# reports CS0102 for a property or event that shares its name with another member of the type,
        // and for a method that shares it with a non-method. Overloads of methods are fine.
        // 'M' method, 'P' property, 'E' event, 'F' field, 'T' nested type.
        static char? NameKind(ISymbol member) => member switch
        {
            IMethodSymbol { MethodKind: MethodKind.Ordinary } => 'M',
            IPropertySymbol { IsIndexer: false } => 'P',
            IEventSymbol => 'E',
            IFieldSymbol { IsImplicitlyDeclared: false } => 'F',
            INamedTypeSymbol => 'T',
            _ => null,
        };

        /// <summary>Records that an implicit member with the name of <paramref name="member"/> is declared.</summary>
        internal static void ClaimName(Dictionary<string, ISymbol> generated, ISymbol member)
        {
            if (NameKind(member) is not char kind)
                return;

            var any = "#name:" + member.Name;
            if (!generated.ContainsKey(any))
                generated.Add(any, member);
            if (kind != 'M')
            {
                var nonMethod = "#nonmethod:" + member.Name;
                if (!generated.ContainsKey(nonMethod))
                    generated.Add(nonMethod, member);
            }
        }

        /// <summary>Whether an implicit <paramref name="member"/> would share its name with a member of another kind.</summary>
        static bool CollidesByName(Dictionary<string, ISymbol> generated, ISymbol member)
        {
            if (NameKind(member) is not char kind)
                return false;

            if (generated.ContainsKey(kind == 'M' ? "#nonmethod:" + member.Name : "#name:" + member.Name))
                return true;

            foreach (var other in "MPEFT")
                if (other != kind && generated.ContainsKey("#base" + other + ":" + member.Name))
                    return true;

            return false;
        }

        /// <summary>
        /// Records the accessible members of the base class chain by kind, so an interface member of
        /// another kind with the same name is implemented explicitly instead of hiding them.
        /// </summary>
        internal static void SeedBaseMembers(Dictionary<string, ISymbol> generated, INamedTypeSymbol? baseType, IAssemblySymbol assembly)
        {
            for (var type = baseType; type != null; type = type.BaseType)
            {
                if (type.TypeKind == TypeKind.Delegate)
                    return;

                foreach (var member in type.GetMembers())
                {
                    if (member.IsImplicitlyDeclared || NameKind(member) is not char kind)
                        continue;
                    if (member.DeclaredAccessibility == Accessibility.Private ||
                        member.DeclaredAccessibility is Accessibility.Internal or Accessibility.ProtectedAndInternal &&
                        !member.ContainingAssembly.GivesAccessTo(assembly))
                        continue;

                    var key = "#base" + kind + ":" + member.Name;
                    if (!generated.ContainsKey(key))
                        generated.Add(key, member);
                }
            }
        }

        // => global::Stunts.DefaultIFoo.Default, cast to the member's interface when a derived 
        // interface provides the default for a base interface member.
        static ExpressionSyntax DefaultInstance(ProcessorContext context, INamedTypeSymbol provider, INamedTypeSymbol iface)
        {
            var fullName = DefaultImplementation.FullName(context, provider);
            ExpressionSyntax instance = MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                ParseName("global::" + fullName),
                IdentifierName(DefaultImplementation.InstanceName));

            if (SymbolEqualityComparer.Default.Equals(provider, iface))
                return instance;

            return ParenthesizedExpression(CastExpression(TypeName(iface), instance));
        }

        static IEnumerable<ConstructorDeclarationSyntax> Constructors(INamedTypeSymbol symbol, LanguageVersion languageVersion)
        {
            var baseType = symbol.BaseType;
            if (baseType == null)
                yield break;

            foreach (var constructor in baseType.Constructors)
            {
                if (constructor.MethodKind != MethodKind.Constructor || constructor.IsStatic)
                    continue;
                if (!InterceptedMembers.Accessible(constructor, symbol.ContainingAssembly))
                    continue;

                var parameters = constructor.Parameters.Select(parameter => Parameter(parameter, symbol.ContainingAssembly, languageVersion)).ToArray();
                var initializer = ConstructorInitializer(
                    SyntaxKind.BaseConstructorInitializer,
                    ArgumentList(SeparatedList(constructor.Parameters.Select(ArgumentFor))));

                yield return ConstructorDeclaration(symbol.Name)
                    .WithAttributeLists(AttributeReplication.Replicate(constructor, AttributeTargets.Constructor, symbol.ContainingAssembly, includeInherited: true))
                    .WithModifiers(TokenList(Token(constructor.Parameters.All(parameter => PublicConstructorParameter(parameter.Type))
                        ? SyntaxKind.PublicKeyword : SyntaxKind.ProtectedKeyword)))
                    .WithParameterList(ParameterList(SeparatedList(parameters)))
                    .WithInitializer(initializer)
                    .WithBody(Block());
            }
        }

        static bool PublicConstructorParameter(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => PublicConstructorParameter(array.ElementType),
            INamedTypeSymbol named => named.DeclaredAccessibility is not (Accessibility.Protected or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal or Accessibility.Private) &&
                (named.ContainingType == null || PublicConstructorParameter(named.ContainingType)) &&
                named.TypeArguments.All(PublicConstructorParameter),
            _ => true,
        };

        // A null receiver throws NotImplementedException. Otherwise, the member proceeds to 
        // base (overrides) or to the default instance (default interface implementations).
        static MemberDeclarationSyntax Stub(ISymbol member, bool isOverride, INamedTypeSymbol? explicitInterface, ExpressionSyntax? defaultInstance = null, INamedTypeSymbol? stunt = null, IAssemblySymbol? assembly = null, LanguageVersion languageVersion = LanguageVersion.Default)
        {
            assembly ??= stunt?.ContainingAssembly ?? member.ContainingAssembly;
            MemberDeclarationSyntax declaration;
            if (member is IMethodSymbol method)
                declaration = Method(method, isOverride, explicitInterface, Receiver(method, isOverride, defaultInstance), assembly, languageVersion);
            else if (member is IPropertySymbol property)
                declaration = property.IsIndexer ? Indexer(property, isOverride, explicitInterface, defaultInstance, assembly, languageVersion) : Property(property, isOverride, explicitInterface, defaultInstance, assembly);
            else
                declaration = Event((IEventSymbol)member, isOverride, explicitInterface, defaultInstance, assembly);

            return WithForward(declaration, member, explicitInterface, stunt)
                .WithAdditionalAnnotations(Contract(member));
        }

        static SyntaxAnnotation Contract(ISymbol member)
            => new(Annotations.ContractKind, member.ContainingType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));

        static ExpressionSyntax? Receiver(IMethodSymbol method, bool isOverride, ExpressionSyntax? defaultInstance)
            => defaultInstance ?? (isOverride && !method.IsAbstract ? BaseExpression() : null);

        // The rewrite casts another invocation target to this type. Interface members use
        // the interface they belong to; class members use the stunt's base class.
        static MemberDeclarationSyntax WithForward(MemberDeclarationSyntax declaration, ISymbol member, INamedTypeSymbol? explicitInterface, INamedTypeSymbol? stunt)
        {
            var type = explicitInterface ??
                (member.ContainingType.TypeKind == TypeKind.Interface ? member.ContainingType : stunt?.BaseType);
            if (type == null)
                return declaration;

            var name = type.SpecialType == SpecialType.System_Object
                ? "global::System.Object"
                : type.ToDisplayString(TypeFormat);
            return declaration.WithAdditionalAnnotations(Annotations.Forward(name));
        }

        static MethodDeclarationSyntax Method(IMethodSymbol method, bool isOverride, INamedTypeSymbol? explicitInterface, ExpressionSyntax? receiver, IAssemblySymbol assembly, LanguageVersion languageVersion)
        {
            var declaration = MethodDeclaration(ReturnType(method.ReturnType, method), IdentifierToken(method.Name))
                .WithAttributeLists(AttributeReplication.Replicate(method, AttributeTargets.Method, assembly, includeInherited: !isOverride)
                    .AddRange(AttributeReplication.ReplicateReturn(method, assembly)))
                .WithModifiers(Modifiers(method, isOverride, explicitInterface != null, assembly))
                .WithParameterList(ParameterList(SeparatedList(method.Parameters.Select(parameter => Parameter(parameter, assembly, languageVersion)))))
                .WithExpressionBody(ArrowExpressionClause(Body(method, receiver)))
                .WithSemicolonToken(Token(SyntaxKind.SemicolonToken));
            if (explicitInterface != null)
                declaration = declaration.WithExplicitInterfaceSpecifier(ExplicitInterfaceSpecifier(ParseName(explicitInterface.ToDisplayString(TypeFormat))));

            if (method.TypeParameters.Length > 0)
            {
                var parameters = TypeParameterList(SeparatedList(
                    method.TypeParameters.Select(parameter => TypeParameter(IdentifierToken(parameter.Name)))));
                if (ClosedMethod.Expression(method, explicitInterface) is string expression)
                    parameters = parameters.WithAdditionalAnnotations(new SyntaxAnnotation(Annotations.ClosedMethodKind, expression));
                declaration = declaration
                    .WithTypeParameterList(parameters)
                    .WithConstraintClauses(Constraints(method, isOverride || explicitInterface != null, languageVersion));
            }

            return Annotate(declaration, method.ReturnType);
        }

        static PropertyDeclarationSyntax Property(IPropertySymbol property, bool isOverride, INamedTypeSymbol? explicitInterface, ExpressionSyntax? defaultInstance, IAssemblySymbol assembly)
        {
            var (getter, setter) = InterceptedMembers.Accessors(property, assembly);
            var declaration = PropertyDeclaration(ReturnType(property.Type, getter), IdentifierToken(property.Name))
                .WithAttributeLists(MemberAttributes(property, getter, assembly))
                .WithModifiers(Modifiers(property, isOverride, explicitInterface != null, assembly))
                .WithAccessorList(AccessorList(List(Accessors(property, getter, setter, isOverride, defaultInstance, assembly))));
            if (explicitInterface != null)
                declaration = declaration.WithExplicitInterfaceSpecifier(ExplicitInterfaceSpecifier(ParseName(explicitInterface.ToDisplayString(TypeFormat))));
            return Annotate(declaration, property.Type);
        }

        static IndexerDeclarationSyntax Indexer(IPropertySymbol property, bool isOverride, INamedTypeSymbol? explicitInterface, ExpressionSyntax? defaultInstance, IAssemblySymbol assembly, LanguageVersion languageVersion)
        {
            var (getter, setter) = InterceptedMembers.Accessors(property, assembly);
            var declaration = IndexerDeclaration(ReturnType(property.Type, getter))
                .WithAttributeLists(MemberAttributes(property, getter, assembly))
                .WithModifiers(Modifiers(property, isOverride, explicitInterface != null, assembly))
                .WithParameterList(BracketedParameterList(SeparatedList(property.Parameters.Select(parameter => Parameter(parameter, assembly, languageVersion)))))
                .WithAccessorList(AccessorList(List(Accessors(property, getter, setter, isOverride, defaultInstance, assembly))));
            if (property.MetadataName != "Item" && explicitInterface == null)
                declaration = declaration.AddAttributeLists(AttributeList(SingletonSeparatedList(
                    Attribute(ParseName("global::System.Runtime.CompilerServices.IndexerNameAttribute"))
                        .WithArgumentList(AttributeArgumentList(SingletonSeparatedList(
                            AttributeArgument(LiteralExpression(SyntaxKind.StringLiteralExpression, Literal(property.MetadataName)))))))));
            if (explicitInterface != null)
                declaration = declaration.WithExplicitInterfaceSpecifier(ExplicitInterfaceSpecifier(ParseName(explicitInterface.ToDisplayString(TypeFormat))));
            return Annotate(declaration, property.Type);
        }

        static EventDeclarationSyntax Event(IEventSymbol ev, bool isOverride, INamedTypeSymbol? explicitInterface, ExpressionSyntax? defaultInstance, IAssemblySymbol assembly)
        {
            AccessorDeclarationSyntax Accessor(SyntaxKind kind, SyntaxKind assignment, IMethodSymbol? method)
            {
                var accessor = AccessorDeclaration(kind)
                    .WithAttributeLists(method == null
                        ? default
                        : AttributeReplication.Replicate(method, AttributeTargets.Method, assembly, includeInherited: !isOverride));
                if (defaultInstance == null)
                    return accessor.WithBody(Block());

                return accessor
                    .WithExpressionBody(ArrowExpressionClause(Proceed(defaultInstance, AssignmentExpression(
                        assignment,
                        MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, defaultInstance, IdentifierName(IdentifierToken(ev.Name))),
                        IdentifierName("value")))))
                    .WithSemicolonToken(Token(SyntaxKind.SemicolonToken));
            }

            var declaration = EventDeclaration(TypeName(ev.Type), IdentifierToken(ev.Name))
                .WithAttributeLists(AttributeReplication.Replicate(ev, AttributeTargets.Event, assembly, includeInherited: true))
                .WithModifiers(Modifiers(ev, isOverride, explicitInterface != null, assembly))
                .WithAccessorList(AccessorList(List(new[]
                {
                    Accessor(SyntaxKind.AddAccessorDeclaration, SyntaxKind.AddAssignmentExpression, ev.AddMethod),
                    Accessor(SyntaxKind.RemoveAccessorDeclaration, SyntaxKind.SubtractAssignmentExpression, ev.RemoveMethod),
                })));
            return explicitInterface == null
                ? declaration
                : declaration.WithExplicitInterfaceSpecifier(ExplicitInterfaceSpecifier(ParseName(explicitInterface.ToDisplayString(TypeFormat))));
        }

        // Property and event attributes are not visible on an override. Accessor methods are.
        static SyntaxList<AttributeListSyntax> MemberAttributes(IPropertySymbol property, IMethodSymbol? getter, IAssemblySymbol assembly)
        {
            var lists = AttributeReplication.Replicate(property, AttributeTargets.Property, assembly, includeInherited: true);
            if (getter != null && InterceptedMembers.Accessible(getter, assembly))
                lists = lists.AddRange(AttributeReplication.ReplicateReturn(getter, assembly));
            return lists;
        }

        static IEnumerable<AccessorDeclarationSyntax> Accessors(IPropertySymbol property, IMethodSymbol? getter, IMethodSymbol? setter, bool isOverride, ExpressionSyntax? defaultInstance, IAssemblySymbol assembly)
        {
            if (getter != null)
            {
                var receiver = Receiver(getter, isOverride, defaultInstance);
                ExpressionSyntax value = receiver != null
                    ? Proceed(receiver, property.IsIndexer
                        ? (ExpressionSyntax)ElementAccess(receiver, property)
                        : MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, receiver, IdentifierName(IdentifierToken(property.Name))))
                    : ThrowNotImplemented();
                if (getter.ReturnsByRef || getter.ReturnsByRefReadonly)
                    value = RefExpression(value);
                yield return AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
                    .WithAttributeLists(AttributeReplication.Replicate(getter, AttributeTargets.Method, assembly, includeInherited: !isOverride))
                    .WithModifiers(NarrowedModifiers(property, getter, assembly))
                    .WithExpressionBody(ArrowExpressionClause(value))
                    .WithSemicolonToken(Token(SyntaxKind.SemicolonToken))
                    .WithAdditionalAnnotations(Contract(getter));
            }

            if (setter != null)
            {
                var receiver = Receiver(setter, isOverride, defaultInstance);
                ExpressionSyntax value = receiver != null
                    ? Proceed(receiver, property.IsIndexer
                        ? AssignmentExpression(SyntaxKind.SimpleAssignmentExpression, ElementAccess(receiver, property), IdentifierName("value"))
                        : AssignmentExpression(SyntaxKind.SimpleAssignmentExpression,
                            MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, receiver, IdentifierName(IdentifierToken(property.Name))),
                            IdentifierName("value")))
                    : ThrowNotImplemented();
                yield return AccessorDeclaration(SetterKind(setter))
                    .WithAttributeLists(AttributeReplication.Replicate(setter, AttributeTargets.Method, assembly, includeInherited: !isOverride))
                    .WithModifiers(NarrowedModifiers(property, setter, assembly))
                    .WithExpressionBody(ArrowExpressionClause(value))
                    .WithSemicolonToken(Token(SyntaxKind.SemicolonToken))
                    .WithAdditionalAnnotations(Contract(setter));
            }
        }

        static SyntaxTokenList NarrowedModifiers(IPropertySymbol property, IMethodSymbol accessor, IAssemblySymbol assembly)
            => InterceptedMembers.AccessorAccessibility(property, accessor, assembly) is Accessibility accessibility
                ? TokenList(AccessibilityModifiers(accessibility))
                : TokenList();

        static SyntaxToken[] AccessibilityModifiers(Accessibility accessibility) => accessibility switch
        {
            Accessibility.Protected => new[] { Token(SyntaxKind.ProtectedKeyword) },
            Accessibility.Internal => new[] { Token(SyntaxKind.InternalKeyword) },
            Accessibility.ProtectedOrInternal => new[] { Token(SyntaxKind.ProtectedKeyword), Token(SyntaxKind.InternalKeyword) },
            Accessibility.ProtectedAndInternal => new[] { Token(SyntaxKind.PrivateKeyword), Token(SyntaxKind.ProtectedKeyword) },
            _ => new[] { Token(SyntaxKind.PublicKeyword) },
        };

        static SyntaxKind SetterKind(IMethodSymbol setter)
            => setter.IsInitOnly ? SyntaxKind.InitAccessorDeclaration : SyntaxKind.SetAccessorDeclaration;

        static SyntaxList<TypeParameterConstraintClauseSyntax> Constraints(IMethodSymbol method, bool inherited, LanguageVersion languageVersion)
        {
            var clauses = new List<TypeParameterConstraintClauseSyntax>();
            foreach (var parameter in method.TypeParameters)
            {
                var constraints = new List<TypeParameterConstraintSyntax>();
                if (inherited)
                {
                    if (parameter.HasValueTypeConstraint)
                        constraints.Add(TypeConstraint(IdentifierName("struct")));
                    else if (parameter.HasReferenceTypeConstraint)
                        constraints.Add(TypeConstraint(IdentifierName("class")));
                    else if (parameter.ConstraintTypes.Length == 0 && !parameter.HasNotNullConstraint &&
                        (UsesNullableParameter(method.ReturnType, parameter) || method.Parameters.Any(value => UsesNullableParameter(value.Type, parameter))))
                        constraints.Add(TypeConstraint(IdentifierName("default")));
                }
                else if (parameter.HasUnmanagedTypeConstraint)
                    constraints.Add(TypeConstraint(IdentifierName("unmanaged")));
                else if (parameter.HasValueTypeConstraint)
                    constraints.Add(TypeConstraint(IdentifierName("struct")));
                else if (parameter.HasReferenceTypeConstraint)
                    constraints.Add(TypeConstraint(IdentifierName("class")));
                else if (parameter.HasNotNullConstraint)
                    constraints.Add(TypeConstraint(IdentifierName("notnull")));

                if (!inherited)
                    foreach (var type in parameter.ConstraintTypes)
                        constraints.Add(TypeConstraint(TypeName(type)));
                if (!inherited && parameter.HasConstructorConstraint)
                    constraints.Add(ConstructorConstraint());
                if (!inherited && parameter.AllowsRefLikeType && languageVersion >= LanguageVersion.CSharp13)
                    constraints.Add(AllowsConstraintClause(SingletonSeparatedList<AllowsConstraintSyntax>(RefStructConstraint())));
                if (constraints.Count == 0)
                    continue;

                clauses.Add(TypeParameterConstraintClause(IdentifierName(IdentifierToken(parameter.Name))).WithConstraints(SeparatedList(constraints)));
            }

            static bool UsesNullableParameter(ITypeSymbol type, ITypeParameterSymbol parameter)
                => type.NullableAnnotation == NullableAnnotation.Annotated && SymbolEqualityComparer.Default.Equals(type, parameter) ||
                    type is IArrayTypeSymbol array && UsesNullableParameter(array.ElementType, parameter) ||
                    type is INamedTypeSymbol named && named.TypeArguments.Any(argument => UsesNullableParameter(argument, parameter));

            return List(clauses);
        }

        static ExpressionSyntax Body(IMethodSymbol method, ExpressionSyntax? receiver)
        {
            if (receiver == null)
                return ThrowNotImplemented();

            var access = MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, receiver, IdentifierName(IdentifierToken(method.Name)));
            if (method.IsGenericMethod)
            {
                access = MemberAccessExpression(
                    SyntaxKind.SimpleMemberAccessExpression,
                    receiver,
                    GenericName(IdentifierToken(method.Name)).WithTypeArgumentList(TypeArgumentList(SeparatedList(
                        method.TypeArguments.Select(TypeName)))));
            }

            ExpressionSyntax invocation = Proceed(receiver, InvocationExpression(access, ArgumentList(SeparatedList(method.Parameters.Select(ArgumentFor)))));
            if (method.ReturnsByRef || method.ReturnsByRefReadonly)
                invocation = RefExpression(invocation);
            return invocation;
        }

        // CSharpRewrite finds base calls by the base keyword. Calls to a default 
        // implementation are flagged with an annotation instead.
        static TExpression Proceed<TExpression>(ExpressionSyntax receiver, TExpression expression) where TExpression : ExpressionSyntax
            => receiver is BaseExpressionSyntax ? expression :
                expression.WithAdditionalAnnotations(Annotations.DefaultImplementation);

        static ElementAccessExpressionSyntax ElementAccess(ExpressionSyntax receiver, IPropertySymbol property)
            => ElementAccessExpression(
                receiver,
                BracketedArgumentList(SeparatedList(property.Parameters.Select(ArgumentFor))));

        internal static TypeSyntax ReturnType(ITypeSymbol type, IMethodSymbol? accessor)
        {
            var syntax = TypeName(type);
            if (accessor == null)
                return syntax;
            // RefKind.RefReadOnly and RefKind.In share the same value, so use the bools.
            if (accessor.ReturnsByRefReadonly)
                return RefType(syntax).WithReadOnlyKeyword(Token(SyntaxKind.ReadOnlyKeyword));
            if (accessor.ReturnsByRef)
                return RefType(syntax);
            return syntax;
        }

        static TNode Annotate<TNode>(TNode node, ITypeSymbol type) where TNode : SyntaxNode
            => Holder(type) is SyntaxAnnotation holder ? (TNode)node.WithAdditionalAnnotations(holder) : node;

        // The kind of holder a type goes through the pipeline in, or null when it goes as itself.
        internal static SyntaxAnnotation? Holder(ITypeSymbol type)
        {
            if (type.IsRefLikeType || type is ITypeParameterSymbol { AllowsRefLikeType: true })
                return Annotations.StructRef;
            if (type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer)
                return Annotations.PointerRef;
            return null;
        }

        internal static ParameterSyntax Parameter(IParameterSymbol parameter, IAssemblySymbol assembly, LanguageVersion languageVersion = LanguageVersion.Default)
        {
            var syntax = SyntaxFactory.Parameter(IdentifierToken(parameter.Name))
                .WithAttributeLists(AttributeReplication.Replicate(parameter, AttributeTargets.Parameter, assembly, includeInherited: true))
                .WithDefault(AttributeReplication.DefaultValue(parameter))
                .WithType(TypeName(parameter.Type));
            if (syntax.Default == null)
                syntax = syntax.WithAttributeLists(syntax.AttributeLists.AddRange(AttributeReplication.Defaults(parameter)));
            var modifiers = new List<SyntaxToken>();
            if (parameter.IsParams)
                modifiers.Add(Token(SyntaxKind.ParamsKeyword));
            if (parameter.ScopedKind != ScopedKind.None && languageVersion >= LanguageVersion.CSharp11)
                modifiers.Add(Token(SyntaxKind.ScopedKeyword));
            switch (parameter.RefKind)
            {
                case Microsoft.CodeAnalysis.RefKind.Ref:
                    modifiers.Add(Token(SyntaxKind.RefKeyword));
                    break;
                case Microsoft.CodeAnalysis.RefKind.Out:
                    modifiers.Add(Token(SyntaxKind.OutKeyword));
                    break;
                case Microsoft.CodeAnalysis.RefKind.In:
                    modifiers.Add(Token(SyntaxKind.InKeyword));
                    break;
                case Microsoft.CodeAnalysis.RefKind.RefReadOnlyParameter:
                    modifiers.Add(Token(SyntaxKind.RefKeyword));
                    modifiers.Add(Token(SyntaxKind.ReadOnlyKeyword));
                    break;
            }

            if (modifiers.Count > 0)
                syntax = syntax.WithModifiers(TokenList(modifiers));
            return Annotate(syntax, parameter.Type);
        }

        static ArgumentSyntax ArgumentFor(IParameterSymbol parameter)
        {
            var argument = Argument(IdentifierName(IdentifierToken(parameter.Name)));
            SyntaxKind? kind = parameter.RefKind switch
            {
                Microsoft.CodeAnalysis.RefKind.Ref => SyntaxKind.RefKeyword,
                Microsoft.CodeAnalysis.RefKind.Out => SyntaxKind.OutKeyword,
                Microsoft.CodeAnalysis.RefKind.In => SyntaxKind.InKeyword,
                Microsoft.CodeAnalysis.RefKind.RefReadOnlyParameter => SyntaxKind.InKeyword,
                _ => null,
            };
            return kind == null ? argument : argument.WithRefKindKeyword(Token(kind.Value));
        }

        internal static TypeSyntax TypeName(ITypeSymbol type)
        {
            var syntax = ParseTypeName(type.ToDisplayString(TypeFormat));
            return type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated
                ? syntax.WithAdditionalAnnotations(new SyntaxAnnotation("Stunts.RuntimeType", type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(TypeFormat)))
                : syntax;
        }

        internal static SyntaxToken IdentifierToken(string name)
            => Identifier(SyntaxFacts.GetKeywordKind(name) == SyntaxKind.None ? name : "@" + name);

        static SyntaxTokenList Modifiers(ISymbol symbol, bool isOverride, bool explicitInterface, IAssemblySymbol assembly)
        {
            var isUnsafe = UsesPointer(symbol);
            if (explicitInterface)
                return isUnsafe ? TokenList(Token(SyntaxKind.UnsafeKeyword)) : TokenList();

            // An override cannot change accessibility (CS0507).
            var tokens = new List<SyntaxToken>(AccessibilityModifiers(isOverride
                ? InterceptedMembers.OverrideAccessibility(symbol, assembly)
                : symbol.DeclaredAccessibility));
            if (isOverride)
                tokens.Add(Token(SyntaxKind.OverrideKeyword));
            if (isUnsafe)
                tokens.Add(Token(SyntaxKind.UnsafeKeyword));
            return TokenList(tokens);
        }

        static bool UsesPointer(ISymbol symbol) => symbol switch
        {
            IMethodSymbol method => UsesPointerType(method.ReturnType) || method.Parameters.Any(p => UsesPointerType(p.Type)),
            IPropertySymbol property => UsesPointerType(property.Type) || property.Parameters.Any(p => UsesPointerType(p.Type)),
            IEventSymbol ev => UsesPointerType(ev.Type),
            _ => false,
        };

        static bool UsesPointerType(ITypeSymbol type) => type switch
        {
            IPointerTypeSymbol or IFunctionPointerTypeSymbol => true,
            IArrayTypeSymbol array => UsesPointerType(array.ElementType),
            _ => false,
        };

        static ThrowExpressionSyntax ThrowNotImplemented()
            => ThrowExpression(ObjectCreationExpression(ParseTypeName("global::System.NotImplementedException")).WithArgumentList(ArgumentList()));

        static string ParameterSignature(ISymbol member)
        {
            if (member is IMethodSymbol method)
                return method.Name + "`" + method.Arity + "(" + string.Join(",", method.Parameters.Select(ParameterKey)) + ")";
            if (member is IPropertySymbol property && property.IsIndexer)
                return "this(" + string.Join(",", property.Parameters.Select(ParameterKey)) + ")";
            return member.Kind + ":" + member.Name;
        }

        static string ParameterKey(IParameterSymbol parameter)
            => (parameter.RefKind == Microsoft.CodeAnalysis.RefKind.None ? "" : "ref ") + TypeSignature(parameter.Type);

        static string TypeSignature(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol { TypeParameterKind: TypeParameterKind.Method } tp => "!!" + tp.Ordinal,
            IArrayTypeSymbol array => TypeSignature(array.ElementType) + "[" + new string(',', array.Rank - 1) + "]",
            IPointerTypeSymbol pointer => TypeSignature(pointer.PointedAtType) + "*",
            INamedTypeSymbol named when named.IsGenericType =>
                named.OriginalDefinition.ToDisplayString() + "<" + string.Join(",", named.TypeArguments.Select(TypeSignature)) + ">",
            _ => type.WithNullableAnnotation(NullableAnnotation.None).ToDisplayString(),
        };
    }
}
