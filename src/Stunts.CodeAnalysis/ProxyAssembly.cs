using System;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;

namespace Stunts.CodeAnalysis;

/// <summary>
/// The assembly that contains the proxies of a contract, which decides the internal members they can
/// override: finds the members of a class that its proxy can override before the proxy exists.
/// </summary>
public sealed class ProxyAssembly
{
    // Null for DynamicProxy, whose assembly only exists at run time.
    readonly IAssemblySymbol? assembly;

    ProxyAssembly(IAssemblySymbol? assembly) => this.assembly = assembly;

    /// <summary>
    /// The assembly that Castle DynamicProxy emits at run time. It can access the internal members of the
    /// assemblies that declare <c>[InternalsVisibleTo("DynamicProxyGenAssembly2")]</c>, with or without a
    /// public key, which includes the assembly being compiled.
    /// </summary>
    public static ProxyAssembly DynamicProxy { get; } = new(null);

    /// <summary>
    /// The assembly that compile-time proxies are generated into. It can access its own internal members and
    /// those of the assemblies that give it friend access.
    /// </summary>
    /// <param name="assembly">The assembly being compiled, from <see cref="Compilation.Assembly"/>.</param>
    public static ProxyAssembly Compiled(IAssemblySymbol assembly)
        => new(assembly ?? throw new ArgumentNullException(nameof(assembly)));

    /// <summary>
    /// The methods, properties, indexers and events that a proxy of <paramref name="contract"/> can override:
    /// those the class and its base classes declare, from the class toward its furthest base and in the
    /// order of <see cref="INamespaceOrTypeSymbol.GetMembers()"/> within each one.
    /// </summary>
    /// <remarks>
    /// Members that a more derived class overrides, seals or hides are not returned, nor are those declared by
    /// <see cref="object"/> or the ones the compiler overrides in every record. A property is returned when the
    /// proxy can override one of its accessors: check each one with <see cref="CanOverride"/>. It has only the
    /// accessors its own declaration has: an override can leave out one that it inherits.
    /// The result doesn't tell whether the proxy can be created, nor whether other code can name a member or
    /// the types of its signature.
    /// </remarks>
    /// <param name="contract">The base class of the proxy.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <returns>The members, or an empty array when the contract is not a class or is sealed.</returns>
    public ImmutableArray<ISymbol> GetOverridableMembers(INamedTypeSymbol contract, CancellationToken cancellationToken = default)
        => contract is { TypeKind: TypeKind.Class, IsSealed: false, IsStatic: false }
            ? InterceptedMembers.OfClass(contract, assembly, cancellationToken).ToImmutableArray()
            : ImmutableArray<ISymbol>.Empty;

    /// <summary>
    /// Whether a proxy can override a class member: a method, a property or an event, or a single property or
    /// event accessor.
    /// </summary>
    /// <remarks>
    /// Reads the declaration of the member only. <see cref="GetOverridableMembers"/> also leaves out what a
    /// class derived from the declaring one overrides, seals or hides.
    /// </remarks>
    /// <param name="member">The member or accessor.</param>
    /// <returns>
    /// Whether the member is abstract, virtual or a non-sealed override of a non-sealed class, and accessible to
    /// a derived class in this assembly. False for the members of an interface.
    /// </returns>
    public bool CanOverride(ISymbol member)
        => member.ContainingType is { TypeKind: TypeKind.Class, IsSealed: false } &&
           (member is IMethodSymbol { AssociatedSymbol: not null }
               ? InterceptedMembers.IsOverridableSlot(member, assembly)
               : InterceptedMembers.IsOverridable(member, assembly));
}
