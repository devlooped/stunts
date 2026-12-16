#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Stunts;
using Xunit;

[assembly: Stunt<Stunts.UnitTests.IObservabilityOrders>]

namespace Stunts.UnitTests
{
    public class ObservabilityBehaviorTests : IRunnable
    {
        public void Run()
        {
            CompletedCallRecordsOneDurationAndOneActivity();
            WithArgumentsLogsAndTagsArguments();
            GuardedRedactionHandlesConstructorAndRedactsMethodCalls();
            TaskDurationIncludesTimeUntilCompletion().GetAwaiter().GetResult();
            AsyncCallRestoresCallerActivityCurrent().GetAwaiter().GetResult();
            RedactionDropsArgumentFromLogAndActivity();
            ReplaceShowsTheDisplayValue();
            SynchronousExceptionIsRecordedThenPropagates();
            CanceledTaskRecordsCanceledStatus().GetAwaiter().GetResult();
            InnerRetriesShareOneSampleAndOneActivity();
            RedactorExceptionDoesNotCallTheTarget();
            UnknownArgumentNameFailsBeforeTheTarget();
            InnerActivityIsParentedToTheObservabilityActivity();
            LoggerFailureDoesNotReplaceTheOutcome();
            NullLoggerOrMeterThrows();
        }

