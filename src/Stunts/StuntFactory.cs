using System;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading;

namespace Stunts
{
    /// <summary>
    /// Allows accessing the default <see cref="IStuntFactory"/> to use to
    /// create stunts, as well as registering per-assembly factories so assemblies
    /// using compiled stunts and dynamic proxies can coexist safely.
    /// </summary>
    public class StuntFactory : IStuntFactory
    {
        static readonly AsyncLocal<IStuntFactory?> localFactory = new();
        static readonly ConcurrentDictionary<Assembly, IStuntFactory> factories = new();
        static readonly IStuntFactory nullFactory = new StuntFactory();
        static IStuntFactory defaultFactory = nullFactory;

        /// <summary>
        /// Gets or sets the default <see cref="IStuntFactory"/> to use
        /// to create stunts. Defaults to the <see cref="NotImplemented"/> factory.
        /// </summary>
        /// <remarks>
        /// A <see cref="LocalDefault"/> can override the value of this global
        /// default, if assigned to a non-null value.
        /// </remarks>
        public static IStuntFactory Default
        {
            get => localFactory.Value ?? defaultFactory;
            set => defaultFactory = value;
        }

        /// <summary>
        /// Gets or sets the <see cref="IStuntFactory"/> to use
        /// in the current (async) flow, so it does not affect other threads/flows.
        /// </summary>
        public static IStuntFactory? LocalDefault
        {
            get => localFactory.Value;
            set => localFactory.Value = value;
        }

        /// <summary>
        /// A factory that throws <see cref="NotImplementedException"/>.
        /// </summary>
        public static IStuntFactory NotImplemented { get; } = nullFactory;

        /// <summary>
        /// Registers the <see cref="IStuntFactory"/> to use for stunts requested by
        /// <paramref name="assembly"/>.
        /// </summary>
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
        /// Resolution order: <see cref="LocalDefault"/> (when non-null), then the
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

        StuntFactory() { }

        /// <summary>
        /// See <see cref="IStuntFactory.CreateStunt(Assembly, Type, Type[], object[])"/>
        /// </summary>
        public object CreateStunt(Assembly assembly, Type baseType, Type[] implementedInterfaces, object?[] constructorArguments)
            => throw new NotImplementedException(ThisAssembly.Strings.StuntFactoryNotImplemented);
    }
}