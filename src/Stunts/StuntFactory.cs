using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Stunts
{
    /// <summary>
    /// Allows accessing the default <see cref="IStuntFactory"/> to use to
    /// create stunts, as well as registering per-assembly factories so assemblies
    /// using compiled stunts and dynamic proxies can coexist safely.
    /// </summary>
    public static class StuntFactory
    {
        static readonly AsyncLocal<IStuntFactory?> localFactory = new();
        static readonly ConcurrentDictionary<Assembly, IStuntFactory> factories = new();
        static readonly IStuntFactory nullFactory = new NotImplementedFactory();
        static IStuntFactory defaultFactory = nullFactory;

        /// <summary>
        /// Gets or sets the default <see cref="IStuntFactory"/> to use
        /// to create stunts. Defaults to the <see cref="NotImplemented"/> factory,
        /// until the first call to <see cref="Register"/>.
        /// </summary>
        /// <remarks>
        /// An ambient <see cref="IStuntFactory"/> set via <see cref="UseAmbient(IStuntFactory)"/>
        /// overrides the value of this global default for the current execution context.
        /// </remarks>
        /// <exception cref="ArgumentNullException">The value set is <see langword="null"/>.</exception>
        public static IStuntFactory Default
        {
            get => localFactory.Value ?? defaultFactory;
            set => defaultFactory = value ?? throw new ArgumentNullException(nameof(value));
        }

        /// <summary>
        /// A factory that throws <see cref="NotImplementedException"/>.
        /// </summary>
        public static IStuntFactory NotImplemented => nullFactory;

        /// <summary>
        /// Gets the factory of the <c>Stunts.DynamicProxy</c> package, or <see langword="null"/> when the
        /// application does not have it or the runtime does not support dynamic code.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IStuntFactory? Dynamic
        {
            get
            {
#if NET8_0_OR_GREATER
                // Native AOT removes the branch, so the probe neither runs there nor roots anything.
                if (!RuntimeFeature.IsDynamicCodeSupported)
                    return null;
#endif
                return DynamicProbe.Factory;
            }
        }

        /// <summary>
        /// Sets an ambient <see cref="IStuntFactory"/> for the current execution context, which
        /// takes precedence over both <see cref="Default"/> and the factories registered via <see cref="Register"/>.
        /// </summary>
        /// <param name="factory">The <see cref="IStuntFactory"/> to use in the current execution context.</param>
        /// <returns>An <see cref="IDisposable"/> that, when disposed, restores the previous ambient factory.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
        public static IDisposable UseAmbient(IStuntFactory factory)
            => new AmbientDisposable(factory ?? throw new ArgumentNullException(nameof(factory)));

        /// <summary>
        /// Registers the <see cref="IStuntFactory"/> to use for stunts requested by
        /// <paramref name="assembly"/>.
        /// </summary>
        /// <remarks>
        /// The first factory registered also becomes the <see cref="Default"/>, unless
        /// <see cref="Default"/> was already set.
        /// </remarks>
        /// <param name="assembly">The requesting assembly.</param>
        /// <param name="factory">The factory to use for that assembly.</param>
        public static void Register(Assembly assembly, IStuntFactory factory)
        {
            if (assembly == null)
                throw new ArgumentNullException(nameof(assembly));
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));

            factories[assembly] = factory;
            Interlocked.CompareExchange(ref defaultFactory, factory, nullFactory);
        }

        /// <summary>
        /// Unregisters the <see cref="IStuntFactory"/> previously registered for
        /// <paramref name="assembly"/>, if any.
        /// </summary>
        /// <param name="assembly">The requesting assembly.</param>
        /// <returns><see langword="true"/> if a registration was removed; otherwise <see langword="false"/>.</returns>
        public static bool Unregister(Assembly assembly)
        {
            if (assembly == null)
                throw new ArgumentNullException(nameof(assembly));

            return factories.TryRemove(assembly, out _);
        }

        /// <summary>
        /// Gets the <see cref="IStuntFactory"/> to use for stunts requested by
        /// <paramref name="assembly"/>.
        /// </summary>
        /// <remarks>
        /// Resolution order: the ambient factory set via <see cref="UseAmbient(IStuntFactory)"/>, then the
        /// factory registered for <paramref name="assembly"/> via <see cref="Register"/>,
        /// and finally <see cref="Default"/>.
        /// </remarks>
        /// <param name="assembly">The requesting assembly.</param>
        public static IStuntFactory GetFactory(Assembly assembly)
        {
            if (assembly == null)
                throw new ArgumentNullException(nameof(assembly));

            if (localFactory.Value is IStuntFactory local)
                return local;

            if (factories.TryGetValue(assembly, out var registered))
                return registered;

            return defaultFactory;
        }

        static class DynamicProbe
        {
            internal static readonly IStuntFactory? Factory =
                Type.GetType("Stunts.DynamicStuntFactory, Stunts.DynamicProxy", throwOnError: false) is { } type
                    ? (IStuntFactory?)Activator.CreateInstance(type)
                    : null;
        }

        sealed class AmbientDisposable : IDisposable
        {
            readonly IStuntFactory? original;

            public AmbientDisposable(IStuntFactory factory)
            {
                original = localFactory.Value;
                localFactory.Value = factory;
            }

            public void Dispose() => localFactory.Value = original;
        }

        sealed class NotImplementedFactory : IStuntFactory
        {
            public object CreateStunt(Assembly assembly, Type baseType, Type[] implementedInterfaces, object?[] constructorArguments)
                => throw new NotImplementedException(ThisAssembly.Strings.StuntFactoryNotImplemented);
        }
    }
}
