using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.UnitTests
{
    public class MemoizeBehaviorTests
    {
        [Fact]
        public void SameKey_CallsTheTargetOnce()
        {
            var calls = 0;
            var pipeline = Pipeline(new MemoizeBehavior(), new PassThrough());

            var first = pipeline.Execute<int>(Call(nameof(IStore.Read), Value(42, () => calls++), "ada"));
            var second = pipeline.Execute<int>(Call(nameof(IStore.Read), Value(42, () => calls++), "ada"));

            Assert.Equal(42, first);
            Assert.Equal(42, second);
            Assert.Equal(1, calls);
        }

        [Fact]
        public void DifferentArguments_GetDifferentEntries()
        {
            var calls = 0;
            var pipeline = Pipeline(new MemoizeBehavior(), new PassThrough());

            pipeline.Execute<int>(Call(nameof(IStore.Read), Value(1, () => calls++), "ada"));
            pipeline.Execute<int>(Call(nameof(IStore.Read), Value(2, () => calls++), "bob"));
            pipeline.Execute<int>(Call(nameof(IStore.Read), Value(1, () => calls++), "ada"));

            Assert.Equal(2, calls);
        }

        [Fact]
        public void ConcurrentCallers_ForOneKey_CallTheTargetOnce()
        {
            var entered = new ManualResetEventSlim(false);
            var release = new ManualResetEventSlim(false);
            var calls = 0;
            InvokeHandler target = (t, c) =>
            {
                Interlocked.Increment(ref calls);
                entered.Set();
                Assert.True(release.Wait(TimeSpan.FromSeconds(30)));
                return c.CreateValueReturn(7, c.Arguments);
            };
            var pipeline = Pipeline(new MemoizeBehavior(), new PassThrough());

            var results = new ConcurrentBag<int>();
            var workers = Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
                results.Add(pipeline.Execute<int>(Call(nameof(IStore.Read), target, "ada"))))).ToArray();

            Assert.True(entered.Wait(TimeSpan.FromSeconds(30)), "the target was not entered");
            Thread.Sleep(100);
            release.Set();
            Assert.True(Task.WaitAll(workers, TimeSpan.FromSeconds(30)), "callers did not finish");

            Assert.All(results, value => Assert.Equal(7, value));
            Assert.Equal(1, calls);
        }

        [Fact]
        public void VoidMember_AlwaysReachesTheTarget()
        {
            var calls = 0;
            var pipeline = Pipeline(new MemoizeBehavior(), new PassThrough());

            pipeline.Execute(Call(nameof(IStore.Run), Value(null, () => calls++), "ada"));
            pipeline.Execute(Call(nameof(IStore.Run), Value(null, () => calls++), "ada"));

            Assert.Equal(2, calls);
        }

        [Fact]
        public void RefParameterMember_AlwaysReachesTheTarget()
        {
            var method = typeof(IStore).GetMethod(nameof(IStore.Touch))!;
            var calls = 0;
            var pipeline = Pipeline(new MemoizeBehavior(), new PassThrough());

            IMethodInvocation CallRef()
                => MethodInvocation.Create(new object(), method, Value(1, () => calls++), "ada", 0);

            Assert.Equal(1, pipeline.Execute<int>(CallRef()));
            Assert.Equal(1, pipeline.Execute<int>(CallRef()));

            Assert.Equal(2, calls);
        }

        [Fact]
        public async Task AsyncMember_CachesTheSettledValue()
        {
            var calls = 0;
            var pipeline = Pipeline(new MemoizeBehavior(), new PassThrough());

            var first = await pipeline.Execute<Task<int>>(Call(nameof(IStore.CountAsync), Value(Task.FromResult(5), () => calls++), "ada"));
            var second = await pipeline.Execute<Task<int>>(Call(nameof(IStore.CountAsync), Value(Task.FromResult(5), () => calls++), "ada"));

            Assert.Equal(5, first);
            Assert.Equal(5, second);
            Assert.Equal(1, calls);
        }

        [Fact]
        public void Failure_IsNotRemembered()
        {
            var calls = 0;
            InvokeHandler target = (t, c) =>
            {
                calls++;
                return calls == 1
                    ? c.CreateExceptionReturn(new InvalidOperationException("boom"))
                    : c.CreateValueReturn(9, c.Arguments);
            };
            var pipeline = Pipeline(new MemoizeBehavior(), new PassThrough());
            var call = Call(nameof(IStore.Read), target, "ada");

            Assert.Throws<InvalidOperationException>(() => pipeline.Execute<int>(call));
            Assert.Equal(9, pipeline.Execute<int>(call));
            Assert.Equal(2, calls);
        }

        [Fact]
        public void ClonedBehavior_GivesEachStuntItsOwnEntries()
        {
            // StuntBuilder clones ICloneable behaviors per built stunt. Verify a clone starts
            // with fresh entries while the original keeps its own.
            var original = new MemoizeBehavior();
            var clone = original.Clone();

            var originalCalls = 0;
            var cloneCalls = 0;
            var originalPipeline = Pipeline(original, new PassThrough());
            var clonePipeline = Pipeline(clone, new PassThrough());
            var read = nameof(IStore.Read);

            Assert.Equal(3, originalPipeline.Execute<int>(Call(read, Value(3, () => originalCalls++), "ada")));
            Assert.Equal(3, originalPipeline.Execute<int>(Call(read, Value(3, () => originalCalls++), "ada")));
            Assert.Equal(1, originalCalls);

            // A different behavior (as a builder clone would produce) has its own entries and
            // must reach the target again for the same key.
            Assert.Equal(3, clonePipeline.Execute<int>(Call(read, Value(3, () => cloneCalls++), "ada")));
            Assert.Equal(1, cloneCalls);
        }

        [Fact]
        public void CustomKeySelector_IsUsedForEntries()
        {
            var calls = 0;
            var pipeline = Pipeline(
                new MemoizeBehavior(inv => new object?[] { ((string)inv.Arguments.GetValue(0)!).Length }),
                new PassThrough());

            pipeline.Execute<int>(Call(nameof(IStore.Read), Value(1, () => calls++), "ada"));
            pipeline.Execute<int>(Call(nameof(IStore.Read), Value(2, () => calls++), "bob"));

            Assert.Equal(1, calls);
        }

        static BehaviorPipeline Pipeline(params IStuntBehavior[] behaviors) => new(behaviors);

        static IMethodInvocation Call(string name, InvokeHandler implementation, string? argument)
            => MethodInvocation.Create(new object(), typeof(IStore).GetMethod(name)!, implementation, argument);

        static InvokeHandler Value(object? value, Action onCall)
            => (t, c) => { onCall(); return c.CreateValueReturn(value, c.Arguments); };

        sealed class PassThrough : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next)
                => next(invocation, next);
        }

        sealed class Script(Func<IMethodInvocation, IMethodReturn> execute) : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next)
                => execute(invocation);
        }

        public interface IStore
        {
            int Read(string name);

            void Run(string name);

            int Touch(string name, ref int state);

            Task<int> CountAsync(string name);
        }
    }
}
