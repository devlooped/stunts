using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.ExceptionServices;

namespace Stunts
{
    /// <summary>
    /// Encapsulates a list of <see cref="IStuntBehavior"/>s
    /// and manages calling them in the proper order with the right inputs.
    /// </summary>
    public sealed class BehaviorPipeline
    {
        readonly BehaviorsCollection behaviors;

        /// <summary>
        /// Creates a new <see cref="BehaviorPipeline"/> with the given set of 
        /// <see cref="ExecuteHandler"/> delegates.
        /// </summary>
        /// <param name="behaviors">Behaviors to add to the pipeline.</param>
        public BehaviorPipeline(params ExecuteHandler[] behaviors)
            : this((IEnumerable<ExecuteHandler>)behaviors)
        {
        }

        /// <summary>
        /// Creates a new <see cref="BehaviorPipeline"/> with the given set of 
        /// <see cref="ExecuteHandler"/> delegates.
        /// </summary>
        /// <param name="behaviors">Behaviors to add to the pipeline.</param>
        public BehaviorPipeline(IEnumerable<ExecuteHandler> behaviors)
            : this(behaviors.Select(behavior => new AnonymousBehavior(behavior)))
        {
        }

        /// <summary>
        /// Creates a new <see cref="BehaviorPipeline"/> with the given set of <see cref="IStuntBehavior"/>s.
        /// </summary>
        /// <param name="behaviors">Behaviors to add to the pipeline.</param>
        public BehaviorPipeline(params IStuntBehavior[] behaviors)
            : this((IEnumerable<IStuntBehavior>)behaviors)
        {
        }

        /// <summary>
        /// Creates a new <see cref="BehaviorPipeline"/> with the given set of <see cref="IStuntBehavior"/>s.
        /// </summary>
        /// <param name="behaviors">Behaviors to add to the pipeline.</param>
        public BehaviorPipeline(IEnumerable<IStuntBehavior> behaviors)
            => this.behaviors = new BehaviorsCollection(behaviors);

        /// <summary>
        /// Creates a new <see cref="BehaviorPipeline"/>.
        /// </summary>
        public BehaviorPipeline()
            => behaviors = new BehaviorsCollection();

        /// <summary>
        /// Creates a pending behavior registration list for a builder or an unconstructed stunt reference.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IList<IStuntBehavior> CreatePending() => new PendingBehaviors();

        /// <summary>
        /// Materializes behavior registrations into the behavior instances for one
        /// pipeline seeding.
        /// </summary>
        /// <param name="behaviors">The registered behaviors.</param>
        /// <returns>
        /// One behavior instance per registration, in registration order:
        /// <see cref="BehaviorFactory"/> registrations are replaced by the instance
        /// their factory creates, behaviors implementing <see cref="ICloneable"/>
        /// are replaced by their <see cref="ICloneable.Clone"/> result, and all other
        /// behaviors are shared as-is.
        /// </returns>
        /// <remarks>
        /// Used when a pipeline is seeded from registrations (e.g. by
        /// <c>StuntBuilder.Build</c>), so stateful behaviors get per-pipeline
        /// instances. Direct <see cref="BehaviorPipeline"/> construction preserves
        /// instance identity and never clones or invokes factories.
        /// </remarks>
        /// <exception cref="InvalidOperationException">
        /// A factory returned <see langword="null"/>, or an <see cref="ICloneable"/>
        /// behavior cloned into a non-<see cref="IStuntBehavior"/> value.
        /// </exception>
        public static IReadOnlyList<IStuntBehavior> Materialize(IEnumerable<IStuntBehavior> behaviors)
            => Materialize(behaviors, clone: true);

        /// <summary>
        /// Materializes behavior registrations into the behavior instances for one
        /// pipeline seeding.
        /// </summary>
        /// <param name="behaviors">The registered behaviors.</param>
        /// <param name="clone">
        /// <see langword="true"/> to clone behaviors implementing <see cref="ICloneable"/>;
        /// <see langword="false"/> to keep non-factory behavior instances as-is.
        /// </param>
        /// <returns>
        /// One behavior instance per registration, in registration order:
        /// <see cref="BehaviorFactory"/> registrations are replaced by the instance
        /// their factory creates, behaviors implementing <see cref="ICloneable"/>
        /// are replaced by their <see cref="ICloneable.Clone"/> result when <paramref name="clone"/>
        /// is <see langword="true"/>, and all other behaviors are kept as-is.
        /// </returns>
        /// <exception cref="ArgumentNullException">
        /// <paramref name="behaviors"/> is <see langword="null"/>.
        /// </exception>
        /// <exception cref="InvalidOperationException">
        /// A factory returned <see langword="null"/>, or an <see cref="ICloneable"/>
        /// behavior cloned into a non-<see cref="IStuntBehavior"/> value.
        /// </exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IReadOnlyList<IStuntBehavior> Materialize(IEnumerable<IStuntBehavior> behaviors, bool clone)
        {
            if (behaviors == null)
                throw new ArgumentNullException(nameof(behaviors));

            var materialized = new List<IStuntBehavior>();
            foreach (var behavior in behaviors)
            {
                // A factory already controls instantiation, so it wins over ICloneable.
                if (behavior is BehaviorFactory factory)
                    materialized.Add(factory.Create());
                else if (clone && behavior is ICloneable cloneable)
                    materialized.Add(cloneable.Clone() as IStuntBehavior
                        ?? throw new InvalidOperationException(ThisAssembly.Strings.CloneableBehaviorWrongType(behavior.GetType())));
                else
                    materialized.Add(behavior);
            }
            return materialized;
        }

