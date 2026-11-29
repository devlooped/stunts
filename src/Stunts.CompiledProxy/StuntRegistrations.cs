using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Stunts.CodeAnalysis;
using Stunts.Processors;

namespace Stunts
{
    /// <summary>A generated stunt, with the assemblies that request it at run time.</summary>
    sealed class GeneratedStunt
    {
        public GeneratedStunt(string name, string shortName, INamedTypeSymbol[] types, SyntaxNode source, SyntaxNode? syntax)
            => (Name, ShortName, Types, Source, Syntax) = (name, shortName, types, source, syntax);

        public string Name { get; }

        public string ShortName { get; }

        public INamedTypeSymbol[] Types { get; }

        public SyntaxNode Source { get; }

        /// <summary>The generated syntax. Null for a cached stunt until registration has to bind it.</summary>
        public SyntaxNode? Syntax { get; set; }

        /// <summary>The cached text, when the stunt comes from the <see cref="StuntCache"/>.</summary>
        public string? Code { get; init; }

        /// <summary>Registration nested forwarders in <see cref="Syntax"/>.</summary>
        public bool Rewritten { get; set; }

        /// <summary>The source added to the compilation.</summary>
        public string? Text { get; set; }

        public SortedSet<string> Assemblies { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>
    /// Emits the module initializer that registers the typed factories of generated stunts 
    /// with the <c>CompiledStuntFactory</c>, and the stunt definitions of the externally visible 
    /// generic wrappers so referencing projects can close them. A generator with its own
    /// generator attribute adds the <see cref="StuntClosure.GeneratedSuffix"/> to the names
    /// it emits and registers under its <see cref="StuntClosure.GeneratorName"/>, so it can
    /// run on the same compilation as other generators.
    /// </summary>
    static class StuntRegistrations
    {
        const string ModuleInitializer = "System.Runtime.CompilerServices.ModuleInitializerAttribute";

        /// <summary>
        /// Declares the attribute where the framework lacks it. Partial and without attributes, 
        /// so the declarations of several generators merge.
        /// </summary>
        internal const string ModuleInitializerPolyfill =
            "namespace System.Runtime.CompilerServices { sealed partial class ModuleInitializerAttribute : global::System.Attribute { } }";

        static readonly SymbolDisplayFormat TypeFormat = SymbolDisplayFormat.FullyQualifiedFormat
            .WithMiscellaneousOptions(SymbolDisplayFormat.FullyQualifiedFormat.MiscellaneousOptions & ~SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);

        /// <summary>
        /// Adds the registration of each stunt, nesting forwarders in the containing types 
        /// of stunts that cannot be accessed from the top-level registration class.
        /// </summary>
        public static string? Register(ProcessorContext context, StuntClosure closure, IReadOnlyList<GeneratedStunt> stunts)
        {
            if (stunts.Count == 0)
                return null;

            var options = (CSharpParseOptions)context.ParseOptions;
            var assemblyName = context.Compilation.Assembly.Name;
            var body = new StringBuilder();
            var slow = new List<GeneratedStunt>();
            // The default generator keeps the overloads without a generator name.
            var generator = closure.GeneratedSuffix.Length == 0 ? "" : SymbolDisplay.FormatLiteral(closure.GeneratorName, true) + ", ";

            // Top-level stunts can be registered from the types that were already bound.
            // Re-parsing every generated tree is most of the cost once there are thousands of them.
            for (var index = 0; index < stunts.Count; index++)
            {
                var stunt = stunts[index];
                if (NeedsGeneratedSymbols(stunt))
                {
                    slow.Add(stunt);
                    continue;
                }

                foreach (var statement in Statements(context.Compilation, null, stunt, assemblyName, generator))
                    body.Append("            ").AppendLine(statement);
            }

            if (slow.Count > 0)
            {
                var trees = slow.ToDictionary(stunt => stunt, stunt => stunt.Syntax == null
                    ? CSharpSyntaxTree.ParseText(stunt.Code!, options, cancellationToken: context.CancellationToken)
                    : SyntaxTree(stunt.Syntax, options));
                var compilation = context.Compilation.AddSyntaxTrees(trees.Values);
                for (var index = 0; index < slow.Count; index++)
                    AppendBound(context, slow[index], trees[slow[index]], compilation, assemblyName, generator, body,
                        closure.GeneratedSuffix.Length == 0 ? "__RegisterStunt" + index : $"__RegisterStunt{closure.GeneratedSuffix}_{index}");
            }

            if (body.Length == 0)
                return null;

            return RegistrationText(context, ClassName(closure), body);
        }

        /// <summary>The name of the class that registers the stunts of a generator, in <c>Stunts.Generated</c>.</summary>
        public static string ClassName(StuntClosure closure) => "StuntRegistrations" + closure.GeneratedSuffix;

        static bool NeedsGeneratedSymbols(GeneratedStunt stunt)
            => stunt.Types.Any(type => type.TypeKind == TypeKind.Delegate ||
                (type.TypeKind != TypeKind.Interface && NestedTypeStunt.MustNest(type)));

        static void AppendBound(ProcessorContext context, GeneratedStunt stunt, SyntaxTree tree, Compilation compilation, string assemblyName, string generator, StringBuilder body, string method)
        {
            var root = tree.GetRoot(context.CancellationToken);
            var declaration = root.DescendantNodes().OfType<TypeDeclarationSyntax>()
                .FirstOrDefault(type => type.Identifier.ValueText == stunt.ShortName && type.BaseList != null);
            if (declaration == null ||
                compilation.GetSemanticModel(tree).GetDeclaredSymbol(declaration, context.CancellationToken) is not INamedTypeSymbol symbol)
                return;

            var statements = Statements(compilation, symbol, stunt, assemblyName, generator).ToArray();
            if (statements.Length == 0)
                return;

            var containers = declaration.Ancestors().OfType<TypeDeclarationSyntax>().ToArray();
            if (containers.Length == 0)
            {
                foreach (var statement in statements)
                    body.Append("            ").AppendLine(statement);
                return;
            }

            var updated = root.ReplaceNodes(containers, (original, rewritten) =>
            {
                var inner = Array.IndexOf(containers, original) - 1;
                var member = inner < 0
                    ? $"internal static void {method}() {{ {string.Join(" ", statements)} }}"
                    : $"internal static void {method}() => {containers[inner].Identifier.ValueText}.{method}();";
                // Cached stunts are written without re-emitting, so the member brings its own line break.
                return rewritten.AddMembers(((MemberDeclarationSyntax)SyntaxFactory.ParseMemberDeclaration(member, options: (CSharpParseOptions)context.ParseOptions)!)
                    .WithLeadingTrivia(SyntaxFactory.CarriageReturnLineFeed));
            });

            stunt.Syntax = updated;
            stunt.Rewritten = true;
            var outermost = (INamedTypeSymbol)symbol.ContainingType!;
            while (outermost.ContainingType != null)
                outermost = outermost.ContainingType;

            body.Append("            ").Append(outermost.ToDisplayString(TypeFormat)).Append('.').Append(method).AppendLine("();");
        }

        static string RegistrationText(ProcessorContext context, string className, StringBuilder body)
        {
            var code = new StringBuilder()
                .AppendLine("// <auto-generated />")
                .AppendLine("#nullable disable")
                .AppendLine("#pragma warning disable CA2255")
                .AppendLine("namespace Stunts.Generated")
                .AppendLine("{")
                .Append("    static partial class ").AppendLine(className)
                .AppendLine("    {")
                .AppendLine("        [global::System.Runtime.CompilerServices.ModuleInitializer]")
                .AppendLine("        internal static void Initialize()")
                .AppendLine("        {")
                .Append(body)
                .AppendLine("        }")
                .AppendLine("    }")
                .AppendLine("}");

            if (context.Compilation.GetTypeByMetadataName(ModuleInitializer) is not INamedTypeSymbol attribute ||
                !context.Compilation.IsSymbolAccessibleWithin(attribute, context.Compilation.Assembly))
            {
                code.AppendLine().AppendLine(ModuleInitializerPolyfill);
            }

            return code.ToString();
        }

        // The scaffold already has a syntax tree. Re-parsing its normalized text just to
        // read the generated constructors dominated registration for thousands of stunts.
        static SyntaxTree SyntaxTree(SyntaxNode syntax, CSharpParseOptions options)
        {
            var tree = syntax.SyntaxTree;
            if (tree != null && tree.GetRoot() == syntax)
                return tree.Options.Equals(options) ? tree : tree.WithRootAndOptions(syntax, options);

            return CSharpSyntaxTree.Create((CSharpSyntaxNode)syntax, options);
        }

        static IEnumerable<IMethodSymbol> BaseConstructors(Compilation compilation, GeneratedStunt stunt)
        {
            var classBase = stunt.Types.FirstOrDefault(type => type.TypeKind is TypeKind.Class or TypeKind.Struct);
            var type = classBase ?? compilation.GetSpecialType(SpecialType.System_Object);
            return type.InstanceConstructors.Where(constructor => constructor.MethodKind == MethodKind.Constructor && !constructor.IsStatic);
        }

        // MemberScaffold copies only the base constructors the generated type can call.
        static bool PublicParameter(ITypeSymbol type) => type switch
        {
            IArrayTypeSymbol array => PublicParameter(array.ElementType),
            INamedTypeSymbol named => named.DeclaredAccessibility is not (Accessibility.Protected or Accessibility.ProtectedOrInternal or Accessibility.ProtectedAndInternal or Accessibility.Private) &&
                (named.ContainingType == null || PublicParameter(named.ContainingType)) &&
                named.TypeArguments.All(PublicParameter),
            _ => true,
        };

        static bool ScaffoldEmits(IMethodSymbol constructor, Compilation compilation)
            => constructor.DeclaredAccessibility switch
            {
                Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal => true,
                Accessibility.Internal => constructor.ContainingAssembly.GivesAccessTo(compilation.Assembly),
                Accessibility.ProtectedAndInternal => SymbolEqualityComparer.Default.Equals(constructor.ContainingAssembly, compilation.Assembly),
                _ => false,
            };

        // Binding a delegate to an Invoke method with a pointer in its signature needs an unsafe context.
        static bool HasUnsafeInvoke(ITypeSymbol type)
            => type is INamedTypeSymbol { DelegateInvokeMethod: IMethodSymbol invoke } &&
                invoke.Parameters.Select(parameter => parameter.Type).Append(invoke.ReturnType)
                    .Any(used => MemberScaffold.Holder(used) == Annotations.PointerRef);

        static IEnumerable<string> Statements(Compilation compilation, INamedTypeSymbol? symbol, GeneratedStunt stunt, string assemblyName, string generator)
        {
            var stuntName = symbol?.ToDisplayString(TypeFormat) ?? "global::" + stunt.Name;
            var types = "new global::System.Type[] { " + string.Join(", ", stunt.Types.Select(type => $"typeof({type.ToDisplayString(TypeFormat)})")) + " }";
            var delegateType = stunt.Types[0].TypeKind == TypeKind.Delegate ? stunt.Types[0].ToDisplayString(TypeFormat) : null;
            var unsafeInvoke = HasUnsafeInvoke(stunt.Types[0]);
            var within = (ISymbol?)symbol?.ContainingType ?? compilation.Assembly;

            var constructors = new List<string>();
            var signatures = new HashSet<string>(StringComparer.Ordinal);
            var expanded = new List<(string Signature, string Constructor)>();
            foreach (var constructor in symbol?.InstanceConstructors ?? BaseConstructors(compilation, stunt))
            {
                var accessibility = constructor.DeclaredAccessibility;
                if (symbol == null)
                {
                    if (!ScaffoldEmits(constructor, compilation))
                        continue;

                    // The scaffold republishes a callable base constructor as public when every
                    // parameter type is public, including a protected default constructor.
                    accessibility = constructor.Parameters.All(parameter => PublicParameter(parameter.Type))
                        ? Accessibility.Public
                        : Accessibility.Protected;
                }

                if (accessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal) ||
                    constructor.Parameters.Any(parameter =>
                        parameter.RefKind is not (RefKind.None or RefKind.In) ||
                        parameter.Type.IsRefLikeType ||
                        parameter.Type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.Error ||
                        !compilation.IsSymbolAccessibleWithin(parameter.Type, within)) ||
                    IsObsoleteError(constructor) ||
                    RequiresMemberInitializer(constructor))
                    continue;

                var parameterTypes = constructor.Parameters.Select(parameter => parameter.Type.ToDisplayString(TypeFormat)).ToArray();
                var signature = string.Join(", ", parameterTypes);
                signatures.Add(signature);
                constructors.Add(Constructor(parameterTypes, parameterTypes.Select((type, index) => $"({type})args[{index}]")));

                // Like C#, a params array can be omitted entirely, unless another constructor has that signature.
                if (constructor.Parameters.LastOrDefault() is { IsParams: true, Type: IArrayTypeSymbol array })
                {
                    var head = parameterTypes.Take(parameterTypes.Length - 1).ToArray();
                    expanded.Add((string.Join(", ", head), Constructor(head, head
                        .Select((type, index) => $"({type})args[{index}]")
                        .Concat(new[] { $"global::System.Array.Empty<{array.ElementType.ToDisplayString(TypeFormat)}>()" }))));
                }
            }

            constructors.AddRange(expanded.Where(x => signatures.Add(x.Signature)).Select(x => x.Constructor));

            string Constructor(string[] parameterTypes, IEnumerable<string> arguments)
            {
                var creation = $"new {stuntName}({string.Join(", ", arguments)})";
                if (delegateType != null)
                    creation = $"new {delegateType}({creation}.Invoke)";
                if (unsafeInvoke)
                    creation = $"{{ unsafe {{ return {creation}; }} }}";

                return "new global::Stunts.StuntConstructor(new global::System.Type[] { " +
                    string.Join(", ", parameterTypes.Select(type => $"typeof({type})")) +
                    $" }}, args => {creation})";
            }

            if (constructors.Count == 0)
                yield break;

            foreach (var assembly in stunt.Assemblies)
            {
                var requester = assembly == assemblyName
                    ? $"typeof({stuntName}).Assembly"
                    : SymbolDisplay.FormatLiteral(assembly, true);

                yield return $"global::Stunts.CompiledStuntFactory.Register({generator}{requester}, typeof({stuntName}), {types}, {string.Join(", ", constructors)});";
            }
        }

        /// <summary>
        /// Emits the stunt definitions of the externally visible generic wrappers in the compilation, 
        /// which <see cref="StuntClosure"/> reads to close them in referencing projects.
        /// </summary>
        public static string? Definitions(ProcessorContext context, StuntClosure closure, IEnumerable<IMethodSymbol> methods)
        {
            if (context.Compilation.GetTypeByMetadataName(StuntClosure.DefinitionAttributeName) == null)
                return null;

            var typeName = closure.DefinitionsTypeName;
            var separator = typeName.LastIndexOf('.');

            var assemblyName = context.Compilation.Assembly.Name;
            var members = new StringBuilder();
            var index = 0;
            foreach (var method in methods.Distinct<IMethodSymbol>(SymbolEqualityComparer.Default))
            {
                if (!method.IsGenericMethod || !IsExternallyVisible(method) ||
                    DocumentationCommentId.CreateDeclarationId(method) is not string id)
                    continue;

                var result = closure.GetDefinitions(method, context.CancellationToken);
                if (result.Error != StuntClosureError.None || result.IsLeaf)
                    continue;

                // The stunt definition of a method that just forwards its own type parameters is implied.
                if (result.Definitions.Length == 1 && result.Definitions[0].Assembly == assemblyName &&
                    result.Definitions[0].Types.SequenceEqual<ITypeSymbol>(method.TypeParameters.Cast<ITypeSymbol>(), SymbolEqualityComparer.Default))
                    continue;

                var typeParameters = string.Join(", ", method.TypeParameters.Select(parameter => parameter.Name));
                var constraints = Constraints(method.TypeParameters);
                foreach (var stuntDefinition in result.Definitions.Where(stuntDefinition => stuntDefinition.Types.All(IsPublic)))
                {
                    var parameters = string.Join(", ", stuntDefinition.Types.Select((type, i) => $"{type.ToDisplayString(TypeFormat)} p{i}"));
                    members
                        .Append("        [global::Stunts.StuntDefinition(").Append(SymbolDisplay.FormatLiteral(id, true)).Append(", ")
                        .Append(SymbolDisplay.FormatLiteral(stuntDefinition.Assembly, true)).AppendLine(")]")
                        .Append("        public static void __Definition").Append(index++).Append('<').Append(typeParameters).Append(">(")
                        .Append(parameters).Append(')').Append(constraints).AppendLine(" { }");
                }
            }

            if (members.Length == 0)
                return null;

            return new StringBuilder()
                .AppendLine("// <auto-generated />")
                .AppendLine("#nullable disable")
                .Append("namespace ").AppendLine(typeName.Substring(0, separator))
                .AppendLine("{")
                .AppendLine("    /// <summary>Describes the stunts created by the generic wrappers in this assembly.</summary>")
                .AppendLine("    [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]")
                .Append("    public static class ").AppendLine(typeName.Substring(separator + 1))
                .AppendLine("    {")
                .Append(members)
                .AppendLine("    }")
                .AppendLine("}")
                .ToString();
        }

        static string Constraints(ImmutableArray<ITypeParameterSymbol> parameters)
        {
            var builder = new StringBuilder();
            foreach (var parameter in parameters)
            {
                var constraints = new List<string>();
                if (parameter.HasUnmanagedTypeConstraint)
                    constraints.Add("unmanaged");
                else if (parameter.HasValueTypeConstraint)
                    constraints.Add("struct");
                else if (parameter.HasReferenceTypeConstraint)
                    constraints.Add("class");
                else if (parameter.HasNotNullConstraint)
                    constraints.Add("notnull");

                // StuntDefinitions is public, so a non-public constraint type cannot appear in the clause.
                // The parameter types still carry the stunt definition.
                constraints.AddRange(parameter.ConstraintTypes.Where(IsPublic).Select(type => type.ToDisplayString(TypeFormat)));
                if (parameter.HasConstructorConstraint)
                    constraints.Add("new()");

                if (constraints.Count > 0)
                    builder.Append(" where ").Append(parameter.Name).Append(" : ").Append(string.Join(", ", constraints));
            }

            return builder.ToString();
        }

        static bool IsExternallyVisible(ISymbol symbol)
        {
            for (var current = symbol; current != null && current is not INamespaceSymbol; current = current.ContainingSymbol)
            {
                if (current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal))
                    return false;
            }

            return true;
        }

