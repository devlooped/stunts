using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Threading;

namespace Stunts
{
    /// <summary>
    /// Holds a reference to a stunt of type <typeparamref name="T"/>, exposing its
    /// <see cref="Behaviors"/> for configuration, and allowing conversion to
    /// <typeparamref name="T"/> via <see cref="ToObject"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// When constructed from a <see cref="Lazy{T}"/>, the stunt is created on the first
    /// <see cref="ToObject"/> call. Behaviors added before that call initialize the pipeline
    /// used during construction, including virtual members invoked from a base constructor,
    /// via <see cref="BehaviorPipelineFactory.UseAmbient"/>. If none were added, the factory
    /// already current at that call is used.
    /// </para>
    /// <para>
    /// The implicit conversion to <typeparamref name="T"/> only applies when
    /// <typeparamref name="T"/> is a class or a delegate, since C# does not allow
    /// user-defined conversions to interface types. Use <see cref="ToObject"/> otherwise.
    /// The conversion calls <see cref="ToObject"/>.
    /// </para>
    /// </remarks>
    public sealed class StuntReference<T> : IStunt
    {
        readonly IList<IStuntBehavior> behaviors = BehaviorPipeline.CreatePending();
        readonly Lazy<T> lazy;
        readonly Type[] interfaces;
        IStunt? stunt = default;

        /// <summary>
        /// Initializes a new instance of <see cref="StuntReference{T}"/> that constructs the stunt
        /// on the first <see cref="ToObject"/> call.
        /// </summary>
        /// <param name="value">The deferred stunt of type <typeparamref name="T"/>.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="value"/> is <see langword="null"/>.</exception>
        public StuntReference(Lazy<T> value)
            : this(value, Array.Empty<Type>())
        {
        }

        /// <summary>
        /// Initializes a new instance of <see cref="StuntReference{T}"/> that constructs the stunt
        /// on the first <see cref="ToObject"/> call, with the additional interfaces it implements.
        /// The <c>Stunt.For</c> methods of each project call it.
        /// </summary>
        /// <param name="value">The deferred stunt of type <typeparamref name="T"/>.</param>
        /// <param name="interfaces">The additional interfaces the stunt implements.</param>
        /// <exception cref="ArgumentNullException">Thrown when an argument is <see langword="null"/>.</exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public StuntReference(Lazy<T> value, Type[] interfaces)
        {
            if (value == null)
                throw new ArgumentNullException(nameof(value));

            lazy = value;
            this.interfaces = interfaces ?? throw new ArgumentNullException(nameof(interfaces));
        }

        /// <summary>
        /// Initializes a new instance of <see cref="StuntReference{T}"/> for an already constructed stunt.
        /// </summary>
        /// <param name="value">The stunt of type <typeparamref name="T"/> to reference.</param>
        /// <exception cref="ArgumentException">Thrown when the value does not implement <see cref="IStunt"/>.</exception>
#if NET5_0_OR_GREATER
        [UnconditionalSuppressMessage("Trimming", "IL2091", Justification = "Lazy<T> wraps an existing instance through a factory and never activates T through its default constructor.")]
#endif
        public StuntReference(T value)
            : this(new Lazy<T>(() => value))
        {
            // Construction already happened, so behaviors apply to the live instance immediately.
            stunt = Unwrap(value);
        }

        /// <summary>
        /// Gets the behaviors associated with the referenced stunt.
        /// </summary>
        /// <remarks>
        /// Before the stunt is constructed, this is the list that seeds its pipeline.
        /// Afterwards it is the stunt's own behavior list.
        /// </remarks>
        public IList<IStuntBehavior> Behaviors => stunt?.Behaviors ?? behaviors;

        /// <summary>
        /// Gets the referenced stunt of type <typeparamref name="T"/>, constructing it on the first call.
        /// </summary>
        public T ToObject()
        {
            if (stunt == null)
            {
                // Capture the current factory first: the ambient scope below hides it,
                // and an unconfigured reference should still construct with that factory.
                var fallback = BehaviorPipelineFactory.Default;
                using var _ = BehaviorPipelineFactory.UseAmbient(new ReferencePipelineFactory(behaviors, interfaces, fallback));
                var created = lazy.Value;
                stunt = Unwrap(created);
                return created;
            }

            return lazy.Value;
        }

        /// <summary>
        /// Adds a behavior of the given type to this stunt reference, creating a new instance
        /// per pipeline seeding, and returns this reference for chaining.
        /// </summary>
        /// <typeparam name="TBehavior">The behavior type. Must have a public parameterless constructor.</typeparam>
        public StuntReference<T> AddBehavior<TBehavior>()
            where TBehavior : IStuntBehavior, new()
        {
            StuntExtensions.AddBehavior<TBehavior>(this);
            return this;
        }

        /// <summary>
        /// Inserts a behavior of the given type at the specified index, creating a new instance
        /// per pipeline seeding, and returns this reference for chaining.
        /// </summary>
        /// <typeparam name="TBehavior">The behavior type. Must have a public parameterless constructor.</typeparam>
        /// <param name="index">The index to insert the behavior at.</param>
        public StuntReference<T> InsertBehavior<TBehavior>(int index)
            where TBehavior : IStuntBehavior, new()
        {
            StuntExtensions.InsertBehavior<TBehavior>(this, index);
            return this;
        }

        /// <summary>
        /// Allows implicit conversion from <see cref="StuntReference{T}"/> to <typeparamref name="T"/>
        /// whenever <typeparamref name="T"/> is not an interface.
        /// </summary>
        public static implicit operator T(StuntReference<T> stunt) => stunt.ToObject();

        static IStunt Unwrap(T value)
        {
            if (value == null)
                throw new ArgumentNullException(nameof(value));

            // A delegate stunt is the bound delegate; its target is the generated instance.
            return value as IStunt ??
                (value as Delegate)?.Target as IStunt ??
                throw new ArgumentException($"Value of type {typeof(T)} does not implement IStunt.", nameof(value));
        }

        class ReferencePipelineFactory : IBehaviorPipelineFactory
        {
            readonly IList<IStuntBehavior> behaviors;
            readonly Type[] interfaces;
            readonly IBehaviorPipelineFactory fallback;
            int consumed;

            public ReferencePipelineFactory(IList<IStuntBehavior> behaviors, Type[] interfaces, IBehaviorPipelineFactory fallback)
            {
                this.behaviors = behaviors;
                this.interfaces = interfaces;
                this.fallback = fallback;
            }

            // Seeds the requested stunt once. Any other stunt created meanwhile (by the lazy factory, a base
            // constructor or a behavior factory) gets its pipeline from the factory current before this one.
            // Behavior factories run on construction; caller-provided instances (including ICloneable) are kept as-is.
            public BehaviorPipeline CreatePipeline<TStunt>()
            {
                if (!StuntRequest.Matches(typeof(TStunt), typeof(T), interfaces) ||
                    Interlocked.Exchange(ref consumed, 1) != 0 ||
                    behaviors.Count == 0)
                    return fallback.CreatePipeline<TStunt>();

                return new BehaviorPipeline(BehaviorPipeline.Materialize(behaviors, clone: false));
            }
        }
    }
}
