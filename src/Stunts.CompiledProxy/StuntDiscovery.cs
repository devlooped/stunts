using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Stunts.CodeAnalysis;

namespace Stunts
{
    enum DiscoveredNodeKind : byte
    {
        None = 0,
        Invocation = 1,
        AssemblyAttribute = 2,
    }

    readonly record struct DiscoveredInvocation(
        TextSpan Span,
        string Name);

    readonly record struct DiscoveredGeneratorMethod(
        TextSpan Span,
        int RawKind,
        string Name,
        bool IsExternallyVisible);

    sealed class DiscoveredTree : IEquatable<DiscoveredTree>
    {
        public static readonly DiscoveredTree Empty = new(
            null!,
            ImmutableArray<DiscoveredInvocation>.Empty,
            ImmutableArray<TextSpan>.Empty,
            ImmutableArray<DiscoveredGeneratorMethod>.Empty);

        public DiscoveredTree(
            SyntaxTree tree,
            ImmutableArray<DiscoveredInvocation> invocations,
            ImmutableArray<TextSpan> assemblyAttributes,
            ImmutableArray<DiscoveredGeneratorMethod> generatorMethods)
            => (Tree, Invocations, AssemblyAttributes, GeneratorMethods)
            = (tree, invocations, assemblyAttributes, generatorMethods);

        public SyntaxTree Tree { get; }

        public ImmutableArray<DiscoveredInvocation> Invocations { get; }

        public ImmutableArray<TextSpan> AssemblyAttributes { get; }

        public ImmutableArray<DiscoveredGeneratorMethod> GeneratorMethods { get; }

        public bool IsEmpty => Tree == null;

        public bool Equals(DiscoveredTree? other)
            => ReferenceEquals(this, other) || (other != null && ReferenceEquals(Tree, other.Tree));

        public override bool Equals(object? obj) => Equals(obj as DiscoveredTree);

        public override int GetHashCode() => Tree == null ? 0 : RuntimeHelpers.GetHashCode(Tree);
    }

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
        enum StaticMethodGroupKind : byte
        {
            NoStaticMethods = 0,
            NotGenerator = 1,
            UniformLeaf = 2,
            UniformWrapper = 3,
            Mixed = 4,
        }

        readonly struct StaticMethodGroup
        {
            public StaticMethodGroup(StaticMethodGroupKind kind, IMethodSymbol? representative = null, string? leafAssembly = null)
                => (Kind, Representative, LeafAssembly) = (kind, representative, leafAssembly);

            public StaticMethodGroupKind Kind { get; }

            public IMethodSymbol? Representative { get; }

            public string? LeafAssembly { get; }
        }

        readonly struct MatchedNode
        {
            public MatchedNode(DiscoveredNodeKind kind, TextSpan span, SyntaxNode root, SemanticModel model)
                => (Kind, Span, Root, Model) = (kind, span, root, model);

            public DiscoveredNodeKind Kind { get; }

            public TextSpan Span { get; }

            public SyntaxNode Root { get; }

            public SemanticModel Model { get; }
        }

