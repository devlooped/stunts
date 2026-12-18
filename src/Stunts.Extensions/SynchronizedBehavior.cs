using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Stunts
{
    /// <summary>
    /// Serializes overlapping calls on a stunt, so that no two of them run the rest of the pipeline at once.
    /// </summary>
    /// <remarks>
    /// Add this behavior first. The pipeline runs the first behavior outermost, so the lock covers
    /// every behavior added after it.
    /// <para>
    /// A <see cref="Task"/> or <see cref="ValueTask"/> member waits for the lock without blocking a thread:
    /// it returns an awaitable at once, runs when the lock is free, and keeps the lock until the awaitable
    /// it got from the rest of the pipeline settles. The wait ends early when the member's
    /// <see cref="CancellationToken"/> argument is canceled, and the call is then canceled without running.
    /// A call that has to wait resumes on a thread-pool thread.
    /// </para>
    /// <para>
    /// A synchronous member blocks its thread until the lock is free. So does an awaitable member whose
    /// arguments are only valid until it returns (see <see cref="ProceedExtensions.CanDefer"/>: writable
    /// <c>ref</c> and <c>out</c>, <c>ref struct</c> or pointer parameters, a by-reference return), which
    /// keeps the lock until its awaitable settles.
    /// </para>
    /// <para>
    /// A member that returns an <see cref="System.Collections.Generic.IAsyncEnumerable{T}"/> takes the lock
    /// while it creates the stream, then once for each step of each enumeration (each <c>MoveNextAsync</c>
    /// and <c>DisposeAsync</c>), and holds nothing while the consumer handles an item. The consumer can call
    /// the stunt again from the body of its <c>await foreach</c>.
    /// </para>
    /// <para>
    /// Ownership is logical: the lock belongs to the asynchronous flow of the call that holds it, before
    /// and after its awaits, not to a thread. A call from that flow while the lock is held, such as a
    /// callback from the target or the constructor, is re-entrant: it fails with an
    /// <see cref="InvalidOperationException"/> instead of deadlocking (a faulted awaitable for an awaitable
    /// member). Once the call has released the lock, its flow is a caller like any other: a continuation
    /// or a task it started waits for the lock as usual. Another flow on the same thread is not
    /// re-entrant either: two calls started one after the other on one thread queue.
    /// </para>
    /// <para>
    /// The parameterless constructor gives the behavior a private lock, so one behavior locks one stunt.
    /// Passing an object shares one lock across every behavior constructed with that instance.
    /// The object is an identity key and is never locked.
    /// </para>
    /// <para>
    /// <c>StuntBuilder</c> clones <see cref="ICloneable"/> registrations per stunt. A private lock is
    /// fresh on each clone. An explicit shared lock stays shared.
    /// </para>
    /// </remarks>
    public sealed class SynchronizedBehavior : IStuntBehavior, ICloneable
    {
        static readonly ConditionalWeakTable<object, Gate> sharedGates = new();

        readonly Gate gate;
        readonly bool shared;

        /// <summary>
        /// Initializes the behavior with a private lock.
        /// </summary>
        public SynchronizedBehavior()
            : this(new Gate(), shared: false)
        {
        }

        /// <summary>
        /// Initializes the behavior with a lock shared by every behavior constructed with <paramref name="syncRoot"/>.
        /// </summary>
        /// <param name="syncRoot">Object whose identity selects the lock.</param>
        /// <exception cref="ArgumentNullException"><paramref name="syncRoot"/> is <see langword="null"/>.</exception>
        public SynchronizedBehavior(object syncRoot)
            : this(GateFor(syncRoot), shared: true)
        {
        }

        static Gate GateFor(object syncRoot)
        {
            ArgumentNullException.ThrowIfNull(syncRoot);
            return sharedGates.GetValue(syncRoot, static _ => new Gate());
        }

        SynchronizedBehavior(Gate gate, bool shared)
        {
            this.gate = gate;
            this.shared = shared;
        }

        /// <summary>
        /// Returns a behavior with the same sharing. A private lock is new; a shared lock stays shared.
        /// </summary>
        public SynchronizedBehavior Clone()
            => new(shared ? gate : new Gate(), shared);

        object ICloneable.Clone() => Clone();

        /// <summary>Synchronizes every invocation the pipeline dispatches.</summary>
        public bool AppliesTo(IMethodInvocation invocation) => true;

        /// <summary>
        /// Runs <paramref name="next"/> while holding the lock. An awaitable member waits for the lock
        /// asynchronously and releases it when its awaitable settles; an async stream takes it for each step.
        /// </summary>
        /// <remarks>
        /// A re-entrant call fails with an <see cref="InvalidOperationException"/>: the stunt throws it for
        /// a synchronous member, and returns it as a faulted awaitable for an awaitable member.
        /// </remarks>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            var awaitable = AsyncRegistry.GetAwaitableType(invocation.MethodBase);
            if (gate.IsHeldByCurrentFlow)
            {
                var error = new InvalidOperationException(ThisAssembly.Strings.ReentrantCall);
                return awaitable == null
                    ? invocation.CreateExceptionReturn(error)
                    : invocation.CreateValueReturn(AsyncRegistry.FromException(awaitable, error), invocation.Arguments);
            }

            if (awaitable != null && invocation.CanDefer())
                return invocation.ProceedAround(next, attempt => RunAsync(gate, CancellationOf(invocation), attempt));

            return RunBlocking(invocation, next, awaitable);
        }

        // Runs in an async method, so the lease it sets in the flow is undone for the caller when the
        // method returns or first suspends, and flows only into the attempt.
        static async ValueTask<ProceedOutcome> RunAsync(Gate gate, CancellationToken[] cancellation, ProceedAttempt attempt)
        {
            try
            {
                if (cancellation.Length > 1)
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                    await gate.WaitAsync(linked.Token).ConfigureAwait(false);
                }
                else
                {
                    await gate.WaitAsync(cancellation.Length == 1 ? cancellation[0] : default).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException canceled)
            {
                return ProceedOutcome.FromCanceled(canceled);
            }

            var lease = gate.Enter();
            try
            {
                return await attempt().ConfigureAwait(false);
            }
            finally
            {
                lease.Release();
            }
        }

        IMethodReturn RunBlocking(IMethodInvocation invocation, NextHandler next, Type? awaitable)
        {
            gate.Wait();
            var outer = gate.CurrentLease;
            var lease = gate.Enter();
            try
            {
                if (AsyncRegistry.GetStreamElementType(invocation.MethodBase) != null)
                    return invocation.ProceedStream(next, () => new StreamSteps(gate));

                if (awaitable == null)
                    return next(invocation);

                // An awaitable whose arguments cannot outlive the call keeps the lock until it settles.
                return invocation.Proceed(next, (outcome, _) =>
                {
                    lease.Release();
                    return new ValueTask<ProceedOutcome>(outcome);
                });
            }
            catch
            {
                lease.Release();
                throw;
            }
            finally
            {
                // Nothing of this call stays in the caller's flow.
                gate.CurrentLease = outer;
                if (awaitable == null)
                    lease.Release();
            }
        }

        // The tokens of the call that can be canceled, any of which ends the wait for the lock.
        static CancellationToken[] CancellationOf(IMethodInvocation invocation)
        {
            var arguments = invocation.Arguments;
            CancellationToken[]? tokens = null;
            for (var i = 0; i < arguments.Count; i++)
            {
                var type = arguments[i].Parameter.ParameterType;
                if ((type == typeof(CancellationToken) || type == typeof(CancellationToken?)) &&
                    arguments.GetValue(i) is CancellationToken { CanBeCanceled: true } token)
                {
                    tokens = tokens == null ? [token] : [.. tokens, token];
                }
            }

            return tokens ?? [];
        }

        /// <summary>Takes the lock for each step of one enumeration of a returned async stream.</summary>
        sealed class StreamSteps(Gate gate) : AsyncStreamInterceptor
        {
            CancellationToken cancellation;

            public override ValueTask OnStartAsync(IMethodInvocation invocation, CancellationToken cancellationToken)
            {
                cancellation = cancellationToken;
                return default;
            }

            public override async ValueTask<bool> OnMoveNextAsync(IMethodInvocation invocation, Func<ValueTask<bool>> moveNext)
            {
                await WaitAsync(cancellation).ConfigureAwait(false);
                var lease = gate.Enter();
                try
                {
                    return await moveNext().ConfigureAwait(false);
                }
                finally
                {
                    lease.Release();
                }
            }

            public override async ValueTask OnDisposeAsync(IMethodInvocation invocation, Func<ValueTask> dispose)
            {
                // Disposal releases the source, so a canceled enumeration still waits for it.
                await WaitAsync(CancellationToken.None).ConfigureAwait(false);
                var lease = gate.Enter();
                try
                {
                    await dispose().ConfigureAwait(false);
                }
                finally
                {
                    lease.Release();
                }
            }

            // The lease is set by the hook itself: what an async method sets in the flow does not reach its caller.
            Task WaitAsync(CancellationToken cancellationToken)
                => gate.IsHeldByCurrentFlow
                    ? throw new InvalidOperationException(ThisAssembly.Strings.ReentrantCall)
                    : gate.WaitAsync(cancellationToken);
        }

        /// <summary>
        /// A semaphore whose holder is the asynchronous flow of a call, marked by a lease in an
        /// <see cref="AsyncLocal{T}"/> of the gate. A lease is active until the call releases the gate, so
        /// a flow that outlives the call (a continuation, a task it started) holds an inactive lease and
        /// waits like any other caller.
        /// </summary>
        sealed class Gate
        {
            readonly SemaphoreSlim semaphore = new(1, 1);
            readonly AsyncLocal<Lease?> current = new();

            public bool IsHeldByCurrentFlow => current.Value?.IsActive == true;

            public Lease? CurrentLease
            {
                get => current.Value;
                set => current.Value = value;
            }

            public void Wait() => semaphore.Wait();

            public Task WaitAsync(CancellationToken cancellationToken) => semaphore.WaitAsync(cancellationToken);

            /// <summary>Marks the current flow as the holder of the gate, which it has just acquired.</summary>
            public Lease Enter()
            {
                var lease = new Lease(this);
                current.Value = lease;
                return lease;
            }

            public sealed class Lease(Gate gate)
            {
                int active = 1;

                public bool IsActive => Volatile.Read(ref active) != 0;

                /// <summary>Deactivates the lease and releases the gate, once.</summary>
                public void Release()
                {
                    if (Interlocked.Exchange(ref active, 0) != 0)
                        gate.semaphore.Release();
                }
            }
        }
    }
}
