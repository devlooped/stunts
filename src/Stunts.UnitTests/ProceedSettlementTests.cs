using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Stunts.UnitTests
{
    public class ProceedSettlementTests
    {
        public static IEnumerable<object?[]> InvalidAwaitableReturns()
        {
            foreach (var method in new[]
            {
                nameof(ISample.GetTaskAsync),
                nameof(ISample.GetValueTaskAsync),
                nameof(ISample.RunTaskAsync),
                nameof(ISample.RunValueTaskAsync),
            })
            {
                yield return [method, 42, typeof(InvalidCastException)];
                yield return [method, null, typeof(InvalidOperationException)];
            }

            yield return [nameof(ISample.GetTaskAsync), Task.CompletedTask, typeof(InvalidCastException)];
            yield return [nameof(ISample.GetTaskAsync), Task.FromResult("wrong"), typeof(InvalidCastException)];
            yield return [nameof(ISample.GetTaskAsync), new ValueTask<int>(42), typeof(InvalidCastException)];

            yield return [nameof(ISample.GetValueTaskAsync), Task.FromResult(42), typeof(InvalidCastException)];
            yield return [nameof(ISample.GetValueTaskAsync), default(ValueTask), typeof(InvalidCastException)];
            yield return [nameof(ISample.GetValueTaskAsync), new ValueTask<string>("wrong"), typeof(InvalidCastException)];

            yield return [nameof(ISample.RunTaskAsync), default(ValueTask), typeof(InvalidCastException)];
            yield return [nameof(ISample.RunTaskAsync), new ValueTask<int>(42), typeof(InvalidCastException)];

            yield return [nameof(ISample.RunValueTaskAsync), Task.CompletedTask, typeof(InvalidCastException)];
            yield return [nameof(ISample.RunValueTaskAsync), new ValueTask<int>(42), typeof(InvalidCastException)];
        }

        public static IEnumerable<object?[]> InvalidCacheableAwaitableReturns()
        {
            foreach (var method in new[]
            {
                nameof(ISample.GetTaskAsync),
                nameof(ISample.GetValueTaskAsync),
            })
            {
                yield return [method, 42, typeof(InvalidCastException)];
                yield return [method, null, typeof(InvalidOperationException)];
            }

            yield return [nameof(ISample.GetTaskAsync), Task.FromResult("wrong"), typeof(InvalidCastException)];
            yield return [nameof(ISample.GetValueTaskAsync), Task.FromResult(42), typeof(InvalidCastException)];
        }

        [Theory]
        [MemberData(nameof(InvalidAwaitableReturns))]
        public async Task InvalidReturnOnAwaitableMemberInvokesCallbackOnceWithFailure(
            string methodName, object? badReturn, Type expectedExceptionType)
        {
            var calls = 0;
            ProceedOutcome seen = default;
            var invocation = MethodInvocation.Create(new object(), Sample(methodName));

            var result = invocation.Proceed(
                call => call.CreateValueReturn(badReturn),
                (outcome, _) =>
                {
                    calls++;
                    seen = outcome;
                    return new ValueTask<ProceedOutcome>(outcome);
                });

            Assert.Equal(1, calls);
            Assert.False(seen.IsCanceled);
            Assert.IsType(expectedExceptionType, seen.Exception);

            if (badReturn is null)
            {
                Assert.Same(seen.Exception, result.Exception);
                Assert.Null(result.ReturnValue);
                Assert.Contains(methodName, result.Exception!.Message);
            }
            else
            {
                Assert.Null(result.Exception);
                var thrown = await AssertFaultedAwaitableAsync(methodName, result.ReturnValue, expectedExceptionType);
                Assert.Same(seen.Exception, thrown);
            }
        }

        [Theory]
        [InlineData(nameof(ISample.RunValueTaskAsync))]
        [InlineData(nameof(ISample.GetValueTaskAsync))]
        public async Task ThrowingValueTaskSourceSettlesIntoFailureOutcome(string methodName)
        {
            var boom = new InvalidOperationException("source failed");
            var calls = 0;
            ProceedOutcome seen = default;
            var invocation = MethodInvocation.Create(new object(), Sample(methodName));

            object badValueTask = methodName == nameof(ISample.RunValueTaskAsync)
                ? new ValueTask(new ThrowingValueTaskSource(boom), 0)
                : new ValueTask<int>(new ThrowingValueTaskSource<int>(boom), 0);

            var result = invocation.Proceed(
                call => call.CreateValueReturn(badValueTask),
                (outcome, _) =>
                {
                    calls++;
                    seen = outcome;
                    return new ValueTask<ProceedOutcome>(outcome);
                });

            Assert.Equal(1, calls);
            Assert.False(seen.IsCanceled);
            Assert.Same(boom, seen.Exception);
            Assert.Null(result.Exception);

            var thrown = await AssertFaultedAwaitableAsync(methodName, result.ReturnValue, typeof(InvalidOperationException));
            Assert.Same(boom, thrown);
        }

        [Theory]
        [MemberData(nameof(InvalidAwaitableReturns))]
        public async Task InvalidReturnReleasesSynchronizedBehavior(
            string methodName, object? badReturn, Type expectedExceptionType)
        {
            var attempt = 0;
            var pipeline = new BehaviorPipeline(
                new SynchronizedBehavior(),
                new AnonymousBehavior((call, _) =>
                {
                    if (Interlocked.Increment(ref attempt) == 1)
                        return call.CreateValueReturn(badReturn);

                    return call.CreateValueReturn(ValidReturn(methodName, 7));
                }));

            var target = new object();
            var first = pipeline.Invoke(MethodInvocation.Create(target, Sample(methodName)));
            if (badReturn is null)
            {
                Assert.IsType(expectedExceptionType, first.Exception);
                Assert.Null(first.ReturnValue);
            }
            else
            {
                Assert.Null(first.Exception);
                await AssertFaultedAwaitableAsync(methodName, first.ReturnValue, expectedExceptionType);
            }

            // Subsequent call on another thread must not deadlock.
            var followUp = Task.Factory.StartNew(async () =>
            {
                var second = pipeline.Invoke(MethodInvocation.Create(target, Sample(methodName)));
                Assert.Null(second.Exception);
                await AwaitValidResultAsync(methodName, second.ReturnValue, 7);
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();

            await followUp.WaitAsync(TimeSpan.FromSeconds(30));
        }

        [Theory]
        [MemberData(nameof(InvalidCacheableAwaitableReturns))]
        public async Task InvalidReturnSettlesCacheBehaviorForConcurrentAndSubsequentCallers(
            string methodName, object? badReturn, Type expectedExceptionType)
        {
            var leaderEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var releaseLeader = new ManualResetEventSlim();
            var attempt = 0;

            var pipeline = new BehaviorPipeline(
                new CacheBehavior(),
                new AnonymousBehavior((call, _) =>
                {
                    if (Interlocked.Increment(ref attempt) == 1)
                    {
                        leaderEntered.TrySetResult();
                        Assert.True(releaseLeader.Wait(TimeSpan.FromSeconds(30)));
                        return call.CreateValueReturn(badReturn);
                    }

                    return call.CreateValueReturn(ValidReturn(methodName, 99));
                }));

            var target = new object();
            var method = Sample(methodName);

            var leaderTask = Task.Factory.StartNew(
                () => pipeline.Invoke(MethodInvocation.Create(target, method)),
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);

            IMethodReturn joinerResult;
            try
            {
                await leaderEntered.Task.WaitAsync(TimeSpan.FromSeconds(30));

                // Second caller joins the in-flight entry while leader is still running.
                joinerResult = pipeline.Invoke(MethodInvocation.Create(target, method));
            }
            finally
            {
                releaseLeader.Set();
            }

            var leaderResult = await leaderTask.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Null(joinerResult.Exception);

            Exception leaderError;
            if (badReturn is null)
            {
                Assert.IsType(expectedExceptionType, leaderResult.Exception);
                Assert.Null(leaderResult.ReturnValue);
                leaderError = leaderResult.Exception!;
            }
            else
            {
                Assert.Null(leaderResult.Exception);
                leaderError = await AssertFaultedAwaitableAsync(methodName, leaderResult.ReturnValue, expectedExceptionType)
                    .WaitAsync(TimeSpan.FromSeconds(30));
            }

            var joinerError = await AssertFaultedAwaitableAsync(methodName, joinerResult.ReturnValue, expectedExceptionType)
                .WaitAsync(TimeSpan.FromSeconds(30));
            Assert.Same(leaderError, joinerError);

            // Subsequent caller must not hang and must succeed with the fresh call.
            var subsequent = pipeline.Invoke(MethodInvocation.Create(target, method));
            Assert.Null(subsequent.Exception);
            await AwaitValidResultAsync(methodName, subsequent.ReturnValue, 99).WaitAsync(TimeSpan.FromSeconds(30));
        }

        [Theory]
        [MemberData(nameof(InvalidAwaitableReturns))]
        public async Task InvalidReturnStopsObservabilityActivityWithErrorTags(
            string methodName, object? badReturn, Type expectedExceptionType)
        {
            var sourceName = "Stunts.ProceedSettlementTests." + Guid.NewGuid().ToString("N");
            using var source = new ActivitySource(sourceName);
            using var meter = new Meter(sourceName);
            var stopped = new ConcurrentQueue<Activity>();
            using var listener = new ActivityListener
            {
                ShouldListenTo = s => s.Name == sourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => stopped.Enqueue(activity),
            };
            ActivitySource.AddActivityListener(listener);

            var logger = new CapturingLogger();
            var duration = meter.CreateHistogram<double>("stunts.invocation.duration", unit: "s");
            var pipeline = new BehaviorPipeline(
                new ObservabilityBehavior(logger, duration, source),
                new AnonymousBehavior((call, _) => call.CreateValueReturn(badReturn)));

            var previous = Activity.Current;
            var result = pipeline.Invoke(MethodInvocation.Create(new object(), Sample(methodName)));
            Assert.Same(previous, Activity.Current);
            if (badReturn is null)
            {
                Assert.IsType(expectedExceptionType, result.Exception);
                Assert.Null(result.ReturnValue);
            }
            else
            {
                Assert.Null(result.Exception);
                await AssertFaultedAwaitableAsync(methodName, result.ReturnValue, expectedExceptionType);
            }

            var activity = Assert.Single(stopped);
            Assert.Equal(methodName, activity.OperationName);
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Equal(expectedExceptionType.FullName, activity.GetTagItem("error.type"));
            Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Error && entry.Exception?.GetType() == expectedExceptionType);
        }

        [Fact]
        public async Task AgainOnAwaitableMemberSettlesInvalidReturnsAndRecovers()
        {
            var attempt = 0;
            var observed = new List<ProceedOutcome>();
            var invocation = MethodInvocation.Create(new object(), Sample(nameof(ISample.GetTaskAsync)));

            var result = invocation.Proceed(
                call => (++attempt) switch
                {
                    1 => call.CreateValueReturn(42),
                    2 => call.CreateValueReturn(default(Task<int>)),
                    3 => call.CreateValueReturn(Task.FromResult("wrong")),
                    _ => call.CreateValueReturn(Task.FromResult(123)),
                },
                async (outcome, again) =>
                {
                    observed.Add(outcome);
                    while (outcome.Exception != null)
                    {
                        outcome = await again();
                        observed.Add(outcome);
                    }

                    return outcome;
                });

            Assert.Null(result.Exception);
            Assert.Equal(123, await Assert.IsType<Task<int>>(result.ReturnValue));
            Assert.Equal(4, observed.Count);
            Assert.IsType<InvalidCastException>(observed[0].Exception);
            Assert.IsType<InvalidOperationException>(observed[1].Exception);
            Assert.IsType<InvalidCastException>(observed[2].Exception);
            Assert.Null(observed[3].Exception);
            Assert.Equal(123, observed[3].Value);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task AgainOnAwaitableMemberReturnsSelectedAttemptOutputsWhenSettledSynchronously(bool selectSecondAttempt)
        {
            var attempt = 0;
            var method = Sample(nameof(ISample.ComputeAsync));
            var invocation = MethodInvocation.Create(new object(), method, 1, string.Empty);

            var result = invocation.Proceed(
                call =>
                {
                    attempt++;
                    return attempt == 1
                        ? call.CreateValueReturn(Task.FromResult(100), 10, "first")
                        : call.CreateValueReturn(Task.FromResult(200), 20, "second");
                },
                async (first, again) =>
                {
                    var second = await again();
                    return selectSecondAttempt ? second : first;
                });

            Assert.Null(result.Exception);
            Assert.Equal(selectSecondAttempt ? 200 : 100, await Assert.IsType<Task<int>>(result.ReturnValue));
            Assert.Equal(selectSecondAttempt ? 20 : 10, result.Outputs.GetValue("count"));
            Assert.Equal(selectSecondAttempt ? "second" : "first", result.Outputs.GetValue("label"));
        }

        [Fact]
        public async Task AgainAfterSynchronousFailureReturnsSelectedAttemptOutputsWhenSettledSynchronously()
        {
            var attempt = 0;
            var method = Sample(nameof(ISample.ComputeAsync));
            var invocation = MethodInvocation.Create(new object(), method, 1, string.Empty);

            var result = invocation.Proceed(
                call =>
                {
                    attempt++;
                    if (attempt == 1)
                        throw new InvalidOperationException("first failed");

                    return call.CreateValueReturn(Task.FromResult(200), 20, "second");
                },
                async (first, again) =>
                {
                    Assert.IsType<InvalidOperationException>(first.Exception);
                    return await again();
                });

            Assert.Null(result.Exception);
            Assert.Equal(200, await Assert.IsType<Task<int>>(result.ReturnValue));
            Assert.Equal(20, result.Outputs.GetValue("count"));
            Assert.Equal("second", result.Outputs.GetValue("label"));
        }

        [Fact]
        public async Task PendingRetryAfterSynchronousFailureReturnsLatestAttemptOutputs()
        {
            var gate = new TaskCompletionSource<int>();
            var attempt = 0;
            var method = Sample(nameof(ISample.ComputeAsync));
            var invocation = MethodInvocation.Create(new object(), method, 1, string.Empty);

            var result = invocation.Proceed(
                call =>
                {
                    attempt++;
                    if (attempt == 1)
                        throw new InvalidOperationException("first failed");

                    return call.CreateValueReturn(gate.Task, 20, "second");
                },
                async (first, again) => await again());

            Assert.Null(result.Exception);
            Assert.Equal(20, result.Outputs.GetValue("count"));
            Assert.Equal("second", result.Outputs.GetValue("label"));

            var task = Assert.IsType<Task<int>>(result.ReturnValue);
            Assert.False(task.IsCompleted);
            gate.SetResult(300);
            Assert.Equal(300, await task);
        }

        [Fact]
        public void ArgumentsOfMergesOutputsByParameterPositionWhenParametersAreUnnamed()
        {
            var method = CreateMethodWithUnnamedRefParameters();
            var parameters = method.GetParameters();
            Assert.All(parameters, parameter => Assert.Null(parameter.Name));

            var args = new ArgumentCollection(
                Argument.Create(parameters[0], "input"),
                Argument.Create(parameters[1], 1),
                Argument.Create(parameters[2], 2));
            var invocation = new MethodInvocation(new object(), method, args);

            var result = invocation.Proceed(
                call =>
                {
                    var updated = new ArgumentCollection(
                        Argument.Create(parameters[0], "input"),
                        Argument.Create(parameters[1], 11),
                        Argument.Create(parameters[2], 22));
                    return call.CreateValueReturn(99, updated);
                },
                (outcome, _) => new ValueTask<ProceedOutcome>(outcome));

            Assert.Null(result.Exception);
            Assert.Equal(99, result.ReturnValue);
            Assert.Equal(11, result.Outputs.GetValue(0));
            Assert.Equal(22, result.Outputs.GetValue(1));
        }

        [Theory]
        [InlineData(nameof(ISample.GetTaskAsync))]
        [InlineData(nameof(ISample.GetValueTaskAsync))]
        [InlineData(nameof(ISample.RunTaskAsync))]
        [InlineData(nameof(ISample.RunValueTaskAsync))]
        public void UnrecoveredFirstAttemptSynchronousFailureReturnsCreateExceptionReturn(string methodName)
        {
            var boom = new InvalidOperationException("sync boom");
            var invocation = MethodInvocation.Create(new object(), Sample(methodName));

            var result = invocation.Proceed(
                _ => throw boom,
                (outcome, _) => new ValueTask<ProceedOutcome>(outcome));

            Assert.Same(boom, result.Exception);
            Assert.Null(result.ReturnValue);
        }

        [Theory]
        [InlineData(nameof(ISample.GetTaskAsync))]
        [InlineData(nameof(ISample.GetValueTaskAsync))]
        [InlineData(nameof(ISample.RunTaskAsync))]
        [InlineData(nameof(ISample.RunValueTaskAsync))]
        public async Task ReplacingFirstAttemptSynchronousFailureWithoutRetryReturnsFaultedAwaitable(string methodName)
        {
            var boom = new InvalidOperationException("sync boom");
            var replacement = new ApplicationException("replaced");
            var invocation = MethodInvocation.Create(new object(), Sample(methodName));

            var result = invocation.Proceed(
                _ => throw boom,
                (outcome, _) => new ValueTask<ProceedOutcome>(ProceedOutcome.FromException(replacement, outcome.Elapsed)));

            Assert.Null(result.Exception);
            var thrown = await AssertFaultedAwaitableAsync(methodName, result.ReturnValue, typeof(ApplicationException));
            Assert.Same(replacement, thrown);
        }

        [Theory]
        [InlineData(nameof(ISample.GetTaskAsync))]
        [InlineData(nameof(ISample.GetValueTaskAsync))]
        [InlineData(nameof(ISample.RunTaskAsync))]
        [InlineData(nameof(ISample.RunValueTaskAsync))]
        public async Task RetryAfterFirstAttemptSynchronousFailureReturnsCompletedAwaitableOnSuccess(string methodName)
        {
            var attempt = 0;
            var invocation = MethodInvocation.Create(new object(), Sample(methodName));

            var result = invocation.Proceed(
                call => ++attempt == 1
                    ? throw new InvalidOperationException("first")
                    : call.CreateValueReturn(ValidReturn(methodName, 55)),
                async (_, again) => await again());

            Assert.Null(result.Exception);
            await AwaitValidResultAsync(methodName, result.ReturnValue, 55);
        }

        [Theory]
        [InlineData(nameof(ISample.GetTaskAsync), false)]
        [InlineData(nameof(ISample.GetTaskAsync), true)]
        [InlineData(nameof(ISample.GetValueTaskAsync), false)]
        [InlineData(nameof(ISample.GetValueTaskAsync), true)]
        [InlineData(nameof(ISample.RunTaskAsync), false)]
        [InlineData(nameof(ISample.RunTaskAsync), true)]
        [InlineData(nameof(ISample.RunValueTaskAsync), false)]
        [InlineData(nameof(ISample.RunValueTaskAsync), true)]
        public async Task RetryAfterFirstAttemptSynchronousFailureReturnsFaultedAwaitableOnFailure(
            string methodName, bool keepOriginalOutcome)
        {
            var firstBoom = new InvalidOperationException("first");
            var secondBoom = new InvalidOperationException("second");
            var attempt = 0;
            var invocation = MethodInvocation.Create(new object(), Sample(methodName));

            var result = invocation.Proceed(
                _ => throw (++attempt == 1 ? firstBoom : secondBoom),
                async (first, again) =>
                {
                    var second = await again();
                    return keepOriginalOutcome ? first : second;
                });

            Assert.Null(result.Exception);
            var thrown = await AssertFaultedAwaitableAsync(methodName, result.ReturnValue, typeof(InvalidOperationException));
            Assert.Same(keepOriginalOutcome ? firstBoom : secondBoom, thrown);
        }

        [Fact]
        public async Task CancelingFirstAttemptSynchronousFailureWithoutRetryReturnsCanceledAwaitable()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var oce = new OperationCanceledException(cts.Token);
            var invocation = MethodInvocation.Create(new object(), Sample(nameof(ISample.GetTaskAsync)));

            var result = invocation.Proceed(
                _ => throw oce,
                (outcome, _) => new ValueTask<ProceedOutcome>(ProceedOutcome.FromCanceled(oce, outcome.Elapsed)));

            Assert.Null(result.Exception);
            var task = Assert.IsType<Task<int>>(result.ReturnValue);
            Assert.True(task.IsCanceled);
            Assert.False(task.IsFaulted);
            var thrown = await Assert.ThrowsAsync<TaskCanceledException>(() => task);
            Assert.Equal(cts.Token, thrown.CancellationToken);
        }

        static MethodInfo Sample(string name) => typeof(ISample).GetMethod(name)!;

        static object ValidReturn(string methodName, int value) => methodName switch
        {
            nameof(ISample.GetTaskAsync) => Task.FromResult(value),
            nameof(ISample.GetValueTaskAsync) => new ValueTask<int>(value),
            nameof(ISample.RunTaskAsync) => Task.CompletedTask,
            nameof(ISample.RunValueTaskAsync) => default(ValueTask),
            _ => throw new ArgumentOutOfRangeException(nameof(methodName)),
        };

        static async Task AwaitValidResultAsync(string methodName, object? returnValue, int expectedValue)
        {
            switch (methodName)
            {
                case nameof(ISample.GetTaskAsync):
                    Assert.Equal(expectedValue, await Assert.IsType<Task<int>>(returnValue));
                    break;
                case nameof(ISample.GetValueTaskAsync):
                    Assert.Equal(expectedValue, await Assert.IsType<ValueTask<int>>(returnValue));
                    break;
                case nameof(ISample.RunTaskAsync):
                    await Assert.IsAssignableFrom<Task>(returnValue);
                    break;
                case nameof(ISample.RunValueTaskAsync):
                    await Assert.IsType<ValueTask>(returnValue);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(methodName));
            }
        }

        static async Task<Exception> AssertFaultedAwaitableAsync(string methodName, object? returnValue, Type expectedExceptionType)
        {
            Task task = methodName switch
            {
                nameof(ISample.GetTaskAsync) => Assert.IsType<Task<int>>(returnValue),
                nameof(ISample.GetValueTaskAsync) => Assert.IsType<ValueTask<int>>(returnValue).AsTask(),
                nameof(ISample.RunTaskAsync) => Assert.IsAssignableFrom<Task>(returnValue),
                nameof(ISample.RunValueTaskAsync) => Assert.IsType<ValueTask>(returnValue).AsTask(),
                _ => throw new ArgumentOutOfRangeException(nameof(methodName)),
            };

            Exception? caught = null;
            try
            {
                await task;
            }
            catch (Exception ex)
            {
                caught = ex;
            }

            Assert.True(task.IsFaulted);
            Assert.False(task.IsCanceled);
            Assert.NotNull(caught);
            Assert.IsType(expectedExceptionType, caught);
            return caught!;
        }

        static MethodInfo CreateMethodWithUnnamedRefParameters()
        {
            var assembly = AssemblyBuilder.DefineDynamicAssembly(
                new AssemblyName("ProceedSettlementUnnamedParams_" + Guid.NewGuid().ToString("N")),
                AssemblyBuilderAccess.Run);
            var module = assembly.DefineDynamicModule("Main");
            var type = module.DefineType("IUnnamed", TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
            type.DefineMethod(
                "Execute",
                MethodAttributes.Public | MethodAttributes.Abstract | MethodAttributes.Virtual,
                typeof(int),
                [typeof(string), typeof(int).MakeByRefType(), typeof(int).MakeByRefType()]);

            return type.CreateType()!.GetMethod("Execute")!;
        }

        interface ISample
        {
            Task RunTaskAsync();

            ValueTask RunValueTaskAsync();

            Task<int> GetTaskAsync();

            ValueTask<int> GetValueTaskAsync();

            Task<int> ComputeAsync(ref int count, out string label);
        }

        sealed class ThrowingValueTaskSource(Exception error) : IValueTaskSource
        {
            public void GetResult(short token) => throw error;

            public ValueTaskSourceStatus GetStatus(short token) => throw error;

            public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
                => throw error;
        }

        sealed class ThrowingValueTaskSource<T>(Exception error) : IValueTaskSource<T>
        {
            public T GetResult(short token) => throw error;

            public ValueTaskSourceStatus GetStatus(short token) => throw error;

            public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
                => throw error;
        }

        sealed class CapturingLogger : ILogger
        {
            public ConcurrentQueue<(LogLevel Level, Exception? Exception, string Message)> Entries { get; } = new();

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries.Enqueue((logLevel, exception, formatter(state, exception)));
        }
    }
}
