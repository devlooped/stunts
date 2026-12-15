#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Xunit;

namespace Stunts.Scenarios.Caching
{
    /// <summary>
    /// CacheBehavior memoizes per stunt by default or caches in an IMemoryCache,
    /// coalesces concurrent callers, unwraps Task/ValueTask results, and skips void/ref/out members.
    /// </summary>
    public class Test : IRunnable
    {
        public void Run()
        {
            Memoization_CachesSyncTaskAndValueTask_AndIgnoresCancellationToken().GetAwaiter().GetResult();
            Memoization_SkipsVoidRefOutAndPropertyGetters_AndCachesInParameters();
            Memoization_SecondStuntFromBuilderDoesNotSeeFirstStuntEntries();
            MemoryCache_SharesEntriesAcrossStunts_AndHonorsConfigureEntryAndRemoval();
            ConcurrentAsyncCallers_ShareSingleTargetExecution().GetAwaiter().GetResult();
            RetryOutsideCache_DoesNotCacheFailedAttempt_CachesRetrySuccess().GetAwaiter().GetResult();
        }

        public async Task Memoization_CachesSyncTaskAndValueTask_AndIgnoresCancellationToken()
        {
            var target = new Catalog();
            ICatalog catalog = Stunt.For<ICatalog>()
                .AddBehavior<CacheBehavior>()
                .AddBehavior(new TargetBehavior(target))
                .ToObject();

            Assert.Equal("sku:a#1", catalog.Get("a"));
            Assert.Equal("sku:a#1", catalog.Get("a"));
            Assert.Equal("sku:b#2", catalog.Get("b"));
            Assert.Equal(2, target.SyncCalls);

            using var cts1 = new CancellationTokenSource();
            using var cts2 = new CancellationTokenSource();

            Assert.Equal(101, await catalog.PriceAsync("a", cts1.Token));
            Assert.Equal(101, await catalog.PriceAsync("a", cts2.Token));
            Assert.Equal(1, target.TaskCalls);

            Assert.Equal(201, await catalog.StockAsync("a", cts1.Token));
            Assert.Equal(201, await catalog.StockAsync("a", cts2.Token));
            Assert.Equal(1, target.ValueTaskCalls);
        }

        public void Memoization_SkipsVoidRefOutAndPropertyGetters_AndCachesInParameters()
        {
            var target = new Catalog();
            var inCalls = 0;
            ICatalog catalog = Stunt.For<ICatalog>()
                .AddBehavior<CacheBehavior>()
                .AddBehavior((call, _) =>
                {
                    inCalls++;
                    return call.CreateValueReturn((int)call.Arguments.GetValue(0)! * 10);
                }, call => call.MethodBase.Name == nameof(ICatalog.Scale))
                .AddBehavior(new TargetBehavior(target))
                .ToObject();

            catalog.Clear();
            catalog.Clear();
            Assert.Equal(2, target.VoidCalls);

            var count = 1;
            Assert.True(catalog.TryAdjust(ref count));
            Assert.True(catalog.TryAdjust(ref count));
            Assert.Equal(3, count);
            Assert.Equal(2, target.RefCalls);

            Assert.True(catalog.TryLookup("a", out var first));
            Assert.True(catalog.TryLookup("a", out var second));
            Assert.Equal(1, first);
            Assert.Equal(2, second);
            Assert.Equal(2, target.OutCalls);

            Assert.Equal(1, catalog.Version);
            Assert.Equal(2, catalog.Version);

            var factor = 5;
            Assert.Equal(50, catalog.Scale(in factor));
            Assert.Equal(50, catalog.Scale(in factor));
            Assert.Equal(1, inCalls);
        }

        public void Memoization_SecondStuntFromBuilderDoesNotSeeFirstStuntEntries()
        {
            var target = new Catalog();
            var builder = Stunt.Builder()
                .AddBehavior(new CacheBehavior())
                .AddBehavior(new TargetBehavior(target));

            ICatalog first = builder.Build<ICatalog>();
            ICatalog second = builder.Build<ICatalog>();

            Assert.Equal("sku:a#1", first.Get("a"));
            Assert.Equal("sku:a#2", second.Get("a"));
            Assert.Equal("sku:a#1", first.Get("a"));
            Assert.Equal("sku:a#2", second.Get("a"));
            Assert.Equal(2, target.SyncCalls);
        }

        public void MemoryCache_SharesEntriesAcrossStunts_AndHonorsConfigureEntryAndRemoval()
        {
            using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 10 });
            var target = new Catalog();
            var builder = Stunt.Builder()
                .AddBehavior(new CacheBehavior(
                    memory,
                    keySelector: call => "catalog:" + call.Arguments.GetValue(0),
                    configureEntry: (_, entry) => entry.Size = 1))
                .AddBehavior(new TargetBehavior(target));

