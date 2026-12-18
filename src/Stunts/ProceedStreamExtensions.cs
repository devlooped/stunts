#if NET8_0_OR_GREATER
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace Stunts
{
    /// <summary>The terminal state of one stream enumeration.</summary>
    public readonly struct StreamOutcome
    {
        internal StreamOutcome(long count, TimeSpan elapsed, Exception? exception, bool completed)
            => (Count, Elapsed, Exception, IsCompleted) = (count, elapsed, exception, completed);

        /// <summary>Gets the number of items yielded to the consumer.</summary>
        public long Count { get; }

        /// <summary>Gets the duration since the enumerator was acquired.</summary>
        public TimeSpan Elapsed { get; }

        /// <summary>Gets the failure, if any, including an exception that signifies cancellation.</summary>
        public Exception? Exception { get; }

        /// <summary>Gets whether the enumeration ended with an <see cref="OperationCanceledException"/>.</summary>
        public bool IsCanceled => Exception is OperationCanceledException;

        /// <summary>Gets the token associated with cancellation, if any.</summary>
        public CancellationToken CancellationToken => Exception is OperationCanceledException canceled ? canceled.CancellationToken : default;

        /// <summary>Gets whether the source was exhausted. This is false after early disposal or a failure while iterating.</summary>
        public bool IsCompleted { get; }

        /// <summary>Replaces the failure, or clears it when <paramref name="exception"/> is null.</summary>
        public StreamOutcome WithException(Exception? exception) => new(Count, Elapsed, exception, IsCompleted);
    }

    /// <summary>Intercepts each enumeration of a returned async stream.</summary>
    /// <remarks>An instance can serve concurrent enumerations. The supplied invocation describes the call that created the stream.</remarks>
    public abstract class AsyncStreamInterceptor
    {
        /// <summary>Runs before the source is first advanced.</summary>
        public virtual ValueTask OnStartAsync(IMethodInvocation invocation, CancellationToken cancellationToken) => default;

        /// <summary>Wraps a call to the source enumerator's move operation.</summary>
        /// <remarks>Invoke <paramref name="moveNext"/> once within the hook and await or return its result.</remarks>
        public virtual ValueTask<bool> OnMoveNextAsync(IMethodInvocation invocation, Func<ValueTask<bool>> moveNext) => moveNext();

        /// <summary>Wraps a call to the source enumerator's disposal operation.</summary>
        /// <remarks>Invoke <paramref name="dispose"/> once within the hook and await or return its result.</remarks>
        public virtual ValueTask OnDisposeAsync(IMethodInvocation invocation, Func<ValueTask> dispose) => dispose();

        /// <summary>Projects the next item before yielding it to the consumer.</summary>
        public virtual ValueTask<T> OnItemAsync<T>(IMethodInvocation invocation, T item, CancellationToken cancellationToken) => new(item);

        /// <summary>Runs once after completion or disposal and selects the terminal exception.</summary>
        public virtual ValueTask<StreamOutcome> OnCompletedAsync(IMethodInvocation invocation, StreamOutcome outcome) => new(outcome);
    }

    /// <summary>Continuation helpers for async streams.</summary>
    public static class ProceedStreamExtensions
    {
        /// <summary>
        /// Calls <paramref name="next"/> once and decorates each enumeration of the returned async stream.
        /// Calls that fail synchronously or return no stream pass through unchanged.
        /// </summary>
        public static IMethodReturn ProceedStream(this IMethodInvocation invocation, NextHandler next, AsyncStreamInterceptor interceptor)
        {
            ArgumentNullException.ThrowIfNull(interceptor);
            return ProceedStream(invocation, next, () => interceptor);
        }

        /// <summary>
        /// Calls <paramref name="next"/> once and uses <paramref name="createInterceptor"/> to create
        /// an interceptor each time the returned stream is enumerated.
        /// </summary>
        public static IMethodReturn ProceedStream(this IMethodInvocation invocation, NextHandler next,
            Func<AsyncStreamInterceptor> createInterceptor)
        {
            ArgumentNullException.ThrowIfNull(invocation);
            ArgumentNullException.ThrowIfNull(next);
            ArgumentNullException.ThrowIfNull(createInterceptor);

            IMethodReturn result;
            try
            {
                result = next(invocation);
            }
            catch (Exception exception)
            {
                return invocation.CreateExceptionReturn(exception);
            }

            if (result.Exception != null || result.ReturnValue == null ||
                AsyncRegistry.GetStreamElementType(invocation.MethodBase) is not Type element)
                return result;

            var decorated = AsyncRegistry.DecorateStream(element, result.ReturnValue, invocation, createInterceptor);
            return result is MethodReturn methodReturn
                ? methodReturn with { ReturnValue = decorated }
                : new StreamReturn(result, decorated);
        }

        sealed class StreamReturn(IMethodReturn inner, object value) : IMethodReturn
        {
            public IArgumentCollection Outputs => inner.Outputs;
            public object ReturnValue => value;
            public Exception? Exception => inner.Exception;
            public IDictionary<string, object> Context => inner.Context;
        }

        internal sealed class Stream<T>(
            IAsyncEnumerable<T> source,
            IMethodInvocation invocation,
            Func<AsyncStreamInterceptor> createInterceptor) : IAsyncEnumerable<T>
        {
            public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            {
                var started = Stopwatch.GetTimestamp();
                return new Enumeration(source, invocation, createInterceptor(), cancellationToken, started);
            }

            sealed class Enumeration : IAsyncEnumerator<T>
            {
                readonly IAsyncEnumerator<T> iterator;
                bool started;
                bool disposed;

                public Enumeration(IAsyncEnumerable<T> source, IMethodInvocation invocation, AsyncStreamInterceptor interceptor,
                    CancellationToken token, long timestamp)
                {
                    iterator = Iterate(source, invocation, interceptor, token, timestamp).GetAsyncEnumerator();
                }

                public T Current => iterator.Current;

                public ValueTask<bool> MoveNextAsync()
                {
                    started = true;
                    return iterator.MoveNextAsync();
                }

                public async ValueTask DisposeAsync()
                {
                    if (disposed)
                        return;
                    disposed = true;
                    // An untouched async iterator skips its finally on disposal. Enter it once to
                    // notify the interceptor without acquiring or advancing the source enumerator.
                    if (!started)
                        await iterator.MoveNextAsync().ConfigureAwait(false);
                    await iterator.DisposeAsync().ConfigureAwait(false);
                }

                async IAsyncEnumerable<T> Iterate(IAsyncEnumerable<T> source, IMethodInvocation invocation,
                    AsyncStreamInterceptor interceptor, [EnumeratorCancellation] CancellationToken token, long timestamp)
                {
                    SourceSteps? steps = null;
                    long count = 0;
                    Exception? failure = null;
                    var completed = false;
                    try
                    {
                        try
                        {
                            await interceptor.OnStartAsync(invocation, token).ConfigureAwait(false);
                            if (!disposed)
                                steps = new SourceSteps(source.GetAsyncEnumerator(token));
                        }
                        catch (Exception exception)
                        {
                            failure = exception;
                        }

                        while (steps != null)
                        {
                            T item;
                            try
                            {
                                steps.Begin(Step.MoveNext);
                                var moved = await interceptor.OnMoveNextAsync(invocation, steps.MoveNext).ConfigureAwait(false);
                                steps.VerifyCalled(nameof(AsyncStreamInterceptor.OnMoveNextAsync));
                                if (!moved)
                                {
                                    completed = true;
                                    break;
                                }
                                item = await interceptor.OnItemAsync(invocation, steps.Current, token).ConfigureAwait(false);
                            }
                            catch (Exception exception)
                            {
                                failure = exception;
                                break;
                            }
                            finally
                            {
                                steps.Begin(Step.None);
                            }

                            count++;
                            yield return item;
                        }
                    }
                    finally
                    {
                        if (steps != null)
                        {
                            try
                            {
                                steps.Begin(Step.Dispose);
                                await interceptor.OnDisposeAsync(invocation, steps.Dispose).ConfigureAwait(false);
                                steps.VerifyCalled(nameof(AsyncStreamInterceptor.OnDisposeAsync));
                            }
                            catch (Exception exception)
                            {
                                failure ??= exception;
                            }
                            finally
                            {
                                steps.Begin(Step.None);
                            }
                        }

                        var outcome = new StreamOutcome(count, Stopwatch.GetElapsedTime(timestamp), failure, completed);
                        outcome = await interceptor.OnCompletedAsync(invocation, outcome).ConfigureAwait(false);
                        if (outcome.Exception is Exception error)
                            ExceptionDispatchInfo.Throw(error);
                    }
                }
            }

            enum Step { None, MoveNext, Dispose }

            sealed class SourceSteps
            {
                readonly IAsyncEnumerator<T> enumerator;
                int pending;

                public SourceSteps(IAsyncEnumerator<T> enumerator)
                {
                    this.enumerator = enumerator;
                    MoveNext = MoveNextCore;
                    Dispose = DisposeCore;
                }

                public T Current => enumerator.Current;
                public Func<ValueTask<bool>> MoveNext { get; }
                public Func<ValueTask> Dispose { get; }

                public void Begin(Step step) => Volatile.Write(ref pending, (int)step);

                public void VerifyCalled(string hook)
                {
                    if (Volatile.Read(ref pending) != (int)Step.None)
                        throw new InvalidOperationException($"{hook} must call its source continuation.");
                }

                void Take(Step step)
                {
                    if (Interlocked.CompareExchange(ref pending, (int)Step.None, (int)step) != (int)step)
                        throw new InvalidOperationException("A stream continuation can only run once within its hook.");
                }

                ValueTask<bool> MoveNextCore()
                {
                    Take(Step.MoveNext);
                    return enumerator.MoveNextAsync();
                }

                ValueTask DisposeCore()
                {
                    Take(Step.Dispose);
                    return enumerator.DisposeAsync();
                }
            }
        }
    }
}
#endif
