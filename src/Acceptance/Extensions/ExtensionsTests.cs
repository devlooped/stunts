using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Stunts;
using Xunit;

namespace Extensions
{
    public class ExtensionsTests
    {
        [Fact]
        public async Task CacheBehavior_MemoizesAndSharesMemoryCacheOnNet10()
        {
            Assert.StartsWith("10.0.", typeof(MemoryCache).Assembly.GetName().Version?.ToString());

            var target = new Catalog();
            ICatalog memoized = Stunt.For<ICatalog>()
                .AddBehavior<CacheBehavior>()
                .AddBehavior(new TargetBehavior(target))
                .ToObject();

            Assert.Equal("sku:a#1", memoized.Get("a"));
            Assert.Equal("sku:a#1", memoized.Get("a"));
            Assert.Equal(1, target.SyncCalls);

            Assert.Equal(101, await memoized.PriceAsync("a", CancellationToken.None));
            Assert.Equal(101, await memoized.PriceAsync("a", CancellationToken.None));
            Assert.Equal(1, target.TaskCalls);

            using var memory = new MemoryCache(new MemoryCacheOptions());
            var sharedTarget = new Catalog();
            var builder = Stunt.Builder()
                .AddBehavior(new CacheBehavior(memory))
                .AddBehavior(new TargetBehavior(sharedTarget));

            ICatalog first = builder.Build<ICatalog>();
            ICatalog second = builder.Build<ICatalog>();

            Assert.Equal("sku:b#1", first.Get("b"));
            Assert.Equal("sku:b#1", second.Get("b"));
            Assert.Equal(1, sharedTarget.SyncCalls);
        }

