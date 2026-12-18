using System;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;

namespace Stunts;

/// <summary>
/// Decorates the services of an <see cref="IServiceCollection"/> with stunts, and registers
/// stunts whose behaviors implement a service.
/// </summary>
/// <remarks>
/// The methods are stunt generators: a project with compile-time stunts generates the stunt
/// of each <c>TService</c> it passes, so decoration needs no reflection and works under Native AOT.
/// Without compile-time stunts, a stunt factory registered in the container as
/// <see cref="IStuntFactory"/> creates the stunts, or else <c>Stunts.DynamicProxy</c> when it
/// is installed and the runtime supports dynamic code.
/// </remarks>
public static class StuntServiceCollectionExtensions
{
    /// <summary>
    /// Replaces every registration of <typeparamref name="TService"/> without a service key
    /// with a stunt that runs the configured behaviors and then forwards to the service it
    /// replaces.
    /// </summary>
    /// <typeparam name="TService">The service type, an interface or a delegate type.</typeparam>
    /// <param name="services">The services to decorate.</param>
    /// <param name="configure">Adds the behaviors of the stunts.</param>
    /// <returns>The <paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// Each registration keeps its place, lifetime and owner: the container still creates and
    /// disposes the service it replaces (an instance given at registration is not disposed), and
    /// the stunt does not forward <see cref="IDisposable.Dispose"/> or <c>DisposeAsync</c> to it.
    /// Decorating again wraps the stunts of the previous decoration.
    /// </remarks>
    /// <exception cref="ArgumentException"><typeparamref name="TService"/> is not an interface or a delegate type.</exception>
    /// <exception cref="InvalidOperationException">No registration of <typeparamref name="TService"/> without a service key exists.
    /// A registration of an open generic service type does not count.</exception>
    [StuntGenerator]
    public static IServiceCollection Decorate<TService>(this IServiceCollection services, Action<StuntDecoration> configure)
        where TService : class
        => DecorateCore<TService>(services, null, configure);

    /// <summary>
    /// Replaces every registration of <typeparamref name="TService"/> with the service key
    /// <paramref name="serviceKey"/> with a stunt that runs the configured behaviors and then
    /// forwards to the service it replaces.
    /// </summary>
    /// <typeparam name="TService">The service type, an interface or a delegate type.</typeparam>
    /// <param name="services">The services to decorate.</param>
    /// <param name="serviceKey">The service key of the registrations to decorate.</param>
    /// <param name="configure">Adds the behaviors of the stunts.</param>
    /// <returns>The <paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// The service the stunt replaces receives <paramref name="serviceKey"/> as before, in a
    /// <see cref="ServiceKeyAttribute"/> parameter or in its keyed factory. Ownership and repeated
    /// decoration work as in <see cref="Decorate{TService}(IServiceCollection, Action{StuntDecoration})"/>.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="serviceKey"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="serviceKey"/> is <see cref="KeyedService.AnyKey"/>, or
    /// <typeparamref name="TService"/> is not an interface or a delegate type.</exception>
    /// <exception cref="InvalidOperationException">No registration of <typeparamref name="TService"/> with
    /// <paramref name="serviceKey"/> exists. A registration of an open generic service type does not count.</exception>
    [StuntGenerator]
    public static IServiceCollection DecorateKeyed<TService>(this IServiceCollection services, object serviceKey, Action<StuntDecoration> configure)
        where TService : class
    {
        if (serviceKey == null)
            throw new ArgumentNullException(nameof(serviceKey));
        if (serviceKey == KeyedService.AnyKey)
            throw new ArgumentException("Decorate the registrations of a specific service key.", nameof(serviceKey));

        return DecorateCore<TService>(services, serviceKey, configure);
    }

    /// <summary>
    /// Registers a stunt of <typeparamref name="TService"/> without a target: its behaviors implement the service.
    /// </summary>
    /// <typeparam name="TService">The service type.</typeparam>
    /// <param name="services">The services to add the stunt to.</param>
    /// <param name="lifetime">The lifetime of the service.</param>
    /// <param name="configure">Adds the behaviors of the stunts.</param>
    /// <returns>The <paramref name="services"/>, for chaining.</returns>
    /// <remarks>
    /// A parameterless <see cref="IDisposable.Dispose"/> or <c>DisposeAsync</c> that no behavior
    /// handles completes, so the container can dispose a disposable service.
    /// </remarks>
    [StuntGenerator]
    public static IServiceCollection AddStunt<TService>(this IServiceCollection services, ServiceLifetime lifetime, Action<StuntDecoration> configure)
        where TService : class
    {
        if (services == null)
            throw new ArgumentNullException(nameof(services));

        var decoration = new StuntDecoration(configure);
        services.Add(ServiceDescriptor.Describe(typeof(TService), provider => decoration.Create<TService>(provider, null), lifetime));
        return services;
    }

