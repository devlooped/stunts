using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;

namespace Stunts;

/// <summary>
/// Configures the behaviors of the stunts that <see cref="StuntServiceCollectionExtensions"/> registers.
/// </summary>
/// <remarks>
/// The behavior extension methods of <see cref="IStunt"/> apply to it. Each service the container
/// creates gets its own stunt, whose behaviors are materialized from <see cref="Behaviors"/> when the
/// service is created: a behavior factory runs again and a behavior that implements
/// <see cref="ICloneable"/> is cloned, as <c>StuntBuilder</c> does.
/// </remarks>
public sealed class StuntDecoration : IStunt
{
    static readonly CompiledStuntFactory compiled = new();
    // Completes a parameterless Dispose or DisposeAsync that reaches the end of a stunt without target.
    static readonly TargetBehavior disposal = TargetBehavior.Route(static _ => null, forwardDispose: false);

    internal StuntDecoration(Action<StuntDecoration> configure)
    {
        if (configure == null)
            throw new ArgumentNullException(nameof(configure));

        configure(this);
    }

    /// <summary>
    /// Gets the behavior registrations, in the order the stunt of each service runs them.
    /// </summary>
    public IList<IStuntBehavior> Behaviors { get; } = BehaviorPipeline.CreatePending();

    /// <summary>
    /// Adds a <typeparamref name="TBehavior"/> for each service, resolved from the service provider
    /// that creates the service, or created with the constructor whose parameters it can supply
    /// when it is not registered.
    /// </summary>
    /// <typeparam name="TBehavior">The type of the behavior.</typeparam>
    /// <returns>This decoration, for chaining.</returns>
    public StuntDecoration AddBehavior<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] TBehavior>()
        where TBehavior : class, IStuntBehavior
        => AddBehavior(provider => ActivatorUtilities.GetServiceOrCreateInstance<TBehavior>(provider));

    /// <summary>
    /// Adds the behavior that <paramref name="factory"/> returns for each service, from the service
    /// provider that creates the service.
    /// </summary>
    /// <param name="factory">Creates or resolves the behavior of a service.</param>
    /// <returns>This decoration, for chaining.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
    public StuntDecoration AddBehavior(Func<IServiceProvider, IStuntBehavior> factory)
    {
        Behaviors.Add(new ServiceBehavior(factory ?? throw new ArgumentNullException(nameof(factory))));
        return this;
    }

    internal TService Create<TService>(IServiceProvider provider, object? inner) where TService : class
    {
        var proxy = CreateStunt(provider, typeof(TService));
        var stunt = (IStunt)(proxy is Delegate handler ? handler.Target! : proxy);
        foreach (var behavior in BehaviorPipeline.Materialize(Behaviors))
            stunt.Behaviors.Add(behavior is ServiceBehavior service ? service.Resolve(provider) : behavior);

        stunt.Behaviors.Add(inner == null ? disposal : TargetBehavior.Borrowed(inner));
        return (TService)proxy;
    }

    static object CreateStunt(IServiceProvider provider, Type type)
    {
        var assembly = typeof(StuntDecoration).Assembly;
        // A call to the generator methods registers the stunt under this assembly's name.
        // [assembly: Stunt<T>] registers it under the assembly that declares the attribute.
        if (compiled.TryCreateStunt(assembly, type, Type.EmptyTypes, Array.Empty<object>(), out var stunt) ||
            compiled.TryCreateStunt(type.Assembly, type, Type.EmptyTypes, Array.Empty<object>(), out stunt) ||
            Assembly.GetEntryAssembly() is { } entry && compiled.TryCreateStunt(entry, type, Type.EmptyTypes, Array.Empty<object>(), out stunt))
            return stunt!;

        if ((provider.GetService<IStuntFactory>() ?? DynamicFactory()) is { } factory)
            return factory.CreateStunt(assembly, type, Type.EmptyTypes, Array.Empty<object>());

        throw new NotSupportedException(
            $"No stunt of {CSharpTypeName.Format(type)} was generated at compile time. Call a method of " +
            $"{nameof(StuntServiceCollectionExtensions)} with that type from a C# project with compile-time stunts, or add " +
            $"[assembly: Stunt<{CSharpTypeName.Format(type)}>] to it; otherwise install Stunts.DynamicProxy, " +
            "on a runtime that supports dynamic code, or register an IStuntFactory in the container.");
    }

    static IStuntFactory? DynamicFactory()
    {
#if NET8_0_OR_GREATER
        // Native AOT removes the branch, so the probe neither runs there nor roots anything.
        if (!RuntimeFeature.IsDynamicCodeSupported)
            return null;
#endif
        return Dynamic.Factory;
    }

    static class Dynamic
    {
        internal static readonly IStuntFactory? Factory =
            Type.GetType("Stunts.DynamicStuntFactory, Stunts.DynamicProxy", throwOnError: false) is { } type
                ? (IStuntFactory?)Activator.CreateInstance(type)
                : null;
    }

    sealed class ServiceBehavior(Func<IServiceProvider, IStuntBehavior> factory) : IStuntBehavior
    {
        public IStuntBehavior Resolve(IServiceProvider provider)
            => factory(provider) ?? throw new InvalidOperationException("The behavior factory of a service returned null.");

        public bool AppliesTo(IMethodInvocation invocation) => true;

        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            => throw new InvalidOperationException("A service behavior runs only once it is resolved for a service.");
    }
}