        /// <summary>
        /// Gets the collection of behaviors applied to this instance.
        /// </summary>
        /// <remarks>
        /// The behaviors in the pipeline can be modified freely at 
        /// any time, but changes to the list are not visible to in-flight 
        /// invocations. Additionally, the list implements <see cref="INotifyCollectionChanged"/> 
        /// to allow components to monitor changes to the pipeline, as well as <see cref="ISupportInitialize"/> 
        /// to perform batches of changes to the behaviors and avoid excessive collection change
        /// notifications.
        /// </remarks>
        public IList<IStuntBehavior> Behaviors => behaviors;

        internal bool IsEmpty => behaviors.Snapshot.Length == 0;

        /// <summary>
        /// For generated by-reference calls, selects a destination that can be invoked
        /// directly with the caller's storage. A null destination means the stunt's body.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public bool TryGetDirectTarget(out object? target)
        {
            var snapshot = behaviors.Snapshot;
            // A ScopedBehavior is intentionally not unwrapped: this fast path has no invocation
            // to evaluate its scope predicate, so a scoped TargetBehavior must run through the pipeline.
            if (snapshot.Length == 1 && snapshot[0] is TargetBehavior forward)
                return forward.TryGetDirectTarget(out target);

            target = null;
            return snapshot.Length == 0;
        }

        /// <summary>
        /// Invoke the pipeline with the given input.
        /// </summary>
        /// <param name="invocation">Input to the method call.</param>
        /// <param name="throwOnException">Whether to throw the <see cref="IMethodReturn.Exception"/> if it has a value after running 
        /// the behaviors.</param>
        /// <returns>Return value from the pipeline.</returns>
        /// <remarks>
        /// The pipeline never throws what a behavior or the member throws: it returns it in
        /// <see cref="IMethodReturn.Exception"/>, and so does each <see cref="NextHandler"/>.
        /// </remarks>
        public IMethodReturn Invoke(IMethodInvocation invocation, bool throwOnException = false)
        {
            if (invocation == null)
                throw new ArgumentNullException(nameof(invocation));

            // Snapshot once so behaviors can be modified for subsequent executions without affecting
            // an in-flight invocation or racing with concurrent writers.
            var snapshot = behaviors.Snapshot;

            var result = ExecuteFrom(snapshot, 0, invocation);

            if (throwOnException && result.Exception != null)
                ExceptionDispatchInfo.Capture(result.Exception).Throw();

            return result;
        }

        // Returns what a behavior or the member throws as the exception of the return, so that
        // next(call) never throws: a behavior can inspect, replace or return the failure.
        static IMethodReturn ExecuteFrom(IStuntBehavior[] snapshot, int startIndex, IMethodInvocation invocation)
        {
            try
            {
                for (var i = startIndex; i < snapshot.Length; i++)
                {
                    var candidate = snapshot[i];
                    var skipped = invocation is MethodInvocation mi
                        ? mi.HasSkipBehaviors && mi.SkipBehaviors.Contains(ScopedBehavior.Unwrap(candidate).GetType())
                        : invocation.SkipBehaviors.Contains(ScopedBehavior.Unwrap(candidate).GetType());
                    if (!skipped && candidate.AppliesTo(invocation))
                    {
                        var nextIndex = i + 1;
                        return candidate.Execute(invocation, m => ExecuteFrom(snapshot, nextIndex,
                            m ?? throw new ArgumentNullException("invocation")));
                    }
                }

                return invocation.HasImplementation
                    ? invocation.CreateInvokeReturn()
                    : invocation.CreateExceptionReturn(new NotImplementedException(
                        ThisAssembly.Strings.NotImplemented(MethodInvocation.FormatSignature(invocation.MethodBase))));
            }
            catch (Exception ex)
            {
                return invocation.CreateExceptionReturn(ex);
            }
        }

        internal sealed class PendingBehaviors : List<IStuntBehavior>
        {
        }
    }
}