        // An obsolete-as-error constructor can be declared, but the registration is not
        // itself obsolete, so calling it is CS0619. Required members make `new T(...)`
        // illegal unless the constructor is marked SetsRequiredMembers (CS9035).
        static bool IsObsoleteError(ISymbol symbol)
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                if (attribute.AttributeClass is not INamedTypeSymbol type ||
                    type.Name != "ObsoleteAttribute" ||
                    type.ContainingNamespace?.ToDisplayString() != "System" ||
                    attribute.ConstructorArguments.Length < 2 ||
                    attribute.ConstructorArguments[1].Value is not true)
                    continue;

                return true;
            }

            return false;
        }

        static bool RequiresMemberInitializer(IMethodSymbol constructor)
        {
            if (HasAttribute(constructor, "System.Runtime.CompilerServices.SetsRequiredMembersAttribute") ||
                HasAttribute(constructor, "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"))
                return false;

            for (var type = constructor.ContainingType; type != null; type = type.BaseType)
            {
                foreach (var member in type.GetMembers())
                {
                    if (!member.IsStatic && IsRequiredMember(member))
                        return true;
                }
            }

            return false;
        }

        // `required` is a modifier. Source symbols expose it as IsRequired, while
        // metadata symbols also carry RequiredMemberAttribute.
        static bool IsRequiredMember(ISymbol member) => member switch
        {
            IFieldSymbol field => field.IsRequired || HasAttribute(field, "System.Runtime.CompilerServices.RequiredMemberAttribute"),
            IPropertySymbol property => property.IsRequired || HasAttribute(property, "System.Runtime.CompilerServices.RequiredMemberAttribute"),
            _ => false,
        };

        static bool HasAttribute(ISymbol symbol, string metadataName)
        {
            foreach (var attribute in symbol.GetAttributes())
            {
                if (attribute.AttributeClass is INamedTypeSymbol type && MetadataName(type) == metadataName)
                    return true;
            }

            return false;
        }

        static string MetadataName(INamedTypeSymbol type)
        {
            var name = type.ContainingType != null ? MetadataName(type.ContainingType) + "+" + type.Name : type.Name;
            var ns = type.ContainingNamespace;
            if (type.ContainingType != null || ns == null || ns.IsGlobalNamespace)
                return name;
            return ns.ToDisplayString() + "." + name;
        }

        static bool IsPublic(ITypeSymbol type) => type switch
        {
            ITypeParameterSymbol => true,
            IArrayTypeSymbol array => IsPublic(array.ElementType),
            IPointerTypeSymbol => false,
            INamedTypeSymbol named => named.TypeKind != TypeKind.Error &&
                named.DeclaredAccessibility == Accessibility.Public &&
                (named.ContainingType == null || IsPublic(named.ContainingType)) &&
                named.TypeArguments.All(IsPublic),
            _ => false,
        };
    }
}
