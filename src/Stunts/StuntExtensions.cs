using System;

namespace Stunts
{
    /// <summary>
    /// Usability functions for working with stunts.
    /// </summary>
    //[EditorBrowsable(EditorBrowsableState.Never)]
    public static class StuntExtensions
    {
        /// <summary>
        /// Scopes <paramref name="behavior"/> so it runs only when both <paramref name="appliesTo"/>
        /// and the behavior's own <see cref="IStuntBehavior.AppliesTo"/> accept the invocation.
        /// </summary>
        /// <param name="behavior">The behavior to scope.</param>
        /// <param name="appliesTo">The predicate gating invocations before <paramref name="behavior"/> runs.</param>
        /// <returns>A scoped behavior wrapping <paramref name="behavior"/>.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="behavior"/> or <paramref name="appliesTo"/> is <see langword="null"/>.</exception>
        public static IStuntBehavior When(this IStuntBehavior behavior, AppliesToHandler appliesTo)
        {
            if (behavior == null)
                throw new ArgumentNullException(nameof(behavior));
            if (appliesTo == null)
                throw new ArgumentNullException(nameof(appliesTo));

            if (behavior is ScopedBehavior scoped)
                return new ScopedBehavior(scoped.Inner, invocation => scoped.Scope(invocation) && appliesTo(invocation));

            return new ScopedBehavior(behavior, appliesTo);
        }

