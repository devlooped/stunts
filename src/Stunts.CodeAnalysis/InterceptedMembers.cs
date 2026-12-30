using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Stunts.CodeAnalysis;

/// <summary>
/// The members of a type that its stunt intercepts, shared by the analyzers, the generator and
/// <see cref="ProxyAssembly"/>.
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
    /// <param name="refStructHolders">Whether ref-struct holders are available; when false, non-abstract virtual class members using ref structs are skipped.</param>
    public static IEnumerable<ISymbol> Of(INamedTypeSymbol type, IAssemblySymbol assembly, bool constructors, bool refStructHolders = true)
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

        foreach (var member in OfClass(type, assembly, refStructHolders: refStructHolders))
            yield return member;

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
    /// The members of <see cref="Overridable"/> that a class or its base classes other than
    /// <see cref="object"/> declare, from the class toward its furthest base.
    /// </summary>
    public static IEnumerable<ISymbol> OfClass(INamedTypeSymbol type, IAssemblySymbol? assembly, CancellationToken cancellationToken = default, bool refStructHolders = true)
        => Overridable(type, assembly, cancellationToken: cancellationToken, refStructHolders: refStructHolders)
            .Where(member => member.ContainingType.SpecialType != SpecialType.System_Object)
            .GroupBy(member => member.ContainingType, (IEqualityComparer<INamedTypeSymbol>)SymbolEqualityComparer.Default)
            .Reverse()
            .SelectMany(members => members);

    /// <summary>
    /// The members a class derived from <paramref name="type"/> can override, from
    /// <see cref="object"/> toward the type: those that no type in between overrides or hides.
    /// </summary>
    /// <param name="type">The base class of the proxy.</param>
    /// <param name="assembly">The assembly that contains the proxy, or null for the one Castle DynamicProxy emits.</param>
    /// <param name="derived">The class derived from the type, when it exists: the members it overrides or
    /// hides are left out. Otherwise, those the compiler synthesizes in a derived record are.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <param name="refStructHolders">Whether ref-struct holders are available; when false, non-abstract virtual members using ref structs are skipped.</param>
    public static List<ISymbol> Overridable(INamedTypeSymbol? type, IAssemblySymbol? assembly, INamedTypeSymbol? derived = null, CancellationToken cancellationToken = default, bool refStructHolders = true)
    {
        var bases = new List<INamedTypeSymbol>();
        for (var current = type; current != null; current = current.BaseType)
            bases.Add(current);

        var ordered = new List<ISymbol>();
        var active = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var byName = new Dictionary<string, List<ISymbol>>(StringComparer.Ordinal);
        for (var i = bases.Count - 1; i >= 0; i--)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RemoveOverridden(active, byName, bases[i]);
            RemoveHidden(active, byName, bases[i]);
            foreach (var member in bases[i].GetMembers())
            {
                if (!IsOverridable(member, assembly) || !active.Add(member))
                    continue;

                ordered.Add(member);
                if (!byName.TryGetValue(member.Name, out var list))
                    byName[member.Name] = list = new List<ISymbol>(1);
                list.Add(member);
            }
        }

        if (derived != null)
        {
            RemoveOverridden(active, byName, derived);
            RemoveHidden(active, byName, derived);
        }

        var synthesized = derived == null && type is { IsRecord: true };
        var result = new List<ISymbol>(active.Count);
        foreach (var member in ordered)
        {
            if (active.Contains(member) &&
                (!synthesized || !IsRecordSynthesized(member, bases)) &&
                (refStructHolders || !RefStructHolders.IsSkippableVirtual(member)))
                result.Add(member);
        }

        return result;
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

    internal static bool IsOverridable(ISymbol member, IAssemblySymbol? assembly) => member switch
    {
        IMethodSymbol method => method.MethodKind == MethodKind.Ordinary && method.CanBeReferencedByName && IsOverridableSlot(method, assembly),
        IPropertySymbol property => OverridableGetter(property, assembly) != null || OverridableSetter(property, assembly) != null,
        IEventSymbol => IsOverridableSlot(member, assembly),
        _ => false,
    };

    internal static bool IsOverridableSlot(ISymbol member, IAssemblySymbol? assembly)
        => IsVirtual(member) && Accessible(member, assembly);

    /// <summary>
    /// The getter a proxy overrides when it overrides the property of a class: the one the property
    /// declares or, when it is an override without a getter, the one it inherits.
    /// </summary>
    internal static IMethodSymbol? OverridableGetter(IPropertySymbol property, IAssemblySymbol? assembly)
        => OverridableAccessor(property, current => current.GetMethod, assembly);

    /// <summary>The setter or init accessor, found as <see cref="OverridableGetter"/> finds the getter.</summary>
    internal static IMethodSymbol? OverridableSetter(IPropertySymbol property, IAssemblySymbol? assembly)
        => OverridableAccessor(property, current => current.SetMethod, assembly);

    static IMethodSymbol? OverridableAccessor(IPropertySymbol property, Func<IPropertySymbol, IMethodSymbol?> declared, IAssemblySymbol? assembly)
    {
        if (!IsVirtual(property))
            return null;

        for (var current = property; current != null; current = current.OverriddenProperty)
        {
            if (declared(current) is IMethodSymbol accessor)
                return IsOverridableSlot(accessor, assembly) && (assembly == null || CanDeclare(property, accessor, assembly)) ? accessor : null;
        }

        return null;
    }

    // C# overrides the accessors through the property, unlike Castle: the property must be accessible too, and
    // no accessor can be more accessible than it (CS0273). An inherited accessor is when it is protected internal
    // in an assembly that gives friend access to the proxy, but not to the assembly of the protected override.
    static bool CanDeclare(IPropertySymbol property, IMethodSymbol accessor, IAssemblySymbol assembly)
    {
        if (!Accessible(property, assembly))
            return false;

        var allowed = OverrideAccessibility(property, assembly);
        var required = OverrideAccessibility(accessor, assembly);
        return required == allowed || allowed switch
        {
            Accessibility.Public => true,
            Accessibility.ProtectedOrInternal => required != Accessibility.Public,
            Accessibility.Protected or Accessibility.Internal => required == Accessibility.ProtectedAndInternal,
            _ => false,
        };
    }

    /// <summary>
    /// The accessibility an override in the assembly must declare (CS0507): protected for a member that is
    /// protected internal in an assembly without friend access.
    /// </summary>
    internal static Accessibility OverrideAccessibility(ISymbol member, IAssemblySymbol assembly)
        => member.DeclaredAccessibility == Accessibility.ProtectedOrInternal && !member.ContainingAssembly.GivesAccessTo(assembly)
            ? Accessibility.Protected
            : member.DeclaredAccessibility;

    /// <summary>
    /// The accessibility the override of a class property must declare on the accessor, or null when it is
    /// the one of the property, which the accessor cannot repeat (CS0273).
    /// </summary>
    internal static Accessibility? AccessorAccessibility(IPropertySymbol property, IMethodSymbol accessor, IAssemblySymbol assembly)
        => property.ContainingType.TypeKind != TypeKind.Interface &&
           OverrideAccessibility(accessor, assembly) is var accessibility && accessibility != OverrideAccessibility(property, assembly)
            ? accessibility
            : null;

    /// <summary>
    /// The accessors a compile-time stunt declares for a property it overrides or, for the property of an
    /// interface, implements.
    /// </summary>
    internal static (IMethodSymbol? Getter, IMethodSymbol? Setter) Accessors(IPropertySymbol property, IAssemblySymbol assembly)
    {
        if (property.ContainingType.TypeKind != TypeKind.Interface)
            return (OverridableGetter(property, assembly), OverridableSetter(property, assembly));

        return (Implementable(property.GetMethod), Implementable(property.SetMethod));

        IMethodSymbol? Implementable(IMethodSymbol? accessor)
            => accessor != null && (accessor.IsAbstract || Accessible(accessor, assembly)) ? accessor : null;
    }

    static bool IsVirtual(ISymbol member)
        => !member.IsStatic && !member.IsSealed && (member.IsAbstract || member.IsVirtual || member.IsOverride);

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

    // A proxy derives from the declaring class, so friend access also permits private protected overrides.
    // The assembly is null for the one Castle DynamicProxy emits, which has no symbol.
    internal static bool Accessible(ISymbol member, IAssemblySymbol? assembly)
    {
        switch (member.DeclaredAccessibility)
        {
            case Accessibility.Public:
            case Accessibility.Protected:
            case Accessibility.ProtectedOrInternal:
                return true;
            case Accessibility.Internal:
            case Accessibility.ProtectedAndInternal:
                return assembly == null
                    ? GivesAccessToDynamicProxy(member.ContainingAssembly)
                    : member.ContainingAssembly.GivesAccessTo(assembly);
            default:
                return false;
        }
    }

    // Castle looks for its name too, whatever the public key.
    static bool GivesAccessToDynamicProxy(IAssemblySymbol assembly)
        => assembly.GetAttributes().Any(attribute =>
            attribute.AttributeClass is { Name: "InternalsVisibleToAttribute" } type &&
            type.ContainingNamespace.ToDisplayString() == "System.Runtime.CompilerServices" &&
            attribute.ConstructorArguments.Length == 1 &&
            attribute.ConstructorArguments[0].Value is string friend &&
            AssemblyIdentity.TryParseDisplayName(friend, out var identity) &&
            string.Equals(identity.Name, "DynamicProxyGenAssembly2", StringComparison.OrdinalIgnoreCase));

    internal static ISymbol? Overridden(ISymbol member) => member switch
    {
        IMethodSymbol method => method.OverriddenMethod,
        IPropertySymbol property => property.OverriddenProperty,
        IEventSymbol symbol => symbol.OverriddenEvent,
        _ => null,
    };

    static void RemoveOverridden(HashSet<ISymbol> active, Dictionary<string, List<ISymbol>> byName, INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers())
        {
            if (Overridden(member) is ISymbol overridden && active.Remove(overridden) &&
                byName.TryGetValue(overridden.Name, out var list))
                list.Remove(overridden);
        }
    }

    static void RemoveHidden(HashSet<ISymbol> active, Dictionary<string, List<ISymbol>> byName, INamedTypeSymbol type)
    {
        foreach (var member in type.GetMembers())
        {
            if (member.IsImplicitlyDeclared || !byName.TryGetValue(member.Name, out var candidates))
                continue;

            for (var i = candidates.Count - 1; i >= 0; i--)
            {
                if (Hides(member, candidates[i]) && active.Remove(candidates[i]))
                    candidates.RemoveAt(i);
            }
        }
    }

    // Both members have the same name.
    static bool Hides(ISymbol member, ISymbol inherited)
    {
        if (member.Kind != inherited.Kind)
            return true;

        if (member is IPropertySymbol property && inherited is IPropertySymbol inheritedProperty)
        {
            return property.IsIndexer == inheritedProperty.IsIndexer &&
                SameParameters(property.Parameters, inheritedProperty.Parameters);
        }

        if (member is not IMethodSymbol method || inherited is not IMethodSymbol inheritedMethod)
            return true;
        if (method.Arity != inheritedMethod.Arity)
            return false;

        // Each generic method has its own type parameters, which are never equal.
        if (method.Arity > 0)
            inheritedMethod = inheritedMethod.Construct(method.TypeParameters.ToArray<ITypeSymbol>());

        return SameParameters(method.Parameters, inheritedMethod.Parameters);
    }

    static bool SameParameters(ImmutableArray<IParameterSymbol> left, ImmutableArray<IParameterSymbol> right)
    {
        if (left.Length != right.Length)
            return false;

        for (var i = 0; i < left.Length; i++)
        {
            if ((left[i].RefKind == RefKind.None) != (right[i].RefKind == RefKind.None) ||
                !SymbolEqualityComparer.Default.Equals(left[i].Type, right[i].Type))
                return false;
        }

        return true;
    }

    // The compiler overrides these members in every derived record, where declaring them again is CS0111.
    static bool IsRecordSynthesized(ISymbol member, List<INamedTypeSymbol> bases) => member switch
    {
        IPropertySymbol property => property.Name == "EqualityContract" && property.Parameters.Length == 0,
        IMethodSymbol { Arity: 0, Parameters.Length: 0 } method => method.Name is nameof(GetHashCode) or nameof(ToString),
        IMethodSymbol { Arity: 0, Parameters.Length: 1 } method => method.Name switch
        {
            "PrintMembers" => method.Parameters[0].Type is INamedTypeSymbol { Name: "StringBuilder", Arity: 0, ContainingType: null } builder &&
                builder.ContainingNamespace.ToDisplayString() == "System.Text",
            nameof(Equals) => method.Parameters[0].Type.SpecialType == SpecialType.System_Object ||
                bases.Any(type => type.IsRecord && SymbolEqualityComparer.Default.Equals(type, method.Parameters[0].Type)),
            _ => false,
        },
        _ => false,
    };
}
