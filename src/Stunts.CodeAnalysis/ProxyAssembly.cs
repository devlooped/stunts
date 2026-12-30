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
    readonly bool refStructHolders;

    ProxyAssembly(IAssemblySymbol? assembly, bool refStructHolders)
        => (this.assembly, this.refStructHolders) = (assembly, refStructHolders);

    /// <summary>
    /// The assembly that Castle DynamicProxy emits at run time. It can access the internal members of the
    /// assemblies that declare <c>[InternalsVisibleTo("DynamicProxyGenAssembly2")]</c>, with or without a
    /// public key, which includes the assembly being compiled.
    /// </summary>
    public static ProxyAssembly DynamicProxy { get; } = new(null, refStructHolders: true);

    /// <summary>
    /// The assembly that compile-time proxies are generated into. It can access its own internal members and
    /// those of the assemblies that give it friend access.
    /// </summary>
    /// <remarks>
    /// The proxies override the virtual members with a ref struct in their signature, such as a
    /// <see cref="Span{T}"/>, only when the compilation targets .NET 9 or later with C# 13 or later.
    /// Otherwise they inherit them from the contract, so the queries leave those members out.
    /// </remarks>
    /// <param name="compilation">The compilation that contains the proxies.</param>
    public static ProxyAssembly Compiled(Compilation compilation)
        => compilation is null
            ? throw new ArgumentNullException(nameof(compilation))
            : new(compilation.Assembly, RefStructHolders.Supported(compilation));

    /// <summary>
    /// The methods, properties, indexers and events that a proxy of <paramref name="contract"/> can override:
    /// those the class and its base classes declare, from the class toward its furthest base and in the
    /// order of <see cref="INamespaceOrTypeSymbol.GetMembers()"/> within each one.
    /// </summary>
    /// <remarks>
    /// Members that a more derived class overrides, seals or hides are not returned, nor are those declared by
    /// <see cref="object"/> or the ones the compiler overrides in every record. A property is returned when the
    /// proxy can override one of its accessors, which <see cref="GetOverridableGetter"/> and
    /// <see cref="GetOverridableSetter"/> find: an override can leave out one that it inherits, so its own
    /// <see cref="IPropertySymbol.GetMethod"/> or <see cref="IPropertySymbol.SetMethod"/> can be null.
    /// The result doesn't tell whether the proxy can be created, nor whether other code can name a member or
    /// the types of its signature.
    /// </remarks>
    /// <param name="contract">The base class of the proxy.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <returns>The members, or an empty array when the contract is not a class or is sealed.</returns>
    public ImmutableArray<ISymbol> GetOverridableMembers(INamedTypeSymbol contract, CancellationToken cancellationToken = default)
        => contract is { TypeKind: TypeKind.Class, IsSealed: false, IsStatic: false }
            ? InterceptedMembers.OfClass(contract, assembly, cancellationToken, refStructHolders).ToImmutableArray()
            : ImmutableArray<ISymbol>.Empty;

    /// <summary>
    /// The getter that a proxy overrides when it overrides a property or indexer: the one its declaration has
    /// or, when it is an override that leaves it out, the one it inherits from the closest base declaration.
    /// </summary>
    /// <remarks>
    /// The <see cref="ISymbol.ContainingType"/> of an inherited accessor is the class that declares it, and
    /// its accessibility and whether it is abstract can differ from those of <paramref name="property"/>. A
    /// property that hides another one doesn't inherit its accessors.
    /// </remarks>
    /// <param name="property">The property or indexer, such as one of <see cref="GetOverridableMembers"/>.</param>
    /// <returns>
    /// The getter, or null when there is none or the proxy can't override it: the property or its class is
    /// sealed, the property is not virtual or belongs to an interface, the getter is not accessible, or the
    /// proxy inherits the property because of a ref struct (see <see cref="Compiled"/>).
    /// </returns>
    public IMethodSymbol? GetOverridableGetter(IPropertySymbol property)
        => IsOverridden(property) ? InterceptedMembers.OverridableGetter(property, assembly) : null;

    /// <summary>
    /// The setter or init accessor that a proxy overrides when it overrides a property or indexer, found as
    /// <see cref="GetOverridableGetter"/> finds the getter.
    /// </summary>
    /// <param name="property">The property or indexer, such as one of <see cref="GetOverridableMembers"/>.</param>
    /// <returns>The accessor, or null when there is none or the proxy can't override it.</returns>
    public IMethodSymbol? GetOverridableSetter(IPropertySymbol property)
        => IsOverridden(property) ? InterceptedMembers.OverridableSetter(property, assembly) : null;

    /// <summary>
    /// Whether a proxy can override a class member: a method, a property or an event, or a single property or
    /// event accessor.
    /// </summary>
    /// <remarks>
    /// Reads the declaration of the member only, with the accessors that a property inherits.
    /// <see cref="GetOverridableMembers"/> also leaves out what a class derived from the declaring one
    /// overrides, seals or hides.
    /// </remarks>
    /// <param name="member">The member or accessor.</param>
    /// <returns>
    /// Whether the member is abstract, virtual or a non-sealed override of a non-sealed class, and accessible to
    /// a derived class in this assembly. False for the members of an interface, and for those the proxy
    /// inherits because of a ref struct (see <see cref="Compiled"/>).
    /// </returns>
    public bool CanOverride(ISymbol member)
        => IsOverridden(member) &&
           (member is IMethodSymbol { AssociatedSymbol: not null }
               ? InterceptedMembers.IsOverridableSlot(member, assembly)
               : InterceptedMembers.IsOverridable(member, assembly));

    // Whether proxies override members like this one. An accessor follows its property, which a proxy
    // overrides or inherits as a whole.
    bool IsOverridden(ISymbol member)
        => member.ContainingType is { TypeKind: TypeKind.Class, IsSealed: false } &&
           (refStructHolders || !RefStructHolders.IsSkippableVirtual((member as IMethodSymbol)?.AssociatedSymbol ?? member));
}
