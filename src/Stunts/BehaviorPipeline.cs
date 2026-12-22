using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace Stunts
{
    sealed class DirectMixinRoute(Type contract, object target, object? fallback)
    {
        public readonly Type Contract = contract;
        public readonly object Target = target;
        public readonly object? Fallback = fallback;
        public Type? LastFallbackContract;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public object? ResolveOther(Type contractType)
        {
            if (contractType.IsInterface && contractType.IsAssignableFrom(Contract))
                return Target;

            LastFallbackContract = contractType;
            return Fallback;
        }
    }

    /// <summary>
    /// Immutable snapshot of a pipeline's behaviors with lazily cached per-slot
    /// <see cref="NextHandler"/> continuations and precomputed fixed-target routing fields.
    /// </summary>
    sealed class PipelineSnapshot
    {
        public static readonly PipelineSnapshot Empty = new(Array.Empty<IStuntBehavior>());

        public readonly IStuntBehavior[] Behaviors;
        public readonly IStuntBehavior? Single;
        public readonly IStuntBehavior? First;
        public readonly object? DirectTarget;
        public readonly DirectMixinRoute? DirectMixin;
        public readonly bool IsDirectRoutingOnly;
        NextHandler? next0;

        public PipelineSnapshot(IStuntBehavior[] behaviors)
        {
            Behaviors = behaviors;

            if (behaviors.Length == 1)
            {
                Single = behaviors[0];
                First = Single;
                if (Single is TargetBehavior { FixedTarget: { } fixedTarget })
                {
                    DirectTarget = fixedTarget;
                    IsDirectRoutingOnly = true;
                }
                else if (Single is IDirectRoutingBehavior { IsFixedDirectRouting: true } routing)
                {
                    IsDirectRoutingOnly = true;
                    if (routing.SingleInterfaceContract is { } contract && routing.FixedTarget is { } mixinTarget)
                        DirectMixin = new DirectMixinRoute(contract, mixinTarget, null);
                }
            }
            else if (behaviors.Length > 1)
            {
                First = behaviors[0];
                var allDirect = true;
                for (var i = 0; i < behaviors.Length; i++)
                {
                    if (behaviors[i] is not IDirectRoutingBehavior { IsFixedDirectRouting: true })
                    {
                        allDirect = false;
                        break;
                    }
                }

                IsDirectRoutingOnly = allDirect;
                if (allDirect && behaviors.Length == 2 &&
                    behaviors[0] is IDirectRoutingBehavior { SingleInterfaceContract: { } mixinContract, FixedTarget: { } mixinTarget } &&
                    behaviors[1] is TargetBehavior { FixedTarget: { } fallbackTarget })
                {
                    DirectMixin = new DirectMixinRoute(mixinContract, mixinTarget, fallbackTarget);
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public object? ResolveDirectTargetSlow(Type contractType)
        {
            var items = Behaviors;
            for (var i = 0; i < items.Length; i++)
            {
                if (((IDirectRoutingBehavior)items[i]).TryResolveDirectContract(contractType, out var target))
                    return target;
            }

            return null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public NextHandler GetFirstNext()
            => Volatile.Read(ref next0) ?? InitializeChain();

        NextHandler InitializeChain()
        {
            var chain = BuildChain(Behaviors, 1);
            return Interlocked.CompareExchange(ref next0, chain, null) ?? chain;
        }

        NextHandler BuildChain(IStuntBehavior[] behaviors, int index)
        {
            if (index >= behaviors.Length)
                return BehaviorPipeline.TerminalNext;

            var behavior = behaviors[index];
            if (index == behaviors.Length - 1)
            {
                if (behavior is TargetBehavior targetBehavior)
                    return targetBehavior.ExecuteAsLast;

                return new LastStep(behavior).Invoke;
            }

            var next = BuildChain(behaviors, index + 1);
            return new BehaviorStep(behavior, next, this, index + 1).Invoke;
        }

        sealed class LastStep(IStuntBehavior behavior)
        {
            [MethodImpl(HotPath.AggressiveOpt)]
            public IMethodReturn Invoke(IMethodInvocation invocation)
                => BehaviorPipeline.ExecuteSingle(behavior, invocation ?? throw new ArgumentNullException(nameof(invocation)));
        }

        sealed class BehaviorStep(IStuntBehavior behavior, NextHandler next, PipelineSnapshot snapshot, int nextIndex)
        {
            [MethodImpl(HotPath.AggressiveOpt)]
            public IMethodReturn Invoke(IMethodInvocation invocation)
            {
                if (invocation == null)
                    throw new ArgumentNullException(nameof(invocation));

                try
                {
                    if (!BehaviorPipeline.IsSkipped(behavior, invocation) && behavior.AppliesTo(invocation))
                        return behavior.Execute(invocation, next);

                    return BehaviorPipeline.ExecuteFrom(snapshot, nextIndex, invocation);
                }
                catch (Exception ex)
                {
                    return invocation.CreateExceptionReturn(ex);
                }
            }
        }
    }

    /// <summary>
    /// Encapsulates a list of <see cref="IStuntBehavior"/>s
    /// and manages calling them in the proper order with the right inputs.
    /// </summary>
    public sealed class BehaviorPipeline
    {
        internal static readonly NextHandler TerminalNext = ExecuteTerminalNext;

        readonly BehaviorsCollection behaviors;
        PipelineSnapshot snapshot = PipelineSnapshot.Empty;
        volatile object? directTarget;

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
            => this.behaviors = new BehaviorsCollection(behaviors, this);

        /// <summary>
        /// Creates a new <see cref="BehaviorPipeline"/>.
        /// </summary>
        public BehaviorPipeline()
            => behaviors = new BehaviorsCollection(this);

        internal void PublishSnapshot(PipelineSnapshot next)
        {
            directTarget = next.DirectTarget;
            Volatile.Write(ref snapshot, next);
        }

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

        internal bool IsEmpty => Volatile.Read(ref snapshot).Behaviors.Length == 0;

        /// <summary>
        /// Gets the fixed direct-forwarding target when the pipeline consists solely of a
        /// non-routed fixed <see cref="TargetBehavior"/>, or <see langword="null"/> otherwise.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public object? DirectTarget
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => directTarget;
        }

        /// <summary>
        /// Resolves a fixed direct-forwarding target for an interface contract when the pipeline
        /// consists solely of fixed <see cref="TargetBehavior"/> and <see cref="MixinBehavior{TContract}"/>
        /// instances, or <see langword="null"/> otherwise.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [MethodImpl(HotPath.InlineOpt)]
        public object? GetDirectTarget(Type contractType)
        {
            var dt = directTarget;
            if (dt != null)
                return dt;

            var snap = Volatile.Read(ref snapshot);
            if (snap.DirectMixin is { } mixin)
            {
                if (contractType == mixin.Contract)
                    return mixin.Target;
                if (contractType == mixin.LastFallbackContract)
                    return mixin.Fallback;
                return mixin.ResolveOther(contractType);
            }

            return snap.IsDirectRoutingOnly ? snap.ResolveDirectTargetSlow(contractType) : null;
        }

        /// <summary>
        /// For generated by-reference calls, selects a destination that can be invoked
        /// directly with the caller's storage. A null destination means the stunt's body.
        /// </summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [MethodImpl(HotPath.InlineOpt)]
        public bool TryGetDirectTarget(out object? target)
        {
            var dt = directTarget;
            if (dt != null)
            {
                target = dt;
                return true;
            }

            var snap = Volatile.Read(ref snapshot);
            // A ScopedBehavior is intentionally not unwrapped: this fast path has no invocation
            // to evaluate its scope predicate, so a scoped TargetBehavior must run through the pipeline.
            if (snap.Single is TargetBehavior forward)
                return forward.TryGetDirectTarget(out target);

            target = null;
            return snap.First == null;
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
            var snap = Volatile.Read(ref snapshot);
            IMethodReturn result;
            if (snap.Single is { } single)
                result = ExecuteSingle(single, invocation);
            else if (snap.First is { } first)
                result = ExecuteFirst(snap, first, invocation);
            else
                result = ExecuteTerminal(invocation);

            if (throwOnException && result is not CompactReturn && result.Exception != null)
                ExceptionDispatchInfo.Capture(result.Exception).Throw();

            return result;
        }

        [MethodImpl(HotPath.InlineOpt)]
        internal IMethodReturn InvokeFastRaw(StuntInvocationBase invocation)
        {
            var snap = Volatile.Read(ref snapshot);
            if (snap.Single is { } single)
            {
                return single.AppliesTo(invocation)
                    ? single.Execute(invocation, TerminalNext)
                    : ExecuteTerminalUnchecked(invocation);
            }

            if (snap.First is { } first)
            {
                return first.AppliesTo(invocation)
                    ? first.Execute(invocation, snap.GetFirstNext())
                    : ExecuteFrom(snap, 1, invocation);
            }

            return ExecuteTerminalUnchecked(invocation);
        }

        [MethodImpl(HotPath.InlineOpt)]
        internal IMethodReturn InvokeFast(StuntInvocationBase invocation)
        {
            var result = InvokeFastRaw(invocation);
            if (!ReferenceEquals(result, invocation) && result is not CompactReturn && result.Exception is { } ex)
                Rethrow(ex);

            return result;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Rethrow(Exception ex)
            => ExceptionDispatchInfo.Capture(ex).Throw();

        [MethodImpl(HotPath.InlineOpt)]
        internal static bool IsSkipped(IStuntBehavior candidate, IMethodInvocation invocation)
        {
            if (invocation is StuntInvocationBase fast)
                return fast.methodOrExtra is not StuntMethod && IsSkippedSlow(candidate, fast);
            if (invocation is MethodInvocation mi)
                return mi.HasSkipBehaviors && IsSkippedSlow(candidate, mi);
            return IsSkippedSlow(candidate, invocation);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static bool IsSkippedSlow(IStuntBehavior candidate, IMethodInvocation invocation)
        {
            if (invocation is StuntInvocationBase fast)
                return fast.HasSkipBehaviors && fast.SkipBehaviors.Contains(ScopedBehavior.Unwrap(candidate).GetType());

            return invocation.SkipBehaviors.Contains(ScopedBehavior.Unwrap(candidate).GetType());
        }

        [MethodImpl(HotPath.AggressiveOpt)]
        static IMethodReturn ExecuteTerminalNext(IMethodInvocation invocation)
        {
            if (invocation == null)
                throw new ArgumentNullException(nameof(invocation));

            try
            {
                if (invocation is StuntInvocationBase fast)
                {
                    var method = fast.Method;
                    if (method.HasImplementation)
                        return method.Invoke(fast.primary, fast);

                    return CreateNotImplemented(fast);
                }

                return ExecuteTerminalUnchecked(invocation);
            }
            catch (Exception ex)
            {
                return invocation.CreateExceptionReturn(ex);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static IMethodReturn CreateNotImplemented(StuntInvocationBase fast)
            => fast.CreateExceptionReturn(new NotImplementedException(
                ThisAssembly.Strings.NotImplemented(MethodInvocation.FormatSignature(fast.Method.Method))));

        [MethodImpl(HotPath.AggressiveOpt)]
        internal static IMethodReturn ExecuteSingle(IStuntBehavior candidate, IMethodInvocation invocation)
        {
            try
            {
                return ExecuteSingleUnchecked(candidate, invocation);
            }
            catch (Exception ex)
            {
                return invocation.CreateExceptionReturn(ex);
            }
        }

        [MethodImpl(HotPath.InlineOpt)]
        internal static IMethodReturn ExecuteSingleUnchecked(IStuntBehavior candidate, IMethodInvocation invocation)
        {
            if (!IsSkipped(candidate, invocation) && candidate.AppliesTo(invocation))
                return candidate.Execute(invocation, TerminalNext);

            return ExecuteTerminalUnchecked(invocation);
        }

        [MethodImpl(HotPath.AggressiveOpt)]
        static IMethodReturn ExecuteFirst(PipelineSnapshot snap, IStuntBehavior first, IMethodInvocation invocation)
        {
            try
            {
                if (!IsSkipped(first, invocation) && first.AppliesTo(invocation))
                    return first.Execute(invocation, snap.GetFirstNext());

                return ExecuteFrom(snap, 1, invocation);
            }
            catch (Exception ex)
            {
                return invocation.CreateExceptionReturn(ex);
            }
        }

        [MethodImpl(HotPath.AggressiveOpt)]
        internal static IMethodReturn ExecuteTerminal(IMethodInvocation invocation)
        {
            try
            {
                return ExecuteTerminalUnchecked(invocation);
            }
            catch (Exception ex)
            {
                return invocation.CreateExceptionReturn(ex);
            }
        }

        [MethodImpl(HotPath.InlineOpt)]
        static IMethodReturn ExecuteTerminalUnchecked(IMethodInvocation invocation)
        {
            if (invocation is StuntInvocationBase fast)
            {
                var method = fast.Method;
                if (method.HasImplementation)
                    return method.Invoke(fast.primary, fast);

                return CreateNotImplemented(fast);
            }

            return invocation.HasImplementation
                ? invocation.CreateInvokeReturn()
                : invocation.CreateExceptionReturn(new NotImplementedException(
                    ThisAssembly.Strings.NotImplemented(MethodInvocation.FormatSignature(invocation.MethodBase))));
        }

        // Returns what a behavior or the member throws as the exception of the return, so that
        // next(call) never throws: a behavior can inspect, replace or return the failure.
        internal static IMethodReturn ExecuteFrom(PipelineSnapshot snapshot, int startIndex, IMethodInvocation invocation)
        {
            try
            {
                var items = snapshot.Behaviors;
                for (var i = startIndex; i < items.Length; i++)
                {
                    var candidate = items[i];
                    if (!IsSkipped(candidate, invocation) && candidate.AppliesTo(invocation))
                    {
                        var nextIndex = i + 1;
                        var next = nextIndex >= items.Length
                            ? TerminalNext
                            : i == 0
                                ? snapshot.GetFirstNext()
                                : new NextHandler(m => ExecuteFrom(snapshot, nextIndex, m ?? throw new ArgumentNullException("invocation")));
                        return candidate.Execute(invocation, next);
                    }
                }

                return ExecuteTerminalUnchecked(invocation);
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