        public static DiscoveredTree DiscoverTree(
            CompilationUnitSyntax root,
            bool hasRegistrationAttribute,
            CancellationToken cancellationToken)
        {
            ImmutableArray<DiscoveredInvocation>.Builder? invocations = null;
            ImmutableArray<TextSpan>.Builder? assemblyAttributes = null;
            ImmutableArray<DiscoveredGeneratorMethod>.Builder? generatorMethods = null;

            if (hasRegistrationAttribute && root.AttributeLists.Count > 0)
            {
                var lists = root.AttributeLists;
                for (var i = 0; i < lists.Count; i++)
                {
                    var list = lists[i];
                    if (list.Target?.Identifier.RawKind != (int)SyntaxKind.AssemblyKeyword)
                        continue;

                    var attrs = list.Attributes;
                    for (var a = 0; a < attrs.Count; a++)
                    {
                        var attribute = attrs[a];
                        if (HasGenericName(attribute.Name))
                            (assemblyAttributes ??= ImmutableArray.CreateBuilder<TextSpan>()).Add(attribute.Span);
                    }
                }
            }

            if (root.Members.Count > 0)
            {
                var stack = new Stack<SyntaxNode>(32);
                PushDiscoveryChildren(stack, root);

                while (stack.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var current = stack.Pop();
                    switch (current)
                    {
                        case InvocationExpressionSyntax invocation:
                            if (TryGetInvocationName(invocation, out var name))
                                (invocations ??= ImmutableArray.CreateBuilder<DiscoveredInvocation>()).Add(new DiscoveredInvocation(invocation.Span, name));
                            PushDiscoveryChildren(stack, invocation);
                            break;

                        case MethodDeclarationSyntax method:
                            if (method.TypeParameterList != null && method.AttributeLists.Count > 0)
                            {
                                (generatorMethods ??= ImmutableArray.CreateBuilder<DiscoveredGeneratorMethod>()).Add(
                                    new DiscoveredGeneratorMethod(method.Span, method.RawKind, method.Identifier.ValueText, HasExternalModifier(method.Modifiers)));
                            }
                            PushDiscoveryChildren(stack, method);
                            break;

                        case LocalFunctionStatementSyntax local:
                            if (local.TypeParameterList != null && local.AttributeLists.Count > 0)
                            {
                                (generatorMethods ??= ImmutableArray.CreateBuilder<DiscoveredGeneratorMethod>()).Add(
                                    new DiscoveredGeneratorMethod(local.Span, local.RawKind, local.Identifier.ValueText, IsExternallyVisible: false));
                            }
                            PushDiscoveryChildren(stack, local);
                            break;

                        default:
                            PushDiscoveryChildren(stack, current);
                            break;
                    }
                }
            }

            if (invocations == null && assemblyAttributes == null && generatorMethods == null)
                return DiscoveredTree.Empty;

            return new DiscoveredTree(
                root.SyntaxTree,
                invocations?.ToImmutable() ?? ImmutableArray<DiscoveredInvocation>.Empty,
                assemblyAttributes?.ToImmutable() ?? ImmutableArray<TextSpan>.Empty,
                generatorMethods?.ToImmutable() ?? ImmutableArray<DiscoveredGeneratorMethod>.Empty);
        }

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
            ImmutableArray<DiscoveredTree> discovered,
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
            for (var t = 0; t < discovered.Length; t++)
            {
                var treeInfo = discovered[t];
                var methods = treeInfo.GeneratorMethods;
                if (methods.IsEmpty)
                    continue;

                var tree = treeInfo.Tree;
                if (tree == null || !compilation.ContainsSyntaxTree(tree))
                    continue;

                SyntaxNode? root = null;
                SemanticModel? model = null;

                for (var m = 0; m < methods.Length; m++)
                {
                    var item = methods[m];
                    if (names.Contains(item.Name))
                        continue;

                    if (item.RawKind == (int)SyntaxKind.MethodDeclaration)
                    {
                        // GetDeclaredSymbol on a MethodDeclarationSyntax reads only signature/attributes
                        // without binding the method body, filtering out unrelated attributes
                        // (e.g. [MethodImpl], [UnconditionalSuppressMessage], or another generator's attribute).
                        cancellationToken.ThrowIfCancellationRequested();
                        root ??= Root(tree);
                        model ??= Model(tree);
                        if (FindNode(root, item.Span, item.RawKind) is SyntaxNode syntax &&
                            model.GetDeclaredSymbol(syntax, cancellationToken) is IMethodSymbol method &&
                            closure.IsGenerator(method))
                            names.Add(item.Name);
                    }
                    else
                    {
                        // Local functions require body binding for GetDeclaredSymbol; keep their names without binding.
                        names.Add(item.Name);
                    }
                }
            }

            foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            {
                foreach (var id in closure.DefinitionMethods(assembly).Select(group => group.Key))
                    names.Add(MethodName(id));
            }

            // Identity forwards are omitted from the definition methods, so their names come from the attribute.
            closure.AddReferencedGeneratorNames(names);

            var hasRegistration = registrationAttribute != null;
            if (names.Count == 0 && !hasRegistration && providerNodes.IsEmpty)
                return new List<(SyntaxNode Source, INamedTypeSymbol[] Types, string Assembly)>();

            var own = compilation.Assembly.Name;
            var matched = new List<MatchedNode>();
            for (var t = 0; t < discovered.Length; t++)
            {
                var treeInfo = discovered[t];
                var tree = treeInfo.Tree;
                if (tree == null || !compilation.ContainsSyntaxTree(tree))
                    continue;

                SyntaxNode? root = null;
                SemanticModel? model = null;

                if (names.Count > 0)
                {
                    var invocations = treeInfo.Invocations;
                    for (var i = 0; i < invocations.Length; i++)
                    {
                        var inv = invocations[i];
                        if (!names.Contains(inv.Name))
                            continue;

                        root ??= Root(tree);
                        model ??= Model(tree);
                        matched.Add(new MatchedNode(DiscoveredNodeKind.Invocation, inv.Span, root, model));
                    }
                }

                if (hasRegistration)
                {
                    var attrs = treeInfo.AssemblyAttributes;
                    for (var i = 0; i < attrs.Length; i++)
                    {
                        root ??= Root(tree);
                        model ??= Model(tree);
                        matched.Add(new MatchedNode(DiscoveredNodeKind.AssemblyAttribute, attrs[i], root, model));
                    }
                }
            }

