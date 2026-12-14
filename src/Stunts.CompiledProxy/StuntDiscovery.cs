using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Stunts.CodeAnalysis;

namespace Stunts
{
    enum DiscoveredNodeKind : byte
    {
        None = 0,
        Invocation = 1,
        AssemblyAttribute = 2,
        GeneratorMethod = 3,
    }

    readonly record struct DiscoveredNode(
        DiscoveredNodeKind Kind,
        Location Location,
        int RawKind,
        string? Name,
        bool IsExternallyVisible = false);

    readonly record struct DiscoveredProviderNode(
        int ProviderIndex,
        Location Location,
        int RawKind);

    /// <summary>
    /// Incremental syntax discovery and semantic resolution for stunt generation candidates,
    /// assembly registrations, generic wrapper declarations, and custom candidate providers.
    /// </summary>
    static class StuntDiscovery
    {
        public static bool IsInterestingNode(SyntaxNode node, bool hasRegistrationAttribute) => node switch
        {
            InvocationExpressionSyntax invocation => IsCandidateInvocation(invocation),
            AttributeSyntax attribute => hasRegistrationAttribute &&
                attribute.Parent is AttributeListSyntax { Target.Identifier.RawKind: (int)SyntaxKind.AssemblyKeyword } &&
                HasGenericName(attribute.Name),
            MethodDeclarationSyntax method => method.TypeParameterList != null && method.AttributeLists.Count > 0,
            LocalFunctionStatementSyntax local => local.TypeParameterList != null && local.AttributeLists.Count > 0,
            _ => false,
        };

        public static DiscoveredNode Discover(SyntaxNode node, bool hasRegistrationAttribute) => node switch
        {
            InvocationExpressionSyntax invocation when TryGetInvocationName(invocation, out var name)
                => new DiscoveredNode(DiscoveredNodeKind.Invocation, invocation.GetLocation(), invocation.RawKind, name),
            AttributeSyntax attribute when hasRegistrationAttribute &&
                attribute.Parent is AttributeListSyntax { Target.Identifier.RawKind: (int)SyntaxKind.AssemblyKeyword } &&
                HasGenericName(attribute.Name)
                => new DiscoveredNode(DiscoveredNodeKind.AssemblyAttribute, attribute.GetLocation(), attribute.RawKind, null),
            MethodDeclarationSyntax method when method.TypeParameterList != null && method.AttributeLists.Count > 0
                => new DiscoveredNode(DiscoveredNodeKind.GeneratorMethod, method.GetLocation(), method.RawKind, method.Identifier.ValueText, HasExternalModifier(method.Modifiers)),
            LocalFunctionStatementSyntax local when local.TypeParameterList != null && local.AttributeLists.Count > 0
                => new DiscoveredNode(DiscoveredNodeKind.GeneratorMethod, local.GetLocation(), local.RawKind, local.Identifier.ValueText, IsExternallyVisible: false),
            _ => default,
        };

        public static bool IsProviderCandidate(SyntaxNode node, ImmutableArray<IStuntCandidatesProvider> providers)
        {
            for (var i = 0; i < providers.Length; i++)
            {
                if (providers[i].IsCandidate(node))
                    return true;
            }

            return false;
        }

        public static ImmutableArray<DiscoveredProviderNode> DiscoverProviderNodes(
            SyntaxNode node,
            ImmutableArray<IStuntCandidatesProvider> providers)
        {
            ImmutableArray<DiscoveredProviderNode>.Builder? builder = null;
            Location? location = null;
            for (var i = 0; i < providers.Length; i++)
            {
                if (!providers[i].IsCandidate(node))
                    continue;

                builder ??= ImmutableArray.CreateBuilder<DiscoveredProviderNode>();
                location ??= node.GetLocation();
                builder.Add(new DiscoveredProviderNode(i, location, node.RawKind));
            }

            return builder?.ToImmutable() ?? ImmutableArray<DiscoveredProviderNode>.Empty;
        }

        /// <summary>
        /// Gets the stunts requested by generator method invocations (closing generic wrappers),
        /// assembly attributes, and custom candidate providers, with the name of the assembly
        /// that requests each at run time.
        /// </summary>
        public static List<(SyntaxNode Source, INamedTypeSymbol[] Types, string Assembly)> GetStunts(
            ProcessorContext context,
            StuntClosure closure,
            Type? registrationAttribute,
            ImmutableArray<DiscoveredNode> discovered,
            ImmutableArray<DiscoveredProviderNode> providerNodes,
            ImmutableArray<IStuntCandidatesProvider> providers,
            Dictionary<SyntaxTree, SemanticModel> models)
        {
            var compilation = context.Compilation;
            var cancellationToken = context.CancellationToken;
            var roots = new Dictionary<SyntaxTree, SyntaxNode>();
            SemanticModel Model(SyntaxTree tree)
            {
                if (!models.TryGetValue(tree, out var model))
                    models.Add(tree, model = compilation.GetSemanticModel(tree));
                return model;
            }
            SyntaxNode Root(SyntaxTree tree)
            {
                if (!roots.TryGetValue(tree, out var root))
                    roots.Add(tree, root = tree.GetRoot(cancellationToken));
                return root;
            }

            // Every collected invocation carries its method name. Only names of known
            // generator methods are bound, whether or not the call has explicit type arguments.
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in discovered)
            {
                if (item.Kind == DiscoveredNodeKind.GeneratorMethod && item.Name != null)
                    names.Add(item.Name);
            }

            foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            {
                foreach (var id in closure.DefinitionMethods(assembly).Select(group => group.Key))
                    names.Add(MethodName(id));
            }

            // Identity forwards are omitted from the definition methods, so their names come from the attribute.
            closure.AddReferencedGeneratorNames(names);

            var own = compilation.Assembly.Name;
            var matched = new List<(DiscoveredNode Item, SyntaxNode Root, SemanticModel Model)>();
            foreach (var item in discovered)
            {
                if (item.Kind == DiscoveredNodeKind.Invocation)
                {
                    if (item.Name != null && !names.Contains(item.Name))
                        continue;
                }
                else if (item.Kind == DiscoveredNodeKind.AssemblyAttribute)
                {
                    if (registrationAttribute == null)
                        continue;
                }
                else
                {
                    continue;
                }

                if (item.Location.SourceTree is not SyntaxTree tree || !compilation.ContainsSyntaxTree(tree))
                    continue;

                matched.Add((item, Root(tree), Model(tree)));
            }

            var results = new List<(SyntaxNode Source, INamedTypeSymbol[] Types, string Assembly)>(matched.Count);
            if (matched.Count >= 32)
            {
                var slots = new List<(SyntaxNode Source, INamedTypeSymbol[] Types, string Assembly)>?[matched.Count];
                var parallel = new ParallelOptions { CancellationToken = cancellationToken };
                Parallel.For(0, matched.Count, parallel, index =>
                {
                    var (item, root, model) = matched[index];
                    ResolveNode(item, root, model, closure, registrationAttribute, own, cancellationToken, ref slots[index]);
                });

                for (var i = 0; i < slots.Length; i++)
                {
                    if (slots[i] is List<(SyntaxNode, INamedTypeSymbol[], string)> list)
                        results.AddRange(list);
                }
            }
            else
            {
                for (var i = 0; i < matched.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var (item, root, model) = matched[i];
                    List<(SyntaxNode, INamedTypeSymbol[], string)>? list = results;
                    ResolveNode(item, root, model, closure, registrationAttribute, own, cancellationToken, ref list);
                }
            }

            foreach (var item in providerNodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item.Location.SourceTree is not SyntaxTree tree || !compilation.ContainsSyntaxTree(tree))
                    continue;

                if (FindNode(Root(tree), item.Location.SourceSpan, item.RawKind) is not SyntaxNode node)
                    continue;

                foreach (var (source, types) in providers[item.ProviderIndex].GetCandidates(node, context))
                {
                    if (!types.IsDefaultOrEmpty && types.All(CanGenerateFor))
                        results.Add((source, types.Select(type => (INamedTypeSymbol)type.WithNullableAnnotation(NullableAnnotation.None)).ToArray(), own));
                }
            }

