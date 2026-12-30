using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Threading;

namespace Stunts
{
    /// <summary>
    /// Builds stunts that all share the same set of <see cref="Behaviors"/>, which are 
    /// applied from the very beginning of the stunt instantiation, including any virtual 
    /// members invoked from a base class constructor.
    /// </summary>
    /// <remarks>
    /// Behaviors are configured with the same <c>AddBehavior</c>/<c>InsertBehavior</c> 
    /// extension methods available for any <see cref="IStunt"/>, and each <c>Build</c> 
    /// call creates the stunt with a pipeline initialized with a snapshot of the 
    /// behaviors configured at that point, via <see cref="BehaviorPipelineFactory.UseAmbient"/>.
    /// Mixins registered with <c>Mixin</c> that match the build are appended next in registration
    /// order, followed by a target registered with <c>Forward</c> when exactly one registration
    /// is assignable to every requested type not already covered by those mixins.
    /// </remarks>
    public sealed class StuntBuilder : IStunt
    {
        /// <summary>
        /// Behaviors applied to every stunt created by this builder.
        /// </summary>
        public IList<IStuntBehavior> Behaviors { get; } = BehaviorPipeline.CreatePending();

        readonly List<ForwardRegistration> forwards = new List<ForwardRegistration>();
        readonly List<MixinRegistration> mixins = new List<MixinRegistration>();

        /// <summary>
        /// Adds a behavior of the given type to this builder, creating a new instance
        /// per built stunt, and returns this builder for chaining.
        /// </summary>
        /// <typeparam name="TBehavior">The behavior type. Must have a public parameterless constructor.</typeparam>
        public StuntBuilder AddBehavior<TBehavior>()
            where TBehavior : IStuntBehavior, new()
        {
            StuntExtensions.AddBehavior<TBehavior>(this);
            return this;
        }

        /// <summary>
        /// Inserts a behavior of the given type at the specified index, creating a new instance
        /// per built stunt, and returns this builder for chaining.
        /// </summary>
        /// <typeparam name="TBehavior">The behavior type. Must have a public parameterless constructor.</typeparam>
        /// <param name="index">The index to insert the behavior at.</param>
        public StuntBuilder InsertBehavior<TBehavior>(int index)
            where TBehavior : IStuntBehavior, new()
        {
            StuntExtensions.InsertBehavior<TBehavior>(this, index);
            return this;
        }

        /// <summary>
        /// Forwards calls on each built stunt to <paramref name="instance"/> when its runtime
        /// type is assignable to every type that build requests.
        /// </summary>
        /// <remarks>
        /// The registration is keyed by the instance's runtime type, so one object can serve
        /// every build it is assignable to. Registering that runtime type again throws.
        /// </remarks>
        /// <exception cref="ArgumentNullException"><paramref name="instance"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">That runtime type is already registered.</exception>
        public StuntBuilder Forward<T>(T instance) where T : class
        {
            if (instance == null)
                throw new ArgumentNullException(nameof(instance));

            return AddForward(instance.GetType(), instance, null);
        }

        /// <summary>
        /// Forwards calls on each built stunt to the object returned by <paramref name="factory"/>.
        /// </summary>
        /// <remarks>
        /// The factory is keyed by <typeparamref name="T"/> and is not invoked while matching,
        /// so a factory must be typed as the concrete class (or an interface that already covers
        /// every build it should serve). It runs once per built stunt, on the first forwarded call.
        /// Reuse of the instance is decided entirely by the factory.
        /// A lambda binds to this overload. An existing <see cref="Func{T}"/> is ambiguous with
        /// <see cref="Forward{T}(T)"/>; specify the type argument to choose.
        /// </remarks>
        /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException"><typeparamref name="T"/> is already registered.</exception>
        public StuntBuilder Forward<T>(Func<T> factory) where T : class
        {
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));

