using System;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Stunts
{
    /// <summary>
    /// Internal marker for built-in routing behaviors (<see cref="TargetBehavior"/> and
    /// <see cref="MixinBehavior{TContract}"/>) that forward directly to a fixed target
    /// without observing or retaining the <see cref="IMethodInvocation"/>.
    /// </summary>
    interface IDirectRoutingBehavior
    {
        bool IsFixedDirectRouting { get; }
        object? FixedTarget { get; }
        Type? SingleInterfaceContract { get; }
        bool TryResolveDirectContract(Type contractType, out object? target);
    }

    /// <summary>
    /// Forwards an invocation to another instance, to an instance created on first use,
    /// or to an instance chosen per call.
    /// </summary>
    /// <remarks>
    /// Constructors and members named <c>Equals</c>, <c>GetHashCode</c>, or <c>ToString</c>
    /// declared on <see cref="object"/> are left to the rest of the pipeline. A lazy factory
    /// or route selector that returns <see langword="null"/> does the same, so a class stunt
    /// runs its base implementation and an interface stunt reports <see cref="NotImplementedException"/>.
    /// A lazy factory runs at most once for this behavior and synchronizes creation with disposal:
    /// disposing a stunt before its lazy target is created completes without invoking the factory,
    /// and a race between first use and disposal neither leaks nor double-creates.
    /// <para>
    /// Pass <c>forwardDispose: false</c> (or use <see cref="Borrowed(object)"/>) when the target's
    /// lifetime is owned elsewhere: parameterless <see cref="IDisposable.Dispose"/> and
    /// <c>IAsyncDisposable.DisposeAsync</c> calls complete without reaching the target or the rest
    /// of the pipeline.
    /// </para>
    /// </remarks>
    public sealed class TargetBehavior : IStuntBehavior, IDirectRoutingBehavior
    {
        const int StateUncreated = 0;
        const int StateCreating = 1;
        const int StateCreated = 2;
        const int StateDisposed = 3;
        const int StateRouted = 4;

        readonly object? fixedTarget;
        readonly object? gate;
        readonly Func<object?>? factory;
        readonly Func<IMethodInvocation, object?>? selector;
        readonly bool forwardDispose;
        object? instance;
        int state;

        /// <summary>
        /// Forwards to <paramref name="target"/>, including disposal.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
        public TargetBehavior(object target)
            : this(target, forwardDispose: true)
        {
        }

        /// <summary>
        /// Forwards to <paramref name="target"/>, optionally consuming disposal calls instead of forwarding them.
        /// </summary>
        /// <param name="target">The instance that receives forwarded calls.</param>
        /// <param name="forwardDispose">
        /// <see langword="true"/> to forward parameterless <see cref="IDisposable.Dispose"/> and
        /// <c>IAsyncDisposable.DisposeAsync</c> to <paramref name="target"/>; <see langword="false"/>
        /// to complete them without invoking <paramref name="target"/>.
        /// </param>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
        public TargetBehavior(object target, bool forwardDispose)
        {
            fixedTarget = target ?? throw new ArgumentNullException(nameof(target));
            instance = fixedTarget;
            this.forwardDispose = forwardDispose;
            state = StateCreated;
        }

        /// <summary>
        /// Forwards to the instance <paramref name="factory"/> returns on the first forwarded call,
        /// including disposal if the target was created.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
        public TargetBehavior(Func<object?> factory)
            : this(factory, forwardDispose: true)
        {
        }

        /// <summary>
        /// Forwards to the instance <paramref name="factory"/> returns on the first forwarded call,
        /// optionally consuming disposal calls instead of forwarding them.
        /// </summary>
        /// <param name="factory">Creates the target instance on the first forwarded call.</param>
        /// <param name="forwardDispose">
        /// <see langword="true"/> to forward parameterless <see cref="IDisposable.Dispose"/> and
        /// <c>IAsyncDisposable.DisposeAsync</c> to the created target (or complete without creating
        /// it if it has not been materialized yet); <see langword="false"/> to complete them without
        /// invoking <paramref name="factory"/> or disposing the target.
        /// </param>
        /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
        public TargetBehavior(Func<object?> factory, bool forwardDispose)
        {
            this.factory = factory ?? throw new ArgumentNullException(nameof(factory));
            this.forwardDispose = forwardDispose;
            gate = new object();
            state = StateUncreated;
        }

        TargetBehavior(Func<IMethodInvocation, object?> selector, bool forwardDispose)
        {
            this.selector = selector ?? throw new ArgumentNullException(nameof(selector));
            this.forwardDispose = forwardDispose;
            state = StateRouted;
        }

        /// <summary>
        /// Creates a <see cref="TargetBehavior"/> that forwards calls to <paramref name="target"/>
        /// without forwarding disposal, leaving ownership of <paramref name="target"/> with its caller.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="target"/> is <see langword="null"/>.</exception>
        public static TargetBehavior Borrowed(object target)
            => new(target, forwardDispose: false);

        /// <summary>
        /// Creates a <see cref="TargetBehavior"/> that forwards calls to the instance returned by
        /// <paramref name="factory"/> without forwarding disposal, leaving ownership with its caller.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="factory"/> is <see langword="null"/>.</exception>
        public static TargetBehavior Borrowed(Func<object?> factory)
            => new(factory, forwardDispose: false);

        /// <summary>
        /// Creates a <see cref="TargetBehavior"/> that selects the target instance per invocation.
        /// </summary>
        /// <param name="selector">
        /// Returns the target instance for the invocation, or <see langword="null"/> to fall through
        /// to the rest of the pipeline.
        /// </param>
        /// <param name="forwardDispose">
        /// <see langword="true"/> to route parameterless <see cref="IDisposable.Dispose"/> and
        /// <c>IAsyncDisposable.DisposeAsync</c> through <paramref name="selector"/>; <see langword="false"/>
        /// to complete them without invoking <paramref name="selector"/>.
        /// </param>
        /// <exception cref="ArgumentNullException"><paramref name="selector"/> is <see langword="null"/>.</exception>
        public static TargetBehavior Route(Func<IMethodInvocation, object?> selector, bool forwardDispose = true)
            => new(selector, forwardDispose);

        /// <summary>
        /// Gets whether a fixed or lazy target has been created (whether the factory has already run).
        /// Always <see langword="false"/> for routed behaviors and for lazy behaviors that were not yet
        /// materialized or were disposed before creation.
        /// </summary>
        public bool IsTargetCreated => Volatile.Read(ref state) == StateCreated;

        internal object? FixedTarget => fixedTarget;

        bool IDirectRoutingBehavior.IsFixedDirectRouting => fixedTarget != null;

        object? IDirectRoutingBehavior.FixedTarget => fixedTarget;

        Type? IDirectRoutingBehavior.SingleInterfaceContract => null;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        bool IDirectRoutingBehavior.TryResolveDirectContract(Type contractType, out object? target)
        {
            if (fixedTarget != null)
            {
                target = fixedTarget;
                return true;
            }

            target = null;
            return false;
        }

        /// <summary>
        /// Gets the target instance if it has already been created and is not <see langword="null"/>,
        /// without invoking a lazy factory or route selector.
        /// </summary>
        /// <param name="target">The created target instance when this method returns <see langword="true"/>; otherwise <see langword="null"/>.</param>
        /// <returns><see langword="true"/> when a non-null target is already available; otherwise <see langword="false"/>.</returns>
        public bool TryGetTarget([NotNullWhen(true)] out object? target)
        {
            if (fixedTarget != null)
            {
                target = fixedTarget;
                return true;
            }

            if (Volatile.Read(ref state) == StateCreated && instance != null)
            {
                target = instance;
                return true;
            }

            target = null;
            return false;
        }

        internal bool TryGetDirectTarget(out object? target)
        {
            if (fixedTarget != null)
            {
                target = fixedTarget;
                return true;
            }

            if (selector != null)
            {
                target = null;
                return false;
            }

            target = ResolveTarget();
            return true;
        }

        /// <summary>
        /// Skips constructors and the object identity members.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool AppliesTo(IMethodInvocation invocation)
        {
            if (invocation is StuntInvocationBase fast)
                return !fast.Metadata.SkipTargetBehavior;
            if (invocation is MethodInvocation concrete)
                return !concrete.Metadata.SkipTargetBehavior;

            return invocation.MethodBase is MethodInfo info
                && !(info.Name is nameof(Equals) or nameof(GetHashCode) or nameof(ToString)
                    && !info.IsGenericMethod
                    && info.GetBaseDefinition().DeclaringType == typeof(object));
        }

        /// <summary>
        /// Invokes the same member on the target, or consumes disposal when configured not to forward it.
        /// The target's exception propagates unchanged.
        /// </summary>
        [MethodImpl(HotPath.InlineOpt)]
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            if (fixedTarget != null && invocation is StuntInvocationBase fastDirect && fastDirect.Method.DirectTargetFast)
                return fastDirect.InvokeDirect(fixedTarget);

            byte disposeKind;
            if (invocation is StuntInvocationBase fast)
            {
                disposeKind = fast.Metadata.DisposeKind;
            }
            else if (invocation is MethodInvocation concrete)
            {
                disposeKind = concrete.Metadata.DisposeKind;
                if (disposeKind == MethodMetadata.DisposeNone && fixedTarget != null)
                    return invocation.Invoke(fixedTarget);
            }
            else
            {
                disposeKind = MethodMetadata.ComputeDisposeKind(invocation.MethodBase, invocation.Arguments.Count, invocation.ContractType);
            }

            if (disposeKind != MethodMetadata.DisposeNone)
                return ExecuteDispose(invocation, next, disposeKind == MethodMetadata.DisposeAsync);

            var target = fixedTarget ?? (selector != null ? selector(invocation) : ResolveTarget());
            return target == null ? next(invocation) : invocation.Invoke(target);
        }

        /// <summary>
        /// Specialized continuation when this <see cref="TargetBehavior"/> is the final behavior in a pipeline.
        /// </summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        internal IMethodReturn ExecuteAsLast(IMethodInvocation invocation)
        {
            if (invocation == null)
                throw new ArgumentNullException(nameof(invocation));

            try
            {
                if (fixedTarget != null && invocation is StuntInvocationBase fast && fast.methodOrExtra is StuntMethod fastMethod && fastMethod.DirectTargetFast)
                    return fastMethod.Invoke(fixedTarget, fast);

                return BehaviorPipeline.ExecuteSingleUnchecked(this, invocation);
            }
            catch (Exception ex)
            {
                return invocation.CreateExceptionReturn(ex);
            }
        }

        IMethodReturn ExecuteDispose(IMethodInvocation invocation, NextHandler next, bool isAsync)
        {
            if (!forwardDispose)
                return ConsumeDispose(invocation, isAsync);

            if (selector != null)
            {
                var routed = selector(invocation);
                return routed == null ? next(invocation) : invocation.Invoke(routed);
            }

            if (gate == null)
                return invocation.Invoke(instance!);

            object? target;
            lock (gate)
            {
                if (state == StateCreating)
                    throw new InvalidOperationException(ThisAssembly.Strings.TargetFactoryReentrant);

                if (state == StateCreated)
                {
                    target = instance;
                }
                else
                {
                    Volatile.Write(ref state, StateDisposed);
                    return ConsumeDispose(invocation, isAsync);
                }
            }

            return target == null ? next(invocation) : invocation.Invoke(target);
        }

        object? ResolveTarget()
        {
            var current = Volatile.Read(ref state);
            if (current == StateCreated)
                return instance;

            lock (gate!)
            {
                if (state == StateCreated)
                    return instance;
                if (state == StateDisposed)
                    throw new ObjectDisposedException(nameof(TargetBehavior));
                if (state == StateCreating)
                    throw new InvalidOperationException(ThisAssembly.Strings.TargetFactoryReentrant);

                state = StateCreating;
                try
                {
                    instance = factory!();
                    Volatile.Write(ref state, StateCreated);
                    return instance;
                }
                catch
                {
                    Volatile.Write(ref state, StateUncreated);
                    throw;
                }
            }
        }

        static IMethodReturn ConsumeDispose(IMethodInvocation invocation, bool isAsync)
            => isAsync
                ? invocation.CreateValueReturn(default(ValueTask), invocation.Arguments)
                : invocation.CreateReturn();
    }
}
