using System;
using System.Diagnostics;
using System.Linq;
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

        internal static ProceedOutcome Success(object? value, TimeSpan elapsed, IArgumentCollection arguments)
            => new(value, null, false, default, elapsed, arguments);

        internal static ProceedOutcome Failure(Exception exception, TimeSpan elapsed, IArgumentCollection arguments)
            => new(null, exception, false, default, elapsed, arguments);

        internal static ProceedOutcome Canceled(Exception exception, CancellationToken cancellationToken, TimeSpan elapsed, IArgumentCollection arguments)
            => new(null, exception, true, cancellationToken, elapsed, arguments);

        static OperationCanceledException CreateCanceledException(CancellationToken cancellationToken)
            => cancellationToken.IsCancellationRequested
                ? new TaskCanceledException(Task.FromCanceled(cancellationToken))
                : new TaskCanceledException();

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
        public static IMethodReturn Proceed(this IMethodInvocation invocation, NextHandler next, ProceedHandler callback)
        {
            if (invocation == null)
                throw new ArgumentNullException(nameof(invocation));
            if (next == null)
                throw new ArgumentNullException(nameof(next));
            if (callback == null)
                throw new ArgumentNullException(nameof(callback));

            return new ProceedCall(invocation, next, callback).Execute();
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

            return MethodMetadata.Get(invocation.MethodBase).DeferBlocker == null;
        }

        sealed class ProceedCall
        {
            readonly IMethodInvocation invocation;
            readonly NextHandler next;
            readonly ProceedHandler callback;
            readonly IArgumentCollection initialArguments;
            IArgumentCollection lastArguments;
            bool againCalled;

            public ProceedCall(IMethodInvocation invocation, NextHandler next, ProceedHandler callback)
            {
                this.invocation = invocation;
                this.next = next;
                this.callback = callback;
                initialArguments = CloneArguments(invocation.Arguments);
                lastArguments = initialArguments;
            }

            public IMethodReturn Execute()
            {
                var started = Stopwatch.GetTimestamp();
                var result = InvokeNext(restoreInputs: false);
                var firstArguments = ArgumentsOf(invocation, result);
                lastArguments = firstArguments;
                var awaitable = AsyncRegistry.GetAwaitableType(invocation.MethodBase);

                if (result.Exception != null || (awaitable != null && result.ReturnValue is null))
                {
                    var error = result.Exception ?? new InvalidOperationException(ThisAssembly.Strings.NullAwaitable(invocation.MethodBase.Name));
                    return Decide(ProceedOutcome.Failure(error, Elapsed(started), firstArguments), awaitable, error);
                }

                if (awaitable == null)
                    return Decide(ProceedOutcome.Success(result.ReturnValue, Elapsed(started), firstArguments), null, null);

                var pending = FinishAsync(result, started, awaitable, firstArguments);
                var used = pending.Status == TaskStatus.RanToCompletion
                    ? pending.Result.Arguments ?? lastArguments
                    : lastArguments;
                return invocation.CreateValueReturn(
                    AsyncRegistry.Start(awaitable, pending),
                    used);
            }

            IMethodReturn Decide(ProceedOutcome outcome, Type? awaitable, Exception? firstSyncException)
            {
                var pending = callback(outcome, Again);
                if (!pending.IsCompleted)
                {
                    if (awaitable == null)
                    {
                        Abandon(pending);
                        throw new InvalidOperationException(ThisAssembly.Strings.ProceedCallbackMustNotAwait(invocation.MethodBase.Name));
                    }

                    return invocation.CreateValueReturn(AsyncRegistry.Start(awaitable, Decision(pending)), lastArguments);
                }

                var decided = pending.GetAwaiter().GetResult();
                var used = decided.Arguments ?? lastArguments;
                if (awaitable == null)
                {
                    return decided.IsCanceled || decided.Exception != null
                        ? invocation.CreateExceptionReturn(decided.Exception ?? new TaskCanceledException())
                        : invocation.CreateValueReturn(decided.Value, used);
                }

                if (firstSyncException != null &&
                    !againCalled &&
                    !decided.IsCanceled &&
                    ReferenceEquals(decided.Exception, firstSyncException))
                {
                    return invocation.CreateExceptionReturn(firstSyncException);
                }

                return invocation.CreateValueReturn(AsyncRegistry.FromOutcome(awaitable, decided), used);
            }

            async Task<ProceedOutcome> FinishAsync(IMethodReturn result, long started, Type awaitable, IArgumentCollection attemptArguments)
            {
                ProceedOutcome outcome;
                try
                {
                    var unwrapped = await AsyncRegistry.Unwrap(awaitable, result.ReturnValue!).ConfigureAwait(false);
                    outcome = ToOutcome(unwrapped, Elapsed(started), attemptArguments);
                }
                catch (Exception exception)
                {
                    outcome = ProceedOutcome.Failure(exception, Elapsed(started), attemptArguments);
                }

                try
                {
                    var decided = await callback(outcome, Again).ConfigureAwait(false);
                    if (decided.Arguments != null)
                        lastArguments = decided.Arguments;
                    return decided;
                }
                catch (Exception exception)
                {
                    return ProceedOutcome.FromException(exception);
                }
            }

            ValueTask<ProceedOutcome> Again()
            {
                againCalled = true;
                var started = Stopwatch.GetTimestamp();
                var result = InvokeNext(restoreInputs: true);
                var used = ArgumentsOf(invocation, result);
                lastArguments = used;
                var awaitable = AsyncRegistry.GetAwaitableType(invocation.MethodBase);
                if (result.Exception != null)
                    return new ValueTask<ProceedOutcome>(ProceedOutcome.Failure(result.Exception, Elapsed(started), used));
                if (awaitable == null)
                    return new ValueTask<ProceedOutcome>(ProceedOutcome.Success(result.ReturnValue, Elapsed(started), used));
                if (result.ReturnValue is null)
                    return new ValueTask<ProceedOutcome>(ProceedOutcome.Failure(
                        new InvalidOperationException(ThisAssembly.Strings.NullAwaitable(invocation.MethodBase.Name)),
                        Elapsed(started),
                        used));

                return AgainAsync(result, started, awaitable, used);
            }

            async ValueTask<ProceedOutcome> AgainAsync(IMethodReturn result, long started, Type awaitable, IArgumentCollection used)
            {
                try
                {
                    var unwrapped = await AsyncRegistry.Unwrap(awaitable, result.ReturnValue!).ConfigureAwait(false);
                    return ToOutcome(unwrapped, Elapsed(started), used);
                }
                catch (Exception exception)
                {
                    return ProceedOutcome.Failure(exception, Elapsed(started), used);
                }
            }

            IMethodReturn InvokeNext(bool restoreInputs)
            {
                if (restoreInputs)
                    Restore(invocation, initialArguments);

                return ProceedExtensions.InvokeNext(invocation, next);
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
                metadata = MethodMetadata.Get(invocation.MethodBase);
                awaitable = AsyncRegistry.GetAwaitableType(invocation.MethodBase);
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
                        return invocation.CreateValueReturn(AsyncRegistry.Start(awaitable, CompleteAsync(pending)), outputs);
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

                return invocation.CreateValueReturn(AsyncRegistry.FromOutcome(awaitable, decided), used);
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
                    used = ArgumentsOf(invocation, result);
                    lastArguments = used;

                    if (result.Exception != null)
                    {
                        if (number == 1)
                            firstSyncException = result.Exception;
                        return Settle(ProceedOutcome.Failure(result.Exception, Elapsed(started), used));
                    }

                    if (awaitable == null)
                        return Settle(ProceedOutcome.Success(result.ReturnValue, Elapsed(started), used));

                    if (result.ReturnValue is null)
                    {
                        return Settle(ProceedOutcome.Failure(
                            new InvalidOperationException(ThisAssembly.Strings.NullAwaitable(invocation.MethodBase.Name)),
                            Elapsed(started),
                            used));
                    }

                    return SettleAsync(result.ReturnValue, awaitable, started, used);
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

            async ValueTask<ProceedOutcome> SettleAsync(object returned, Type awaitable, long started, IArgumentCollection used)
            {
                try
                {
                    var unwrapped = await AsyncRegistry.Unwrap(awaitable, returned).ConfigureAwait(false);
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

        static ProceedOutcome ToOutcome(UnwrappedOutcome unwrapped, TimeSpan elapsed, IArgumentCollection arguments)
        {
            if (unwrapped.IsCanceled)
                return ProceedOutcome.Canceled(unwrapped.Error ?? new TaskCanceledException(), unwrapped.CancellationToken, elapsed, arguments);
            if (unwrapped.Error != null)
                return ProceedOutcome.Failure(unwrapped.Error, elapsed, arguments);
            return ProceedOutcome.Success(unwrapped.Value, elapsed, arguments);
        }

        // The arguments of an attempt, with the outputs it returned, copied so that a later attempt
        // does not change them.
        static IArgumentCollection ArgumentsOf(IMethodInvocation invocation, IMethodReturn result)
        {
            if (invocation.Arguments.Count == 0 && result.Outputs.Count == 0)
                return invocation.Arguments;

            var merged = CloneArguments(invocation.Arguments);
            foreach (Argument output in result.Outputs)
                merged.SetValue(output.Parameter.Position, output.RawValue);
            return merged;
        }

        static IArgumentCollection CloneArguments(IArgumentCollection source)
        {
            if (source.Count == 0)
                return ArgumentCollection.Empty;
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

        static TimeSpan Elapsed(long started)
            => TimeSpan.FromTicks((long)((Stopwatch.GetTimestamp() - started) * (double)TimeSpan.TicksPerSecond / Stopwatch.Frequency));
    }
}
