using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Stunts
{
    /// <summary>
    /// The settled result of one attempt performed by <see cref="ProceedExtensions.Proceed"/> or
    /// <see cref="ProceedExtensions.ProceedAround"/>.
    /// </summary>
    public readonly struct ProceedOutcome
    {
        /// <summary>
        /// Creates a successful attempt. For <see cref="Task{TResult}"/> and <see cref="ValueTask{TResult}"/>,
        /// <paramref name="value"/> is the result, not the awaitable.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ProceedOutcome FromValue(object? value, TimeSpan elapsed = default)
            => new(value, null, false, default, elapsed, null);

        /// <summary>
        /// Creates a failed attempt. Returning it from the callback faults the invocation (including when
        /// <paramref name="exception"/> is an <see cref="OperationCanceledException"/>).
        /// </summary>
        public static ProceedOutcome FromException(Exception exception, TimeSpan elapsed = default)
        {
            if (exception == null)
                throw new ArgumentNullException(nameof(exception));

            return new ProceedOutcome(null, exception, false, default, elapsed, null);
        }

        /// <summary>
        /// Creates a canceled attempt. Returning it from the callback cancels an awaitable invocation
        /// (or throws an <see cref="OperationCanceledException"/> for a synchronous invocation).
        /// </summary>
        public static ProceedOutcome FromCanceled()
            => FromCanceled(default(CancellationToken), default);

        /// <summary>
        /// Creates a canceled attempt associated with <paramref name="cancellationToken"/>.
        /// </summary>
        public static ProceedOutcome FromCanceled(CancellationToken cancellationToken)
            => FromCanceled(cancellationToken, default);

        /// <summary>
        /// Creates a canceled attempt associated with <paramref name="cancellationToken"/> and <paramref name="elapsed"/>.
        /// </summary>
        public static ProceedOutcome FromCanceled(CancellationToken cancellationToken, TimeSpan elapsed)
            => new(null, CreateCanceledException(cancellationToken), true, cancellationToken, elapsed, null);

        /// <summary>
        /// Creates a canceled attempt preserving <paramref name="exception"/> and its <see cref="OperationCanceledException.CancellationToken"/>.
        /// </summary>
        public static ProceedOutcome FromCanceled(OperationCanceledException exception)
            => FromCanceled(exception, default);

        /// <summary>
        /// Creates a canceled attempt preserving <paramref name="exception"/> and its <see cref="OperationCanceledException.CancellationToken"/>.
        /// </summary>
        public static ProceedOutcome FromCanceled(OperationCanceledException exception, TimeSpan elapsed)
        {
            if (exception == null)
                throw new ArgumentNullException(nameof(exception));

            return new ProceedOutcome(null, exception, true, exception.CancellationToken, elapsed, null);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ProceedOutcome Success(object? value, TimeSpan elapsed, IArgumentCollection? arguments)
            => new(value, null, false, default, elapsed, arguments);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ProceedOutcome Failure(Exception exception, TimeSpan elapsed, IArgumentCollection? arguments)
            => new(null, exception, false, default, elapsed, arguments);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static ProceedOutcome Canceled(Exception exception, CancellationToken cancellationToken, TimeSpan elapsed, IArgumentCollection? arguments)
            => new(null, exception, true, cancellationToken, elapsed, arguments);

        static OperationCanceledException CreateCanceledException(CancellationToken cancellationToken)
            => cancellationToken.IsCancellationRequested
                ? new TaskCanceledException(Task.FromCanceled(cancellationToken))
                : new TaskCanceledException();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        ProceedOutcome(object? value, Exception? exception, bool isCanceled, CancellationToken cancellationToken, TimeSpan elapsed, IArgumentCollection? arguments)
        {
            Value = value;
            Exception = exception;
            IsCanceled = isCanceled;
            CancellationToken = cancellationToken;
            Elapsed = elapsed;
            Arguments = arguments;
        }

        /// <summary>The attempt's return value when <see cref="Exception"/> is <see langword="null"/> and <see cref="IsCanceled"/> is <see langword="false"/>.</summary>
        public object? Value { get; }

        /// <summary>The attempt's failure or cancellation exception, or <see langword="null"/> when it succeeded.</summary>
        public Exception? Exception { get; }

        /// <summary>Whether the attempt settled in the canceled state rather than faulting.</summary>
        public bool IsCanceled { get; }

        /// <summary>The cancellation token associated with a canceled attempt, or <see cref="CancellationToken.None"/>.</summary>
        public CancellationToken CancellationToken { get; }

        /// <summary>How long the attempt ran, including the time spent awaiting its task.</summary>
        public TimeSpan Elapsed { get; }

        internal IArgumentCollection? Arguments { get; }
    }

    /// <summary>Invokes the rest of the pipeline once and returns that attempt.</summary>
    public delegate ValueTask<ProceedOutcome> ProceedAgain();

    /// <summary>
    /// Receives one settled attempt and returns the attempt the caller should observe.
    /// </summary>
    public delegate ValueTask<ProceedOutcome> ProceedHandler(ProceedOutcome outcome, ProceedAgain again);

    /// <summary>
    /// Runs the rest of the pipeline once for <see cref="ProceedExtensions.ProceedAround"/> and settles into
    /// the outcome of that attempt. It never throws: an attempt that cannot run settles as a failed outcome.
    /// </summary>
    /// <param name="cancellationToken">
    /// When not <see langword="null"/>, replaces the value of the member's <see cref="CancellationToken"/>
    /// parameter for this attempt. Nothing changes when the member has none, and the attempt fails with
    /// an <see cref="InvalidOperationException"/> when it has several.
    /// </param>
    public delegate ValueTask<ProceedOutcome> ProceedAttempt(CancellationToken? cancellationToken = null);

    /// <summary>
    /// Awaits task-returning members before the behavior inspects the result.
    /// </summary>
    public static class ProceedExtensions
    {
        static readonly bool isDirectTicks = Stopwatch.Frequency == TimeSpan.TicksPerSecond;
        static readonly double tickScale = (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency;

        /// <summary>
        /// Calls <paramref name="next"/> and passes the settled attempt to <paramref name="callback"/>.
        /// Synchronous members run the callback before this method returns. Task and value-task members
        /// return a new awaitable of the same type immediately; the callback runs when that attempt finishes.
        /// </summary>
        /// <remarks>
        /// The <paramref name="callback"/> receives an again delegate that calls <paramref name="next"/> once more
        /// and waits for that attempt. A synchronous member's callback must itself finish synchronously.
        /// Returning an exception fails the call. A synchronous failure is thrown by the stunt.
        /// A faulted task stays faulted, with the original exception, instead of throwing before a task is returned.
        /// </remarks>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn Proceed(this IMethodInvocation invocation, NextHandler next, ProceedHandler callback)
        {
            if (invocation == null)
                throw new ArgumentNullException(nameof(invocation));
            if (next == null)
                throw new ArgumentNullException(nameof(next));
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            if (invocation is StuntInvocationBase fastInv &&
                (fastInv.flags & StuntInvocationBase.FlagHasOutputs) == 0 &&
                fastInv.methodOrExtra is StuntMethod fastMethod &&
                fastMethod.AsyncAdapter is { } cachedAdapter)
            {
                fastInv.flags |= StuntInvocationBase.FlagTrackInitialArgs;
                var startedFast = Stopwatch.GetTimestamp();

                IMethodReturn fastResult;
                bool canOverwrite;
                if (fastMethod.DirectTargetFast && next.Target is TargetBehavior { FixedTarget: { } fixedTarget })
                {
                    canOverwrite = true;
                    fastResult = InvokeDirectSafe(fastMethod, fixedTarget, fastInv);
                }
                else
                {
                    canOverwrite = ReferenceEquals(next, BehaviorPipeline.TerminalNext);
                    fastResult = InvokeNext(fastInv, next);
                }

                if (fastInv.methodOrExtra is StuntMethod && ReferenceEquals(fastResult, fastInv))
                {
                    var handled = cachedAdapter.TryProceedSyncFast(fastInv, startedFast, next, callback, canOverwrite);
                    if (handled != null)
                        return handled;
                }

                return ProceedAfterInvoke(fastInv, next, callback, fastInv.Metadata, cachedAdapter, fastInv, null, fastResult, startedFast);
            }

            return ProceedSlow(invocation, next, callback);
        }

        [MethodImpl(HotPath.InlineOpt)]
        static IMethodReturn InvokeDirectSafe(StuntMethod method, object target, StuntInvocationBase invocation)
        {
            try
            {
                return method.Invoke(target, invocation);
            }
            catch (Exception exception)
            {
                return invocation.CreateExceptionReturn(exception);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static IMethodReturn ProceedSlow(IMethodInvocation invocation, NextHandler next, ProceedHandler callback)
        {
            var meta = GetMetadata(invocation);
            var fastInv = invocation as StuntInvocationBase;
            IArgumentCollection? eagerInitialArgs = null;
            if (fastInv != null)
                fastInv.EnableInitialArgTracking();
            else if (invocation.Arguments.Count > 0)
                eagerInitialArgs = CloneArguments(invocation.Arguments);

            var started = Stopwatch.GetTimestamp();
            var result = InvokeNext(invocation, next);
            var adapter = meta.GetAsyncAdapter();
            if (fastInv != null && adapter != null)
            {
                var method = fastInv.Method;
                if (method.AsyncAdapter == null)
                    method.AsyncAdapter = adapter;
            }

            return ProceedAfterInvoke(invocation, next, callback, meta, adapter, fastInv, eagerInitialArgs, result, started);
        }

        static IMethodReturn ProceedAfterInvoke(
            IMethodInvocation invocation,
            NextHandler next,
            ProceedHandler callback,
            MethodMetadata meta,
            AsyncRegistry.Adapter? adapter,
            StuntInvocationBase? fastInv,
            IArgumentCollection? eagerInitialArgs,
            IMethodReturn result,
            long started)
        {
            var hasOutputs = meta.OutputIndices.Length > 0 && result.Outputs.Count > 0;
            IArgumentCollection? firstArguments;
            if (hasOutputs)
                firstArguments = MergeOutputs(invocation, result);
            else if (fastInv != null)
                firstArguments = fastInv.TryGetInitialArguments() != null ? fastInv.SnapshotArguments() : null;
            else
                firstArguments = invocation.Arguments;

            var syncException = result is CompactReturn ? null : result.Exception;

            if (meta.AwaitableType == null)
            {
                var args = firstArguments ?? fastInv!.Arguments;
                var outcome = syncException != null
                    ? ProceedOutcome.Failure(syncException, Elapsed(started), args)
                    : ProceedOutcome.Success(result.ReturnValue, Elapsed(started), args);
                return FinishSyncDecide(invocation, next, callback, meta, null, eagerInitialArgs,
                    outcome, args, syncException, catchCallbackAsOutcome: false);
            }

            // Awaitable method: handle synchronous failure before requiring an adapter when possible,
            // except recovery/replacement still resolves it through meta.GetAsyncAdapter().
            if (syncException != null)
            {
                var args = firstArguments ?? fastInv!.Arguments;
                var outcome = ProceedOutcome.Failure(syncException, Elapsed(started), args);
                return FinishSyncDecide(invocation, next, callback, meta, null, eagerInitialArgs,
                    outcome, args, syncException, catchCallbackAsOutcome: false);
            }

            adapter ??= meta.GetAsyncAdapter()!;
            UnwrappedOutcome failure = default;
            var status = adapter.TryUnwrapCompleted(result, out var value, ref failure);
            if (status == UnwrapStatus.Succeeded)
            {
                if (!hasOutputs && fastInv != null && firstArguments == null)
                {
                    var canOverwrite = ReferenceEquals(result, fastInv) &&
                        (ReferenceEquals(next, BehaviorPipeline.TerminalNext) || next.Target is TargetBehavior { FixedTarget: not null });
                    return FinishSyncAwaitableFast(fastInv, next, callback, adapter,
                        ProceedOutcome.Success(value, Elapsed(started), null), canOverwrite);
                }

                var args = firstArguments ?? fastInv!.Arguments;
                var outcome = ProceedOutcome.Success(value, Elapsed(started), args);
                return FinishSyncDecide(invocation, next, callback, meta, adapter, eagerInitialArgs,
                    outcome, args, firstSyncException: null, catchCallbackAsOutcome: true);
            }

            if (status == UnwrapStatus.FailedOrCanceled)
            {
                if (!hasOutputs && fastInv != null && firstArguments == null)
                {
                    var canOverwrite = ReferenceEquals(result, fastInv) &&
                        (ReferenceEquals(next, BehaviorPipeline.TerminalNext) || next.Target is TargetBehavior { FixedTarget: not null });
                    return FinishSyncAwaitableFast(fastInv, next, callback, adapter,
                        ToOutcome(failure, Elapsed(started), null), canOverwrite);
                }

                var args = firstArguments ?? fastInv!.Arguments;
                var outcome = ToOutcome(failure, Elapsed(started), args);
                return FinishSyncDecide(invocation, next, callback, meta, adapter, eagerInitialArgs,
                    outcome, args, firstSyncException: null, catchCallbackAsOutcome: true);
            }

            if (status == UnwrapStatus.NullAwaitable)
            {
                var args = firstArguments ?? fastInv!.Arguments;
                var error = new InvalidOperationException(ThisAssembly.Strings.NullAwaitable(invocation.MethodBase.Name));
                var outcome = ProceedOutcome.Failure(error, Elapsed(started), args);
                return FinishSyncDecide(invocation, next, callback, meta, adapter, eagerInitialArgs,
                    outcome, args, error, catchCallbackAsOutcome: false);
            }

            var pendingArgs = firstArguments ?? fastInv!.Arguments;
            var call = new ProceedCall();
            call.Initialize(invocation, next, callback, meta, adapter, eagerInitialArgs, pendingArgs);
            var pending = call.FinishAsync(result, started, pendingArgs);
            var used = pending.Status == TaskStatus.RanToCompletion
                ? pending.Result.Arguments ?? call.LastArguments!
                : call.LastArguments!;
            return invocation.CreateValueReturn(adapter.Start(pending), used);
        }

        [MethodImpl(HotPath.InlineOpt)]
        internal static IMethodReturn? RunSyncCallbackFast(
            StuntInvocationBase fastInv,
            NextHandler next,
            ProceedHandler callback,
            AsyncRegistry.Adapter adapter,
            in ProceedOutcome outcome,
            bool canOverwrite,
            out ProceedOutcome decided,
            out bool overwrite)
        {
            var call = ProceedCall.AcquireFast(fastInv, next);
            try
            {
                var pending = callback(outcome, call.AgainDelegate);
                if (!pending.IsCompleted)
                {
                    call.DetachThreadCall();
                    call.LastArguments ??= fastInv.Arguments;
                    decided = default;
                    overwrite = false;
                    return fastInv.CreateValueReturn(adapter.Start(DecisionSafe(pending, call)), call.LastArguments);
                }

                decided = pending.GetAwaiter().GetResult();
            }
            catch (Exception exception)
            {
                decided = ProceedOutcome.FromException(exception);
            }

            if (!call.AgainCalled)
            {
                call.ReleaseFast();
                overwrite = canOverwrite;
            }
            else
            {
                call.DetachThreadCall();
                overwrite = false;
            }

            return null;
        }

        [MethodImpl(HotPath.AggressiveOpt)]
        static IMethodReturn FinishSyncAwaitableFast(
            StuntInvocationBase fastInv,
            NextHandler next,
            ProceedHandler callback,
            AsyncRegistry.Adapter adapter,
            ProceedOutcome outcome,
            bool canOverwrite)
        {
            if (RunSyncCallbackFast(fastInv, next, callback, adapter, in outcome, canOverwrite, out var decided, out var overwrite) is { } asyncReturn)
                return asyncReturn;

            return overwrite
                ? adapter.OverwriteFastReturn(fastInv, in decided)
                : adapter.CreateFastReturn(fastInv, in decided);
        }

        static IMethodReturn FinishSyncDecide(
            IMethodInvocation invocation,
            NextHandler next,
            ProceedHandler callback,
            MethodMetadata meta,
            AsyncRegistry.Adapter? adapter,
            IArgumentCollection? eagerInitialArgs,
            ProceedOutcome outcome,
            IArgumentCollection firstArguments,
            Exception? firstSyncException,
            bool catchCallbackAsOutcome)
        {
            var call = ProceedCall.Acquire(invocation, next, callback, meta, adapter, eagerInitialArgs, firstArguments);
            var keepCall = false;
            try
            {
                ValueTask<ProceedOutcome> pending;
                ProceedOutcome decided;
                if (catchCallbackAsOutcome)
                {
                    try
                    {
                        pending = callback(outcome, call.AgainDelegate);
                    }
                    catch (Exception exception)
                    {
                        return adapter!.CreateReturn(invocation, ProceedOutcome.FromException(exception), call.LastArguments!);
                    }

                    if (!pending.IsCompleted)
                    {
                        keepCall = true;
                        return invocation.CreateValueReturn(adapter!.Start(DecisionSafe(pending, call)), call.LastArguments!);
                    }

                    try
                    {
                        decided = pending.GetAwaiter().GetResult();
                    }
                    catch (Exception exception)
                    {
                        decided = ProceedOutcome.FromException(exception);
                    }
                }
                else
                {
                    pending = callback(outcome, call.AgainDelegate);
                    if (!pending.IsCompleted)
                    {
                        if (meta.AwaitableType == null)
                        {
                            Abandon(pending);
                            throw new InvalidOperationException(ThisAssembly.Strings.ProceedCallbackMustNotAwait(invocation.MethodBase.Name));
                        }

                        keepCall = true;
                        adapter ??= meta.GetAsyncAdapter()!;
                        return invocation.CreateValueReturn(adapter.Start(Decision(pending)), call.LastArguments!);
                    }

                    decided = pending.GetAwaiter().GetResult();
                }

                var used = decided.Arguments ?? call.LastArguments!;
                if (meta.AwaitableType == null)
                {
                    return decided.IsCanceled || decided.Exception != null
                        ? invocation.CreateExceptionReturn(decided.Exception ?? new TaskCanceledException())
                        : invocation.CreateValueReturn(decided.Value, used);
                }

                if (firstSyncException != null &&
                    !call.AgainCalled &&
                    !decided.IsCanceled &&
                    ReferenceEquals(decided.Exception, firstSyncException))
                {
                    return invocation.CreateExceptionReturn(firstSyncException);
                }

                adapter ??= meta.GetAsyncAdapter()!;
                return adapter.CreateReturn(invocation, decided, used);
            }
            finally
            {
                if (!keepCall && !call.AgainCalled)
                    call.Release();
            }
        }

        static async Task<ProceedOutcome> DecisionSafe(ValueTask<ProceedOutcome> pending, ProceedCall call)
        {
            try
            {
                var decided = await pending.ConfigureAwait(false);
                if (decided.Arguments != null)
                    call.LastArguments = decided.Arguments;
                return decided;
            }
            catch (Exception exception)
            {
                return ProceedOutcome.FromException(exception);
            }
        }

        /// <summary>
        /// Hands <paramref name="around"/> an attempt delegate that runs the rest of the pipeline, so the
        /// behavior can work (and await) before, between and after attempts. The outcome <paramref name="around"/>
        /// returns is what the caller observes.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <paramref name="around"/> may call the attempt zero, one or several times, one at a time: an attempt
        /// started while another one runs fails. Each attempt after the first restores the arguments the call
        /// had when <see cref="ProceedAround"/> started, and settles into an outcome of its own. The attempt
        /// closes when <paramref name="around"/> completes, and later calls fail. The attempt never throws.
        /// </para>
        /// <para>
        /// A synchronous member cannot wait: its <paramref name="around"/> must complete synchronously, or the
        /// call fails with an <see cref="InvalidOperationException"/> and the attempt closes. A task or value-task
        /// member returns a new awaitable of the same type at once, which completes with the outcome
        /// <paramref name="around"/> returns. An exception <paramref name="around"/> throws faults it (an
        /// <see cref="OperationCanceledException"/> cancels it, as in an async method).
        /// </para>
        /// <para>
        /// Once the member returned to its caller, an attempt can only run when <see cref="CanDefer"/> is
        /// <see langword="true"/>: otherwise it fails at once, before it touches any argument. An attempt
        /// started before the member returned keeps the outputs it produced, and the caller gets the
        /// <c>ref</c> and <c>out</c> values of the attempt <paramref name="around"/> returns.
        /// </para>
        /// </remarks>
        public static IMethodReturn ProceedAround(this IMethodInvocation invocation, NextHandler next, Func<ProceedAttempt, ValueTask<ProceedOutcome>> around)
        {
            if (invocation == null)
                throw new ArgumentNullException(nameof(invocation));
            if (next == null)
                throw new ArgumentNullException(nameof(next));
            if (around == null)
                throw new ArgumentNullException(nameof(around));

            return new AroundCall(invocation, next, around).Execute();
        }

        /// <summary>
        /// Whether the arguments of <paramref name="invocation"/> stay valid after the member returns to its
        /// caller, so an attempt of <see cref="ProceedAround"/> can run then.
        /// </summary>
        /// <returns>
        /// <see langword="false"/> when the member has a writable <c>ref</c> or <c>out</c> parameter, whose value
        /// reaches the caller when the member returns, a <c>ref struct</c>, pointer or function pointer parameter,
        /// whose holder is invalidated then, or a by-reference return. It depends on the signature alone.
        /// </returns>
        public static bool CanDefer(this IMethodInvocation invocation)
        {
            if (invocation == null)
                throw new ArgumentNullException(nameof(invocation));

            return GetMetadata(invocation).DeferBlocker == null;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static MethodMetadata GetMetadata(IMethodInvocation invocation)
            => invocation is StuntInvocationBase fast ? fast.Metadata
             : invocation is MethodInvocation mi ? mi.Metadata
             : MethodMetadata.Get(invocation.MethodBase);

        sealed class ProceedCall
        {
            [ThreadStatic]
            static ProceedCall? threadCall;

            [ThreadStatic]
            static ProceedCall? cached;

            IMethodInvocation invocation = null!;
            NextHandler next = null!;
            ProceedHandler? callback;
            MethodMetadata? meta;
            AsyncRegistry.Adapter? adapter;
            IArgumentCollection? initialArguments;
            public IArgumentCollection? LastArguments;
            public bool AgainCalled;
            public readonly ProceedAgain AgainDelegate;

            public ProceedCall() => AgainDelegate = Again;

            [MethodImpl(HotPath.InlineOpt)]
            public static ProceedCall AcquireFast(IMethodInvocation invocation, NextHandler next)
            {
                var call = threadCall;
                if (call != null && call.invocation == null)
                {
                    call.invocation = invocation;
                    call.next = next;
                    return call;
                }

                return AcquireFastSlow(invocation, next);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            static ProceedCall AcquireFastSlow(IMethodInvocation invocation, NextHandler next)
            {
                var call = new ProceedCall
                {
                    invocation = invocation,
                    next = next,
                };
                threadCall ??= call;
                return call;
            }

            [MethodImpl(HotPath.InlineOpt)]
            public void ReleaseFast()
            {
                invocation = null!;
                next = null!;
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            public void DetachThreadCall()
            {
                if (ReferenceEquals(threadCall, this))
                    threadCall = null;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public static ProceedCall Acquire(
                IMethodInvocation invocation,
                NextHandler next,
                ProceedHandler callback,
                MethodMetadata meta,
                AsyncRegistry.Adapter? adapter,
                IArgumentCollection? initialArguments,
                IArgumentCollection lastArguments)
            {
                var call = cached;
                if (call != null)
                    cached = null;
                else
                    call = new ProceedCall();

                call.Initialize(invocation, next, callback, meta, adapter, initialArguments, lastArguments);
                return call;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Initialize(
                IMethodInvocation invocation,
                NextHandler next,
                ProceedHandler callback,
                MethodMetadata meta,
                AsyncRegistry.Adapter? adapter,
                IArgumentCollection? initialArguments,
                IArgumentCollection lastArguments)
            {
                this.invocation = invocation;
                this.next = next;
                this.callback = callback;
                this.meta = meta;
                this.adapter = adapter;
                this.initialArguments = initialArguments;
                LastArguments = lastArguments;
                AgainCalled = false;
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Release()
            {
                invocation = null!;
                next = null!;
                callback = null;
                meta = null;
                adapter = null;
                initialArguments = null;
                LastArguments = null;
                cached = this;
            }

            public async Task<ProceedOutcome> FinishAsync(IMethodReturn result, long started, IArgumentCollection attemptArguments)
            {
                ProceedOutcome outcome;
                try
                {
                    var unwrapped = await adapter!.Unwrap(result.ReturnValue!).ConfigureAwait(false);
                    outcome = ToOutcome(unwrapped, Elapsed(started), attemptArguments);
                }
                catch (Exception exception)
                {
                    outcome = ProceedOutcome.Failure(exception, Elapsed(started), attemptArguments);
                }

                try
                {
                    var decided = await callback!(outcome, AgainDelegate).ConfigureAwait(false);
                    if (decided.Arguments != null)
                        LastArguments = decided.Arguments;
                    return decided;
                }
                catch (Exception exception)
                {
                    return ProceedOutcome.FromException(exception);
                }
            }

            ValueTask<ProceedOutcome> Again()
            {
                AgainCalled = true;
                var restoreSource = initialArguments ?? (invocation as StuntInvocationBase)?.TryGetInitialArguments();
                if (restoreSource != null)
                    Restore(invocation, restoreSource);

                var m = meta ??= GetMetadata(invocation);
                var started = Stopwatch.GetTimestamp();
                var result = InvokeNext(invocation, next);
                var used = m.OutputIndices.Length > 0 && result.Outputs.Count > 0
                    ? MergeOutputs(invocation, result)
                    : CloneArguments(invocation.Arguments);
                LastArguments = used;

                var syncEx = result is CompactReturn ? null : result.Exception;
                if (syncEx != null)
                    return new ValueTask<ProceedOutcome>(ProceedOutcome.Failure(syncEx, Elapsed(started), used));
                if (m.AwaitableType == null)
                    return new ValueTask<ProceedOutcome>(ProceedOutcome.Success(result.ReturnValue, Elapsed(started), used));

                adapter ??= m.GetAsyncAdapter()!;
                UnwrappedOutcome failure = default;
                var status = adapter.TryUnwrapCompleted(result, out var value, ref failure);
                if (status == UnwrapStatus.Succeeded)
                    return new ValueTask<ProceedOutcome>(ProceedOutcome.Success(value, Elapsed(started), used));
                if (status == UnwrapStatus.FailedOrCanceled)
                    return new ValueTask<ProceedOutcome>(ToOutcome(failure, Elapsed(started), used));
                if (status == UnwrapStatus.NullAwaitable)
                {
                    return new ValueTask<ProceedOutcome>(ProceedOutcome.Failure(
                        new InvalidOperationException(ThisAssembly.Strings.NullAwaitable(invocation.MethodBase.Name)),
                        Elapsed(started),
                        used));
                }

                return AgainAsync(result, started, adapter, used);
            }

            static async ValueTask<ProceedOutcome> AgainAsync(IMethodReturn result, long started, AsyncRegistry.Adapter adapter, IArgumentCollection used)
            {
                try
                {
                    var unwrapped = await adapter.Unwrap(result.ReturnValue!).ConfigureAwait(false);
                    return ToOutcome(unwrapped, Elapsed(started), used);
                }
                catch (Exception exception)
                {
                    return ProceedOutcome.Failure(exception, Elapsed(started), used);
                }
            }
        }

        sealed class AroundCall
        {
            readonly IMethodInvocation invocation;
            readonly NextHandler next;
            readonly Func<ProceedAttempt, ValueTask<ProceedOutcome>> around;
            readonly MethodMetadata metadata;
            readonly Type? awaitable;
            readonly IArgumentCollection initialArguments;
            // The thread that runs the synchronous part of around, while Execute has it on the stack.
            // An attempt on that thread runs before the member returns to its caller.
            int eagerThread;
            int closed;
            int running;
            int attempts;
            Exception? firstSyncException;
            IArgumentCollection? lastArguments;

            public AroundCall(IMethodInvocation invocation, NextHandler next, Func<ProceedAttempt, ValueTask<ProceedOutcome>> around)
            {
                this.invocation = invocation;
                this.next = next;
                this.around = around;
                metadata = GetMetadata(invocation);
                awaitable = metadata.AwaitableType;
                initialArguments = CloneArguments(invocation.Arguments);
            }

            public IMethodReturn Execute()
            {
                ProceedOutcome decided;
                eagerThread = Environment.CurrentManagedThreadId;
                try
                {
                    var pending = around(Attempt);
                    if (!pending.IsCompleted)
                    {
                        eagerThread = 0;
                        if (awaitable == null)
                        {
                            Close();
                            Abandon(pending);
                            return invocation.CreateExceptionReturn(new InvalidOperationException(
                                ThisAssembly.Strings.ProceedAroundMustNotAwait(invocation.MethodBase.Name)));
                        }

                        // The caller gets the outputs of the attempts that ran so far.
                        var outputs = lastArguments ?? invocation.Arguments;
                        return invocation.CreateValueReturn(metadata.GetAsyncAdapter()!.Start(CompleteAsync(pending)), outputs);
                    }

                    decided = pending.GetAwaiter().GetResult();
                }
                catch (Exception exception)
                {
                    decided = Thrown(exception);
                }
                finally
                {
                    eagerThread = 0;
                }

                Close();
                var used = decided.Arguments ?? lastArguments ?? invocation.Arguments;
                if (awaitable == null)
                {
                    return decided.IsCanceled || decided.Exception != null
                        ? invocation.CreateExceptionReturn(decided.Exception ?? new TaskCanceledException())
                        : invocation.CreateValueReturn(decided.Value, used);
                }

                // A member that throws instead of returning a faulted task keeps doing so when around
                // returns that failure of its only attempt.
                if (firstSyncException != null &&
                    Volatile.Read(ref attempts) == 1 &&
                    !decided.IsCanceled &&
                    ReferenceEquals(decided.Exception, firstSyncException))
                {
                    return invocation.CreateExceptionReturn(firstSyncException);
                }

                return metadata.GetAsyncAdapter()!.CreateReturn(invocation, decided, used);
            }

            async Task<ProceedOutcome> CompleteAsync(ValueTask<ProceedOutcome> pending)
            {
                try
                {
                    return await pending.ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    return Thrown(exception);
                }
                finally
                {
                    Close();
                }
            }

            static ProceedOutcome Thrown(Exception exception)
                => exception is OperationCanceledException canceled
                    ? ProceedOutcome.FromCanceled(canceled)
                    : ProceedOutcome.FromException(exception);

            void Close() => Volatile.Write(ref closed, 1);

            ValueTask<ProceedOutcome> Attempt(CancellationToken? cancellationToken)
            {
                var eager = eagerThread == Environment.CurrentManagedThreadId;
                if (Volatile.Read(ref closed) != 0)
                    return Rejected(ThisAssembly.Strings.ProceedAttemptClosed(invocation.MethodBase.Name));
                if (!eager && awaitable == null)
                    return Rejected(ThisAssembly.Strings.ProceedAroundMustNotAwait(invocation.MethodBase.Name));
                if (!eager && metadata.DeferBlocker != null)
                    return Rejected(ThisAssembly.Strings.ProceedAttemptCannotDefer(invocation.MethodBase.Name, metadata.DeferBlocker));
                if (cancellationToken != null && metadata.CancellationTokenIndex == -2)
                    return Rejected(ThisAssembly.Strings.AmbiguousCancellationToken(invocation.MethodBase.Name));
                if (Interlocked.CompareExchange(ref running, 1, 0) != 0)
                    return Rejected(ThisAssembly.Strings.ProceedAttemptOverlaps(invocation.MethodBase.Name));

                var started = Stopwatch.GetTimestamp();
                IArgumentCollection used = invocation.Arguments;
                try
                {
                    var number = Interlocked.Increment(ref attempts);
                    if (number > 1)
                        Restore(invocation, initialArguments);
                    if (cancellationToken is { } token && metadata.CancellationTokenIndex >= 0)
                        invocation.Arguments.SetValue(metadata.CancellationTokenIndex, token);

                    var result = InvokeNext(invocation, next);
                    used = result.Outputs.Count > 0 ? MergeOutputs(invocation, result) : CloneArguments(invocation.Arguments);
                    lastArguments = used;

                    if (result.Exception != null)
                    {
                        if (number == 1)
                            firstSyncException = result.Exception;
                        return Settle(ProceedOutcome.Failure(result.Exception, Elapsed(started), used));
                    }

                    if (awaitable == null)
                        return Settle(ProceedOutcome.Success(result.ReturnValue, Elapsed(started), used));

                    var adapter = metadata.GetAsyncAdapter()!;
                    UnwrappedOutcome failure = default;
                    var status = adapter.TryUnwrapCompleted(result, out var value, ref failure);
                    if (status == UnwrapStatus.Succeeded)
                        return Settle(ProceedOutcome.Success(value, Elapsed(started), used));
                    if (status == UnwrapStatus.FailedOrCanceled)
                        return Settle(ToOutcome(failure, Elapsed(started), used));
                    if (status == UnwrapStatus.NullAwaitable)
                    {
                        return Settle(ProceedOutcome.Failure(
                            new InvalidOperationException(ThisAssembly.Strings.NullAwaitable(invocation.MethodBase.Name)),
                            Elapsed(started),
                            used));
                    }

                    return SettleAsync(result.ReturnValue!, adapter, started, used);
                }
                catch (Exception exception)
                {
                    return Settle(ProceedOutcome.Failure(exception, Elapsed(started), used));
                }
            }

            ValueTask<ProceedOutcome> Settle(ProceedOutcome outcome)
            {
                Volatile.Write(ref running, 0);
                return new ValueTask<ProceedOutcome>(outcome);
            }

            async ValueTask<ProceedOutcome> SettleAsync(object returned, AsyncRegistry.Adapter adapter, long started, IArgumentCollection used)
            {
                try
                {
                    var unwrapped = await adapter.Unwrap(returned).ConfigureAwait(false);
                    return ToOutcome(unwrapped, Elapsed(started), used);
                }
                catch (Exception exception)
                {
                    return ProceedOutcome.Failure(exception, Elapsed(started), used);
                }
                finally
                {
                    Volatile.Write(ref running, 0);
                }
            }

            static ValueTask<ProceedOutcome> Rejected(string message)
                => new(ProceedOutcome.FromException(new InvalidOperationException(message)));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static IMethodReturn InvokeNext(IMethodInvocation invocation, NextHandler next)
        {
            try
            {
                return next(invocation);
            }
            catch (Exception exception)
            {
                return invocation.CreateExceptionReturn(exception);
            }
        }

        static void Restore(IMethodInvocation invocation, IArgumentCollection initialArguments)
        {
            for (var i = 0; i < initialArguments.Count; i++)
                invocation.Arguments.SetValue(i, initialArguments.GetValue(i));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static ProceedOutcome ToOutcome(UnwrappedOutcome unwrapped, TimeSpan elapsed, IArgumentCollection? arguments)
        {
            if (unwrapped.IsCanceled)
                return ProceedOutcome.Canceled(unwrapped.Error ?? new TaskCanceledException(), unwrapped.CancellationToken, elapsed, arguments);
            if (unwrapped.Error != null)
                return ProceedOutcome.Failure(unwrapped.Error, elapsed, arguments);
            return ProceedOutcome.Success(unwrapped.Value, elapsed, arguments);
        }

        static IArgumentCollection MergeOutputs(IMethodInvocation invocation, IMethodReturn result)
        {
            var merged = CloneArguments(invocation.Arguments);
            foreach (Argument output in result.Outputs)
                merged.SetValue(output.Parameter.Position, output.RawValue);
            return merged;
        }

        static IArgumentCollection CloneArguments(IArgumentCollection source)
        {
            if (source.Count == 0)
                return ArgumentCollection.Empty;
            if (source is StuntInvocationBase fast)
                return fast.SnapshotArguments();
            if (source is ArgumentCollection concrete)
                return concrete.Clone();
            return new ArgumentCollection(source.ToArray());
        }

        static Task<ProceedOutcome> Decision(ValueTask<ProceedOutcome> pending)
            => pending.AsTask();

        static void Abandon(ValueTask<ProceedOutcome> pending)
            => _ = pending.AsTask().ContinueWith(
                task => _ = task.Exception,
                default,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);

        [MethodImpl(HotPath.InlineOpt)]
        internal static TimeSpan Elapsed(long started)
        {
            var delta = Stopwatch.GetTimestamp() - started;
            return isDirectTicks
                ? new TimeSpan(delta)
                : TimeSpan.FromTicks((long)(delta * tickScale));
        }
    }
}
