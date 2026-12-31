using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Stunts.CodeAnalysis;

static class InterfaceImplementation
{
    public static ISymbol? InaccessibleMember(INamedTypeSymbol type, Compilation compilation)
    {
        var interfaces = type.TypeKind == TypeKind.Interface
            ? type.AllInterfaces.Insert(0, type)
            : type.AllInterfaces;
        foreach (var iface in interfaces)
        {
            foreach (var member in iface.GetMembers())
            {
                if (member.IsStatic || !member.IsAbstract)
                    continue;
                var implementation = type.FindImplementationForInterfaceMember(member);
                if (implementation != null && !implementation.IsAbstract)
                    continue;

                ISymbol? inaccessible = null;
                if (member is IPropertySymbol property)
                {
                    if (property.GetMethod is { IsAbstract: true } getter &&
                        !compilation.IsSymbolAccessibleWithin(getter, compilation.Assembly))
                        inaccessible = getter;
                    else if (property.SetMethod is { IsAbstract: true } setter &&
                        !compilation.IsSymbolAccessibleWithin(setter, compilation.Assembly))
                        inaccessible = setter;
                }
                else if (member is IEventSymbol ev)
                {
                    if (ev.AddMethod is { IsAbstract: true } add &&
                        !compilation.IsSymbolAccessibleWithin(add, compilation.Assembly))
                        inaccessible = add;
                    else if (ev.RemoveMethod is { IsAbstract: true } remove &&
                        !compilation.IsSymbolAccessibleWithin(remove, compilation.Assembly))
                        inaccessible = remove;
                }
                else if (member is IMethodSymbol method && method.MethodKind == MethodKind.Ordinary &&
                    !compilation.IsSymbolAccessibleWithin(method, compilation.Assembly))
                {
                    inaccessible = method;
                }
                if (inaccessible != null)
                    return inaccessible;
            }
        }

        return null;
    }

    public static ISymbol? StaticAbstractMember(INamedTypeSymbol type)
    {
        if (type.TypeKind == TypeKind.Interface)
            return FindUnresolvedStaticMember(baseClass: null, type.AllInterfaces.Insert(0, type));

        if (type.AllInterfaces.IsEmpty)
            return null;

        return FindUnresolvedStaticMember(type, type.AllInterfaces);
    }

    public static (INamedTypeSymbol Type, ISymbol Member)? StaticAbstractMember(IReadOnlyList<INamedTypeSymbol> types)
    {
        if (types.Count == 0)
            return null;

        if (types.Count == 1)
            return StaticAbstractMember(types[0]) is ISymbol single ? (types[0], single) : null;

        INamedTypeSymbol? baseClass = null;
        var seen = new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
        var interfaces = ImmutableArray.CreateBuilder<INamedTypeSymbol>();
        for (var i = 0; i < types.Count; i++)
        {
            var type = types[i];
            if (type.TypeKind == TypeKind.Class)
                baseClass ??= type;
            else if (type.TypeKind == TypeKind.Interface && seen.Add(type))
                interfaces.Add(type);

            var all = type.AllInterfaces;
            for (var j = 0; j < all.Length; j++)
            {
                if (seen.Add(all[j]))
                    interfaces.Add(all[j]);
            }
        }

        if (interfaces.Count == 0)
            return null;

        if (FindUnresolvedStaticMember(baseClass, interfaces.ToImmutable()) is not ISymbol member)
            return null;

        var owner = types[0];
        if (member.ContainingType is INamedTypeSymbol declaring)
        {
            for (var i = 0; i < types.Count; i++)
            {
                if (SymbolEqualityComparer.Default.Equals(types[i], declaring) ||
                    types[i].AllInterfaces.Contains(declaring, SymbolEqualityComparer.Default))
                {
                    owner = types[i];
                    break;
                }
            }
        }

        return (owner, member);
    }

