using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Stunts.UnitTests
{
    public class ObserverRegressionTests
    {
        [Theory(Skip = "Release review phase 4 - async completion")]
        [InlineData(nameof(IAsyncSample.RunAsync), true, true)]
        [InlineData(nameof(IAsyncSample.RunAsync), true, false)]
        [InlineData(nameof(IAsyncSample.RunAsync), false, true)]
        [InlineData(nameof(IAsyncSample.RunAsync), false, false)]
        [InlineData(nameof(IAsyncSample.CountAsync), true, true)]
        [InlineData(nameof(IAsyncSample.CountAsync), true, false)]
        [InlineData(nameof(IAsyncSample.CountAsync), false, true)]
        [InlineData(nameof(IAsyncSample.CountAsync), false, false)]
        [InlineData(nameof(IAsyncSample.FlushAsync), true, true)]
        [InlineData(nameof(IAsyncSample.FlushAsync), true, false)]
        [InlineData(nameof(IAsyncSample.FlushAsync), false, true)]
        [InlineData(nameof(IAsyncSample.FlushAsync), false, false)]
        [InlineData(nameof(IAsyncSample.MeasureAsync), true, true)]
        [InlineData(nameof(IAsyncSample.MeasureAsync), true, false)]
        [InlineData(nameof(IAsyncSample.MeasureAsync), false, true)]
        [InlineData(nameof(IAsyncSample.MeasureAsync), false, false)]
        public async Task ObserverPreservesCompletionState(string method, bool delayed, bool canceled)
        {
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var error = new OperationCanceledException(new CancellationToken(true));
            void Complete()
            {
                if (canceled)
                    gate.SetCanceled();
                else
                    gate.SetException(error);
            }

            if (!delayed)
                Complete();

            var pipeline = new BehaviorPipeline(new ExceptionMappingBehavior(static _ => null));
            var result = pipeline.Invoke(AsyncCall(method, (_, call) => method switch
            {
                nameof(IAsyncSample.FlushAsync) => call.CreateValueReturn(new ValueTask(gate.Task)),
                nameof(IAsyncSample.MeasureAsync) => call.CreateValueReturn(new ValueTask<int>(gate.Task)),
                _ => call.CreateValueReturn(gate.Task)
            }), true);

            var task = result.ReturnValue switch
            {
                ValueTask pending => pending.AsTask(),
                ValueTask<int> pending => pending.AsTask(),
                _ => Assert.IsAssignableFrom<Task>(result.ReturnValue)
            };
            if (delayed)
            {
                Assert.False(task.IsCompleted);
                Complete();
            }

            var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
            Assert.Equal(canceled, task.IsCanceled);
            Assert.Equal(!canceled, task.IsFaulted);
            if (canceled)
                Assert.Equal(CancellationToken.None, thrown.CancellationToken);
            else
                Assert.Same(error, thrown);
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public async Task PassThroughObserver_IValueTaskSource_ConsumesOnceAndPreservesCompletionState()
        {
            var pipeline = new BehaviorPipeline(new ExceptionMappingBehavior(static _ => null));

            var canceledSource = new SingleUseValueTaskSource<int>();
            canceledSource.SetCanceledWithoutToken();
            var canceledResult = pipeline.Invoke(
                AsyncCall(nameof(IAsyncSample.MeasureAsync), (_, call) =>
                    call.CreateValueReturn(new ValueTask<int>(canceledSource, canceledSource.Version))),
                true);

            Assert.Null(canceledResult.Exception);
            var canceledTask = Assert.IsType<ValueTask<int>>(canceledResult.ReturnValue).AsTask();
            var canceledException = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceledTask);
            Assert.True(canceledTask.IsCanceled);
            Assert.False(canceledTask.IsFaulted);
            Assert.False(canceledException.CancellationToken.IsCancellationRequested);
            Assert.Equal(1, canceledSource.GetResultCalls);

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var error = new OperationCanceledException("faulted-source", cts.Token);
            var faultedSource = new SingleUseValueTaskSource<int>();
            faultedSource.SetFaulted(error);
            var faultedResult = pipeline.Invoke(
                AsyncCall(nameof(IAsyncSample.MeasureAsync), (_, call) =>
                    call.CreateValueReturn(new ValueTask<int>(faultedSource, faultedSource.Version))),
                true);

            Assert.Null(faultedResult.Exception);
            var faultedTask = Assert.IsType<ValueTask<int>>(faultedResult.ReturnValue).AsTask();
            var thrown = await Assert.ThrowsAsync<OperationCanceledException>(() => faultedTask);
            Assert.True(faultedTask.IsFaulted);
            Assert.False(faultedTask.IsCanceled);
            Assert.Same(error, thrown);
            Assert.Equal(1, faultedSource.GetResultCalls);
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public async Task ExceptionMappingBehavior_MappedOperationCanceledException_FaultsAwaitable()
        {
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var mapped = new OperationCanceledException("mapped", cts.Token);
            var pipeline = new BehaviorPipeline(new ExceptionMappingBehavior(exception =>
                exception is IOException ? mapped : exception));

            var taskResult = pipeline.Invoke(
                AsyncCall(nameof(IAsyncSample.CountAsync), (_, call) =>
                    call.CreateValueReturn(Task.FromException<int>(new IOException("disk")))),
                true);

            Assert.Null(taskResult.Exception);
            var task = Assert.IsAssignableFrom<Task<int>>(taskResult.ReturnValue);
            var thrownFromTask = await Assert.ThrowsAsync<OperationCanceledException>(() => task);
            Assert.True(task.IsFaulted);
            Assert.False(task.IsCanceled);
            Assert.Same(mapped, thrownFromTask);

            var valueTaskResult = pipeline.Invoke(
                AsyncCall(nameof(IAsyncSample.MeasureAsync), (_, call) =>
                    call.CreateValueReturn(ValueTask.FromException<int>(new IOException("disk")))),
                true);

            Assert.Null(valueTaskResult.Exception);
            var valueTask = Assert.IsType<ValueTask<int>>(valueTaskResult.ReturnValue).AsTask();
            var thrownFromValueTask = await Assert.ThrowsAsync<OperationCanceledException>(() => valueTask);
            Assert.True(valueTask.IsFaulted);
            Assert.False(valueTask.IsCanceled);
            Assert.Same(mapped, thrownFromValueTask);
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public async Task ObservabilityBehavior_FaultedOperationCanceledException_RecordsErrorAndStaysFaulted()
        {
            using var observed = new ObservedCall();
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var error = new OperationCanceledException("stop", cts.Token);
            var pipeline = new BehaviorPipeline(observed.Behavior);

            var result = pipeline.Invoke(
                AsyncCall(nameof(IAsyncSample.CountAsync), (_, call) =>
                    call.CreateValueReturn(Task.FromException<int>(error))),
                true);

            Assert.Null(result.Exception);
            var task = Assert.IsAssignableFrom<Task<int>>(result.ReturnValue);
            var thrown = await Assert.ThrowsAsync<OperationCanceledException>(() => task);
            Assert.True(task.IsFaulted);
            Assert.False(task.IsCanceled);
            Assert.Same(error, thrown);

            var entry = Assert.Single(observed.Logger.Entries);
            Assert.Equal(LogLevel.Error, entry.Level);
            Assert.Same(error, entry.Exception);
            Assert.Contains("error", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("canceled", entry.Message, StringComparison.Ordinal);

            var activity = Assert.Single(observed.Activities);
            Assert.Equal(ActivityStatusCode.Error, activity.Status);
            Assert.Equal(typeof(OperationCanceledException).FullName, activity.GetTagItem("error.type"));
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public void Proceed_RetryChoosingFirstOutcome_PreservesFirstAttemptRefOutputs()
        {
            var attempt = 0;
            var method = typeof(IRetrySample).GetMethod(nameof(IRetrySample.Step))!;
            var invocation = MethodInvocation.Create(new object(), method, (_, call) =>
            {
                attempt++;
                return call.CreateValueReturn(attempt, attempt);
            }, 0);

            var pipeline = new BehaviorPipeline((call, next) =>
                call.Proceed(next, async (first, again) =>
                {
                    var second = await again();
                    Assert.Equal(1, first.Value);
                    Assert.Equal(2, second.Value);
                    return first;
                }));

            var result = pipeline.Invoke(invocation, true);

            Assert.Equal(2, attempt);
            Assert.Null(result.Exception);
            Assert.Equal(1, result.ReturnValue);
            Assert.Equal(1, result.Outputs.GetValue("value"));
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public void Proceed_RetryAfterFirstAttemptSetsRefOutput_KeepsOriginalInputForSecondAttempt()
        {
            var seenInputs = new List<int>();
            var attempt = 0;
            var method = typeof(IRetrySample).GetMethod(nameof(IRetrySample.Step))!;
            var invocation = MethodInvocation.Create(new object(), method, (_, call) =>
            {
                seenInputs.Add((int)call.Arguments.GetValue("value")!);
                attempt++;
                return call.CreateValueReturn(attempt, attempt);
            }, 0);

            var pipeline = new BehaviorPipeline((call, next) =>
                call.Proceed(next, static (_, again) => again()));

            var result = pipeline.Invoke(invocation, true);

            Assert.Equal(new[] { 0, 0 }, seenInputs);
            Assert.Equal(2, result.ReturnValue);
            Assert.Equal(2, result.Outputs.GetValue("value"));
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public void ObservabilityBehavior_RedactedUnimplementedCall_DoesNotLeakSecretInLoggedException()
        {
            using var observed = new ObservedCall();
            var behavior = observed.Behavior.WithRedaction(static (call, arguments) =>
            {
                if (call.Arguments.Contains("password"))
                    arguments.Drop("password");
            });
            var pipeline = new BehaviorPipeline(behavior);
            var method = typeof(ISecretService).GetMethod(nameof(ISecretService.Save))!;
            var invocation = MethodInvocation.Create(new object(), method, "do-not-log");

            var thrown = Assert.Throws<NotImplementedException>(() => pipeline.Execute(invocation));

            Assert.Contains(nameof(ISecretService.Save), thrown.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("do-not-log", thrown.Message, StringComparison.Ordinal);

            var entry = Assert.Single(observed.Logger.Entries);
            Assert.Equal(LogLevel.Error, entry.Level);
            Assert.DoesNotContain("do-not-log", entry.Message, StringComparison.Ordinal);
            Assert.NotNull(entry.Exception);
            Assert.DoesNotContain("do-not-log", entry.Exception!.ToString(), StringComparison.Ordinal);

            var activity = Assert.Single(observed.Activities);
            Assert.Null(activity.GetTagItem("stunts.argument.password"));
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public void MethodInvocation_UnimplementedDefaultError_OmitsArgumentValues()
        {
            var saveMethod = typeof(ISecretService).GetMethod(nameof(ISecretService.Save))!;
            var saveCall = MethodInvocation.Create(new object(), saveMethod, "do-not-log");

            var methodError = Assert.Throws<NotImplementedException>(() => saveCall.CreateInvokeReturn());
            Assert.Contains(nameof(ISecretService.Save), methodError.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("do-not-log", methodError.Message, StringComparison.Ordinal);

            var setterMethod = typeof(ISecretService).GetProperty(nameof(ISecretService.Secret))!.SetMethod!;
            var setterCall = MethodInvocation.Create(new object(), setterMethod, "setter-secret");

            var setterError = Assert.Throws<NotImplementedException>(() => setterCall.CreateInvokeReturn());
            Assert.Contains(nameof(ISecretService.Secret), setterError.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("setter-secret", setterError.Message, StringComparison.Ordinal);
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public void ObservabilityBehavior_ThrowingActivityStartedListener_RestoresActivityAndProceedsOnce()
        {
            using var observed = new ObservedCall(onActivityStarted: static _ => throw new InvalidOperationException("listener-start"));
            var pipeline = new BehaviorPipeline(observed.Behavior);
            var targetCalls = 0;
            Activity? activityInsideTarget = null;
            var method = typeof(ISecretService).GetMethod(nameof(ISecretService.Compute))!;
            var invocation = MethodInvocation.Create(new object(), method, (_, call) =>
            {
                targetCalls++;
                activityInsideTarget = Activity.Current;
                return call.CreateValueReturn(42);
            }, "input");

            var saved = Activity.Current;
            try
            {
                using var outer = new Activity("outer").Start();
                var result = pipeline.Execute<int>(invocation);

                Assert.Equal(42, result);
                Assert.Equal(1, targetCalls);
                Assert.Same(outer, activityInsideTarget);
                Assert.Same(outer, Activity.Current);
                Assert.Single(observed.Samples);
                Assert.Single(observed.Logger.Entries);
            }
            finally
            {
                Activity.Current = saved;
            }
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public async Task ObservabilityBehavior_ThrowingActivityStartedListener_AsyncCallProceedsOnceAndRestoresActivity()
        {
            using var observed = new ObservedCall(onActivityStarted: static _ => throw new InvalidOperationException("listener-start"));
            var pipeline = new BehaviorPipeline(observed.Behavior);
            var targetCalls = 0;
            Activity? activityInsideTarget = null;
            var invocation = AsyncCall(nameof(IAsyncSample.CountAsync), (_, call) =>
            {
                targetCalls++;
                activityInsideTarget = Activity.Current;
                return call.CreateValueReturn(Task.FromResult(42));
            });

            var saved = Activity.Current;
            try
            {
                using var outer = new Activity("outer").Start();
                var pending = pipeline.Execute<Task<int>>(invocation);

                Assert.NotNull(pending);
                Assert.Equal(42, await pending!);
                Assert.Equal(1, targetCalls);
                Assert.Same(outer, activityInsideTarget);
                Assert.Same(outer, Activity.Current);
                Assert.Single(observed.Samples);
                Assert.Single(observed.Logger.Entries);
            }
            finally
            {
                Activity.Current = saved;
            }
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public void ObservabilityBehavior_DefaultConfiguration_DoesNotCaptureMethodArguments()
        {
            using var observed = new ObservedCall();
            var pipeline = new BehaviorPipeline(observed.Behavior);
            var method = typeof(ISecretService).GetMethod(nameof(ISecretService.Save))!;
            var invocation = MethodInvocation.Create(new object(), method, (_, call) => call.CreateReturn(), "top-secret-password");

            pipeline.Execute(invocation);

            var sample = Assert.Single(observed.Samples);
            Assert.Equal(nameof(ISecretService.Save), Tag(sample.Tags, "stunts.member"));

            var activity = Assert.Single(observed.Activities);
            Assert.Equal(nameof(ISecretService.Save), activity.OperationName);
            Assert.Equal(ActivityStatusCode.Ok, activity.Status);
            Assert.Null(activity.GetTagItem("stunts.argument.password"));
            Assert.DoesNotContain(activity.TagObjects, tag => tag.Key.StartsWith("stunts.argument.", StringComparison.Ordinal));

            var entry = Assert.Single(observed.Logger.Entries);
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.Equal(ObservabilityBehavior.StuntInvocation, entry.EventId);
            Assert.Contains(nameof(ISecretService.Save), entry.Message, StringComparison.Ordinal);
            Assert.Contains("ok", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("top-secret-password", entry.Message, StringComparison.Ordinal);

            var defaultLogger = new ListLogger();
            using var meter = new Meter("Stunts.Test." + Guid.NewGuid().ToString("N"));
            var defaultPipeline = new BehaviorPipeline(new ObservabilityBehavior(defaultLogger, meter));
            var defaultInvocation = MethodInvocation.Create(new object(), method, (_, call) => call.CreateReturn(), "meter-secret-password");

            defaultPipeline.Execute(defaultInvocation);

            var defaultEntry = Assert.Single(defaultLogger.Entries);
            Assert.Contains(nameof(ISecretService.Save), defaultEntry.Message, StringComparison.Ordinal);
            Assert.Contains("ok", defaultEntry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("meter-secret-password", defaultEntry.Message, StringComparison.Ordinal);
        }

        [Fact(Skip = "Release review phase 4 - observers and retries")]
        public void ObservabilityBehavior_DefaultConfiguration_DoesNotCaptureConstructorArguments()
        {
            using var observed = new ObservedCall();
            var pipeline = new BehaviorPipeline(observed.Behavior);
            var constructor = typeof(SecretTarget).GetConstructor(new[] { typeof(string) })!;
            var invocation = MethodInvocation.Create(new SecretTarget("ignored"), constructor, (_, call) => call.CreateReturn(), "ctor-secret-token");

            pipeline.Execute(invocation);

            var activity = Assert.Single(observed.Activities);
            Assert.Equal(ActivityStatusCode.Ok, activity.Status);
            Assert.Null(activity.GetTagItem("stunts.argument.apiKey"));
            Assert.DoesNotContain(activity.TagObjects, tag => tag.Key.StartsWith("stunts.argument.", StringComparison.Ordinal));

            var entry = Assert.Single(observed.Logger.Entries);
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.DoesNotContain("ctor-secret-token", entry.Message, StringComparison.Ordinal);
        }

        static IMethodInvocation AsyncCall(string methodName, InvokeHandler implementation)
            => MethodInvocation.Create(new object(), typeof(IAsyncSample).GetMethod(methodName)!, implementation);

        static object? Tag(IReadOnlyList<KeyValuePair<string, object?>> tags, string key)
        {
            foreach (var tag in tags)
            {
                if (tag.Key == key)
                    return tag.Value;
            }

            throw new InvalidOperationException(key);
        }

        interface IAsyncSample
        {
            Task RunAsync();

            Task<int> CountAsync();

            ValueTask FlushAsync();

            ValueTask<int> MeasureAsync();
        }

        interface IRetrySample
        {
            int Step(ref int value);
        }

        interface ISecretService
        {
            string Secret { set; }

            void Save(string password);

            int Compute(string input);
        }

        sealed class SecretTarget(string apiKey)
        {
            public string ApiKey { get; } = apiKey;
        }

        sealed class SingleUseValueTaskSource<T> : IValueTaskSource<T>
        {
            ManualResetValueTaskSourceCore<T> core;
            ValueTaskSourceStatus? completedStatus;
            int getResultCalls;

            public short Version => core.Version;

            public int GetResultCalls => Volatile.Read(ref getResultCalls);

            public void SetCanceledWithoutToken()
            {
                completedStatus = ValueTaskSourceStatus.Canceled;
                core.SetException(new TaskCanceledException());
            }

            public void SetFaulted(Exception exception)
            {
                completedStatus = ValueTaskSourceStatus.Faulted;
                core.SetException(exception);
            }

            public T GetResult(short token)
            {
                if (Interlocked.Increment(ref getResultCalls) > 1)
                    throw new InvalidOperationException("IValueTaskSource<T>.GetResult was invoked more than once.");

                return core.GetResult(token);
            }

            public ValueTaskSourceStatus GetStatus(short token)
            {
                var status = core.GetStatus(token);
                return status == ValueTaskSourceStatus.Pending ? status : completedStatus ?? status;
            }

            public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
                => core.OnCompleted(continuation, state, token, flags);
        }

        sealed class ObservedCall : IDisposable
        {
            readonly Meter meter = new("Stunts.Test." + Guid.NewGuid().ToString("N"));
            readonly MeterListener metrics = new();
            readonly ActivityListener traces = new();

            public ObservedCall(Action<Activity>? onActivityStarted = null)
            {
                Logger = new ListLogger();
                Traces = new ActivitySource("Stunts.Test." + Guid.NewGuid().ToString("N"));

                metrics.InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter == meter)
                        listener.EnableMeasurementEvents(instrument);
                };
                metrics.SetMeasurementEventCallback<double>((_, value, tags, _) =>
                    Samples.Add(new Sample(value, tags.ToArray())));
                metrics.Start();

                traces.ShouldListenTo = activitySource => activitySource == Traces;
                traces.Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded;
                if (onActivityStarted != null)
                    traces.ActivityStarted = onActivityStarted;
                traces.ActivityStopped = Activities.Add;
                ActivitySource.AddActivityListener(traces);

                Behavior = new ObservabilityBehavior(
                    Logger,
                    meter.CreateHistogram<double>("stunts.invocation.duration", "s"),
                    Traces);
            }

            public ActivitySource Traces { get; }

            public ListLogger Logger { get; }

            public ObservabilityBehavior Behavior { get; }

            public List<Sample> Samples { get; } = new();

            public List<Activity> Activities { get; } = new();

            public void Dispose()
            {
                traces.Dispose();
                metrics.Dispose();
                Traces.Dispose();
                meter.Dispose();
            }
        }

        sealed record Sample(double Value, KeyValuePair<string, object?>[] Tags);

        sealed class ListLogger : ILogger
        {
            public List<Entry> Entries { get; } = new();

            public IDisposable BeginScope<TState>(TState state) where TState : notnull => NullScope.Instance;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => Entries.Add(new Entry(logLevel, eventId, exception, formatter(state, exception)));

            public sealed record Entry(LogLevel Level, EventId EventId, Exception? Exception, string Message);

            sealed class NullScope : IDisposable
            {
                public static readonly NullScope Instance = new();

                public void Dispose()
                {
                }
            }
        }
    }
}
