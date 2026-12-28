using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Stunts.CodeAnalysis;

/// <summary>
/// The members of a type that its stunt intercepts, for the checks of their signatures.
/// </summary>
static class InterceptedMembers
{
    /// <summary>
    /// The <c>Invoke</c> method of a delegate, or the overridable and interface members of a
    /// class or interface, with the accessible constructors of the class when
    /// <paramref name="constructors"/> is true: a compile-time stunt intercepts them, and a
    /// run-time stunt does not.
    /// </summary>
    /// <param name="type">The type the stunt inherits or implements.</param>
    /// <param name="assembly">The assembly that contains the stunt.</param>
    /// <param name="constructors">Whether the stunt intercepts the constructors.</param>
    public static IEnumerable<ISymbol> Of(INamedTypeSymbol type, IAssemblySymbol assembly, bool constructors)
    {
        if (type.TypeKind == TypeKind.Delegate)
        {
            if (type.DelegateInvokeMethod is IMethodSymbol invoke)
                yield return invoke;

            yield break;
        }

        if (type.TypeKind == TypeKind.Interface)
        {
            foreach (var current in new[] { type }.Concat(type.AllInterfaces))
            {
                foreach (var member in current.GetMembers())
                {
                    if (IsInterfaceMember(member))
                        yield return member;
                }
            }

            yield break;
        }

        var overridden = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        for (var current = type; current != null && current.SpecialType != SpecialType.System_Object; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                if (Overridden(member) is ISymbol previous)
                    overridden.Add(previous);
                if (overridden.Contains(member))
                    continue;
                if (IsOverridable(member, assembly))
                    yield return member;
            }
        }

        if (constructors)
        {
            foreach (var constructor in type.InstanceConstructors)
            {
                if (Accessible(constructor, assembly))
                    yield return constructor;
            }
        }

        foreach (var iface in type.AllInterfaces)
        {
            foreach (var member in iface.GetMembers())
            {
                if (!IsInterfaceMember(member))
                    continue;

                var implementation = type.FindImplementationForInterfaceMember(member);
                if (implementation == null || implementation.ContainingType.TypeKind == TypeKind.Interface)
                    yield return member;
            }
        }
    }

    /// <summary>
    /// Whether a type of the signature of the member (its return, property or event type, or
    /// one of its parameters) matches.
    /// </summary>
    public static bool Uses(ISymbol member, Func<ITypeSymbol, bool> matches) => member switch
    {
        IMethodSymbol method => matches(method.ReturnType) || method.Parameters.Any(parameter => matches(parameter.Type)),
        IPropertySymbol property => matches(property.Type) || property.Parameters.Any(parameter => matches(parameter.Type)),
        IEventSymbol symbol => matches(symbol.Type),
        _ => false,
    };

    static bool IsOverridable(ISymbol member, IAssemblySymbol assembly)
        => IsCallable(member) &&
           !member.IsSealed &&
           (member.IsAbstract || member.IsVirtual || member.IsOverride) &&
           Accessible(member, assembly);

    static bool IsInterfaceMember(ISymbol member)
        => IsCallable(member) && !IsExplicit(member);

    static bool IsCallable(ISymbol member)
    {
        if (member.IsStatic || member.IsImplicitlyDeclared)
            return false;

        if (member is IMethodSymbol method)
            return method.MethodKind == MethodKind.Ordinary && method.CanBeReferencedByName;

        return member is IPropertySymbol or IEventSymbol;
    }

    static bool IsExplicit(ISymbol member) => member switch
    {
        IMethodSymbol method => method.ExplicitInterfaceImplementations.Length > 0,
        IPropertySymbol property => property.ExplicitInterfaceImplementations.Length > 0,
        IEventSymbol symbol => symbol.ExplicitInterfaceImplementations.Length > 0,
        _ => false,
    };

    // A stunt derives from the declaring class, so friend access also permits private protected overrides.
    internal static bool Accessible(ISymbol member, IAssemblySymbol assembly)
    {
        switch (member.DeclaredAccessibility)
        {
            case Accessibility.Public:
            case Accessibility.Protected:
            case Accessibility.ProtectedOrInternal:
                return true;
            case Accessibility.Internal:
            case Accessibility.ProtectedAndInternal:
                return member.ContainingAssembly.GivesAccessTo(assembly);
            default:
                return false;
        }
    }

    static ISymbol? Overridden(ISymbol member) => member switch
    {
        IMethodSymbol method => method.OverriddenMethod,
        IPropertySymbol property => property.OverriddenProperty,
        IEventSymbol symbol => symbol.OverriddenEvent,
        _ => null,
    };
}