        /// <summary>
        /// Adds a behavior to a stunt.
        /// </summary>
        /// <param name="stunt">The stunt to add the behavior to.</param>
        /// <param name="behavior">(invocation, next) => invocation.CreateValueReturn() | invocation.CreateExceptionReturn() | next(invocation)</param>
        /// <param name="appliesTo">invocation => true|false</param>
        /// <param name="name">Optional friendly name for the behavior.</param>
        public static TStunt AddBehavior<TStunt>(this TStunt stunt, ExecuteHandler behavior, AppliesToHandler? appliesTo = null, string? name = null)
            where TStunt : IStunt
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));
            if (behavior == null)
                throw new ArgumentNullException(nameof(behavior));

            stunt.Behaviors.Add(new AnonymousBehavior(behavior, appliesTo, name));
            return stunt;
        }

        /// <summary>
        /// Adds a behavior to a stunt.
        /// </summary>
        /// <param name="stunt">The stunt to add the behavior to.</param>
        /// <param name="behavior">A custom behavior to apply to the stunt.</param>
        public static TStunt AddBehavior<TStunt>(this TStunt stunt, IStuntBehavior behavior)
            where TStunt : IStunt
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));
            if (behavior == null)
                throw new ArgumentNullException(nameof(behavior));

            stunt.Behaviors.Add(behavior);
            return stunt;
        }

        /// <summary>
        /// Adds a behavior to a stunt, scoped to the invocations accepted by <paramref name="appliesTo"/>.
        /// </summary>
        /// <param name="stunt">The stunt to add the behavior to.</param>
        /// <param name="behavior">A custom behavior to apply to the stunt.</param>
        /// <param name="appliesTo">Predicate gating invocations before <paramref name="behavior"/> runs.</param>
        public static TStunt AddBehavior<TStunt>(this TStunt stunt, IStuntBehavior behavior, AppliesToHandler appliesTo)
            where TStunt : IStunt
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));
            if (behavior == null)
                throw new ArgumentNullException(nameof(behavior));
            if (appliesTo == null)
                throw new ArgumentNullException(nameof(appliesTo));

            stunt.Behaviors.Add(behavior.When(appliesTo));
            return stunt;
        }

        /// <summary>
        /// Adds a behavior factory to a stunt, so each pipeline seeded from these
        /// behaviors gets its own behavior instance instead of sharing one.
        /// </summary>
        /// <param name="stunt">The stunt to add the behavior factory to.</param>
        /// <param name="factory">Function invoked to create the behavior instance.</param>
        /// <remarks>
        /// If the stunt is not constructed yet, the factory is registered and invoked
        /// once per pipeline seeding (e.g. per <c>StuntBuilder.Build</c> call). If the
        /// stunt is already constructed, the factory is invoked immediately and the
        /// resulting instance is added to the live pipeline.
        /// </remarks>
        /// <exception cref="InvalidOperationException">The factory function returned <see langword="null"/>.</exception>
        public static TStunt AddBehavior<TStunt>(this TStunt stunt, Func<IStuntBehavior> factory)
            where TStunt : IStunt
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));

            stunt.Behaviors.Add(CreateBehavior(stunt, factory));
            return stunt;
        }

        /// <summary>
        /// Adds a behavior factory to a stunt, scoped to the invocations accepted by <paramref name="appliesTo"/>,
        /// so each pipeline seeded from these behaviors gets its own scoped behavior instance instead of sharing one.
        /// </summary>
        /// <param name="stunt">The stunt to add the behavior factory to.</param>
        /// <param name="factory">Function invoked to create the behavior instance.</param>
        /// <param name="appliesTo">Predicate gating invocations before the created behavior runs.</param>
        /// <remarks>
        /// If the stunt is not constructed yet, the factory is registered and invoked
        /// once per pipeline seeding (e.g. per <c>StuntBuilder.Build</c> call). If the
        /// stunt is already constructed, the factory is invoked immediately and the
        /// resulting scoped instance is added to the live pipeline.
        /// </remarks>
        /// <exception cref="InvalidOperationException">The factory function returned <see langword="null"/>.</exception>
        public static TStunt AddBehavior<TStunt>(this TStunt stunt, Func<IStuntBehavior> factory, AppliesToHandler appliesTo)
            where TStunt : IStunt
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));
            if (appliesTo == null)
                throw new ArgumentNullException(nameof(appliesTo));

            stunt.Behaviors.Add(CreateBehavior(stunt, WrapFactory(factory, appliesTo)));
            return stunt;
        }

        /// <summary>
        /// Inserts a behavior into the stunt behavior pipeline at the specified 
        /// index.
        /// </summary>
        /// <param name="stunt">The stunt to insert the behavior to.</param>
        /// <param name="index">The index to insert the behavior at.</param>
        /// <param name="behavior">(invocation, next) => invocation.CreateValueReturn() | invocation.CreateExceptionReturn() | next(invocation)</param>
        /// <param name="appliesTo">invocation => true|false</param>
        /// <param name="name">Optional friendly name for the behavior.</param>
        public static TStunt InsertBehavior<TStunt>(this TStunt stunt, int index, ExecuteHandler behavior, AppliesToHandler? appliesTo = null, string? name = null)
            where TStunt : IStunt
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));
            if (behavior == null)
                throw new ArgumentNullException(nameof(behavior));

            stunt.Behaviors.Insert(index, new AnonymousBehavior(behavior, appliesTo, name));
            return stunt;
        }

        /// <summary>
        /// Inserts a behavior into the stunt behavior pipeline at the specified 
        /// index.
        /// </summary>
        /// <param name="stunt">The stunt to add the behavior to.</param>
        /// <param name="index">The index to insert the behavior at.</param>
        /// <param name="behavior">A custom behavior to apply to the stunt.</param>
        public static TStunt InsertBehavior<TStunt>(this TStunt stunt, int index, IStuntBehavior behavior)
            where TStunt : IStunt
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));
            if (behavior == null)
                throw new ArgumentNullException(nameof(behavior));

            stunt.Behaviors.Insert(index, behavior);
            return stunt;
        }

        /// <summary>
        /// Inserts a behavior into the stunt behavior pipeline at the specified
        /// index, scoped to the invocations accepted by <paramref name="appliesTo"/>.
        /// </summary>
        /// <param name="stunt">The stunt to insert the behavior into.</param>
        /// <param name="index">The index to insert the behavior at.</param>
        /// <param name="behavior">A custom behavior to apply to the stunt.</param>
        /// <param name="appliesTo">Predicate gating invocations before <paramref name="behavior"/> runs.</param>
        public static TStunt InsertBehavior<TStunt>(this TStunt stunt, int index, IStuntBehavior behavior, AppliesToHandler appliesTo)
            where TStunt : IStunt
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));
            if (behavior == null)
                throw new ArgumentNullException(nameof(behavior));
            if (appliesTo == null)
                throw new ArgumentNullException(nameof(appliesTo));

            stunt.Behaviors.Insert(index, behavior.When(appliesTo));
            return stunt;
        }

        /// <summary>
        /// Inserts a behavior factory into the stunt behavior pipeline at the specified
        /// index, so each pipeline seeded from these behaviors gets its own behavior
        /// instance instead of sharing one.
        /// </summary>
        /// <param name="stunt">The stunt to insert the behavior factory to.</param>
        /// <param name="index">The index to insert the behavior factory at.</param>
        /// <param name="factory">Function invoked to create the behavior instance.</param>
        /// <remarks>
        /// If the stunt is not constructed yet, the factory is registered and invoked
        /// once per pipeline seeding (e.g. per <c>StuntBuilder.Build</c> call). If the
        /// stunt is already constructed, the factory is invoked immediately and the
        /// resulting instance is inserted into the live pipeline.
        /// </remarks>
        /// <exception cref="InvalidOperationException">The factory function returned <see langword="null"/>.</exception>
        public static TStunt InsertBehavior<TStunt>(this TStunt stunt, int index, Func<IStuntBehavior> factory)
            where TStunt : IStunt
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));

            stunt.Behaviors.Insert(index, CreateBehavior(stunt, factory));
            return stunt;
        }

        /// <summary>
        /// Inserts a behavior factory into the stunt behavior pipeline at the specified
        /// index, scoped to the invocations accepted by <paramref name="appliesTo"/>, so each
        /// pipeline seeded from these behaviors gets its own scoped behavior instance instead of sharing one.
        /// </summary>
        /// <param name="stunt">The stunt to insert the behavior factory into.</param>
        /// <param name="index">The index to insert the behavior factory at.</param>
        /// <param name="factory">Function invoked to create the behavior instance.</param>
        /// <param name="appliesTo">Predicate gating invocations before the created behavior runs.</param>
        /// <remarks>
        /// If the stunt is not constructed yet, the factory is registered and invoked
        /// once per pipeline seeding (e.g. per <c>StuntBuilder.Build</c> call). If the
        /// stunt is already constructed, the factory is invoked immediately and the
        /// resulting scoped instance is inserted into the live pipeline.
        /// </remarks>
        /// <exception cref="InvalidOperationException">The factory function returned <see langword="null"/>.</exception>
        public static TStunt InsertBehavior<TStunt>(this TStunt stunt, int index, Func<IStuntBehavior> factory, AppliesToHandler appliesTo)
            where TStunt : IStunt
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));
            if (appliesTo == null)
                throw new ArgumentNullException(nameof(appliesTo));

            stunt.Behaviors.Insert(index, CreateBehavior(stunt, WrapFactory(factory, appliesTo)));
            return stunt;
        }

        static Func<IStuntBehavior> WrapFactory(Func<IStuntBehavior> factory, AppliesToHandler appliesTo)
            => () => (factory() ?? throw new InvalidOperationException(ThisAssembly.Strings.BehaviorFactoryReturnedNull)).When(appliesTo);

        static IStuntBehavior CreateBehavior<TStunt>(TStunt stunt, Func<IStuntBehavior> factory)
            where TStunt : IStunt
            // Only an explicit pending registration list defers factory execution to pipeline seeding;
            // a live pipeline or hand-written IStunt list gets the factory's instance right away.
            => stunt.Behaviors is BehaviorPipeline.PendingBehaviors
                ? new BehaviorFactory(factory)
                : factory() ?? throw new InvalidOperationException(ThisAssembly.Strings.BehaviorFactoryReturnedNull);

        /// <summary>
        /// Adds a behavior of the given type to a stunt, creating a new instance
        /// per pipeline seeding.
        /// </summary>
        /// <typeparam name="TBehavior">The behavior type. Must have a public parameterless constructor.</typeparam>
        /// <param name="stunt">The stunt to add the behavior to.</param>
        /// <returns>The stunt, for chaining.</returns>
        /// <remarks>
        /// Equivalent to <c>AddBehavior(() => new TBehavior())</c>: if the stunt is
        /// not constructed yet, a new instance is created per pipeline seeding
        /// (e.g. per <c>StuntBuilder.Build</c> call); if it is already constructed,
        /// the instance is created immediately and added to the live pipeline.
        /// </remarks>
        public static IStunt AddBehavior<TBehavior>(this IStunt stunt)
            where TBehavior : IStuntBehavior, new()
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));

            stunt.Behaviors.Add(CreateBehavior(stunt, () => new TBehavior()));
            return stunt;
        }

        /// <summary>
        /// Inserts a behavior of the given type into the stunt behavior pipeline at the
        /// specified index, creating a new instance per pipeline seeding.
        /// </summary>
        /// <typeparam name="TBehavior">The behavior type. Must have a public parameterless constructor.</typeparam>
        /// <param name="stunt">The stunt to insert the behavior into.</param>
        /// <param name="index">The index to insert the behavior at.</param>
        /// <returns>The stunt, for chaining.</returns>
        /// <remarks>
        /// Equivalent to <c>InsertBehavior(index, () =&gt; new TBehavior())</c>: if the stunt is
        /// not constructed yet, a new instance is created per pipeline seeding
        /// (e.g. per <c>StuntBuilder.Build</c> call); if it is already constructed,
        /// the instance is created immediately and inserted into the live pipeline.
        /// </remarks>
        public static IStunt InsertBehavior<TBehavior>(this IStunt stunt, int index)
            where TBehavior : IStuntBehavior, new()
        {
            if (stunt == null)
                throw new ArgumentNullException(nameof(stunt));

            stunt.Behaviors.Insert(index, CreateBehavior(stunt, () => new TBehavior()));
            return stunt;
        }
    }
}