    static IServiceCollection DecorateCore<TService>(IServiceCollection services, object? key, Action<StuntDecoration> configure)
        where TService : class
    {
        if (services == null)
            throw new ArgumentNullException(nameof(services));

        var service = typeof(TService);
        // A class stunt would run its non-virtual members on itself instead of the service it replaces.
        if (!service.IsInterface && !typeof(Delegate).IsAssignableFrom(service))
            throw new ArgumentException($"Only interface and delegate services can be decorated, but {CSharpTypeName.Format(service)} is a class.");

        var matches = services.Select((descriptor, index) => (descriptor, index))
            .Where(item => item.descriptor.ServiceType == service && Equals(item.descriptor.ServiceKey, key))
            .ToArray();

        if (matches.Length == 0)
            throw new InvalidOperationException(key == null
                ? $"Register {CSharpTypeName.Format(service)} before decorating it. A registration of an open generic service type cannot be decorated."
                : $"Register {CSharpTypeName.Format(service)} with the service key '{key}' before decorating it. A registration of an open generic service type cannot be decorated.");

        var decoration = new StuntDecoration(configure);
        foreach (var (descriptor, index) in matches)
        {
            // The container owns the decorated service under a key nobody else has, with its own lifetime.
            var sentinel = new object();
            services.Add(Inner(descriptor, sentinel));
            object Create(IServiceProvider provider)
                => decoration.Create<TService>(provider, provider.GetRequiredKeyedService<object>(sentinel));

            services[index] = key == null
                ? ServiceDescriptor.Describe(service, Create, descriptor.Lifetime)
                : ServiceDescriptor.DescribeKeyed(service, key, (provider, _) => Create(provider), descriptor.Lifetime);
        }

        return services;
    }

    // Registered as object, so not even GetKeyedServices<TService>(KeyedService.AnyKey) returns it.
    static ServiceDescriptor Inner(ServiceDescriptor descriptor, object sentinel)
    {
        var keyed = descriptor.IsKeyedService;
        // The container does not dispose an instance it was given.
        if ((keyed ? descriptor.KeyedImplementationInstance : descriptor.ImplementationInstance) is object instance)
            return ServiceDescriptor.KeyedSingleton(typeof(object), sentinel, instance);

        if (keyed && descriptor.KeyedImplementationFactory is { } keyedFactory)
            return ServiceDescriptor.DescribeKeyed(typeof(object), sentinel, (provider, _) => keyedFactory(provider, descriptor.ServiceKey), descriptor.Lifetime);

        if (!keyed && descriptor.ImplementationFactory is { } factory)
            return ServiceDescriptor.DescribeKeyed(typeof(object), sentinel, (provider, _) => factory(provider), descriptor.Lifetime);

        return InnerType(keyed ? descriptor.KeyedImplementationType! : descriptor.ImplementationType!,
            descriptor.ServiceKey, sentinel, descriptor.Lifetime);
    }

    static ServiceDescriptor InnerType([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type implementation,
        object? key, object sentinel, ServiceLifetime lifetime)
    {
        var constructors = implementation.GetConstructors();
        if (!constructors.Any(ctor => ctor.GetParameters().Any(parameter => parameter.IsDefined(typeof(ServiceKeyAttribute)))))
            return ServiceDescriptor.DescribeKeyed(typeof(object), sentinel, implementation, lifetime);

        // The container would pass the sentinel to a [ServiceKey] parameter. ActivatorUtilities cannot
        // help: it gives an explicit argument to the first parameter of a compatible type, annotated or not.
        var candidates = constructors.OrderByDescending(ctor => ctor.GetParameters().Length).ToArray();
        return ServiceDescriptor.DescribeKeyed(typeof(object), sentinel,
            (provider, _) => Activate(provider, candidates, key), lifetime);
    }

    // Selects the constructor as the container does: the longest one it can supply, which must
    // take every parameter type of any other constructor it can supply.
    static object Activate(IServiceProvider provider, ConstructorInfo[] candidates, object? key)
    {
        var available = provider.GetRequiredService<IServiceProviderIsKeyedService>();
        bool CanSupply(ParameterInfo parameter)
        {
            if (parameter.IsDefined(typeof(ServiceKeyAttribute)))
                return key != null && parameter.ParameterType.IsInstanceOfType(key);

            return parameter.HasDefaultValue || (parameter.GetCustomAttribute<FromKeyedServicesAttribute>() is { } keyed
                ? available.IsKeyedService(parameter.ParameterType, keyed.Key)
                : available.IsService(parameter.ParameterType));
        }

        object? Resolve(ParameterInfo parameter)
        {
            if (parameter.IsDefined(typeof(ServiceKeyAttribute)))
                return key;

            var value = parameter.GetCustomAttribute<FromKeyedServicesAttribute>() is { } keyed
                ? ((IKeyedServiceProvider)provider).GetKeyedService(parameter.ParameterType, keyed.Key)
                : provider.GetService(parameter.ParameterType);

            return value ?? (parameter.HasDefaultValue ? parameter.DefaultValue
                : throw new InvalidOperationException($"Unable to resolve {CSharpTypeName.Format(parameter.ParameterType)} for {CSharpTypeName.Format(parameter.Member.DeclaringType!)}."));
        }

        ConstructorInfo? selected = null;
        foreach (var candidate in candidates)
        {
            var parameters = candidate.GetParameters();
            if (!parameters.All(CanSupply))
                continue;

            if (selected == null)
                selected = candidate;
            else if (parameters.Select(p => p.ParameterType).Except(selected.GetParameters().Select(p => p.ParameterType)).Any())
                throw new InvalidOperationException($"The constructors of {CSharpTypeName.Format(candidate.DeclaringType!)} are ambiguous.");
        }

        if (selected == null)
            throw new InvalidOperationException($"No constructor of {CSharpTypeName.Format(candidates[0].DeclaringType!)} can be supplied by the container.");

        var arguments = selected.GetParameters().Select(Resolve).ToArray();
        try
        {
            return selected.Invoke(arguments);
        }
        catch (TargetInvocationException ex) when (ex.InnerException != null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }
}
