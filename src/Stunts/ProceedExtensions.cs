using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Stunts
{
    /// <summary>
    /// The settled result of one attempt performed by <see cref="ProceedExtensions.Proceed"/>.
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
                var firstArguments = ArgumentsOf(result);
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
                var used = ArgumentsOf(result);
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

            static ProceedOutcome ToOutcome(UnwrappedOutcome unwrapped, TimeSpan elapsed, IArgumentCollection arguments)
            {
                if (unwrapped.IsCanceled)
                    return ProceedOutcome.Canceled(unwrapped.Error ?? new TaskCanceledException(), unwrapped.CancellationToken, elapsed, arguments);
                if (unwrapped.Error != null)
                    return ProceedOutcome.Failure(unwrapped.Error, elapsed, arguments);
                return ProceedOutcome.Success(unwrapped.Value, elapsed, arguments);
            }

            IMethodReturn InvokeNext(bool restoreInputs)
            {
                if (restoreInputs && initialArguments.Count > 0)
                {
                    for (var i = 0; i < initialArguments.Count; i++)
                        invocation.Arguments.SetValue(i, initialArguments.GetValue(i));
                }

                try
                {
                    return next(invocation);
                }
                catch (Exception exception)
                {
                    return invocation.CreateExceptionReturn(exception);
                }
            }

            IArgumentCollection ArgumentsOf(IMethodReturn result)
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