        [Fact]
        public async Task SynchronizedBehavior_SerializesOverlappingCallsAndRejectsReentrancy()
        {
            var active = 0;
            var maxActive = 0;
            var firstEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            IWorker? worker = null;

            async Task<int> RunAsync(int value)
            {
                var current = Interlocked.Increment(ref active);
                if (current > maxActive)
                    Interlocked.Exchange(ref maxActive, current);

                if (value == 3)
                {
                    firstEntered.SetResult();
                    await releaseFirst.Task;
                }
                else
                {
                    await Task.Yield();
                }

                Interlocked.Decrement(ref active);
                return value * 2;
            }

            worker = Stunt.For<IWorker>()
                .AddBehavior(new SynchronizedBehavior())
                .AddBehavior((invocation, _) =>
                {
                    if (invocation.MethodBase.Name == nameof(IWorker.Reentrant))
                    {
                        worker!.Work(1);
                        return invocation.CreateValueReturn(0);
                    }

                    if (invocation.MethodBase.Name == nameof(IWorker.WorkAsync))
                        return invocation.CreateValueReturn(RunAsync((int)invocation.Arguments.GetValue(0)!));

                    return invocation.CreateValueReturn(0);
                }, call => call.MethodBase is not ConstructorInfo)
                .ToObject();

            var first = worker.WorkAsync(3);
            await firstEntered.Task;

            var second = Task.Run(() => worker.WorkAsync(4));
            await Task.Delay(30);
            Assert.False(second.IsCompleted);

            releaseFirst.SetResult();
            var results = await Task.WhenAll(first, second);

            Assert.Equal(1, maxActive);
            Assert.Equal([6, 8], results);

            var error = Assert.Throws<InvalidOperationException>(() => worker.Reentrant());
            Assert.Contains("Re-entrant", error.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task GuardBehavior_RejectsSyncAndAsyncCallsBeforeTarget()
        {
            var calls = 0;
            var error = new ArgumentException("invalid sku", "sku");

            IOrders orders = Stunt.For<IOrders>()
                .AddBehavior(new GuardBehavior(call =>
                    call.Arguments.Count > 0 && string.IsNullOrWhiteSpace(call.Arguments.GetValue(0) as string)
                        ? error
                        : null))
                .AddBehavior((call, _) =>
                {
                    calls++;
                    return call.MethodBase.Name switch
                    {
                        nameof(IOrders.TrackAsync) => call.CreateValueReturn(Task.FromResult(42)),
                        nameof(IOrders.MeasureAsync) => call.CreateValueReturn(new ValueTask<int>(7)),
                        _ => call.CreateValueReturn(1),
                    };
                }, call => call.MethodBase is not ConstructorInfo)
                .ToObject();

            var syncEx = Assert.Throws<ArgumentException>(() => orders.Count(" "));
            Assert.Same(error, syncEx);
            Assert.Equal(0, calls);

            var faultedTask = orders.TrackAsync("");
            Assert.True(faultedTask.IsFaulted);
            Assert.Equal(0, calls);
            await Assert.ThrowsAsync<ArgumentException>(() => faultedTask);

            var faultedValueTask = orders.MeasureAsync("");
            Assert.True(faultedValueTask.IsFaulted);
            Assert.Equal(0, calls);
            await Assert.ThrowsAsync<ArgumentException>(() => faultedValueTask.AsTask());

            Assert.Equal(1, orders.Count("abc"));
            Assert.Equal(42, await orders.TrackAsync("abc"));
            Assert.Equal(7, await orders.MeasureAsync("abc"));
            Assert.Equal(3, calls);
        }

        [Fact]
        public void ObservabilityBehavior_LogsMetricsAndActivitiesWithNet10Logging()
        {
            Assert.StartsWith("10.0.", typeof(LoggerFactory).Assembly.GetName().Version?.ToString());

            var logs = new List<(LogLevel Level, EventId EventId, string Message)>();
            using var loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(new ListLoggerProvider(logs)));
            var logger = loggerFactory.CreateLogger<ExtensionsTests>();

            var meterName = "Extensions.Acceptance." + Guid.NewGuid().ToString("N");
            using var meter = new Meter(meterName);
            var samples = new ConcurrentBag<(string Name, double Value, KeyValuePair<string, object?>[] Tags)>();
            using var meterListener = new MeterListener();
            meterListener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter == meter)
                    listener.EnableMeasurementEvents(instrument);
            };
            meterListener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) =>
                samples.Add((instrument.Name, measurement, tags.ToArray())));
            meterListener.Start();

            var sourceName = ObservabilityBehavior.Source.Name;
            var activities = new ConcurrentBag<Activity>();
            using var activityListener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == sourceName,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity => activities.Add(activity),
            };
            ActivitySource.AddActivityListener(activityListener);

            var behavior = new ObservabilityBehavior(logger, meter).WithArguments();
            IOrders orders = Stunt.For<IOrders>()
                .AddBehavior(behavior)
                .AddBehavior((call, _) => call.CreateValueReturn(9), call => call.MethodBase is not ConstructorInfo)
                .ToObject();

            Assert.Equal(9, orders.Count("sku-1"));

            var sample = Assert.Single(samples, s => s.Tags.Any(t => t.Key == "stunts.member" && Equals(t.Value, nameof(IOrders.Count))));
            Assert.Equal("stunts.invocation.duration", sample.Name);

            var activity = Assert.Single(activities, a => a.OperationName == nameof(IOrders.Count));
            Assert.Equal(ActivityStatusCode.Ok, activity.Status);
            Assert.Equal("sku-1", activity.GetTagItem("stunts.argument.sku"));

            var entry = Assert.Single(logs, l => l.Message.Contains(nameof(IOrders.Count), StringComparison.Ordinal));
            Assert.Equal(ObservabilityBehavior.StuntInvocation, entry.EventId);
            Assert.Contains("ok", entry.Message, StringComparison.Ordinal);
            Assert.Contains("sku=sku-1", entry.Message, StringComparison.Ordinal);
        }

        [Fact]
        public async Task DataAnnotationsBehavior_ValidatesSyncAndAsyncCallsBeforeTarget()
        {
            var calls = 0;
            IAccount account = Stunt.For<IAccount>()
                .AddBehavior<DataAnnotationsBehavior>()
                .AddBehavior((call, _) =>
                {
                    calls++;
                    return call.MethodBase.Name switch
                    {
                        nameof(IAccount.UpdateAsync) => call.CreateValueReturn(Task.FromResult(1)),
                        nameof(IAccount.CheckAsync) => call.CreateValueReturn(new ValueTask<int>(2)),
                        _ => call.CreateValueReturn((object?)null),
                    };
                }, call => call.MethodBase is not ConstructorInfo)
                .ToObject();

            Assert.Throws<ValidationException>(() => account.Email = "   ");
            Assert.Throws<ValidationException>(() => account.Rename("a", 1));
            Assert.Throws<ValidationException>(() => account.Rename("ada", 20));
            Assert.Equal(0, calls);

            var faultedTask = account.UpdateAsync(" ");
            Assert.True(faultedTask.IsFaulted);
            await Assert.ThrowsAsync<ValidationException>(() => faultedTask);

            var faultedValueTask = account.CheckAsync(0);
            Assert.True(faultedValueTask.IsFaulted);
            await Assert.ThrowsAsync<ValidationException>(() => faultedValueTask.AsTask());
            Assert.Equal(0, calls);

            account.Email = "ada@example.com";
            account.Rename("ada", 5);
            Assert.Equal(1, await account.UpdateAsync("ada"));
            Assert.Equal(2, await account.CheckAsync(3));
            Assert.Equal(4, calls);
        }

        public interface ICatalog
        {
            string Get(string sku);
            Task<int> PriceAsync(string sku, CancellationToken cancellationToken);
        }

        sealed class Catalog : ICatalog
        {
            public int SyncCalls { get; private set; }
            public int TaskCalls { get; private set; }

            public string Get(string sku) => $"sku:{sku}#{++SyncCalls}";

            public Task<int> PriceAsync(string sku, CancellationToken cancellationToken)
                => Task.FromResult(100 + ++TaskCalls);
        }

        public interface IWorker
        {
            int Work(int value);
            Task<int> WorkAsync(int value);
            void Reentrant();
        }

        public interface IOrders
        {
            int Count(string sku);
            Task<int> TrackAsync(string sku);
            ValueTask<int> MeasureAsync(string sku);
        }

        public interface IAccount
        {
            [Required]
            string? Email { get; set; }

            void Rename([Required, StringLength(10, MinimumLength = 2)] string name, [Range(1, 10)] int tier);
            Task<int> UpdateAsync([Required] string name);
            ValueTask<int> CheckAsync([Range(1, 10)] int tier);
        }

        sealed class ListLoggerProvider(List<(LogLevel Level, EventId EventId, string Message)> entries) : ILoggerProvider
        {
            public ILogger CreateLogger(string categoryName) => new ListLogger(entries);
            public void Dispose() { }

            sealed class ListLogger(List<(LogLevel Level, EventId EventId, string Message)> entries) : ILogger
            {
                public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
                public bool IsEnabled(LogLevel logLevel) => true;
                public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                    => entries.Add((logLevel, eventId, formatter(state, exception)));
            }
        }
    }
}
