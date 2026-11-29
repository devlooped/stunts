using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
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
        string? Name);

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
            InvocationExpressionSyntax invocation => InvocationName(invocation).Length > 0,
            AttributeSyntax attribute => hasRegistrationAttribute &&
                attribute.Parent is AttributeListSyntax { Target.Identifier.RawKind: (int)SyntaxKind.AssemblyKeyword } &&
                attribute.Name.DescendantNodesAndSelf().OfType<GenericNameSyntax>().Any(),
            MethodDeclarationSyntax method => method.TypeParameterList != null && method.AttributeLists.Count > 0,
            LocalFunctionStatementSyntax local => local.TypeParameterList != null && local.AttributeLists.Count > 0,
            _ => false,
        };

        public static DiscoveredNode Discover(SyntaxNode node, bool hasRegistrationAttribute) => node switch
        {
            InvocationExpressionSyntax invocation when InvocationName(invocation) is { Length: > 0 } name
                => new DiscoveredNode(DiscoveredNodeKind.Invocation, invocation.GetLocation(), invocation.RawKind, name),
            AttributeSyntax attribute when hasRegistrationAttribute &&
                attribute.Parent is AttributeListSyntax { Target.Identifier.RawKind: (int)SyntaxKind.AssemblyKeyword } &&
                attribute.Name.DescendantNodesAndSelf().OfType<GenericNameSyntax>().Any()
                => new DiscoveredNode(DiscoveredNodeKind.AssemblyAttribute, attribute.GetLocation(), attribute.RawKind, null),
            MethodDeclarationSyntax method when method.TypeParameterList != null && method.AttributeLists.Count > 0
                => new DiscoveredNode(DiscoveredNodeKind.GeneratorMethod, method.GetLocation(), method.RawKind, method.Identifier.ValueText),
            LocalFunctionStatementSyntax local when local.TypeParameterList != null && local.AttributeLists.Count > 0
                => new DiscoveredNode(DiscoveredNodeKind.GeneratorMethod, local.GetLocation(), local.RawKind, local.Identifier.ValueText),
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
        public static IEnumerable<(SyntaxNode Source, INamedTypeSymbol[] Types, string Assembly)> GetStunts(
            ProcessorContext context,
            StuntClosure closure,
            Type? registrationAttribute,
            ImmutableArray<DiscoveredNode> discovered,
            ImmutableArray<DiscoveredProviderNode> providerNodes,
            ImmutableArray<IStuntCandidatesProvider> providers)
        {
            var compilation = context.Compilation;
            var cancellationToken = context.CancellationToken;
            var models = new Dictionary<SyntaxTree, SemanticModel>();
            SemanticModel Model(SyntaxTree tree)
            {
                if (!models.TryGetValue(tree, out var model))
                    models.Add(tree, model = compilation.GetSemanticModel(tree));
                return model;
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
            foreach (var item in discovered)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (item.Kind)
                {
                    case DiscoveredNodeKind.Invocation:
                        if (item.Name != null && !names.Contains(item.Name))
                            continue;

                        if (FindNode(compilation, item.Location, item.RawKind, cancellationToken) is not InvocationExpressionSyntax invocation)
                            continue;

                        if (Model(invocation.SyntaxTree).GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method ||
                            !method.IsGenericMethod || !closure.IsGenerator(method))
                            continue;

                        foreach (var (types, assembly) in closure.Close(method, cancellationToken))
                        {
                            if (Candidate(types) is INamedTypeSymbol[] candidate)
                                yield return (invocation, candidate, assembly);
                        }
                        break;

                    case DiscoveredNodeKind.AssemblyAttribute:
                        if (registrationAttribute == null ||
                            FindNode(compilation, item.Location, item.RawKind, cancellationToken) is not AttributeSyntax attribute)
                            continue;

                        if (Model(attribute.SyntaxTree).GetSymbolInfo(attribute, cancellationToken).Symbol is IMethodSymbol constructor &&
                            constructor.ContainingType is { IsGenericType: true } type &&
                            type.IsRegistrationAttribute(registrationAttribute) &&
                            Candidate(type.TypeArguments) is INamedTypeSymbol[] registered)
                            yield return (attribute, registered, own);
                        break;
                }
            }

            foreach (var item in providerNodes)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (FindNode(compilation, item.Location, item.RawKind, cancellationToken) is not SyntaxNode node)
                    continue;

                foreach (var (source, candidate) in providers[item.ProviderIndex].GetCandidates(node, context))
                {
                    if (candidate is { Length: > 0 } && candidate.All(CanGenerateFor))
                        yield return (source, candidate.Select(type => (INamedTypeSymbol)type.WithNullableAnnotation(NullableAnnotation.None)).ToArray(), own);
                }
            }
        }

        /// <summary>Gets the generator methods declared in source.</summary>
        public static IEnumerable<IMethodSymbol> GetGeneratorMethods(
            ProcessorContext context,
            StuntClosure closure,
            ImmutableArray<DiscoveredNode> discovered)
        {
            var compilation = context.Compilation;
            var cancellationToken = context.CancellationToken;
            var models = new Dictionary<SyntaxTree, SemanticModel>();
            SemanticModel Model(SyntaxTree tree)
            {
                if (!models.TryGetValue(tree, out var model))
                    models.Add(tree, model = compilation.GetSemanticModel(tree));
                return model;
            }

            foreach (var item in discovered)
            {
                if (item.Kind != DiscoveredNodeKind.GeneratorMethod)
                    continue;

                cancellationToken.ThrowIfCancellationRequested();
                if (FindNode(compilation, item.Location, item.RawKind, cancellationToken) is SyntaxNode syntax &&
                    Model(syntax.SyntaxTree).GetDeclaredSymbol(syntax, cancellationToken) is IMethodSymbol method &&
                    closure.IsGenerator(method))
                    yield return method;
            }
        }

        static SyntaxNode? FindNode(Compilation compilation, Location location, int rawKind, CancellationToken cancellationToken)
        {
            if (location.SourceTree is not SyntaxTree tree || !compilation.ContainsSyntaxTree(tree))
                return null;

            var root = tree.GetRoot(cancellationToken);
            var node = root.FindNode(location.SourceSpan, getInnermostNodeForTie: true);
            for (var current = node; current != null && current.Span == location.SourceSpan; current = current.Parent)
            {
                if (current.RawKind == rawKind)
                    return current;
            }

            return null;
        }

        static string InvocationName(InvocationExpressionSyntax invocation) => invocation.Expression switch
        {
            MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic.Identifier.ValueText,
            GenericNameSyntax generic => generic.Identifier.ValueText,
            MemberAccessExpressionSyntax { Name: IdentifierNameSyntax identifier } => identifier.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => "",
        };

        static bool CanGenerateFor(INamedTypeSymbol? symbol) => symbol != null && symbol.TypeKind != TypeKind.Error;

        static INamedTypeSymbol[]? Candidate(ImmutableArray<ITypeSymbol> types)
        {
            if (types.Length == 0 || !types.All(type => type is INamedTypeSymbol named && CanGenerateFor(named)))
                return null;

            return types.Select(type => (INamedTypeSymbol)type.WithNullableAnnotation(NullableAnnotation.None)).ToArray();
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