            ICatalog first = builder.Build<ICatalog>();
            ICatalog second = builder.Build<ICatalog>();

            Assert.Equal("sku:a#1", first.Get("a"));
            Assert.Equal("sku:a#1", second.Get("a"));
            Assert.Equal(1, target.SyncCalls);

            memory.Remove("catalog:a");
            Assert.Equal("sku:a#2", second.Get("a"));
            Assert.Equal(2, target.SyncCalls);
        }

        public async Task ConcurrentAsyncCallers_ShareSingleTargetExecution()
        {
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var target = new DelayedCatalog(gate);
            ICatalog catalog = Stunt.For<ICatalog>()
                .AddBehavior(new CacheBehavior())
                .AddBehavior(new TargetBehavior(target))
                .ToObject();

            var tasks = Enumerable.Range(0, 6)
                .Select(_ => catalog.PriceAsync("hot", CancellationToken.None))
                .ToArray();

            Assert.Equal(1, target.Calls);
            gate.SetResult(42);

            Assert.All(await Task.WhenAll(tasks), value => Assert.Equal(42, value));
            Assert.Equal(1, target.Calls);
        }

        public async Task RetryOutsideCache_DoesNotCacheFailedAttempt_CachesRetrySuccess()
        {
            var target = new FlakyCatalog();
            ICatalog catalog = Stunt.For<ICatalog>()
                .AddBehavior(new RetryBehavior())
                .AddBehavior(new CacheBehavior())
                .AddBehavior(new TargetBehavior(target))
                .ToObject();

            Assert.Equal(100, await catalog.PriceAsync("flaky", CancellationToken.None));
            Assert.Equal(2, target.Calls);

            Assert.Equal(100, await catalog.PriceAsync("flaky", CancellationToken.None));
            Assert.Equal(2, target.Calls);
        }

        sealed class RetryBehavior : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => invocation.MethodBase is MethodInfo;

            public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next)
                => invocation.Proceed(next, async (outcome, again) =>
                {
                    while (outcome.Exception is IOException)
                        outcome = await again();
                    return outcome;
                });
        }

        sealed class Catalog : ICatalog
        {
            public int SyncCalls;
            public int TaskCalls;
            public int ValueTaskCalls;
            public int VoidCalls;
            public int RefCalls;
            public int OutCalls;
            int version;

            public int Version => ++version;

            public string Get(string sku) => $"sku:{sku}#{++SyncCalls}";

            public Task<int> PriceAsync(string sku, CancellationToken cancellationToken)
                => Task.FromResult(100 + ++TaskCalls);

            public ValueTask<int> StockAsync(string sku, CancellationToken cancellationToken)
                => new(Task.FromResult(200 + ++ValueTaskCalls));

            public void Clear() => VoidCalls++;

            public bool TryAdjust(ref int count)
            {
                RefCalls++;
                count++;
                return true;
            }

            public bool TryLookup(string sku, out int value)
            {
                value = ++OutCalls;
                return true;
            }

            public int Scale(in int factor) => factor * 10;
        }

        sealed class DelayedCatalog(TaskCompletionSource<int> gate) : ICatalog
        {
            int calls;

            public int Calls => Volatile.Read(ref calls);

            public int Version => 0;

            public string Get(string sku) => sku;

            public Task<int> PriceAsync(string sku, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref calls);
                return gate.Task;
            }

            public ValueTask<int> StockAsync(string sku, CancellationToken cancellationToken) => new(0);

            public void Clear() { }

            public bool TryAdjust(ref int count) => true;

            public bool TryLookup(string sku, out int value)
            {
                value = 0;
                return true;
            }

            public int Scale(in int factor) => factor;
        }

        sealed class FlakyCatalog : ICatalog
        {
            public int Calls;

            public int Version => 0;

            public string Get(string sku) => sku;

            public Task<int> PriceAsync(string sku, CancellationToken cancellationToken)
            {
                Calls++;
                return Calls == 1
                    ? Task.FromException<int>(new IOException("transient"))
                    : Task.FromResult(100);
            }

            public ValueTask<int> StockAsync(string sku, CancellationToken cancellationToken) => new(0);

            public void Clear() { }

            public bool TryAdjust(ref int count) => true;

            public bool TryLookup(string sku, out int value)
            {
                value = 0;
                return true;
            }

            public int Scale(in int factor) => factor;
        }
    }

    public interface ICatalog
    {
        int Version { get; }

        string Get(string sku);

        Task<int> PriceAsync(string sku, CancellationToken cancellationToken);

        ValueTask<int> StockAsync(string sku, CancellationToken cancellationToken);

        void Clear();

        bool TryAdjust(ref int count);

        bool TryLookup(string sku, out int value);

        int Scale(in int factor);
    }
}
