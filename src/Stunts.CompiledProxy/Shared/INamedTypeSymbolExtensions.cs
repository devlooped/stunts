using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Stunts.CodeAnalysis;

/// <summary>
/// Finds the members a stunt overrides or implements: the overridable members of its base
/// types, the interface members it has not implemented yet, and the members whose
/// implementation is a default interface member.
/// </summary>
public static class INamedTypeSymbolExtensions
{
    /// <summary>
    /// Overridable members from <see cref="object"/> toward <paramref name="containingType"/>,
    /// skipping members that type already overrides. Furthest base first.
    /// </summary>
    public static ImmutableArray<ISymbol> GetOverridableMembers(this INamedTypeSymbol containingType, System.Threading.CancellationToken cancellationToken = default)
    {
        if (containingType.TypeKind != TypeKind.Class && containingType.TypeKind != TypeKind.Struct || containingType.IsStatic)
            return ImmutableArray<ISymbol>.Empty;

        var ordered = new List<ISymbol>();
        var active = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var byName = new Dictionary<string, List<ISymbol>>(System.StringComparer.Ordinal);
        var bases = BaseTypes(containingType);
        for (var i = bases.Count - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var type = bases[i];
            RemoveOverridden(active, byName, type);
            RemoveCollisions(active, byName, type);
            foreach (var member in type.GetMembers())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!IsOverridable(member, containingType) || !active.Add(member))
                    continue;
                ordered.Add(member);
                if (!byName.TryGetValue(member.Name, out var list))
                    byName[member.Name] = list = new List<ISymbol>();
                list.Add(member);
            }
        }

        RemoveOverridden(active, byName, containingType);
        RemoveCollisions(active, byName, containingType);

        var result = ImmutableArray.CreateBuilder<ISymbol>(active.Count);
        foreach (var member in ordered)
        {
            if (active.Contains(member))
                result.Add(member);
        }

        return result.MoveToImmutable();
    }

    /// <summary>
    /// Interface members the type has not implemented yet. This is the other half of
    /// what the Implement Interface code fix used to discover.
    /// </summary>
    public static ImmutableArray<ISymbol> GetUnimplementedInterfaceMembers(this INamedTypeSymbol containingType, System.Threading.CancellationToken cancellationToken = default)
    {
        var result = new List<ISymbol>();
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        // Most-derived interfaces first so a colliding member (GetEnumerator) keeps
        // the specific signature public and the base one can be explicit.
        var interfaces = containingType.AllInterfaces.OrderByDescending(iface => iface.AllInterfaces.Length);
        foreach (var iface in interfaces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var member in iface.GetMembers())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (member is not (IMethodSymbol or IPropertySymbol or IEventSymbol) ||
                    member.IsStatic || member.IsImplicitlyDeclared || IsExplicitImplementation(member))
                    continue;
                if (member is IMethodSymbol method && method.MethodKind != MethodKind.Ordinary)
                    continue;
                if (containingType.FindImplementationForInterfaceMember(member) != null)
                    continue;
                if (seen.Add(member))
                    result.Add(member);
            }
        }

        return result.ToImmutableArray();
    }

    /// <summary>
    /// Interface members whose implementation is a default provided by an interface, 
    /// together with the interface that provides it (the member's own interface, or 
    /// a derived one that supplies a more specific default).
    /// </summary>
    /// <remarks>
    /// Only interfaces the type declares (directly or through interface inheritance) are 
    /// considered. Interfaces inherited from a base class keep that class' mapping, since 
    /// a member declared in the derived type does not re-implement them.
    /// </remarks>
    public static ImmutableArray<(ISymbol Member, INamedTypeSymbol Provider)> GetDefaultImplementedInterfaceMembers(this INamedTypeSymbol containingType, System.Threading.CancellationToken cancellationToken = default)
    {
        var result = new List<(ISymbol, INamedTypeSymbol)>();
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var interfaces = containingType.Interfaces
            .SelectMany(iface => new[] { iface }.Concat(iface.AllInterfaces))
            .Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default)
            .OrderByDescending(iface => iface.AllInterfaces.Length);

        foreach (var iface in interfaces)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var member in iface.GetMembers())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (member.IsStatic || member.IsImplicitlyDeclared || member.DeclaredAccessibility != Accessibility.Public)
                    continue;
                // Sealed interface members cannot be implemented.
                if (!member.IsVirtual && !member.IsAbstract)
                    continue;
                if (member is IMethodSymbol method && method.MethodKind != MethodKind.Ordinary)
                    continue;
                if (containingType.FindImplementationForInterfaceMember(member) is not { ContainingType: { TypeKind: TypeKind.Interface } provider })
                    continue;
                if (seen.Add(member))
                    result.Add((member, provider));
            }
        }

        return result.ToImmutableArray();
    }

    /// <summary>
    /// Members of the interfaces a stunt adds to its base class that C# maps to a member of that
    /// base class the stunt cannot override (non-virtual, sealed or inaccessible), together with
    /// the interface that provides their default implementation, if any.
    /// </summary>
    /// <remarks>
    /// The stunt implements these explicitly, so calls through the interface reach its behavior
    /// pipeline instead of the base member. Interfaces the base class implements (directly or through
    /// interface inheritance) keep the base class' mapping. A member the stunt overrides already
    /// intercepts both calls, so it is not returned unless one of the interface accessors is left
    /// unmapped by the override.
    /// </remarks>
    internal static ImmutableArray<(ISymbol Member, INamedTypeSymbol? Provider)> GetInterfaceMembersOverBase(this INamedTypeSymbol stunt, System.Threading.CancellationToken cancellationToken = default)
    {
        if (stunt.TypeKind != TypeKind.Class || stunt.BaseType is not INamedTypeSymbol baseType)
            return ImmutableArray<(ISymbol, INamedTypeSymbol?)>.Empty;

        var baseInterfaces = new HashSet<INamedTypeSymbol>(baseType.AllInterfaces, SymbolEqualityComparer.Default);
        var added = stunt.AllInterfaces.Where(iface => !baseInterfaces.Contains(iface)).ToList();
        if (added.Count == 0)
            return ImmutableArray<(ISymbol, INamedTypeSymbol?)>.Empty;

        var result = new List<(ISymbol, INamedTypeSymbol?)>();
        var seen = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        foreach (var iface in added.OrderByDescending(iface => iface.AllInterfaces.Length))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var member in iface.GetMembers())
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (member is not (IMethodSymbol or IPropertySymbol or IEventSymbol) ||
                    member.IsStatic || member.IsImplicitlyDeclared || IsExplicitImplementation(member))
                    continue;
                if (member is IMethodSymbol method && method.MethodKind != MethodKind.Ordinary)
                    continue;
                // Sealed interface members cannot be implemented.
                if (!member.IsVirtual && !member.IsAbstract)
                    continue;
                // Unmapped members are in GetUnimplementedInterfaceMembers.
                if (stunt.FindImplementationForInterfaceMember(member) is not ISymbol implementation ||
                    !MappedToBase(stunt, implementation))
                    continue;
                if (IsOverridable(implementation, stunt) && AccessorsOverridden(stunt, member))
                    continue;
                if (seen.Add(member))
                    result.Add((member, DefaultProvider(member, added)));
            }
        }

        return result.ToImmutableArray();
    }

    static bool MappedToBase(INamedTypeSymbol stunt, ISymbol implementation)
        => implementation.ContainingType is { TypeKind: TypeKind.Class } type &&
           !SymbolEqualityComparer.Default.Equals(type, stunt);

    // Every accessor of the interface member maps to an accessor the stunt overrides.
    static bool AccessorsOverridden(INamedTypeSymbol stunt, ISymbol member)
    {
        IEnumerable<IMethodSymbol?> accessors = member switch
        {
            IPropertySymbol property => new[] { property.GetMethod, property.SetMethod },
            IEventSymbol ev => new[] { ev.AddMethod, ev.RemoveMethod },
            _ => System.Array.Empty<IMethodSymbol?>(),
        };

        foreach (var accessor in accessors)
        {
            if (accessor == null || (!accessor.IsAbstract && !accessor.IsVirtual))
                continue;
            if (stunt.FindImplementationForInterfaceMember(accessor) is not IMethodSymbol implementation ||
                !MappedToBase(stunt, implementation) ||
                implementation.IsSealed || (!implementation.IsVirtual && !implementation.IsAbstract && !implementation.IsOverride) ||
                !Accessible(implementation, stunt))
                return false;
        }

        return true;
    }

    // The most specific default implementation among the added interfaces: a derived interface
    // that implements the member explicitly, or the member's own body.
    static INamedTypeSymbol? DefaultProvider(ISymbol member, List<INamedTypeSymbol> interfaces)
    {
        (ISymbol Implementation, INamedTypeSymbol Declaring)? winner = null;
        foreach (var iface in interfaces)
        {
            foreach (var candidate in iface.GetMembers(member.Name))
            {
                if (!ExplicitImplementations(candidate).Contains(member, SymbolEqualityComparer.Default))
                    continue;
                if (winner == null || iface.AllInterfaces.Contains(winner.Value.Declaring, SymbolEqualityComparer.Default))
                    winner = (candidate, iface);
            }
        }

        if (winner is { } found)
            return found.Implementation.IsAbstract ? null : found.Declaring;

        return member.IsAbstract ? null : member.ContainingType;
    }

    static IEnumerable<ISymbol> ExplicitImplementations(ISymbol member) => member switch
    {
        IMethodSymbol method => method.ExplicitInterfaceImplementations,
        IPropertySymbol property => property.ExplicitInterfaceImplementations,
        IEventSymbol ev => ev.ExplicitInterfaceImplementations,
        _ => System.Array.Empty<ISymbol>(),
    };

    // A derived interface providing a default for a base interface member (int IFoo.Value => 6).
    static bool IsExplicitImplementation(ISymbol member) => member switch
    {
        IMethodSymbol method => method.ExplicitInterfaceImplementations.Length > 0,
        IPropertySymbol property => property.ExplicitInterfaceImplementations.Length > 0,
        IEventSymbol ev => ev.ExplicitInterfaceImplementations.Length > 0,
        _ => false,
    };

    static bool IsOverridable(ISymbol member, INamedTypeSymbol stunt)
    {
        if (member.IsStatic || member.IsSealed)
            return false;
        if (!member.IsAbstract && !member.IsVirtual && !member.IsOverride)
            return false;
        if (!Accessible(member, stunt))
            return false;

        if (member is IMethodSymbol method)
            return method.MethodKind == MethodKind.Ordinary && method.CanBeReferencedByName;
        return member is IPropertySymbol || member is IEventSymbol;
    }

    // The stunt derives from the member's type, in this compilation's assembly.
    // Internal includes InternalsVisibleTo; private protected does not.
    static bool Accessible(ISymbol member, INamedTypeSymbol stunt)
    {
        switch (member.DeclaredAccessibility)
        {
            case Accessibility.Public:
            case Accessibility.Protected:
            case Accessibility.ProtectedOrInternal:
                return true;
            case Accessibility.Internal:
                return member.ContainingAssembly.GivesAccessTo(stunt.ContainingAssembly);
            case Accessibility.ProtectedAndInternal:
                return SymbolEqualityComparer.Default.Equals(member.ContainingAssembly, stunt.ContainingAssembly);
            default:
                return false;
        }
    }

    static void RemoveOverridden(HashSet<ISymbol> active, Dictionary<string, List<ISymbol>> byName, INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers())
        {
            var overridden = Overridden(member);
            if (overridden != null && active.Remove(overridden) &&
                byName.TryGetValue(overridden.Name, out var list))
            {
                list.Remove(overridden);
            }
        }
    }

    static void RemoveCollisions(HashSet<ISymbol> active, Dictionary<string, List<ISymbol>> byName, INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers())
        {
            if (member.IsImplicitlyDeclared || !byName.TryGetValue(member.Name, out var candidates))
                continue;
            for (var i = candidates.Count - 1; i >= 0; i--)
            {
                var candidate = candidates[i];
                if (SameSignature(member, candidate) && active.Remove(candidate))
                    candidates.RemoveAt(i);
            }
        }
    }

    static bool SameSignature(ISymbol left, ISymbol right)
    {
        if (left.Name != right.Name)
            return false;
        if (left.Kind != right.Kind)
            return true;
        if (left is IPropertySymbol leftProperty && right is IPropertySymbol rightProperty)
        {
            if (!leftProperty.IsIndexer && !rightProperty.IsIndexer)
                return true;
            if (leftProperty.IsIndexer != rightProperty.IsIndexer)
                return false;
            return SameParameters(leftProperty.Parameters, rightProperty.Parameters);
        }
        if (left is not IMethodSymbol leftMethod || right is not IMethodSymbol rightMethod)
            return true;
        if (leftMethod.TypeParameters.Length != rightMethod.TypeParameters.Length)
            return false;

        return SameParameters(leftMethod.Parameters, rightMethod.Parameters);
    }

    static bool SameParameters(ImmutableArray<IParameterSymbol> left, ImmutableArray<IParameterSymbol> right)
    {
        if (left.Length != right.Length)
            return false;
        for (var i = 0; i < left.Length; i++)
        {
            if ((left[i].RefKind == RefKind.None) != (right[i].RefKind == RefKind.None))
                return false;
            if (!SymbolEqualityComparer.Default.Equals(left[i].Type, right[i].Type))
                return false;
        }

        return true;
    }

    static ISymbol? Overridden(ISymbol member)
    {
        if (member is IMethodSymbol method)
            return method.OverriddenMethod;
        if (member is IPropertySymbol property)
            return property.OverriddenProperty;
        if (member is IEventSymbol ev)
            return ev.OverriddenEvent;
        return null;
    }

    static List<INamedTypeSymbol> BaseTypes(INamedTypeSymbol type)
    {
        var chain = new List<INamedTypeSymbol>();
        for (var current = type.BaseType; current != null; current = current.BaseType)
            chain.Add(current);
        return chain;
    }
}
