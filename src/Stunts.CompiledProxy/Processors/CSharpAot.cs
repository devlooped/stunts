using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Stunts.Processors
{
    /// <summary>Roots closed stunts and emits statically typed default value factories.</summary>
    public class CSharpAot : ISyntaxProcessor
    {
        /// <inheritdoc/>
        public ProcessorPhase Phase => ProcessorPhase.Fixup;

        /// <inheritdoc/>
        public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
        {
            if (syntax is not CompilationUnitSyntax unit)
                return syntax;

            var declaration = unit.DescendantNodes().OfType<TypeDeclarationSyntax>().FirstOrDefault(type => type.BaseList != null);
            if (declaration == null)
                return syntax;

            var suppression = context.Compilation.GetTypeByMetadataName(WellKnownTypes.UnconditionalSuppressMessageAttribute);
            var canAnnotate = suppression != null && context.Compilation.IsSymbolAccessibleWithin(suppression, context.Compilation.Assembly);
            var model = context.Compilation.GetSemanticModel(syntax.SyntaxTree);
            if (model.GetDeclaredSymbol(declaration) is not INamedTypeSymbol symbol)
                return syntax;

            var types = new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
            var asyncAdapters = new HashSet<string>();
            var registrations = new List<StatementSyntax>();
            var usesQueryable = false;
            var streamDefinition = StreamRegistration.FindDefinition(context.Compilation);
            void RegisterAwaitable(ITypeSymbol type)
            {
                if (type is not INamedTypeSymbol named || !named.IsGenericType)
                    return;

                var definition = named.OriginalDefinition.ToDisplayString();
                if (definition != "System.Threading.Tasks.Task<TResult>" &&
                    definition != "System.Threading.Tasks.ValueTask<TResult>")
                    return;

                var argument = named.TypeArguments[0];
                if (argument.TypeKind is TypeKind.TypeParameter or TypeKind.Error || argument.IsRefLikeType)
                    return;

                var name = argument.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                if (asyncAdapters.Add(name))
                    registrations.Add(ParseStatement($"global::Stunts.AsyncRegistry.Register<{name}>();"));
            }
            void Register(ITypeSymbol type)
            {
                if (type.SpecialType == SpecialType.System_Void || type.IsRefLikeType ||
                    type.TypeKind is TypeKind.Pointer or TypeKind.FunctionPointer or TypeKind.TypeParameter or TypeKind.Error ||
                    !types.Add(type))
                    return;

                var name = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                var expression = $"default({name})";
                var fallback = expression;
                var needsRegistration = false;
                if (type is IArrayTypeSymbol array)
                {
                    needsRegistration = true;
                    Register(array.ElementType);
                    expression = EmptyArray(array);
                }
                else if (type is INamedTypeSymbol named)
                {
                    foreach (var argument in named.TypeArguments)
                        Register(argument);
                    var definition = named.OriginalDefinition.ToDisplayString();
                    var arguments = named.TypeArguments.Select(argument => argument.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)).ToArray();
                    // A struct whose implicit constructor would leave required members unset (CS9035),
                    // or whose parameterless constructor the consumer cannot call, keeps default(T).
                    var constructible = named.IsValueType && !named.IsTupleType &&
                        named.OriginalDefinition.SpecialType != SpecialType.System_Nullable_T &&
                        StuntFingerprint.CanConstructValueType(named, context.Compilation.Assembly);

                    if (named.SpecialType == SpecialType.System_Array)
                    {
                        needsRegistration = true;
                        expression = "throw new global::System.ArgumentException(\"type\")";
                    }
                    else if (definition == "System.Threading.Tasks.Task<TResult>")
                    {
                        needsRegistration = true;
                        var bang = named.TypeArguments[0].IsValueType ? "" : "!";
                        expression = $"global::System.Threading.Tasks.Task.FromResult<{arguments[0]}>(provider.GetDefault<{arguments[0]}>(){bang})";
                    }
                    else if (definition == "System.Threading.Tasks.ValueTask<TResult>")
                    {
                        needsRegistration = true;
                        var bang = named.TypeArguments[0].IsValueType ? "" : "!";
                        expression = $"new {name}(provider.GetDefault<{arguments[0]}>(){bang})";
                    }
                    else if (definition == "System.Collections.Generic.IEnumerable<T>")
                    {
                        needsRegistration = true;
                        expression = EmptyArray(context.Compilation.CreateArrayTypeSymbol(named.TypeArguments[0]));
                    }
                    else if (StreamRegistration.GetElement(streamDefinition, named) is ITypeSymbol element)
                    {
                        needsRegistration = true;
                        var argument = element.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                        expression = $"global::Stunts.AsyncRegistry.EmptyStream<{argument}>()";
                        fallback += "!";
                        registrations.Add(ParseStatement($"global::Stunts.AsyncRegistry.RegisterStream<{argument}>();"));
                    }
                    else if (named.Name == "ValueTuple" && named.ContainingNamespace.ToDisplayString() == "System" && arguments.Length > 0)
                    {
                        needsRegistration = true;
                        expression = $"new global::System.ValueTuple<{string.Join(", ", arguments)}>({string.Join(", ", named.TypeArguments.Select((argument, i) => $"provider.GetDefault<{arguments[i]}>(){(argument.IsValueType ? "" : "!")}"))})";
                    }
                    else if (named.ContainingNamespace.ToDisplayString() == "System.Linq" && named.Name == "IQueryable")
                    {
                        needsRegistration = true;
                        usesQueryable = true;
                        expression = "throw new global::System.NotSupportedException(\"Queryable defaults require dynamic code. Register a typed DefaultValueProvider factory for Native AOT.\")";
                    }
                    else if (named.IsValueType)
                    {
                        needsRegistration = true;
                        if (constructible)
                            expression = $"new {name}()";
                    }

                    if (constructible)
                        fallback = $"new {name}()";
                }

                if (needsRegistration)
                    registrations.Add(ParseStatement($"global::Stunts.DefaultValueProvider.RegisterGenerated<{name}>(provider => {expression}, () => {fallback});"));
            }

            foreach (var method in symbol.GetMembers().OfType<IMethodSymbol>().Where(method => !method.IsStatic))
            {
                if (method.IsGenericMethod)
                {
                    if (StreamRegistration.GetElement(streamDefinition, method.ReturnType) != null)
                        Register(method.ReturnType);
                    continue;
                }

                if (method.MethodKind == MethodKind.PropertyGet &&
                    method.ExplicitInterfaceImplementations.Length == 1 &&
                    method.ExplicitInterfaceImplementations[0].ContainingType.Name == nameof(IStunt) &&
                    method.ExplicitInterfaceImplementations[0].ContainingType.ContainingNamespace?.ToDisplayString() == "Stunts")
                    continue;

                Register(method.ReturnType);
                RegisterAwaitable(method.ReturnType);
                foreach (var parameter in method.Parameters.Where(parameter => parameter.RefKind == RefKind.Out))
                    Register(parameter.Type);
            }

            var updated = canAnnotate
                ? (TypeDeclarationSyntax)new RootedMetadata().Visit(declaration)! : declaration;
            if (registrations.Count > 0)
                updated = updated.AddMembers(ConstructorDeclaration(declaration.Identifier)
                    .WithModifiers(TokenList(Token(SyntaxKind.StaticKeyword)))
                    .WithBody(RegistrationWarnings.ForDefaults(types).ApplyTo(Block(registrations))));
            if (usesQueryable)
                updated = updated.WithAdditionalAnnotations(new SyntaxAnnotation("Stunts.AotQueryable"));
            return unit.ReplaceNode(declaration, updated);
        }

        static string EmptyArray(IArrayTypeSymbol array)
        {
            var syntax = (ArrayTypeSyntax)ParseTypeName(array.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat));
            var rank = syntax.RankSpecifiers[0].WithSizes(SeparatedList<ExpressionSyntax>(
                Enumerable.Repeat<ExpressionSyntax>(LiteralExpression(SyntaxKind.NumericLiteralExpression, Literal(0)), array.Rank)));
            return SyntaxText.EmitExpression(ArrayCreationExpression(syntax.WithRankSpecifiers(syntax.RankSpecifiers.Replace(syntax.RankSpecifiers[0], rank))));
        }

        sealed class RootedMetadata : CSharpSyntaxRewriter
        {
            static readonly AttributeListSyntax metadata = ParseCompilationUnit(
                "[global::System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage(\"Trimming\", \"IL2026\", Justification = \"CompiledStuntFactory.Register preserves all members of registered stunts.\")] class Placeholder {}")
                .Members.OfType<ClassDeclarationSyntax>().Single().AttributeLists.Single();

            static SyntaxList<AttributeListSyntax> Root(SyntaxList<AttributeListSyntax> attributes) => attributes.Add(metadata);

            public override SyntaxNode? VisitMethodDeclaration(MethodDeclarationSyntax node)
                => node.TypeParameterList == null ? node.WithAttributeLists(Root(node.AttributeLists)) : node;

            public override SyntaxNode? VisitConstructorDeclaration(ConstructorDeclarationSyntax node)
                => node.WithAttributeLists(Root(node.AttributeLists));

            public override SyntaxNode? VisitAccessorDeclaration(AccessorDeclarationSyntax node)
                => node.WithAttributeLists(Root(node.AttributeLists));

            public override SyntaxNode? VisitPropertyDeclaration(PropertyDeclarationSyntax node)
            {
                if (node.Identifier.ValueText == nameof(IStunt.Behaviors) &&
                    node.ExplicitInterfaceSpecifier?.Name.ToString() == nameof(IStunt))
                    return node;

                if (node.ExpressionBody != null)
                    return node.WithExpressionBody(null).WithSemicolonToken(default)
                        .WithAccessorList(AccessorList(SingletonList(
                            AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
                                .WithAttributeLists(Root(default))
                                .WithExpressionBody(node.ExpressionBody)
                                .WithSemicolonToken(Token(SyntaxKind.SemicolonToken)))));
                return base.VisitPropertyDeclaration(node);
            }

            public override SyntaxNode? VisitIndexerDeclaration(IndexerDeclarationSyntax node)
            {
                if (node.ExpressionBody != null)
                    return node.WithExpressionBody(null).WithSemicolonToken(default)
                        .WithAccessorList(AccessorList(SingletonList(
                            AccessorDeclaration(SyntaxKind.GetAccessorDeclaration)
                                .WithAttributeLists(Root(default))
                                .WithExpressionBody(node.ExpressionBody)
                                .WithSemicolonToken(Token(SyntaxKind.SemicolonToken)))));
                return base.VisitIndexerDeclaration(node);
            }
        }
    }
}