            return AddForward(typeof(T), null, () => factory());
        }

        StuntBuilder AddForward(Type type, object? instance, Func<object?>? factory)
        {
            if (forwards.Exists(registration => registration.Type == type))
                throw new InvalidOperationException(type + " is already registered.");

            forwards.Add(new ForwardRegistration(type, instance, factory));
            return this;
        }

        /// <summary>
        /// Routes calls declared on <typeparamref name="TContract"/> (and its inherited interfaces)
        /// on each built stunt to <paramref name="instance"/> when that build requests
        /// <typeparamref name="TContract"/> or a related interface.
        /// </summary>
        /// <remarks>
        /// Matched mixins run after the builder's <see cref="Behaviors"/>, in registration order,
        /// and before any target matched by <c>Forward</c>. When combined with <c>Forward</c>,
        /// <c>Forward</c> only requires assignability to the requested types not already covered
        /// by registered mixins. Registering the same contract interface twice throws.
        /// </remarks>
        /// <typeparam name="TContract">The interface contract handled by this mixin.</typeparam>
        /// <exception cref="ArgumentException"><typeparamref name="TContract"/> is not an interface.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="instance"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException"><typeparamref name="TContract"/> is already registered.</exception>
        public StuntBuilder Mixin<TContract>(TContract instance) where TContract : class
        {
            if (!typeof(TContract).IsInterface)
                throw new ArgumentException(typeof(TContract) + " must be an interface.");
            if (instance == null)
                throw new ArgumentNullException(nameof(instance));

            return AddMixin(typeof(TContract), () => new MixinBehavior<TContract>(instance));
        }

        /// <summary>
        /// Routes calls declared on <typeparamref name="TContract"/> (and its inherited interfaces)
        /// on each built stunt to the object returned by <paramref name="factory"/>.
        /// </summary>
        /// <remarks>
        /// The factory is not invoked while matching and runs at most once per built stunt, on the
        /// first matching call. Matched mixins run after the builder's <see cref="Behaviors"/>,
        /// in registration order, and before any target matched by <c>Forward</c>.
        /// A lambda binds to this overload. An existing <see cref="Func{T}"/> is ambiguous with
        /// <see cref="Mixin{TContract}(TContract)"/>; specify the type argument to choose.
        /// </remarks>
        /// <typeparam name="TContract">The interface contract handled by this mixin.</typeparam>
        /// <exception cref="ArgumentException"><typeparamref name="TContract"/> is not an interface.</exception>
        /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException"><typeparamref name="TContract"/> is already registered.</exception>
        public StuntBuilder Mixin<TContract>(Func<TContract> factory) where TContract : class
        {
            if (!typeof(TContract).IsInterface)
                throw new ArgumentException(typeof(TContract) + " must be an interface.");
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));

            return AddMixin(typeof(TContract), () => new MixinBehavior<TContract>(() => factory()));
        }

        StuntBuilder AddMixin(Type contractType, Func<IStuntBehavior> createBehavior)
        {
            if (mixins.Exists(registration => registration.ContractType == contractType))
                throw new InvalidOperationException(contractType + " is already registered.");

            mixins.Add(new MixinRegistration(contractType, createBehavior));
            return this;
        }

        /// <summary>
        /// Runs <paramref name="create"/> with the pipeline of this builder for the stunt it creates.
        /// The <c>Build</c> methods of each project call it, since a project creates its own stunts.
        /// </summary>
        /// <param name="create">Creates the stunt.</param>
        /// <param name="interfaces">The additional interfaces the stunt implements.</param>
        /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public T Create<T>(Func<T> create, params Type[] interfaces)
        {
            if (create == null)
                throw new ArgumentNullException(nameof(create));
            if (interfaces == null)
                throw new ArgumentNullException(nameof(interfaces));

            // The pipeline factory only sees the generated stunt class, so the requested
            // interfaces have to be matched here, before that class is constructed.
            var behaviors = new List<IStuntBehavior>(Behaviors);
            var matchedMixins = MatchMixins(typeof(T), interfaces);
            for (var i = 0; i < matchedMixins.Count; i++)
                behaviors.Add(matchedMixins[i].CreateBehavior());

            var match = MatchForward(typeof(T), interfaces, matchedMixins);
            if (match != null)
                behaviors.Add(match.CreateBehavior());

            // Capture the current factory first: the ambient scope below hides it, and stunts other
            // than the requested one still get their pipeline from it.
            var fallback = BehaviorPipelineFactory.Default;
            using (BehaviorPipelineFactory.UseAmbient(new BuilderPipelineFactory(behaviors, typeof(T), interfaces, fallback)))
                return create();
        }

        List<MixinRegistration> MatchMixins(Type primary, Type[] interfaces)
        {
            var matched = new List<MixinRegistration>();
            for (var i = 0; i < mixins.Count; i++)
            {
                var candidate = mixins[i];
                if (AppliesToBuild(candidate.ContractType, primary, interfaces))
                    matched.Add(candidate);
            }

            return matched;
        }

        static bool AppliesToBuild(Type contractType, Type primary, Type[] interfaces)
        {
            if ((primary.IsInterface && primary.IsAssignableFrom(contractType)) || contractType.IsAssignableFrom(primary))
                return true;

            for (var i = 0; i < interfaces.Length; i++)
            {
                var iface = interfaces[i];
                if ((iface.IsInterface && iface.IsAssignableFrom(contractType)) || contractType.IsAssignableFrom(iface))
                    return true;
            }

            return false;
        }

        static bool IsCoveredByMixins(Type requested, List<MixinRegistration> matchedMixins)
        {
            if (!requested.IsInterface)
                return false;

            for (var i = 0; i < matchedMixins.Count; i++)
            {
                if (requested.IsAssignableFrom(matchedMixins[i].ContractType))
                    return true;
            }

            return false;
        }

        ForwardRegistration? MatchForward(Type primary, Type[] interfaces, List<MixinRegistration> matchedMixins)
        {
            if (forwards.Count == 0)
                return null;

            List<Type>? uncovered = null;
            if (matchedMixins.Count > 0)
            {
                uncovered = new List<Type>();
                if (!IsCoveredByMixins(primary, matchedMixins))
                    uncovered.Add(primary);

                for (var i = 0; i < interfaces.Length; i++)
                {
                    if (!IsCoveredByMixins(interfaces[i], matchedMixins))
                        uncovered.Add(interfaces[i]);
                }

                if (uncovered.Count == 0)
                    return null;
            }

            ForwardRegistration? found = null;
            foreach (var candidate in forwards)
            {
                var matches = uncovered == null
                    ? StuntRequest.AssignableToAll(candidate.Type, primary, interfaces)
                    : AssignableToAll(candidate.Type, uncovered);
                if (!matches)
                    continue;

                if (found != null)
                    throw new AmbiguousMatchException(found.Type + " and " + candidate.Type + " both match the requested stunt.");

                found = candidate;
            }

            return found;
        }

        static bool AssignableToAll(Type candidate, List<Type> types)
        {
            for (var i = 0; i < types.Count; i++)
            {
                if (!types[i].IsAssignableFrom(candidate))
                    return false;
            }

            return true;
        }

        sealed class MixinRegistration
        {
            readonly Func<IStuntBehavior> createBehavior;

            public MixinRegistration(Type contractType, Func<IStuntBehavior> createBehavior)
            {
                ContractType = contractType;
                this.createBehavior = createBehavior;
            }

            public Type ContractType { get; }

            public IStuntBehavior CreateBehavior() => createBehavior();
        }

        sealed class ForwardRegistration
        {
            readonly object? instance;
            readonly Func<object?>? factory;

            public ForwardRegistration(Type type, object? instance, Func<object?>? factory)
            {
                Type = type;
                this.instance = instance;
                this.factory = factory;
            }

            public Type Type { get; }

            public IStuntBehavior CreateBehavior()
            {
                if (instance != null)
                    return new TargetBehavior(instance);

                return new TargetBehavior(factory ?? throw new InvalidOperationException(Type + " has no target."));
            }
        }

        class BuilderPipelineFactory : IBehaviorPipelineFactory
        {
            readonly IEnumerable<IStuntBehavior> behaviors;
            readonly Type primary;
            readonly Type[] interfaces;
            readonly IBehaviorPipelineFactory fallback;
            int consumed;

            public BuilderPipelineFactory(IEnumerable<IStuntBehavior> behaviors, Type primary, Type[] interfaces, IBehaviorPipelineFactory fallback)
            {
                this.behaviors = behaviors;
                this.primary = primary;
                this.interfaces = interfaces;
                this.fallback = fallback;
            }

            // Seeds the requested stunt once. Any other stunt created meanwhile (by a base constructor or a
            // behavior factory) gets its pipeline from the factory current before this one.
            // The pipeline copies the behaviors, so later builder changes don't affect created stunts.
            // Behavior factories and ICloneable behaviors are materialized into per-pipeline instances.
            public BehaviorPipeline CreatePipeline<TStunt>()
            {
                if (!StuntRequest.Matches(typeof(TStunt), primary, interfaces) ||
                    Interlocked.Exchange(ref consumed, 1) != 0)
                    return fallback.CreatePipeline<TStunt>();

                return new BehaviorPipeline(BehaviorPipeline.Materialize(behaviors));
            }
        }
    }
}