    static ISymbol? FindUnresolvedStaticMember(INamedTypeSymbol? baseClass, ImmutableArray<INamedTypeSymbol> interfaces)
    {
        if (!HasStaticVirtualOrAbstract(interfaces))
            return null;

        Dictionary<IMethodSymbol, List<(IMethodSymbol Impl, INamedTypeSymbol Declaring)>>? explicitImpls = null;
        for (var i = 0; i < interfaces.Length; i++)
        {
            var iface = interfaces[i];
            var members = iface.GetMembers();
            for (var m = 0; m < members.Length; m++)
            {
                if (members[m] is not IMethodSymbol { IsStatic: true } method || method.ExplicitInterfaceImplementations.IsEmpty)
                    continue;

                explicitImpls ??= new Dictionary<IMethodSymbol, List<(IMethodSymbol, INamedTypeSymbol)>>(SymbolEqualityComparer.Default);
                var targets = method.ExplicitInterfaceImplementations;
                for (var t = 0; t < targets.Length; t++)
                {
                    if (!explicitImpls.TryGetValue(targets[t], out var list))
                        explicitImpls[targets[t]] = list = new List<(IMethodSymbol, INamedTypeSymbol)>(1);
                    list.Add((method, iface));
                }
            }
        }

        for (var i = 0; i < interfaces.Length; i++)
        {
            var iface = interfaces[i];
            var members = iface.GetMembers();
            for (var m = 0; m < members.Length; m++)
            {
                var member = members[m];
                if (!member.IsStatic)
                    continue;

                switch (member)
                {
                    case IPropertySymbol property when property.ExplicitInterfaceImplementations.IsEmpty:
                        if (HasUnresolvedAccessor(property.GetMethod, baseClass, explicitImpls) ||
                            HasUnresolvedAccessor(property.SetMethod, baseClass, explicitImpls) ||
                            (property.GetMethod == null && property.SetMethod == null && property.IsAbstract))
                            return property;
                        break;

                    case IEventSymbol ev when ev.ExplicitInterfaceImplementations.IsEmpty:
                        if (HasUnresolvedAccessor(ev.AddMethod, baseClass, explicitImpls) ||
                            HasUnresolvedAccessor(ev.RemoveMethod, baseClass, explicitImpls) ||
                            (ev.AddMethod == null && ev.RemoveMethod == null && ev.IsAbstract))
                            return ev;
                        break;

                    case IMethodSymbol method when method.ExplicitInterfaceImplementations.IsEmpty &&
                        method.MethodKind is not (MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove or MethodKind.StaticConstructor):
                        if ((method.IsAbstract || method.IsVirtual) && !IsResolved(method, baseClass, explicitImpls))
                            return method;
                        break;
                }
            }
        }

        return null;
    }

    static bool HasStaticVirtualOrAbstract(ImmutableArray<INamedTypeSymbol> interfaces)
    {
        for (var i = 0; i < interfaces.Length; i++)
        {
            var members = interfaces[i].GetMembers();
            for (var m = 0; m < members.Length; m++)
            {
                var member = members[m];
                if (member.IsStatic && (member.IsAbstract || member.IsVirtual))
                    return true;
            }
        }

        return false;
    }

    static bool HasUnresolvedAccessor(
        IMethodSymbol? accessor,
        INamedTypeSymbol? baseClass,
        Dictionary<IMethodSymbol, List<(IMethodSymbol Impl, INamedTypeSymbol Declaring)>>? explicitImpls)
        => accessor != null && (accessor.IsAbstract || accessor.IsVirtual) && !IsResolved(accessor, baseClass, explicitImpls);

    static bool IsResolved(
        IMethodSymbol slot,
        INamedTypeSymbol? baseClass,
        Dictionary<IMethodSymbol, List<(IMethodSymbol Impl, INamedTypeSymbol Declaring)>>? explicitImpls)
    {
        if (baseClass != null)
        {
            var classImpl = baseClass.FindImplementationForInterfaceMember(slot);
            if (classImpl != null && !classImpl.IsAbstract && classImpl.ContainingType.TypeKind != TypeKind.Interface)
                return true;
        }

        if (explicitImpls != null && explicitImpls.TryGetValue(slot, out var candidates))
            return TryPickMostDerived(candidates, out var winner) && !winner.Impl.IsAbstract;

        return !slot.IsAbstract;
    }

    static bool TryPickMostDerived(
        List<(IMethodSymbol Impl, INamedTypeSymbol Declaring)> candidates,
        out (IMethodSymbol Impl, INamedTypeSymbol Declaring) winner)
    {
        if (candidates.Count == 1)
        {
            winner = candidates[0];
            return true;
        }

        for (var i = 0; i < candidates.Count; i++)
        {
            var declaring = candidates[i].Declaring;
            var dominatesAll = true;
            for (var j = 0; j < candidates.Count; j++)
            {
                if (i == j)
                    continue;
                if (!declaring.AllInterfaces.Contains(candidates[j].Declaring, SymbolEqualityComparer.Default))
                {
                    dominatesAll = false;
                    break;
                }
            }

            if (dominatesAll)
            {
                winner = candidates[i];
                return true;
            }
        }

        winner = default;
        return false;
    }

    public static INamedTypeSymbol? FileLocalType(ITypeSymbol type)
    {
        switch (type)
        {
            case IArrayTypeSymbol array:
                return FileLocalType(array.ElementType);
            case IPointerTypeSymbol pointer:
                return FileLocalType(pointer.PointedAtType);
            case INamedTypeSymbol named:
                if (named.IsFileLocal)
                    return named;
                if (named.ContainingType != null && FileLocalType(named.ContainingType) is INamedTypeSymbol containing)
                    return containing;
                foreach (var arg in named.TypeArguments)
                {
                    if (FileLocalType(arg) is INamedTypeSymbol argFileLocal)
                        return argFileLocal;
                }
                return null;
            default:
                return null;
        }
    }
}