        public void CompletedCallRecordsOneDurationAndOneActivity()
        {
            using var observed = new ObservedCall(builtIn: true);
            var target = new CountingTarget();
            IObservabilityOrders orders = Create(observed.Behavior, target);

            Assert.Equal(1, orders.Count("m1"));

            var sample = Assert.Single(observed.Samples);
            Assert.Equal("stunts.invocation.duration", observed.InstrumentName);
            Assert.Equal("s", observed.Unit);
            Assert.True(sample.Value >= 0);
            Assert.Equal(nameof(IObservabilityOrders.Count), Tag(sample.Tags, "stunts.member"));
            Assert.Equal(orders.GetType().FullName, Tag(sample.Tags, "stunts.type"));
            Assert.Equal(new[] { "stunts.type", "stunts.member" }, sample.Tags.Select(tag => tag.Key));

            var activity = Assert.Single(observed.Activities);
            Assert.Equal(nameof(IObservabilityOrders.Count), activity.OperationName);
            Assert.Equal("Stunts", activity.Source.Name);
            Assert.Equal(ActivityStatusCode.Ok, activity.Status);
            Assert.Null(activity.GetTagItem("stunts.argument.sku"));
            Assert.DoesNotContain(activity.TagObjects, tag => tag.Key.StartsWith("stunts.argument.", StringComparison.Ordinal));

            var entry = Assert.Single(observed.Logger.Entries);
            Assert.Equal(LogLevel.Information, entry.Level);
            Assert.Equal("StuntInvocation", entry.EventId.Name);
            Assert.Contains("Count", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("sku=m1", entry.Message, StringComparison.Ordinal);
            Assert.Contains("ok", entry.Message, StringComparison.Ordinal);
        }

        public void WithArgumentsLogsAndTagsArguments()
        {
            using var observed = new ObservedCall(builtIn: true);
            var target = new CountingTarget();
            IObservabilityOrders orders = Create(observed.Behavior.WithArguments(), target);

            Assert.Equal(1, orders.Count("m1"));

            var activity = Assert.Single(observed.Activities);
            Assert.Equal("m1", activity.GetTagItem("stunts.argument.sku"));

            var entry = Assert.Single(observed.Logger.Entries);
            Assert.Contains("sku=m1", entry.Message, StringComparison.Ordinal);
        }

        public void GuardedRedactionHandlesConstructorAndRedactsMethodCalls()
        {
            using var observed = new ObservedCall();
            var behavior = observed.Behavior.WithRedaction(static (call, arguments) =>
            {
                if (call.Arguments.Contains("apiKey"))
                    arguments.Drop("apiKey");
                if (call.Arguments.Contains("token"))
                    arguments.Drop("token");
            });

            var stunt = Stunt.For<ObservabilitySecretClient>("ctor-secret").AddBehavior(behavior);
            ObservabilitySecretClient client = stunt.ToObject();

            Assert.Equal("ctor-secret:method-secret:hello", client.Send("method-secret", "hello"));

            Assert.Equal(2, observed.Activities.Count);
            Assert.Equal(2, observed.Logger.Entries.Count);

            var ctorActivity = observed.Activities[0];
            Assert.Null(ctorActivity.GetTagItem("stunts.argument.apiKey"));
            var ctorEntry = observed.Logger.Entries[0];
            Assert.DoesNotContain("ctor-secret", ctorEntry.Message, StringComparison.Ordinal);

            var sendActivity = observed.Activities[1];
            Assert.Null(sendActivity.GetTagItem("stunts.argument.token"));
            Assert.Equal("hello", sendActivity.GetTagItem("stunts.argument.payload"));
            var sendEntry = observed.Logger.Entries[1];
            Assert.DoesNotContain("method-secret", sendEntry.Message, StringComparison.Ordinal);
            Assert.Contains("payload=hello", sendEntry.Message, StringComparison.Ordinal);
        }

        public async Task TaskDurationIncludesTimeUntilCompletion()
        {
            using var observed = new ObservedCall();
            var gate = new TaskCompletionSource<int>();
            IObservabilityOrders orders = Create(observed.Behavior, new DelayedTarget(gate));

            var pending = orders.TrackAsync("ord-1");

            Assert.False(pending.IsCompleted);
            Assert.Empty(observed.Samples);
            var started = Stopwatch.GetTimestamp();
            await Task.Delay(50);
            var waited = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            gate.SetResult(7);

            Assert.Equal(7, await pending);
            var sample = Assert.Single(observed.Samples);
            Assert.True(sample.Value * 1000 >= waited - 15, $"duration {sample.Value * 1000} ms, waited {waited} ms");
            Assert.Equal(nameof(IObservabilityOrders.TrackAsync), Assert.Single(observed.Activities).OperationName);
        }

        public async Task AsyncCallRestoresCallerActivityCurrent()
        {
            using var observed = new ObservedCall();
            var gate = new TaskCompletionSource<int>();
            IObservabilityOrders orders = Create(observed.Behavior, new DelayedTarget(gate));

            using var outer = new Activity("outer").Start();
            var pending = orders.TrackAsync("ord-2");

            Assert.Same(outer, Activity.Current);

            gate.SetResult(9);
            Assert.Equal(9, await pending);
            Assert.Same(outer, Activity.Current);
        }

        public void RedactionDropsArgumentFromLogAndActivity()
        {
            using var observed = new ObservedCall();
            var behavior = observed.Behavior.WithRedaction(static (_, arguments) => arguments.Drop("card"));
            var target = new CountingTarget();
            IObservabilityOrders orders = Create(behavior, target);

            orders.Bill("4111111111111111", 12.5m);

            Assert.Equal("4111111111111111", target.Card);
            Assert.Equal(12.5m, target.Amount);
            var entry = Assert.Single(observed.Logger.Entries);
            Assert.DoesNotContain("4111111111111111", entry.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("card", entry.Message, StringComparison.Ordinal);
            Assert.Contains("amount=12.5", entry.Message, StringComparison.Ordinal);
            var activity = Assert.Single(observed.Activities);
            Assert.Null(activity.GetTagItem("stunts.argument.card"));
            Assert.Equal(12.5m, activity.GetTagItem("stunts.argument.amount"));
        }

        public void ReplaceShowsTheDisplayValue()
        {
            using var observed = new ObservedCall();
            var behavior = observed.Behavior.WithRedaction(static (_, arguments) => arguments.Replace("card", "***"));
            var target = new CountingTarget();
            IObservabilityOrders orders = Create(behavior, target);

            orders.Bill("4111111111111111", 1m);

            Assert.Equal("4111111111111111", target.Card);
            Assert.Contains("card=***", Assert.Single(observed.Logger.Entries).Message, StringComparison.Ordinal);
            Assert.Equal("***", Assert.Single(observed.Activities).GetTagItem("stunts.argument.card"));
        }

        public void SynchronousExceptionIsRecordedThenPropagates()
        {
            using var observed = new ObservedCall();
            var thrown = new InvalidOperationException("fail");
            IObservabilityOrders orders = Create(observed.Behavior, new ThrowingTarget(thrown));

            var actual = Assert.Throws<InvalidOperationException>(() => orders.Count("m1"));

            Assert.Same(thrown, actual);
            Assert.Equal(thrown.GetType().FullName, Tag(Assert.Single(observed.Samples).Tags, "error.type"));
            var entry = Assert.Single(observed.Logger.Entries);
            Assert.Equal(LogLevel.Error, entry.Level);
            Assert.Same(thrown, entry.Exception);
            var failed = Assert.Single(observed.Activities);
            Assert.Equal(ActivityStatusCode.Error, failed.Status);
            Assert.Equal(thrown.GetType().FullName, failed.GetTagItem("error.type"));
        }

        public async Task CanceledTaskRecordsCanceledStatus()
        {
            using var observed = new ObservedCall();
            IObservabilityOrders orders = Create(observed.Behavior, new CanceledTarget());

            await Assert.ThrowsAsync<TaskCanceledException>(() => orders.TrackAsync("ord-1"));

            Assert.Equal(typeof(TaskCanceledException).FullName, Tag(Assert.Single(observed.Samples).Tags, "error.type"));
            Assert.Equal(LogLevel.Warning, Assert.Single(observed.Logger.Entries).Level);
            var canceled = Assert.Single(observed.Activities);
            Assert.Equal(ActivityStatusCode.Unset, canceled.Status);
            Assert.Null(canceled.GetTagItem("error.type"));
        }

        public void InnerRetriesShareOneSampleAndOneActivity()
        {
            using var observed = new ObservedCall();
            var twice = new TwiceBehavior();
            var stunt = Stunt.For<IObservabilityOrders>();
            IObservabilityOrders orders = stunt.ToObject();
            stunt.AddBehavior(observed.Behavior);
            stunt.AddBehavior(twice);

            orders.Count("m1");

            Assert.Equal(2, twice.Calls);
            Assert.Single(observed.Samples);
            Assert.Single(observed.Activities);
        }

        public void RedactorExceptionDoesNotCallTheTarget()
        {
            using var observed = new ObservedCall();
            var behavior = observed.Behavior.WithRedaction(static (_, _) => throw new InvalidOperationException("redact"));
            var target = new CountingTarget();
            IObservabilityOrders orders = Create(behavior, target);

            Assert.Throws<InvalidOperationException>(() => orders.Count("m1"));

            Assert.Equal(0, target.Calls);
            Assert.Empty(observed.Samples);
            Assert.Empty(observed.Activities);
            Assert.Empty(observed.Logger.Entries);
        }

        public void UnknownArgumentNameFailsBeforeTheTarget()
        {
            using var observed = new ObservedCall();
            var behavior = observed.Behavior.WithRedaction(static (_, arguments) => arguments.Drop("missing"));
            var target = new CountingTarget();
            IObservabilityOrders orders = Create(behavior, target);

            Assert.Throws<ArgumentOutOfRangeException>(() => orders.Count("m1"));

            Assert.Equal(0, target.Calls);
            Assert.Empty(observed.Samples);
        }

        public void InnerActivityIsParentedToTheObservabilityActivity()
        {
            using var observed = new ObservedCall();
            Activity? parent = null;
            IObservabilityOrders orders = Create(observed.Behavior, new ParentTarget(parentActivity => parent = parentActivity));

            orders.Count("m1");

            Assert.NotNull(parent);
            Assert.Equal(observed.Traces.Name, parent.Source.Name);
            Assert.Equal(nameof(IObservabilityOrders.Count), parent.OperationName);
        }

        public void LoggerFailureDoesNotReplaceTheOutcome()
        {
            using var observed = new ObservedCall(new ThrowingLogger());
            var target = new CountingTarget();
            IObservabilityOrders orders = Create(observed.Behavior, target);

            Assert.Equal(1, orders.Count("m1"));
            Assert.Single(observed.Samples);
        }

        public void NullLoggerOrMeterThrows()
        {
            using var meter = new Meter(nameof(NullLoggerOrMeterThrows));
            var histogram = meter.CreateHistogram<double>("stunts.invocation.duration", "s");

            Assert.Throws<ArgumentNullException>(() => new ObservabilityBehavior(null!, meter));
            Assert.Throws<ArgumentNullException>(() => new ObservabilityBehavior(new ListLogger(), (Meter)null!));
            Assert.Throws<ArgumentNullException>(() => new ObservabilityBehavior(null!, histogram));
            Assert.Throws<ArgumentNullException>(() => new ObservabilityBehavior(new ListLogger(), (Histogram<double>)null!));
            Assert.Throws<ArgumentNullException>(() => new ObservabilityBehavior(new ListLogger(), meter).WithRedaction(null!));
        }

        static IObservabilityOrders Create(IStuntBehavior behavior, IStuntBehavior target)
        {
            var stunt = Stunt.For<IObservabilityOrders>();
            IObservabilityOrders orders = stunt.ToObject();
            stunt.AddBehavior(behavior);
            stunt.AddBehavior(target);
            return orders;
        }

        static object? Tag(IReadOnlyList<KeyValuePair<string, object?>> tags, string key)
        {
            foreach (var tag in tags)
            {
                if (tag.Key == key)
                    return tag.Value;
            }

            throw new InvalidOperationException(key);
        }

        sealed class ObservedCall : IDisposable
        {
            readonly Meter meter = new("Stunts.Test." + Guid.NewGuid().ToString("N"));
            readonly MeterListener metrics = new();
            readonly ActivityListener traces = new();
            readonly ActivitySource? ownedSource;

            public ObservedCall(ILogger? logger = null, bool builtIn = false)
            {
                Logger = new ListLogger();
                var log = logger ?? Logger;
                if (builtIn)
                    Traces = ObservabilityBehavior.Source;
                else
                    Traces = ownedSource = new ActivitySource("Stunts.Test." + Guid.NewGuid().ToString("N"));

                metrics.InstrumentPublished = (instrument, listener) =>
                {
                    if (instrument.Meter == meter)
                    {
                        InstrumentName = instrument.Name;
                        Unit = instrument.Unit;
                        listener.EnableMeasurementEvents(instrument);
                    }
                };
                metrics.SetMeasurementEventCallback<double>((_, value, tags, _) =>
                    Samples.Add(new Sample(value, tags.ToArray())));
                metrics.Start();

                traces.ShouldListenTo = activitySource => activitySource == Traces || activitySource.Name == "Stunts.Probe";
                traces.Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded;
                traces.ActivityStopped = Activities.Add;
                ActivitySource.AddActivityListener(traces);

                if (builtIn)
                    Behavior = new ObservabilityBehavior(log, meter);
                else
                    Behavior = new ObservabilityBehavior(log, meter.CreateHistogram<double>("stunts.invocation.duration", "s"), Traces);
            }

            public ActivitySource Traces { get; }

            public ListLogger Logger { get; }

            public ObservabilityBehavior Behavior { get; }

            public List<Sample> Samples { get; } = new();

            public List<Activity> Activities { get; } = new();

            public string? InstrumentName { get; private set; }

            public string? Unit { get; private set; }

            public void Dispose()
            {
                traces.Dispose();
                metrics.Dispose();
                ownedSource?.Dispose();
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

        sealed class ThrowingLogger : ILogger
        {
            public IDisposable BeginScope<TState>(TState state) where TState : notnull => throw new NotImplementedException();

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => throw new InvalidOperationException("log");
        }

        sealed class CountingTarget : IStuntBehavior
        {
            public int Calls { get; private set; }

            public string? Card { get; private set; }

            public decimal Amount { get; private set; }

            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                Calls++;
                if (invocation.Arguments.Contains("card"))
                {
                    Card = (string?)invocation.Arguments.GetValue("card");
                    Amount = (decimal)invocation.Arguments.GetValue("amount")!;
                }

                return invocation.MethodBase.Name == nameof(IObservabilityOrders.Bill)
                    ? invocation.CreateValueReturn(null, invocation.Arguments)
                    : invocation.CreateValueReturn(1);
            }
        }

        sealed class DelayedTarget(TaskCompletionSource<int> gate) : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
                => invocation.CreateValueReturn(gate.Task);
        }

        sealed class ThrowingTarget(Exception exception) : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next) => throw exception;
        }

        sealed class CanceledTarget : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
                => invocation.CreateValueReturn(Task.FromCanceled<int>(new CancellationToken(true)));
        }

        sealed class TwiceBehavior : IStuntBehavior
        {
            readonly CountingTarget target = new();

            public int Calls => target.Calls;

            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                target.Execute(invocation, next);
                return target.Execute(invocation, next);
            }
        }

        sealed class ParentTarget(Action<Activity?> parent) : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                using var probe = new ActivitySource("Stunts.Probe");
                using var activity = probe.StartActivity("probe");
                parent(activity?.Parent);
                return invocation.CreateValueReturn(1);
            }
        }
    }

    public interface IObservabilityOrders
    {
        int Count(string sku);

        Task<int> TrackAsync(string orderId);

        void Bill(string card, decimal amount);
    }

    public class ObservabilitySecretClient
    {
        public ObservabilitySecretClient(string apiKey) => ApiKey = apiKey;

        public string ApiKey { get; }

        public virtual string Send(string token, string payload) => $"{ApiKey}:{token}:{payload}";
    }
}
