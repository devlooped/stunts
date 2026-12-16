using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Stunts.UnitTests
{
    public class CacheBehaviorTests
    {
        static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

        [Fact]
        public void NullCacheOrKeySelectorThrows()
        {
            var cacheException = Assert.Throws<ArgumentNullException>(() => new CacheBehavior((IMemoryCache)null!));
            Assert.Equal("cache", cacheException.ParamName);

            var keyException = Assert.Throws<ArgumentNullException>(() => new CacheBehavior((Func<IMethodInvocation, object?>)null!));
            Assert.Equal("keySelector", keyException.ParamName);
        }

        [Fact]
        public void NullArgumentsThrow()
        {
            var behavior = new CacheBehavior();
            var invocation = Call(nameof(IStore.Read), (_, c) => c.CreateValueReturn("a"), "k");

            Assert.False(behavior.AppliesTo(null!));
            Assert.Throws<ArgumentNullException>("invocation", () => behavior.Execute(null!, _ => invocation.CreateValueReturn("a")));
            Assert.Throws<ArgumentNullException>("next", () => behavior.Execute(invocation, null!));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task SameKeyInvokesTargetOnce_SyncTaskAndValueTask(bool useMemoryCache)
        {
            using var memory = useMemoryCache ? new MemoryCache(new MemoryCacheOptions()) : null;
            var behavior = memory != null ? new CacheBehavior(memory) : new CacheBehavior();
            var pipeline = new BehaviorPipeline(behavior);
            var target = new object();
            var calls = 0;

            var first = pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn("v-" + calls);
            }, "k1"));
            var second = pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn("v-" + calls);
            }, "k1"));

            Assert.Equal("v-1", first);
            Assert.Equal("v-1", second);
            Assert.Equal(1, calls);

            var task1 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(Task.FromResult(10 + calls));
            }, "k1", CancellationToken.None));
            var task2 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(Task.FromResult(10 + calls));
            }, "k1", CancellationToken.None));

            Assert.Equal(12, await task1);
            Assert.Equal(12, await task2);
            Assert.True(task2.IsCompletedSuccessfully);
            Assert.Equal(2, calls);

            var vt1 = pipeline.Execute<ValueTask<int>>(Call(target, nameof(IStore.MeasureAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(new ValueTask<int>(Task.FromResult(20 + calls)));
            }, "k1", CancellationToken.None));
            Assert.Equal(23, await vt1);

            var vt2 = pipeline.Execute<ValueTask<int>>(Call(target, nameof(IStore.MeasureAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(new ValueTask<int>(Task.FromResult(20 + calls)));
            }, "k1", CancellationToken.None));
            var vt3 = pipeline.Execute<ValueTask<int>>(Call(target, nameof(IStore.MeasureAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(new ValueTask<int>(Task.FromResult(20 + calls)));
            }, "k1", CancellationToken.None));

            Assert.True(vt2.IsCompletedSuccessfully);
            Assert.True(vt3.IsCompletedSuccessfully);
            Assert.Equal(23, await vt2);
            Assert.Equal(23, await vt3);
            Assert.Equal(3, calls);
        }

        [Fact]
        public async Task CancellationTokenIsIgnoredInDefaultKey()
        {
            var pipeline = new BehaviorPipeline(new CacheBehavior());
            var target = new object();
            var calls = 0;

            using var cts1 = new CancellationTokenSource();
            using var cts2 = new CancellationTokenSource();

            var a = await pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(Task.FromResult(42));
            }, "same", cts1.Token));

            var b = await pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(Task.FromResult(99));
            }, "same", cts2.Token));

            Assert.Equal(42, a);
            Assert.Equal(42, b);
            Assert.Equal(1, calls);

            // Also works when CancellationToken is the only parameter.
            var c1 = await pipeline.Execute<Task<int>>(Call(target, nameof(IStore.LoadAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(Task.FromResult(7));
            }, cts1.Token));
            var c2 = await pipeline.Execute<Task<int>>(Call(target, nameof(IStore.LoadAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(Task.FromResult(8));
            }, cts2.Token));

            Assert.Equal(7, c1);
            Assert.Equal(7, c2);
            Assert.Equal(2, calls);
        }

        [Fact]
        public void DifferentArgumentsInvokeTargetAgain()
        {
            var pipeline = new BehaviorPipeline(new CacheBehavior());
            var target = new object();
            var calls = 0;

            InvokeHandler handler = (_, c) =>
            {
                calls++;
                return c.CreateValueReturn((string?)c.Arguments.GetValue(0) + ":" + calls);
            };

            Assert.Equal("a:1", pipeline.Execute<string>(Call(target, nameof(IStore.Read), handler, "a")));
            Assert.Equal("b:2", pipeline.Execute<string>(Call(target, nameof(IStore.Read), handler, "b")));
            Assert.Equal("a:1", pipeline.Execute<string>(Call(target, nameof(IStore.Read), handler, "a")));
            Assert.Equal(2, calls);
        }

        [Fact]
        public void InParameterIsCachedByValue()
        {
            var behavior = new CacheBehavior();
            var pipeline = new BehaviorPipeline(behavior);
            var target = new object();
            var calls = 0;

            var call1 = Call(target, nameof(IStore.ReadIn), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn((int)c.Arguments.GetValue(0)! * 2);
            }, 5);
            Assert.True(behavior.AppliesTo(call1));
            Assert.Equal(10, pipeline.Execute<int>(call1));

            var call2 = Call(target, nameof(IStore.ReadIn), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(999);
            }, 5);
            Assert.Equal(10, pipeline.Execute<int>(call2));
            Assert.Equal(1, calls);

            var call3 = Call(target, nameof(IStore.ReadIn), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn((int)c.Arguments.GetValue(0)! * 2);
            }, 6);
            Assert.Equal(12, pipeline.Execute<int>(call3));
            Assert.Equal(2, calls);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task NullReturnValueIsCached(bool useMemoryCache)
        {
            using var memory = useMemoryCache ? new MemoryCache(new MemoryCacheOptions()) : null;
            var pipeline = new BehaviorPipeline(memory != null ? new CacheBehavior(memory) : new CacheBehavior());
            var target = new object();
            var calls = 0;

            Assert.Null(pipeline.Execute<string?>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(null, c.Arguments);
            }, "missing")));
            Assert.Null(pipeline.Execute<string?>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn("should-not-run");
            }, "missing")));
            Assert.Equal(1, calls);

            Assert.Null(await pipeline.Execute<Task<string?>>(Call(target, nameof(IStore.FindAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(Task.FromResult<string?>(null));
            }, "missing")));
            Assert.Null(await pipeline.Execute<Task<string?>>(Call(target, nameof(IStore.FindAsync), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn(Task.FromResult<string?>("should-not-run"));
            }, "missing")));
            Assert.Equal(2, calls);
        }

        [Fact]
        public void SkipsVoidNonGenericAwaitablesRefOutPropertiesRefReturnAndRefStruct()
        {
            var behavior = new CacheBehavior();
            var target = new object();

            Assert.False(behavior.AppliesTo(Call(target, nameof(IStore.Run), (_, c) => c.CreateReturn(), "a")));
            Assert.False(behavior.AppliesTo(Call(target, nameof(IStore.SaveAsync), (_, c) => c.CreateValueReturn(Task.CompletedTask), "a")));
            Assert.False(behavior.AppliesTo(Call(target, nameof(IStore.FlushAsync), (_, c) => c.CreateValueReturn(default(ValueTask)), "a")));
            Assert.False(behavior.AppliesTo(Call(target, nameof(IStore.TryRef), (_, c) => c.CreateValueReturn(true, 1), 1)));
            Assert.False(behavior.AppliesTo(Call(target, nameof(IStore.TryOut), (_, c) => c.CreateValueReturn(true, "a", 1), "a", 0)));
            Assert.False(behavior.AppliesTo(Call(target, "get_" + nameof(IStore.Name), (_, c) => c.CreateValueReturn("n"))));
            Assert.False(behavior.AppliesTo(Call(target, nameof(IStore.RefReturn), (_, c) => c.CreateValueReturn(Ref.Create(1)))));
            Span<int> span = default;
            var spanRef = new SpanRef<int>(ref span);
            Assert.False(behavior.AppliesTo(Call(target, nameof(IStore.SpanArg), (_, c) => c.CreateValueReturn(1), spanRef)));
            Assert.False(behavior.AppliesTo(Call(target, nameof(IStore.InSpanArg), (_, c) => c.CreateValueReturn(1), spanRef)));
            Assert.False(behavior.AppliesTo(Call(target, nameof(IStore.SpanReturn), (_, c) => c.CreateValueReturn(spanRef))));

            var ctor = typeof(object).GetConstructor(Type.EmptyTypes)!;
            Assert.False(behavior.AppliesTo(MethodInvocation.Create(target, ctor, (_, c) => c.CreateValueReturn(target))));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ConcurrentSyncCallersShareOneExecution(bool useMemoryCache)
        {
            using var memory = useMemoryCache ? new MemoryCache(new MemoryCacheOptions()) : null;
            var pipeline = new BehaviorPipeline(memory != null ? new CacheBehavior(memory) : new CacheBehavior());
            var target = new object();
            var calls = 0;
            using var entered = new ManualResetEventSlim();
            using var release = new ManualResetEventSlim();
            using var start = new Barrier(5);

            var tasks = Enumerable.Range(0, 4).Select(_ => Dedicated(() =>
            {
                Assert.True(start.SignalAndWait(WaitTimeout));
                return pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
                {
                    var n = Interlocked.Increment(ref calls);
                    entered.Set();
                    Assert.True(release.Wait(WaitTimeout));
                    return c.CreateValueReturn("val-" + n);
                }, "shared"));
            })).ToArray();

            Assert.True(start.SignalAndWait(WaitTimeout));
            Assert.True(entered.Wait(WaitTimeout));
            release.Set();

            var results = await Task.WhenAll(tasks).WaitAsync(WaitTimeout);
            Assert.All(results, result => Assert.Equal("val-1", result));
            Assert.Equal(1, calls);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ConcurrentAsyncCallersShareOneExecutionWithoutBlocking(bool useMemoryCache)
        {
            using var memory = useMemoryCache ? new MemoryCache(new MemoryCacheOptions()) : null;
            var pipeline = new BehaviorPipeline(memory != null ? new CacheBehavior(memory) : new CacheBehavior());
            var target = new object();
            var calls = 0;
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            InvokeHandler taskHandler = (_, c) =>
            {
                Interlocked.Increment(ref calls);
                return c.CreateValueReturn(gate.Task);
            };

            // Both callers run on the same thread without blocking: follower gets a pending Task<int>.
            var first = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), taskHandler, "k", CancellationToken.None));
            var second = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), taskHandler, "k", CancellationToken.None));

            Assert.False(first.IsCompleted);
            Assert.False(second.IsCompleted);
            Assert.Equal(1, calls);

            gate.SetResult(77);
            Assert.Equal(77, await first);
            Assert.Equal(77, await second);
            Assert.Equal(1, calls);

            // Same non-blocking coalescing for ValueTask<T>.
            var vtGate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            InvokeHandler vtHandler = (_, c) =>
            {
                Interlocked.Increment(ref calls);
                return c.CreateValueReturn(new ValueTask<int>(vtGate.Task));
            };

            var vt1 = pipeline.Execute<ValueTask<int>>(Call(target, nameof(IStore.MeasureAsync), vtHandler, "k", CancellationToken.None));
            var vt2 = pipeline.Execute<ValueTask<int>>(Call(target, nameof(IStore.MeasureAsync), vtHandler, "k", CancellationToken.None));

            Assert.False(vt1.IsCompleted);
            Assert.False(vt2.IsCompleted);
            Assert.Equal(2, calls);

            vtGate.SetResult(88);
            Assert.Equal(88, await vt1);
            Assert.Equal(88, await vt2);
            Assert.Equal(2, calls);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ConcurrentAsyncCallersCoalescingOnCanceledAndFaultedOcePreserveCompletionState(bool useMemoryCache)
        {
            using var memory = useMemoryCache ? new MemoryCache(new MemoryCacheOptions()) : null;
            var pipeline = new BehaviorPipeline(memory != null ? new CacheBehavior(memory) : new CacheBehavior());
            var target = new object();
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            // Coalescing on a canceled Task<int> with signaled token preserves IsCanceled.
            var taskCalls = 0;
            var cancelTaskGate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            InvokeHandler cancelTaskHandler = (_, c) =>
            {
                Interlocked.Increment(ref taskCalls);
                return c.CreateValueReturn(cancelTaskGate.Task);
            };

            var t1 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), cancelTaskHandler, "cancel-task", CancellationToken.None));
            var t2 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), cancelTaskHandler, "cancel-task", CancellationToken.None));
            Assert.False(t1.IsCompleted);
            Assert.False(t2.IsCompleted);
            Assert.Equal(1, taskCalls);

            cancelTaskGate.SetCanceled(cts.Token);
            var t1Ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t1);
            var t2Ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => t2);
            Assert.True(t1.IsCanceled);
            Assert.False(t1.IsFaulted);
            Assert.Equal(cts.Token, t1Ex.CancellationToken);
            Assert.True(t2.IsCanceled);
            Assert.False(t2.IsFaulted);
            Assert.Equal(cts.Token, t2Ex.CancellationToken);

            // Coalescing on a canceled ValueTask<int> without signaled token preserves IsCanceled.
            var vtCalls = 0;
            var cancelVtGate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            InvokeHandler cancelVtHandler = (_, c) =>
            {
                Interlocked.Increment(ref vtCalls);
                return c.CreateValueReturn(new ValueTask<int>(cancelVtGate.Task));
            };

            var vt1 = pipeline.Execute<ValueTask<int>>(Call(target, nameof(IStore.MeasureAsync), cancelVtHandler, "cancel-vt", CancellationToken.None));
            var vt2 = pipeline.Execute<ValueTask<int>>(Call(target, nameof(IStore.MeasureAsync), cancelVtHandler, "cancel-vt", CancellationToken.None));
            Assert.False(vt1.IsCompleted);
            Assert.False(vt2.IsCompleted);
            Assert.Equal(1, vtCalls);

            cancelVtGate.SetCanceled();
            var vt1Task = vt1.AsTask();
            var vt2Task = vt2.AsTask();
            var vt1Ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vt1Task);
            var vt2Ex = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vt2Task);
            Assert.True(vt1Task.IsCanceled);
            Assert.False(vt1Task.IsFaulted);
            Assert.Equal(CancellationToken.None, vt1Ex.CancellationToken);
            Assert.True(vt2Task.IsCanceled);
            Assert.False(vt2Task.IsFaulted);
            Assert.Equal(CancellationToken.None, vt2Ex.CancellationToken);

            // Coalescing on a faulted OperationCanceledException Task<int> preserves IsFaulted (not IsCanceled).
            var faultCalls = 0;
            var faultOceGate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            InvokeHandler faultOceHandler = (_, c) =>
            {
                Interlocked.Increment(ref faultCalls);
                return c.CreateValueReturn(faultOceGate.Task);
            };

            var f1 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), faultOceHandler, "fault-oce", CancellationToken.None));
            var f2 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), faultOceHandler, "fault-oce", CancellationToken.None));
            Assert.False(f1.IsCompleted);
            Assert.False(f2.IsCompleted);
            Assert.Equal(1, faultCalls);

            var faultOce = new OperationCanceledException("fault", cts.Token);
            faultOceGate.SetException(faultOce);
            Assert.Same(faultOce, await Assert.ThrowsAsync<OperationCanceledException>(() => f1));
            Assert.Same(faultOce, await Assert.ThrowsAsync<OperationCanceledException>(() => f2));
            Assert.True(f1.IsFaulted);
            Assert.False(f1.IsCanceled);
            Assert.True(f2.IsFaulted);
            Assert.False(f2.IsCanceled);

            // Canceled and faulted outcomes stay uncached by default.
            var retry = await pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                Interlocked.Increment(ref taskCalls);
                return c.CreateValueReturn(Task.FromResult(123));
            }, "cancel-task", CancellationToken.None));
            Assert.Equal(123, retry);
            Assert.Equal(2, taskCalls);
        }

        [Fact]
        public async Task ConcurrentCallersForDifferentKeysRunInParallel()
        {
            var pipeline = new BehaviorPipeline(new CacheBehavior());
            var target = new object();
            using var bothEntered = new Barrier(2);

            var first = Dedicated(() => pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                Assert.True(bothEntered.SignalAndWait(WaitTimeout));
                return c.CreateValueReturn("a");
            }, "k1")));

            var second = Dedicated(() => pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                Assert.True(bothEntered.SignalAndWait(WaitTimeout));
                return c.CreateValueReturn("b");
            }, "k2")));

            var results = await Task.WhenAll(first, second).WaitAsync(WaitTimeout);
            Assert.Equal("a", results[0]);
            Assert.Equal("b", results[1]);
        }

        [Fact]
        public async Task FailuresStayUncachedByDefault_AndFollowersObserveFailure()
        {
            var pipeline = new BehaviorPipeline(new CacheBehavior());
            var target = new object();
            var syncCalls = 0;

            var boom = new InvalidOperationException("boom");
            var thrown = Assert.Throws<InvalidOperationException>(() =>
                pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
                {
                    syncCalls++;
                    return c.CreateExceptionReturn(boom);
                }, "k")));
            Assert.Same(boom, thrown);

            var recovered = pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                syncCalls++;
                return c.CreateValueReturn("ok");
            }, "k"));
            Assert.Equal("ok", recovered);
            Assert.Equal(2, syncCalls);

            // Async fault with concurrent follower: both observe failure, then next call retries and succeeds.
            var asyncCalls = 0;
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            InvokeHandler faultHandler = (_, c) =>
            {
                Interlocked.Increment(ref asyncCalls);
                return c.CreateValueReturn(gate.Task);
            };

            var t1 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), faultHandler, "f", CancellationToken.None));
            var t2 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), faultHandler, "f", CancellationToken.None));

            var asyncBoom = new IOException("net");
            gate.SetException(asyncBoom);

            Assert.Same(asyncBoom, await Assert.ThrowsAsync<IOException>(() => t1));
            Assert.Same(asyncBoom, await Assert.ThrowsAsync<IOException>(() => t2));
            Assert.Equal(1, asyncCalls);

            // Subsequent call retries and caches the success.
            var t3 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                Interlocked.Increment(ref asyncCalls);
                return c.CreateValueReturn(Task.FromResult(5));
            }, "f", CancellationToken.None));
            Assert.Equal(5, await t3);
            Assert.Equal(2, asyncCalls);

            var t4 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                Interlocked.Increment(ref asyncCalls);
                return c.CreateValueReturn(Task.FromResult(999));
            }, "f", CancellationToken.None));
            Assert.Equal(5, await t4);
            Assert.Equal(2, asyncCalls);

            // Canceled task stays uncached too.
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var canceled = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
                c.CreateValueReturn(Task.FromCanceled<int>(cts.Token)), "c", cts.Token));
            Assert.True(canceled.IsCanceled);
            await Assert.ThrowsAsync<TaskCanceledException>(() => canceled);

            var afterCancel = await pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
                c.CreateValueReturn(Task.FromResult(11)), "c", CancellationToken.None));
            Assert.Equal(11, afterCancel);

            // Null awaitable fails cleanly and does not poison the cache.
            Assert.Throws<InvalidOperationException>(() =>
            {
                _ = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
                    c.CreateValueReturn(default(Task<int>)), "nulltask", CancellationToken.None));
            });

            var afterNull = await pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
                c.CreateValueReturn(Task.FromResult(12)), "nulltask", CancellationToken.None));
            Assert.Equal(12, afterNull);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task OptInFailureCachingCachesMatchingExceptionsOnly(bool useMemoryCache)
        {
            using var memory = useMemoryCache ? new MemoryCache(new MemoryCacheOptions()) : null;
            Func<Exception, bool> predicate = ex => ex is KeyNotFoundException;
            var behavior = memory != null
                ? new CacheBehavior(memory, cacheException: predicate)
                : new CacheBehavior(null, predicate);
            var pipeline = new BehaviorPipeline(behavior);
            var target = new object();

            var missingCalls = 0;
            var missing = new KeyNotFoundException("gone");
            var first = Assert.Throws<KeyNotFoundException>(() =>
                pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
                {
                    missingCalls++;
                    return c.CreateExceptionReturn(missing);
                }, "m")));
            var second = Assert.Throws<KeyNotFoundException>(() =>
                pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
                {
                    missingCalls++;
                    return c.CreateValueReturn("should-not-run");
                }, "m")));
            Assert.Same(missing, first);
            Assert.Same(missing, second);
            Assert.Equal(1, missingCalls);

            // Non-matching exception is not cached.
            var ioCalls = 0;
            Assert.Throws<IOException>(() =>
                pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
                {
                    ioCalls++;
                    return c.CreateExceptionReturn(new IOException());
                }, "io")));
            Assert.Equal("ok", pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                ioCalls++;
                return c.CreateValueReturn("ok");
            }, "io")));
            Assert.Equal(2, ioCalls);

            // Async opt-in failure caching returns a faulted Task<T> / ValueTask<T>.
            var asyncCalls = 0;
            var asyncMissing = new KeyNotFoundException("async-gone");
            var t1 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                asyncCalls++;
                return c.CreateValueReturn(Task.FromException<int>(asyncMissing));
            }, "am", CancellationToken.None));
            Assert.Same(asyncMissing, await Assert.ThrowsAsync<KeyNotFoundException>(() => t1));

            var t2 = pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                asyncCalls++;
                return c.CreateValueReturn(Task.FromResult(1));
            }, "am", CancellationToken.None));
            Assert.True(t2.IsFaulted);
            Assert.Same(asyncMissing, await Assert.ThrowsAsync<KeyNotFoundException>(() => t2));
            Assert.Equal(1, asyncCalls);

            // A method whose normal return value is an Exception is not treated as a failure.
            var returnedException = new InvalidOperationException("value");
            var exCalls = 0;
            var v1 = pipeline.Execute<Exception>(Call(target, nameof(IStore.ReturnException), (_, c) =>
            {
                exCalls++;
                return c.CreateValueReturn(returnedException);
            }, "e"));
            var v2 = pipeline.Execute<Exception>(Call(target, nameof(IStore.ReturnException), (_, c) =>
            {
                exCalls++;
                return c.CreateValueReturn(new Exception("other"));
            }, "e"));
            Assert.Same(returnedException, v1);
            Assert.Same(returnedException, v2);
            Assert.Equal(1, exCalls);
        }

        [Fact]
        public void CustomKeySelectorGroupsCallsAndNullSkipsCaching()
        {
            var behavior = new CacheBehavior(keySelector: call =>
            {
                var arg = (string?)call.Arguments.GetValue(0);
                return arg == "bypass" ? null : arg?.ToUpperInvariant();
            });
            var pipeline = new BehaviorPipeline(behavior);
            var target = new object();
            var calls = 0;

            InvokeHandler handler = (_, c) =>
            {
                calls++;
                return c.CreateValueReturn("r-" + calls);
            };

            Assert.Equal("r-1", pipeline.Execute<string>(Call(target, nameof(IStore.Read), handler, "abc")));
            Assert.Equal("r-1", pipeline.Execute<string>(Call(target, nameof(IStore.Read), handler, "ABC")));
            Assert.Equal(1, calls);

            Assert.Equal("r-2", pipeline.Execute<string>(Call(target, nameof(IStore.Read), handler, "bypass")));
            Assert.Equal("r-3", pipeline.Execute<string>(Call(target, nameof(IStore.Read), handler, "bypass")));
            Assert.Equal(3, calls);
        }

        [Fact]
        public void MemoryCacheMode_AppliesConfigureEntry_ExposesValue_AndRespectsInvalidation()
        {
            using var memory = new MemoryCache(new MemoryCacheOptions { SizeLimit = 10 });
            using var cts = new CancellationTokenSource();
            var behavior = new CacheBehavior(
                memory,
                keySelector: call => "item:" + call.Arguments.GetValue(0),
                configureEntry: (_, entry) =>
                {
                    entry.Size = 1;
                    entry.AddExpirationToken(new CancellationChangeToken(cts.Token));
                });
            var pipeline = new BehaviorPipeline(behavior);
            var target = new object();
            var calls = 0;

            InvokeHandler handler = (_, c) =>
            {
                calls++;
                return c.CreateValueReturn("v-" + calls);
            };

            Assert.Equal("v-1", pipeline.Execute<string>(Call(target, nameof(IStore.Read), handler, "42")));
            Assert.True(memory.TryGetValue("item:42", out string? raw));
            Assert.Equal("v-1", raw);

            // External removal invalidates the cache.
            memory.Remove("item:42");
            Assert.Equal("v-2", pipeline.Execute<string>(Call(target, nameof(IStore.Read), handler, "42")));
            Assert.Equal(2, calls);

            // Change token invalidates the cache.
            cts.Cancel();
            Assert.Equal("v-3", pipeline.Execute<string>(Call(target, nameof(IStore.Read), handler, "42")));
            Assert.Equal(3, calls);
        }

        [Fact]
        public void MemoryCacheMode_ThrowingConfigureEntry_DoesNotCommitOrLeaveStuckLock()
        {
            using var memory = new MemoryCache(new MemoryCacheOptions());
            var failConfigure = true;
            var behavior = new CacheBehavior(
                memory,
                keySelector: call => "k:" + call.Arguments.GetValue(0),
                configureEntry: (_, _) =>
                {
                    if (failConfigure)
                    {
                        failConfigure = false;
                        throw new InvalidOperationException("bad entry");
                    }
                });
            var pipeline = new BehaviorPipeline(behavior);
            var target = new object();
            var calls = 0;

            Assert.Throws<InvalidOperationException>(() =>
                pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
                {
                    calls++;
                    return c.CreateValueReturn("v1");
                }, "1")));

            Assert.False(memory.TryGetValue("k:1", out _));
            Assert.Equal("v2", pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                calls++;
                return c.CreateValueReturn("v2");
            }, "1")));
            Assert.Equal(2, calls);
        }

        [Fact]
        public async Task MemoryCacheMode_SharedAcrossBehaviorsCoalescesStampede()
        {
            using var memory = new MemoryCache(new MemoryCacheOptions());
            var first = new BehaviorPipeline(new CacheBehavior(memory));
            var second = new BehaviorPipeline(new CacheBehavior(memory));
            var calls = 0;
            var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);

            InvokeHandler handler = (_, c) =>
            {
                Interlocked.Increment(ref calls);
                return c.CreateValueReturn(gate.Task);
            };

            var t1 = first.Execute<Task<int>>(Call(new object(), nameof(IStore.CountAsync), handler, "shared", CancellationToken.None));
            var t2 = second.Execute<Task<int>>(Call(new object(), nameof(IStore.CountAsync), handler, "shared", CancellationToken.None));

            Assert.Equal(1, calls);
            gate.SetResult(55);

            Assert.Equal(55, await t1);
            Assert.Equal(55, await t2);
        }

        [Fact]
        public void MemoizationMode_IsolatesTargetsEvenWhenBehaviorInstanceIsShared()
        {
            var shared = new CacheBehavior();
            var pipeline = new BehaviorPipeline(shared);
            var first = new object();
            var second = new object();
            var calls = 0;

            InvokeHandler handler = (_, c) =>
            {
                calls++;
                return c.CreateValueReturn("v-" + calls);
            };

            Assert.Equal("v-1", pipeline.Execute<string>(Call(first, nameof(IStore.Read), handler, "k")));
            Assert.Equal("v-2", pipeline.Execute<string>(Call(second, nameof(IStore.Read), handler, "k")));
            Assert.Equal("v-1", pipeline.Execute<string>(Call(first, nameof(IStore.Read), handler, "k")));
            Assert.Equal("v-2", pipeline.Execute<string>(Call(second, nameof(IStore.Read), handler, "k")));
            Assert.Equal(2, calls);
        }

        [Fact]
        public void MemoizationMode_DroppingTargetReleasesEntries()
        {
            var behavior = new CacheBehavior();
            var (targetRef, valueRef) = PopulateAndDrop(behavior);

            for (var i = 0; i < 5 && (targetRef.IsAlive || valueRef.IsAlive); i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            Assert.False(targetRef.IsAlive);
            Assert.False(valueRef.IsAlive);
            GC.KeepAlive(behavior);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (WeakReference Target, WeakReference Value) PopulateAndDrop(CacheBehavior behavior)
        {
            var target = new object();
            var value = new string("payload".ToCharArray());
            var pipeline = new BehaviorPipeline(behavior);

            Assert.Same(value, pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) => c.CreateValueReturn(value), "k")));
            return (new WeakReference(target), new WeakReference(value));
        }

        [Fact]
        public void Clone_CreatesFreshMemoStore_AndKeepsSharedMemoryCache()
        {
            var memo = new CacheBehavior();
            var memoClone = memo.Clone();
            var target = new object();
            var calls = 0;

            var p1 = new BehaviorPipeline(memo);
            var p2 = new BehaviorPipeline(memoClone);

            InvokeHandler handler = (_, c) =>
            {
                calls++;
                return c.CreateValueReturn("v-" + calls);
            };

            Assert.Equal("v-1", p1.Execute<string>(Call(target, nameof(IStore.Read), handler, "k")));
            Assert.Equal("v-2", p2.Execute<string>(Call(target, nameof(IStore.Read), handler, "k")));
            Assert.Equal(2, calls);

            using var memory = new MemoryCache(new MemoryCacheOptions());
            var cached = new CacheBehavior(memory);
            var cachedClone = cached.Clone();
            var mp1 = new BehaviorPipeline(cached);
            var mp2 = new BehaviorPipeline(cachedClone);

            Assert.Equal("v-3", mp1.Execute<string>(Call(target, nameof(IStore.Read), handler, "k")));
            Assert.Equal("v-3", mp2.Execute<string>(Call(target, nameof(IStore.Read), handler, "k")));
            Assert.Equal(3, calls);
        }

        [Fact]
        public void ReentrantSyncCallForSameKeyThrows_WhileDifferentKeySucceeds()
        {
            var pipeline = new BehaviorPipeline(new CacheBehavior());
            var target = new object();

            // Re-entering the same key synchronously throws instead of deadlocking.
            var exception = Assert.Throws<InvalidOperationException>(() =>
                pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
                    c.CreateValueReturn(pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c2) => c2.CreateValueReturn("inner"), "same"))), "same")));
            Assert.Contains("Re-entrant", exception.Message, StringComparison.Ordinal);

            // In-flight entry was cleaned up, so a later call succeeds.
            Assert.Equal("ok", pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) => c.CreateValueReturn("ok"), "same")));

            // Recursive calls with different keys (e.g. Fibonacci) succeed and memoize.
            var fibCalls = 0;
            int Fib(int n) => pipeline.Execute<int>(Call(target, nameof(IStore.Compute), (_, c) =>
            {
                fibCalls++;
                var value = (int)c.Arguments.GetValue(0)!;
                return c.CreateValueReturn(value <= 1 ? value : Fib(value - 1) + Fib(value - 2));
            }, n));

            Assert.Equal(55, Fib(10));
            Assert.Equal(11, fibCalls);
        }

        [Fact]
        public async Task SitsInsideRetry_FailedAttemptIsNotCached_LaterSuccessIsCached()
        {
            var retry = new RetryBehavior();
            var cache = new CacheBehavior();
            var pipeline = new BehaviorPipeline(retry, cache);
            var target = new object();

            // Sync retry
            var syncAttempts = 0;
            var syncResult = pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                syncAttempts++;
                return syncAttempts < 3
                    ? c.CreateExceptionReturn(new IOException("transient"))
                    : c.CreateValueReturn("sync-ok");
            }, "r1"));
            Assert.Equal("sync-ok", syncResult);
            Assert.Equal(3, syncAttempts);

            // Second call hits cache directly.
            Assert.Equal("sync-ok", pipeline.Execute<string>(Call(target, nameof(IStore.Read), (_, c) =>
            {
                syncAttempts++;
                return c.CreateValueReturn("unexpected");
            }, "r1")));
            Assert.Equal(3, syncAttempts);

            // Async retry
            var asyncAttempts = 0;
            var asyncResult = await pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                asyncAttempts++;
                return asyncAttempts < 3
                    ? c.CreateValueReturn(Task.FromException<int>(new IOException("transient")))
                    : c.CreateValueReturn(Task.FromResult(99));
            }, "r2", CancellationToken.None));
            Assert.Equal(99, asyncResult);
            Assert.Equal(3, asyncAttempts);

            var cachedAsync = await pipeline.Execute<Task<int>>(Call(target, nameof(IStore.CountAsync), (_, c) =>
            {
                asyncAttempts++;
                return c.CreateValueReturn(Task.FromResult(1));
            }, "r2", CancellationToken.None));
            Assert.Equal(99, cachedAsync);
            Assert.Equal(3, asyncAttempts);
        }

        [Fact]
        public async Task AsyncRegistryHelpers_HandleCompletedPendingAndNonCanceledOce()
        {
            Assert.Throws<ArgumentNullException>("awaitable", () => AsyncRegistry.FromOutcome(null!, ProceedOutcome.FromValue(1)));
            Assert.Throws<ArgumentNullException>("awaitable", () => AsyncRegistry.Start(null!, Task.FromResult(ProceedOutcome.FromValue(1))));
            Assert.Throws<ArgumentNullException>("pending", () => AsyncRegistry.Start(typeof(Task<int>), null!));

            var vt = Assert.IsType<ValueTask<int>>(AsyncRegistry.FromOutcome(typeof(ValueTask<int>), ProceedOutcome.FromValue(7)));
            Assert.True(vt.IsCompletedSuccessfully);
            Assert.Equal(7, await vt);

            // OperationCanceledException with a non-canceled token faults instead of throwing ArgumentOutOfRangeException.
            var manualOce = new OperationCanceledException("manual");
            var faulted = Assert.IsType<Task<int>>(AsyncRegistry.FromOutcome(typeof(Task<int>), ProceedOutcome.FromException(manualOce)));
            Assert.True(faulted.IsFaulted);
            Assert.Same(manualOce, await Assert.ThrowsAsync<OperationCanceledException>(() => faulted));

            var pending = new TaskCompletionSource<ProceedOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            var started = Assert.IsType<ValueTask<int>>(AsyncRegistry.Start(typeof(ValueTask<int>), pending.Task));
            Assert.False(started.IsCompleted);
            pending.SetResult(ProceedOutcome.FromValue(42));
            Assert.Equal(42, await started);
        }

        static Task<T> Dedicated<T>(Func<T> func)
            => Task.Factory.StartNew(func, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        static IMethodInvocation Call(string name, InvokeHandler implementation, params object?[] args)
            => Call(new object(), name, implementation, args);

        static IMethodInvocation Call(object target, string name, InvokeHandler implementation, params object?[] args)
        {
            var method = typeof(IStore).GetMethod(name)!;
            var parameters = method.GetParameters();
            var arguments = new Argument[parameters.Length];
            for (var i = 0; i < parameters.Length; i++)
                arguments[i] = new ObjectArgument(parameters[i], args[i]);

            return new MethodInvocation(target, method, implementation, new ArgumentCollection(arguments));
        }

        sealed class RetryBehavior : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
                => invocation.Proceed(next, async (outcome, again) =>
                {
                    while (outcome.Exception is IOException)
                        outcome = await again();
                    return outcome;
                });
        }

        interface IStore
        {
            string Name { get; }

            string? Read(string key);

            int Compute(int n);

            int ReadIn(in int value);

            void Run(string key);

            bool TryRef(ref int value);

            bool TryOut(string key, out int value);

            ref int RefReturn();

            int SpanArg(Span<int> span);

            int InSpanArg(in Span<int> span);

            Span<int> SpanReturn();

            Exception ReturnException(string key);

            Task SaveAsync(string key);

            ValueTask FlushAsync(string key);

            Task<int> LoadAsync(CancellationToken cancellationToken);

            Task<int> CountAsync(string key, CancellationToken cancellationToken);

            ValueTask<int> MeasureAsync(string key, CancellationToken cancellationToken);

            Task<string?> FindAsync(string key);
        }
    }
}