            var results = new List<(SyntaxNode Source, INamedTypeSymbol[] Types, string Assembly)>(matched.Count);
            if (matched.Count > 0)
            {
                var cache = new ResolutionCache();
                if (matched.Count >= 32)
                {
                    var slots = new List<(SyntaxNode Source, INamedTypeSymbol[] Types, string Assembly)>?[matched.Count];
                    var parallel = new ParallelOptions { CancellationToken = cancellationToken };
                    Parallel.For(0, matched.Count, parallel, index =>
                    {
                        var item = matched[index];
                        ResolveNode(item, closure, registrationAttribute, own, cache, cancellationToken, ref slots[index]);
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
                        var item = matched[i];
                        List<(SyntaxNode, INamedTypeSymbol[], string)>? list = results;
                        ResolveNode(item, closure, registrationAttribute, own, cache, cancellationToken, ref list);
                    }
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
            MatchedNode item,
            StuntClosure closure,
            Type? registrationAttribute,
            string own,
            ResolutionCache cache,
            CancellationToken cancellationToken,
            ref List<(SyntaxNode Source, INamedTypeSymbol[] Types, string Assembly)>? target)
        {
            switch (item.Kind)
            {
                case DiscoveredNodeKind.Invocation:
                    if (FindNode(item.Root, item.Span, (int)SyntaxKind.InvocationExpression) is not InvocationExpressionSyntax invocation)
                        return;

                    if (TryResolveStaticGenericInvocation(invocation, item.Model, closure, cache, cancellationToken, ref target))
                        return;

                    if (item.Model.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method ||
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
                        FindNode(item.Root, item.Span, (int)SyntaxKind.Attribute) is not AttributeSyntax attribute)
                        return;

                    if (item.Model.GetSymbolInfo(attribute, cancellationToken).Symbol is IMethodSymbol constructor &&
                        constructor.ContainingType is { IsGenericType: true } type &&
                        type.IsRegistrationAttribute(registrationAttribute) &&
                        Candidate(type.TypeArguments) is INamedTypeSymbol[] registered)
                        (target ??= new List<(SyntaxNode, INamedTypeSymbol[], string)>(1)).Add((attribute, registered, own));
                    break;
            }
        }

        static bool TryResolveStaticGenericInvocation(
            InvocationExpressionSyntax invocation,
            SemanticModel model,
            StuntClosure closure,
            ResolutionCache cache,
            CancellationToken cancellationToken,
            ref List<(SyntaxNode Source, INamedTypeSymbol[] Types, string Assembly)>? target)
        {
            if (invocation.Expression is not MemberAccessExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.SimpleMemberAccessExpression,
                    Name: GenericNameSyntax generic,
                } ma)
                return false;

            var typeArgNodes = generic.TypeArgumentList.Arguments;
            var arity = typeArgNodes.Count;
            if (arity == 0)
                return false;

            for (var i = 0; i < arity; i++)
            {
                if (typeArgNodes[i] is OmittedTypeArgumentSyntax)
                    return false;
            }

            if (!TryGetStaticReceiver(ma.Expression, out var leftmostIdentifier))
                return false;

            if (!TryGetTypeScope(invocation, out var scopePos, out var enclosingMember, out var enclosingType))
                return false;

            if (leftmostIdentifier != null && cache.IsShadowed(enclosingMember!, enclosingType!, leftmostIdentifier))
                return false;

            var tree = invocation.SyntaxTree;
            var receiverSymbol = cache.GetReceiverSymbol(model, tree, scopePos, ma.Expression);
            if (receiverSymbol is not INamedTypeSymbol { TypeKind: TypeKind.Class or TypeKind.Struct or TypeKind.Interface } receiverType)
                return false;

            var group = cache.GetStaticMethodGroup(receiverType, generic.Identifier.ValueText, arity, closure, cancellationToken);
            switch (group.Kind)
            {
                case StaticMethodGroupKind.NotGenerator:
                    return true;

                case StaticMethodGroupKind.UniformLeaf:
                case StaticMethodGroupKind.UniformWrapper:
                    break;

                default:
                    return false;
            }

            var representative = group.Representative!;
            if (representative.ContainingType != null && HasTypeParameter(representative.ContainingType.TypeArguments))
                return true;

            var resolvedArgs = new ITypeSymbol[arity];
            for (var i = 0; i < arity; i++)
            {
                var argType = cache.GetTypeArg(model, tree, scopePos, typeArgNodes[i]);
                if (argType == null ||
                    argType.SpecialType == SpecialType.System_Void ||
                    ContainsErrorType(argType) ||
                    StuntClosure.ContainsTypeParameter(argType))
                    return true;

                resolvedArgs[i] = argType;
            }

            if (group.Kind == StaticMethodGroupKind.UniformLeaf)
            {
                if (Candidate(resolvedArgs) is INamedTypeSymbol[] candidate)
                    (target ??= new List<(SyntaxNode, INamedTypeSymbol[], string)>(1)).Add((invocation, candidate, group.LeafAssembly!));
                return true;
            }

            var constructed = representative.Construct(resolvedArgs);
            foreach (var (types, assembly) in closure.Close(constructed, cancellationToken))
            {
                if (Candidate(types) is INamedTypeSymbol[] candidate)
                    (target ??= new List<(SyntaxNode, INamedTypeSymbol[], string)>(1)).Add((invocation, candidate, assembly));
            }

            return true;
        }

        static bool TryGetStaticReceiver(ExpressionSyntax expr, out string? leftmostIdentifier)
        {
            while (expr is MemberAccessExpressionSyntax
                {
                    RawKind: (int)SyntaxKind.SimpleMemberAccessExpression,
                    Name: IdentifierNameSyntax,
                } ma)
                expr = ma.Expression;

            switch (expr)
            {
                case IdentifierNameSyntax id:
                    leftmostIdentifier = id.Identifier.ValueText;
                    return leftmostIdentifier.Length > 0;
                case AliasQualifiedNameSyntax { Name: IdentifierNameSyntax }:
                    leftmostIdentifier = null;
                    return true;
                default:
                    leftmostIdentifier = null;
                    return false;
            }
        }

        static bool TryGetTypeScope(
            InvocationExpressionSyntax invocation,
            out int scopePos,
            out SyntaxNode? enclosingMember,
            out TypeDeclarationSyntax? enclosingType)
        {
            scopePos = -1;
            enclosingMember = null;
            enclosingType = null;

            for (var current = invocation.Parent; current != null; current = current.Parent)
            {
                switch (current)
                {
                    case LocalFunctionStatementSyntax { TypeParameterList: not null }:
                    case GlobalStatementSyntax:
                    case TypeDeclarationSyntax:
                        return false;

                    case MethodDeclarationSyntax method:
                        if (method.Parent is not TypeDeclarationSyntax methodType ||
                            methodType.OpenBraceToken.IsMissing ||
                            methodType.OpenBraceToken.RawKind != (int)SyntaxKind.OpenBraceToken)
                            return false;

                        if (method.TypeParameterList != null)
                        {
                            if (method.ParameterList.OpenParenToken.IsMissing)
                                return false;
                            scopePos = method.ParameterList.OpenParenToken.SpanStart;
                        }
                        else
                        {
                            scopePos = methodType.OpenBraceToken.Span.End;
                        }

                        enclosingMember = method;
                        enclosingType = methodType;
                        return true;

                    case MemberDeclarationSyntax member:
                        if (member.Parent is not TypeDeclarationSyntax memberType ||
                            memberType.OpenBraceToken.IsMissing ||
                            memberType.OpenBraceToken.RawKind != (int)SyntaxKind.OpenBraceToken)
                            return false;

                        scopePos = memberType.OpenBraceToken.Span.End;
                        enclosingMember = member;
                        enclosingType = memberType;
                        return true;
                }
            }

            return false;
        }

        static StaticMethodGroup ClassifyStaticMethodGroup(
            INamedTypeSymbol receiverType,
            string name,
            int arity,
            StuntClosure closure,
            CancellationToken cancellationToken)
        {
            List<IMethodSymbol>? generatorMethods = null;
            var hasNonGenerator = false;
            var hasAny = false;

            for (var current = receiverType; current != null; current = current.BaseType)
            {
                var members = current.GetMembers(name);
                for (var i = 0; i < members.Length; i++)
                {
                    if (members[i] is not IMethodSymbol { IsStatic: true, MethodKind: MethodKind.Ordinary } method ||
                        method.TypeParameters.Length != arity)
                        continue;

                    hasAny = true;
                    if (closure.IsGenerator(method))
                        (generatorMethods ??= new List<IMethodSymbol>(2)).Add(method);
                    else
                        hasNonGenerator = true;
                }
            }

            if (!hasAny)
                return new StaticMethodGroup(StaticMethodGroupKind.NoStaticMethods);

            if (generatorMethods == null)
                return new StaticMethodGroup(StaticMethodGroupKind.NotGenerator);

            if (hasNonGenerator)
                return new StaticMethodGroup(StaticMethodGroupKind.Mixed);

            var first = generatorMethods[0];
            var firstResult = closure.GetDefinitions(first.OriginalDefinition, cancellationToken);

            if (generatorMethods.Count == 1)
            {
                if (firstResult.Error != StuntClosureError.None || firstResult.Definitions.IsEmpty)
                    return new StaticMethodGroup(StaticMethodGroupKind.NotGenerator);

                if (firstResult.IsLeaf && firstResult.Definitions.Length == 1)
                    return new StaticMethodGroup(StaticMethodGroupKind.UniformLeaf, first, firstResult.Definitions[0].Assembly);

                return new StaticMethodGroup(StaticMethodGroupKind.UniformWrapper, first);
            }

            var firstHasContainingTypeParam = first.ContainingType != null && HasTypeParameter(first.ContainingType.TypeArguments);
            var allLeafSameAssembly = firstResult.Error == StuntClosureError.None &&
                firstResult.IsLeaf &&
                firstResult.Definitions.Length == 1;
            var leafAssembly = allLeafSameAssembly ? firstResult.Definitions[0].Assembly : null;

            var allSameClosure = true;
            for (var i = 1; i < generatorMethods.Count; i++)
            {
                var method = generatorMethods[i];
                var hasContainingTypeParam = method.ContainingType != null && HasTypeParameter(method.ContainingType.TypeArguments);
                if (hasContainingTypeParam != firstHasContainingTypeParam)
                    return new StaticMethodGroup(StaticMethodGroupKind.Mixed);

                var result = closure.GetDefinitions(method.OriginalDefinition, cancellationToken);
                if (allLeafSameAssembly)
                {
                    if (result.Error == StuntClosureError.None &&
                        result.IsLeaf &&
                        result.Definitions.Length == 1 &&
                        result.Definitions[0].Assembly == leafAssembly)
                        continue;

                    allLeafSameAssembly = false;
                }

                if (!SameClosureSemantics(closure, first.OriginalDefinition, firstResult, method.OriginalDefinition, result))
                {
                    allSameClosure = false;
                    break;
                }
            }

            if (allLeafSameAssembly)
                return new StaticMethodGroup(StaticMethodGroupKind.UniformLeaf, first, leafAssembly);

            if (!allSameClosure)
                return new StaticMethodGroup(StaticMethodGroupKind.Mixed);

            if (firstResult.Error != StuntClosureError.None || firstResult.Definitions.IsEmpty)
                return new StaticMethodGroup(StaticMethodGroupKind.NotGenerator);

            return new StaticMethodGroup(StaticMethodGroupKind.UniformWrapper, first);
        }

        static bool SameClosureSemantics(
            StuntClosure closure,
            IMethodSymbol firstDef,
            StuntClosureResult firstResult,
            IMethodSymbol otherDef,
            StuntClosureResult otherResult)
        {
            if (firstResult.Error != otherResult.Error ||
                firstResult.IsLeaf != otherResult.IsLeaf ||
                firstResult.Definitions.Length != otherResult.Definitions.Length)
                return false;

            if (firstResult.Definitions.IsEmpty)
                return true;

            if (firstResult.IsLeaf && firstResult.Definitions.Length == 1)
                return firstResult.Definitions[0].Assembly == otherResult.Definitions[0].Assembly;

            var map = new Dictionary<ITypeParameterSymbol, ITypeSymbol>(otherDef.TypeParameters.Length, SymbolEqualityComparer.Default);
            for (var i = 0; i < otherDef.TypeParameters.Length; i++)
                map[otherDef.TypeParameters[i]] = firstDef.TypeParameters[i];

            var count = firstResult.Definitions.Length;
            if (count == 1)
                return SameDefinition(closure, firstResult.Definitions[0], otherResult.Definitions[0], map);

            var matched = new bool[count];
            for (var i = 0; i < count; i++)
            {
                var found = false;
                for (var j = 0; j < count; j++)
                {
                    if (!matched[j] && SameDefinition(closure, firstResult.Definitions[i], otherResult.Definitions[j], map))
                    {
                        matched[j] = true;
                        found = true;
                        break;
                    }
                }

                if (!found)
                    return false;
            }

            return true;
        }

        static bool SameDefinition(
            StuntClosure closure,
            StuntDefinition first,
            StuntDefinition other,
            IReadOnlyDictionary<ITypeParameterSymbol, ITypeSymbol> map)
        {
            if (first.Assembly != other.Assembly || first.Types.Length != other.Types.Length)
                return false;

            for (var i = 0; i < first.Types.Length; i++)
            {
                var substituted = closure.Substitute(other.Types[i], map);
                if (!SymbolEqualityComparer.Default.Equals(first.Types[i], substituted))
                    return false;
            }

            return true;
        }

        /// <summary>Gets the externally visible generator methods declared in source.</summary>
        public static IEnumerable<IMethodSymbol> GetGeneratorMethods(
            ProcessorContext context,
            StuntClosure closure,
            ImmutableArray<DiscoveredTree> discovered,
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

            for (var t = 0; t < discovered.Length; t++)
            {
                var treeInfo = discovered[t];
                var methods = treeInfo.GeneratorMethods;
                if (methods.IsEmpty)
                    continue;

                var tree = treeInfo.Tree;
                if (tree == null || !compilation.ContainsSyntaxTree(tree))
                    continue;

                SyntaxNode? root = null;
                SemanticModel? model = null;

                for (var i = 0; i < methods.Length; i++)
                {
                    var item = methods[i];
                    if (!item.IsExternallyVisible)
                        continue;

                    cancellationToken.ThrowIfCancellationRequested();
                    root ??= Root(tree);
                    model ??= Model(tree);

                    if (FindNode(root, item.Span, item.RawKind) is SyntaxNode syntax &&
                        model.GetDeclaredSymbol(syntax, cancellationToken) is IMethodSymbol method &&
                        closure.IsGenerator(method))
                        yield return method;
                }
            }
        }

        static SyntaxNode? FindNode(SyntaxNode root, TextSpan span, int rawKind)
        {
            var node = root.FindNode(span, getInnermostNodeForTie: true);
            for (var current = node; current != null && current.Span == span; current = current.Parent)
            {
                if (current.RawKind == rawKind)
                    return current;
            }

            return null;
        }

        static void PushDiscoveryChildren(Stack<SyntaxNode> stack, SyntaxNode node)
        {
            var children = node.ChildNodesAndTokens();
            for (var i = children.Count - 1; i >= 0; i--)
            {
                var child = children[i];
                if (!child.IsNode)
                    continue;

                var childNode = child.AsNode()!;
                switch ((SyntaxKind)childNode.RawKind)
                {
                    case SyntaxKind.UsingDirective:
                    case SyntaxKind.ExternAliasDirective:
                    case SyntaxKind.AttributeList:
                    case SyntaxKind.TypeArgumentList:
                    case SyntaxKind.TypeParameterList:
                    case SyntaxKind.TypeParameterConstraintClause:
                    case SyntaxKind.IdentifierName:
                    case SyntaxKind.PredefinedType:
                    case SyntaxKind.GenericName:
                    case SyntaxKind.QualifiedName:
                    case SyntaxKind.AliasQualifiedName:
                    case SyntaxKind.NumericLiteralExpression:
                    case SyntaxKind.StringLiteralExpression:
                    case SyntaxKind.CharacterLiteralExpression:
                    case SyntaxKind.TrueLiteralExpression:
                    case SyntaxKind.FalseLiteralExpression:
                    case SyntaxKind.NullLiteralExpression:
                    case SyntaxKind.DefaultLiteralExpression:
                        continue;
                }

                stack.Push(childNode);
            }
        }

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

        static bool HasTypeParameter(ImmutableArray<ITypeSymbol> types)
        {
            for (var i = 0; i < types.Length; i++)
            {
                if (StuntClosure.ContainsTypeParameter(types[i]))
                    return true;
            }

            return false;
        }

        static bool ContainsErrorType(ITypeSymbol type)
        {
            if (type.TypeKind == TypeKind.Error)
                return true;

            switch (type)
            {
                case IArrayTypeSymbol array:
                    return ContainsErrorType(array.ElementType);
                case IPointerTypeSymbol pointer:
                    return ContainsErrorType(pointer.PointedAtType);
                case INamedTypeSymbol named:
                    var args = named.TypeArguments;
                    for (var i = 0; i < args.Length; i++)
                    {
                        if (ContainsErrorType(args[i]))
                            return true;
                    }
                    return named.ContainingType != null && ContainsErrorType(named.ContainingType);
                default:
                    return false;
            }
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

        static INamedTypeSymbol[]? Candidate(ITypeSymbol[] types)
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

        sealed class StaticMethodGroupKeyComparer : IEqualityComparer<(INamedTypeSymbol Receiver, string Name, int Arity)>
        {
            public static readonly StaticMethodGroupKeyComparer Instance = new();

            public bool Equals((INamedTypeSymbol Receiver, string Name, int Arity) x, (INamedTypeSymbol Receiver, string Name, int Arity) y)
                => x.Arity == y.Arity &&
                   StringComparer.Ordinal.Equals(x.Name, y.Name) &&
                   SymbolEqualityComparer.Default.Equals(x.Receiver, y.Receiver);

            public int GetHashCode((INamedTypeSymbol Receiver, string Name, int Arity) obj)
            {
                unchecked
                {
                    var hash = SymbolEqualityComparer.Default.GetHashCode(obj.Receiver);
                    hash = (hash * 397) ^ StringComparer.Ordinal.GetHashCode(obj.Name);
                    hash = (hash * 397) ^ obj.Arity;
                    return hash;
                }
            }
        }

        sealed class ResolutionCache
        {
            readonly ConcurrentDictionary<SyntaxNode, HashSet<string>?> memberShadowed = new();
            readonly ConcurrentDictionary<TypeDeclarationSyntax, HashSet<string>?> typePrimaryParams = new();
            readonly ConcurrentDictionary<(SyntaxTree Tree, int ScopePos, string ExprText), ISymbol?> receiverSymbols = new();
            readonly ConcurrentDictionary<(SyntaxTree Tree, int ScopePos, string ArgText), ITypeSymbol?> typeArgs = new();
            readonly ConcurrentDictionary<(INamedTypeSymbol Receiver, string Name, int Arity), StaticMethodGroup> methodGroups = new(StaticMethodGroupKeyComparer.Instance);

            public bool IsShadowed(SyntaxNode enclosingMember, TypeDeclarationSyntax enclosingType, string identifier)
            {
                if (identifier == "value" && enclosingMember is PropertyDeclarationSyntax or IndexerDeclarationSyntax or EventDeclarationSyntax)
                    return true;
                if (identifier == "field" && enclosingMember is PropertyDeclarationSyntax)
                    return true;

                var memberNames = memberShadowed.GetOrAdd(enclosingMember, CollectMemberShadowedNames);
                if (memberNames != null && memberNames.Contains(identifier))
                    return true;

                var typeNames = typePrimaryParams.GetOrAdd(enclosingType, CollectTypePrimaryParameters);
                return typeNames != null && typeNames.Contains(identifier);
            }

            public ISymbol? GetReceiverSymbol(
                SemanticModel model,
                SyntaxTree tree,
                int scopePos,
                ExpressionSyntax expression)
            {
                var key = (tree, scopePos, SyntaxKey(expression));
                if (receiverSymbols.TryGetValue(key, out var cached))
                    return cached;

                var symbol = model.GetSpeculativeSymbolInfo(scopePos, expression, SpeculativeBindingOption.BindAsExpression).Symbol;
                return receiverSymbols.GetOrAdd(key, symbol);
            }

            public ITypeSymbol? GetTypeArg(
                SemanticModel model,
                SyntaxTree tree,
                int scopePos,
                TypeSyntax typeSyntax)
            {
                var key = (tree, scopePos, SyntaxKey(typeSyntax));
                if (typeArgs.TryGetValue(key, out var cached))
                    return cached;

                var type = model.GetSpeculativeTypeInfo(scopePos, typeSyntax, SpeculativeBindingOption.BindAsTypeOrNamespace).Type;
                return typeArgs.GetOrAdd(key, type);
            }

            public StaticMethodGroup GetStaticMethodGroup(
                INamedTypeSymbol receiverType,
                string name,
                int arity,
                StuntClosure closure,
                CancellationToken cancellationToken)
            {
                var key = (receiverType, name, arity);
                if (methodGroups.TryGetValue(key, out var cached))
                    return cached;

                var classified = ClassifyStaticMethodGroup(receiverType, name, arity, closure, cancellationToken);
                return methodGroups.GetOrAdd(key, classified);
            }

            static string SyntaxKey(ExpressionSyntax expr) => expr switch
            {
                IdentifierNameSyntax id => id.Identifier.Text,
                PredefinedTypeSyntax predefined => predefined.Keyword.Text,
                _ => expr.ToString(),
            };

            static HashSet<string>? CollectTypePrimaryParameters(TypeDeclarationSyntax enclosingType)
            {
                HashSet<string>? names = null;
                for (SyntaxNode? current = enclosingType; current != null; current = current.Parent)
                {
                    if (current is TypeDeclarationSyntax { ParameterList: { Parameters.Count: > 0 } paramList })
                    {
                        var parameters = paramList.Parameters;
                        for (var i = 0; i < parameters.Count; i++)
                            AddName(ref names, parameters[i].Identifier);
                    }
                }

                return names;
            }

            static HashSet<string>? CollectMemberShadowedNames(SyntaxNode member)
            {
                HashSet<string>? names = null;
                if (member is MethodDeclarationSyntax { TypeParameterList: { Parameters.Count: > 0 } typeParams })
                {
                    var parameters = typeParams.Parameters;
                    for (var i = 0; i < parameters.Count; i++)
                        AddName(ref names, parameters[i].Identifier);
                }

                var stack = new Stack<SyntaxNode>(16);
                PushShadowChildren(stack, member);

                while (stack.Count > 0)
                {
                    var current = stack.Pop();
                    switch (current)
                    {
                        case VariableDeclaratorSyntax declarator:
                            AddName(ref names, declarator.Identifier);
                            break;
                        case ParameterSyntax parameter:
                            AddName(ref names, parameter.Identifier);
                            break;
                        case ForEachStatementSyntax forEach:
                            AddName(ref names, forEach.Identifier);
                            break;
                        case CatchDeclarationSyntax catchDecl:
                            AddName(ref names, catchDecl.Identifier);
                            break;
                        case SingleVariableDesignationSyntax designation:
                            AddName(ref names, designation.Identifier);
                            break;
                        case LocalFunctionStatementSyntax localFunction:
                            AddName(ref names, localFunction.Identifier);
                            break;
                        case FromClauseSyntax fromClause:
                            AddName(ref names, fromClause.Identifier);
                            break;
                        case LetClauseSyntax letClause:
                            AddName(ref names, letClause.Identifier);
                            break;
                        case JoinClauseSyntax joinClause:
                            AddName(ref names, joinClause.Identifier);
                            break;
                        case JoinIntoClauseSyntax joinInto:
                            AddName(ref names, joinInto.Identifier);
                            break;
                        case QueryContinuationSyntax continuation:
                            AddName(ref names, continuation.Identifier);
                            break;
                    }

                    PushShadowChildren(stack, current);
                }

                return names;
            }

            static void PushShadowChildren(Stack<SyntaxNode> stack, SyntaxNode node)
            {
                var children = node.ChildNodesAndTokens();
                for (var i = children.Count - 1; i >= 0; i--)
                {
                    var child = children[i];
                    if (!child.IsNode)
                        continue;

                    var childNode = child.AsNode()!;
                    switch ((SyntaxKind)childNode.RawKind)
                    {
                        case SyntaxKind.AttributeList:
                        case SyntaxKind.TypeArgumentList:
                        case SyntaxKind.TypeParameterList:
                        case SyntaxKind.TypeParameterConstraintClause:
                        case SyntaxKind.IdentifierName:
                        case SyntaxKind.PredefinedType:
                        case SyntaxKind.GenericName:
                        case SyntaxKind.QualifiedName:
                        case SyntaxKind.AliasQualifiedName:
                        case SyntaxKind.NumericLiteralExpression:
                        case SyntaxKind.StringLiteralExpression:
                        case SyntaxKind.CharacterLiteralExpression:
                        case SyntaxKind.TrueLiteralExpression:
                        case SyntaxKind.FalseLiteralExpression:
                        case SyntaxKind.NullLiteralExpression:
                        case SyntaxKind.DefaultLiteralExpression:
                            continue;
                    }

                    stack.Push(childNode);
                }
            }

            static void AddName(ref HashSet<string>? names, SyntaxToken token)
            {
                if (token.IsMissing)
                    return;

                var text = token.ValueText;
                if (text.Length > 0)
                    (names ??= new HashSet<string>(StringComparer.Ordinal)).Add(text);
            }
        }
    }
}