            return results;
        }

        static void ResolveNode(
            DiscoveredNode item,
            SyntaxNode root,
            SemanticModel model,
            StuntClosure closure,
            Type? registrationAttribute,
            string own,
            CancellationToken cancellationToken,
            ref List<(SyntaxNode Source, INamedTypeSymbol[] Types, string Assembly)>? target)
        {
            switch (item.Kind)
            {
                case DiscoveredNodeKind.Invocation:
                    if (FindNode(root, item.Location.SourceSpan, item.RawKind) is not InvocationExpressionSyntax invocation)
                        return;

                    if (model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method ||
                        !method.IsGenericMethod || !closure.IsGenerator(method))
                        return;

                    foreach (var (types, assembly) in closure.Close(method, cancellationToken))
                    {
                        if (Candidate(types) is INamedTypeSymbol[] candidate)
                            (target ??= new List<(SyntaxNode, INamedTypeSymbol[], string)>(1)).Add((invocation, candidate, assembly));
                    }
                    break;

                case DiscoveredNodeKind.AssemblyAttribute:
                    if (registrationAttribute == null ||
                        FindNode(root, item.Location.SourceSpan, item.RawKind) is not AttributeSyntax attribute)
                        return;

                    if (model.GetSymbolInfo(attribute, cancellationToken).Symbol is IMethodSymbol constructor &&
                        constructor.ContainingType is { IsGenericType: true } type &&
                        type.IsRegistrationAttribute(registrationAttribute) &&
                        Candidate(type.TypeArguments) is INamedTypeSymbol[] registered)
                        (target ??= new List<(SyntaxNode, INamedTypeSymbol[], string)>(1)).Add((attribute, registered, own));
                    break;
            }
        }

        /// <summary>Gets the externally visible generator methods declared in source.</summary>
        public static IEnumerable<IMethodSymbol> GetGeneratorMethods(
            ProcessorContext context,
            StuntClosure closure,
            ImmutableArray<DiscoveredNode> discovered,
            Dictionary<SyntaxTree, SemanticModel> models)
        {
            var compilation = context.Compilation;
            var cancellationToken = context.CancellationToken;
            var roots = new Dictionary<SyntaxTree, SyntaxNode>();
            SemanticModel Model(SyntaxTree tree)
            {
                if (!models.TryGetValue(tree, out var model))
                    models.Add(tree, model = compilation.GetSemanticModel(tree));
                return model;
            }
            SyntaxNode Root(SyntaxTree tree)
            {
                if (!roots.TryGetValue(tree, out var root))
                    roots.Add(tree, root = tree.GetRoot(cancellationToken));
                return root;
            }

            foreach (var item in discovered)
            {
                if (item.Kind != DiscoveredNodeKind.GeneratorMethod || !item.IsExternallyVisible)
                    continue;

                cancellationToken.ThrowIfCancellationRequested();
                if (item.Location.SourceTree is SyntaxTree tree &&
                    compilation.ContainsSyntaxTree(tree) &&
                    FindNode(Root(tree), item.Location.SourceSpan, item.RawKind) is SyntaxNode syntax &&
                    Model(tree).GetDeclaredSymbol(syntax, cancellationToken) is IMethodSymbol method &&
                    closure.IsGenerator(method))
                    yield return method;
            }
        }

        static SyntaxNode? FindNode(SyntaxNode root, Microsoft.CodeAnalysis.Text.TextSpan span, int rawKind)
        {
            var node = root.FindNode(span, getInnermostNodeForTie: true);
            for (var current = node; current != null && current.Span == span; current = current.Parent)
            {
                if (current.RawKind == rawKind)
                    return current;
            }

            return null;
        }

        static bool IsCandidateInvocation(InvocationExpressionSyntax invocation) => invocation.Expression switch
        {
            MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic.Identifier.ValueText.Length > 0,
            GenericNameSyntax generic => generic.Identifier.ValueText.Length > 0,
            // Type-inferred generic calls without explicit type arguments require at least one argument.
            MemberAccessExpressionSyntax { Name: IdentifierNameSyntax identifier } => invocation.ArgumentList.Arguments.Count > 0 && identifier.Identifier.ValueText.Length > 0,
            IdentifierNameSyntax identifier => invocation.ArgumentList.Arguments.Count > 0 && identifier.Identifier.ValueText.Length > 0,
            _ => false,
        };

        static bool TryGetInvocationName(InvocationExpressionSyntax invocation, out string name)
        {
            switch (invocation.Expression)
            {
                case MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } when generic.Identifier.ValueText.Length > 0:
                    name = generic.Identifier.ValueText;
                    return true;
                case GenericNameSyntax generic when generic.Identifier.ValueText.Length > 0:
                    name = generic.Identifier.ValueText;
                    return true;
                case MemberAccessExpressionSyntax { Name: IdentifierNameSyntax identifier } when invocation.ArgumentList.Arguments.Count > 0 && identifier.Identifier.ValueText.Length > 0:
                    name = identifier.Identifier.ValueText;
                    return true;
                case IdentifierNameSyntax identifier when invocation.ArgumentList.Arguments.Count > 0 && identifier.Identifier.ValueText.Length > 0:
                    name = identifier.Identifier.ValueText;
                    return true;
                default:
                    name = "";
                    return false;
            }
        }

        static bool HasGenericName(NameSyntax name) => name switch
        {
            GenericNameSyntax => true,
            QualifiedNameSyntax qualified => HasGenericName(qualified.Right) || HasGenericName(qualified.Left),
            AliasQualifiedNameSyntax alias => HasGenericName(alias.Name),
            _ => false,
        };

        static bool HasExternalModifier(SyntaxTokenList modifiers)
        {
            for (var i = 0; i < modifiers.Count; i++)
            {
                var kind = modifiers[i].RawKind;
                if (kind == (int)SyntaxKind.PublicKeyword || kind == (int)SyntaxKind.ProtectedKeyword)
                    return true;
            }

            return false;
        }

        static bool CanGenerateFor(INamedTypeSymbol? symbol) => symbol != null && symbol.TypeKind != TypeKind.Error;

        static INamedTypeSymbol[]? Candidate(ImmutableArray<ITypeSymbol> types)
        {
            if (types.Length == 0)
                return null;

            var result = new INamedTypeSymbol[types.Length];
            for (var i = 0; i < types.Length; i++)
            {
                if (types[i] is not INamedTypeSymbol named || !CanGenerateFor(named))
                    return null;
                result[i] = (INamedTypeSymbol)named.WithNullableAnnotation(NullableAnnotation.None);
            }

            return result;
        }

        static string MethodName(string id)
        {
            var end = id.IndexOf('(');
            if (end < 0)
                end = id.Length;
            var arity = id.LastIndexOf("``", end, StringComparison.Ordinal);
            if (arity > 0)
                end = arity;
            var start = id.LastIndexOf('.', end - 1) + 1;
            return id.Substring(start, end - start);
        }
    }
}
