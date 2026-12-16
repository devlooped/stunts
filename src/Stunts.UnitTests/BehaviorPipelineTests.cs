using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.UnitTests
{
    public class BehaviorPipelineTests
    {
        [Fact]
        public void WhenInvokingPipelineWithNoBehaviors_ThenInvokesTarget()
        {
            var targetCalled = false;

            var pipeline = new BehaviorPipeline();

            Action a = WhenInvokingPipelineWithNoBehaviors_ThenInvokesTarget;

            pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(),
                (target, m) => { targetCalled = true; return m.CreateReturn(); }));

            Assert.True(targetCalled);
        }

        [Fact]
        public void WhenInvokingPipeline_ThenInvokesAllBehaviorsAndTarget()
        {
            var firstCalled = false;
            var secondCalled = false;
            var targetCalled = false;

            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => { firstCalled = true; return n(m); }),
                new ExecuteHandler((m, n) => { secondCalled = true; return n(m); }));

            Action a = WhenInvokingPipeline_ThenInvokesAllBehaviorsAndTarget;

            pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(),
                (target, m) => { targetCalled = true; return m.CreateReturn(); }));

            Assert.True(firstCalled);
            Assert.True(secondCalled);
            Assert.True(targetCalled);
        }

        [Fact]
        public void WhenInvokingPipelineWithNoApplicableBehaviors_ThenInvokesTarget()
        {
            var firstCalled = false;
            var secondCalled = false;
            var targetCalled = false;

            var pipeline = new BehaviorPipeline(
                new AnonymousBehavior((m, n) => { firstCalled = true; return n(m); }, m => false),
                new AnonymousBehavior((m, n) => { secondCalled = true; return n(m); }, m => false));

            Action a = WhenInvokingPipelineWithNoApplicableBehaviors_ThenInvokesTarget;

            pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(),
                (target, m) => { targetCalled = true; return m.CreateReturn(); }));

            Assert.False(firstCalled);
            Assert.False(secondCalled);
            Assert.True(targetCalled);
        }

        [Fact]
        public void WhenInvokingPipeline_ThenSkipsNonApplicableBehaviors()
        {
            var firstCalled = false;
            var secondCalled = false;
            var targetCalled = false;

            var pipeline = new BehaviorPipeline(
                new AnonymousBehavior((m, n) => { firstCalled = true; return n(m); }),
                new AnonymousBehavior((m, n) => { secondCalled = true; return n(m); }, m => false));

            Action a = WhenInvokingPipeline_ThenInvokesAllBehaviorsAndTarget;

            pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(),
                (target, m) => { targetCalled = true; return m.CreateReturn(); }));

            Assert.True(firstCalled);
            Assert.False(secondCalled);
            Assert.True(targetCalled);
        }

        [Fact]
        public void WhenInvokingPipeline_ThenBehaviorCanShortcircuitInvocation()
        {
            var firstCalled = false;
            var secondCalled = false;
            var targetCalled = false;

            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => { firstCalled = true; return m.CreateReturn(); }),
                new ExecuteHandler((m, n) => { secondCalled = true; return n(m); }));

            Action a = WhenInvokingPipeline_ThenBehaviorCanShortcircuitInvocation;

            pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(),
                (target, m) => { targetCalled = true; return m.CreateReturn(); }));

            Assert.True(firstCalled);
            Assert.False(secondCalled);
            Assert.False(targetCalled);
        }

        [Fact]
        public void WhenInvokingPipeline_ThenBehaviorsCanPassDataWithContext()
        {
            var expected = Guid.NewGuid();
            var actual = Guid.Empty;

            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => { m.Context["guid"] = expected; return n(m); }),
                new ExecuteHandler((m, n) => { actual = (Guid)m.Context["guid"]; return n(m); }));

            Action a = WhenInvokingPipeline_ThenBehaviorsCanPassDataWithContext;

            var result = pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(), (target, m) => m.CreateReturn()));

            Assert.Equal(expected, actual);
            Assert.True(result.Context.ContainsKey("guid"));
            Assert.Equal(expected, result.Context["guid"]);
        }

        [Fact]
        public void WhenInvokingPipeline_ThenBehaviorsCanReturnValue()
        {
            var expected = new object();

            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => m.CreateValueReturn(expected)));

            Func<object?> a = NonVoidMethod;

            var result = pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo()));

            Assert.Equal(expected, result.ReturnValue);
        }

        [Fact]
        public void WhenInvokingPipeline_ThenBehaviorsCanReturnValueWithArg()
        {
            var expected = new object();

            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => m.CreateValueReturn(expected, m.Arguments)));

            Func<object, object?> a = NonVoidMethodWithArg;

            var result = pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(), expected));

            Assert.Equal(expected, result.ReturnValue);
        }

        [Fact]
        public void WhenInvokingPipeline_ThenBehaviorsCanReturnValueWithRef()
        {
            var expected = new object();
            var output = new object();

            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => m.CreateValueReturn(expected, new object(), output)));

            NonVoidMethodWithArgRefDelegate a = NonVoidMethodWithArgRef;

            var result = pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(), expected, output));

            Assert.Equal(expected, result.ReturnValue);
            Assert.Equal(output, result.Outputs.GetValue(0));
        }

        [Fact]
        public void WhenInvokingPipeline_ThenBehaviorsCanReturnException()
        {
            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => m.CreateExceptionReturn(new ArgumentException())));

            Action a = WhenInvokingPipeline_ThenBehaviorsCanReturnException;

            Assert.Throws<ArgumentException>(() => pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo()), true));
        }

        [Fact]
        public void WhenInvokingPipeline_ThenBehaviorsCanReturnValueWithOut()
        {
            var expected = new object();
            var output = new object();

            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => m.CreateValueReturn(expected, new object(), output)));

            NonVoidMethodWithArgOutDelegate a = NonVoidMethodWithArgOut;

            var result = pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(), expected, output));

            Assert.Equal(expected, result.ReturnValue);
            Assert.Equal(output, result.Outputs.GetValue(0));
        }

        [Fact]
        public void WhenInvokingPipeline_ThenBehaviorsCanReturnValueWithRefOut()
        {
            var expected = new object();
            var output = new object();
            var byref = new object();

            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => m.CreateValueReturn(expected, new object(), byref, output)));

            NonVoidMethodWithArgRefOutDelegate a = NonVoidMethodWithArgRefOut;

            var result = pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(), expected, byref, output));

            Assert.Equal(expected, result.ReturnValue);
            Assert.Equal(byref, result.Outputs.GetValue(0));
            Assert.Equal(output, result.Outputs.GetValue(1));
        }

        [Fact]
        public void CanExecutePipelineResultNoTarget()
        {
            var value = new object();

            var pipeline = new BehaviorPipeline(new ExecuteHandler((m, n) => m.CreateValueReturn(value)));

            Func<object?> f = NonVoidMethod;

            Assert.Same(value, pipeline.Execute<object>(MethodInvocation.Create(this, f.GetMethodInfo())));
        }

        [Fact]
        public void CanExecutePipelineResultWithTarget()
        {
            var value = new object();

            var pipeline = new BehaviorPipeline();

            Func<object?> f = NonVoidMethod;

            Assert.Same(value, pipeline.Execute<object>(MethodInvocation.Create(this, f.GetMethodInfo(),
                (target, m) => m.CreateValueReturn(value))));
        }

        [Fact]
        public void CanExecutePipelineNoTarget()
        {
            var pipeline = new BehaviorPipeline(new ExecuteHandler((m, n) => m.CreateReturn()));

            Action a = CanExecutePipelineNoTarget;

            pipeline.Execute(new MethodInvocation(this, a.GetMethodInfo()));
        }

        [Fact]
        public void CanExecutePipelineWithTarget()
        {
            var pipeline = new BehaviorPipeline();

            Action a = CanExecutePipelineWithTarget;

            pipeline.Execute(MethodInvocation.Create(this, a.GetMethodInfo(), (target, m) => m.CreateReturn()));
        }

        [Fact]
        public void WhenExecutingPipelineWithNoTarget_ThenThrowsIfNoBehaviorReturns()
        {
            var pipeline = new BehaviorPipeline();

            Action a = CanExecutePipelineNoTarget;

            Assert.Throws<NotImplementedException>(()
                => pipeline.Execute(MethodInvocation.Create(this, a.GetMethodInfo())));
        }

        [Fact]
        public void WhenExecutingPipeline_ThenBehaviorCanThrow()
        {
            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => m.CreateExceptionReturn(new ArgumentException())));

            Action a = WhenInvokingPipeline_ThenBehaviorsCanReturnException;

            Assert.Throws<ArgumentException>(()
                => pipeline.Execute(MethodInvocation.Create(this, a.GetMethodInfo())));
        }

        [Fact]
        public void WhenExecutingPipelineResult_ThenBehaviorCanThrow()
        {
            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => m.CreateExceptionReturn(new ArgumentException())));

            Func<object?> f = NonVoidMethod;

            Assert.Throws<ArgumentException>(()
                => pipeline.Execute<object>(MethodInvocation.Create(this, f.GetMethodInfo())));
        }

        [Fact]
        public void WhenExecutingPipelineResultWithNoTarget_ThenThrowsIfNoResult()
        {
            var pipeline = new BehaviorPipeline();

            Func<object?> f = NonVoidMethod;

            Assert.Throws<NotImplementedException>(()
                => pipeline.Execute<object>(MethodInvocation.Create(this, f.GetMethodInfo())));
        }

        [Fact]
        public void WhenSkippingBehavior_ThenBehaviorIsNotExecuted()
        {
            var pipeline = new BehaviorPipeline();

            pipeline.Behaviors.Add(new TestBehavior());

            var invocation = MethodInvocation.Create(new object(), typeof(object).GetMethod("ToString")!);
            invocation.SkipBehavior<TestBehavior>();

            Assert.Throws<NotImplementedException>(()
                => pipeline.Execute<string>(invocation));
        }

        [Fact]
        public void WhenAddingMultipleBehaviors_ThenCanOptimizeCollectionChanges()
        {
            var changes = new List<NotifyCollectionChangedAction>();

            var pipeline = new BehaviorPipeline();
            ((INotifyCollectionChanged)pipeline.Behaviors).CollectionChanged += (sender, args) => changes.Add(args.Action);

            (pipeline.Behaviors as ISupportInitialize)?.BeginInit();

            pipeline.Behaviors.Add(new TestBehavior());
            pipeline.Behaviors.Add(new TestBehavior());
            pipeline.Behaviors.Add(new TestBehavior());

            Assert.Empty(changes);

            (pipeline.Behaviors as ISupportInitialize)?.EndInit();

            Assert.Single(changes);
            Assert.Equal(NotifyCollectionChangedAction.Reset, changes[0]);
        }

        [Fact]
        public void WhenCloningBehaviors_ThenCanManipulateCopyWithoutAffectingOriginal()
        {
            var pipeline = new BehaviorPipeline();
            pipeline.Behaviors.Add(new TestBehavior());
            pipeline.Behaviors.Add(new TestBehavior());
            pipeline.Behaviors.Add(new TestBehavior());

            var clone = (IList<IStuntBehavior>)((ICloneable)pipeline.Behaviors).Clone();

            Assert.True(pipeline.Behaviors.SequenceEqual(clone));

            clone.Clear();

            Assert.NotEmpty(pipeline.Behaviors);
            Assert.Empty(clone);
        }

        [Fact]
        public async Task WhenRunningParallel_ThenCanReplaceLocalPipelineFactory()
        {
            var factory1 = new TestBehaviorPipelineFactory();
            var factory2 = new TestBehaviorPipelineFactory();
            using var barrier = new Barrier(2);

            await Task.WhenAll(
                Task.Run(() =>
                {
                    using var ambient = BehaviorPipelineFactory.UseAmbient(factory1);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(30)));
                    Assert.Same(factory1, BehaviorPipelineFactory.Default);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(30)));
                }),
                Task.Run(() =>
                {
                    using var ambient = BehaviorPipelineFactory.UseAmbient(factory2);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(30)));
                    Assert.Same(factory2, BehaviorPipelineFactory.Default);
                    Assert.True(barrier.SignalAndWait(TimeSpan.FromSeconds(30)));
                })
            );

            Assert.NotSame(factory1, BehaviorPipelineFactory.Default);
            Assert.NotSame(factory2, BehaviorPipelineFactory.Default);
        }

        [Fact]
        public void NextAcceptsASubstituteInvocationAndKeepsTheOriginalSnapshot()
        {
            var method = typeof(object).GetMethod(nameof(ToString))!;
            var original = new MethodInvocation(this, method);
            var replacement = new MethodInvocation(new object(), method);
            var calls = 0;
            var pipeline = new BehaviorPipeline();
            pipeline.Behaviors.Add(new AnonymousBehavior((call, next) =>
            {
                pipeline.Behaviors.Clear();
                next(call);
                return next(replacement);
            }));
            pipeline.Behaviors.Add(new AnonymousBehavior((call, next) =>
            {
                Assert.Same(calls++ == 0 ? original : replacement, call);
                return call.CreateValueReturn("done");
            }));

            Assert.Equal("done", pipeline.Invoke(original).ReturnValue);
            Assert.Equal(2, calls);
            Assert.Empty(pipeline.Behaviors);
        }

        [Fact]
        public void WhenBehaviorRetriesWithNext_ThenDownstreamBehaviorsRunEachTime()
        {
            var downstreamCalls = 0;
            var targetCalls = 0;

            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) =>
                {
                    var first = n(m);
                    return first.Exception != null ? n(m) : first;
                }),
                new ExecuteHandler((m, n) =>
                {
                    downstreamCalls++;
                    return n(m);
                }));

            Action a = WhenBehaviorRetriesWithNext_ThenDownstreamBehaviorsRunEachTime;
            var result = pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo(), (target, m) =>
            {
                targetCalls++;
                return targetCalls == 1
                    ? m.CreateExceptionReturn(new InvalidOperationException("transient"))
                    : m.CreateReturn();
            }), throwOnException: true);

            Assert.Null(result.Exception);
            Assert.Equal(2, targetCalls);
            Assert.Equal(2, downstreamCalls);
        }

        [Fact]
        public void WhenInvokeWithThrowOnExceptionFalse_ThenReturnsExceptionWithoutThrowing()
        {
            var expected = new InvalidOperationException("boom");
            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => m.CreateExceptionReturn(expected)));

            Action a = WhenInvokeWithThrowOnExceptionFalse_ThenReturnsExceptionWithoutThrowing;
            var result = pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo()), throwOnException: false);

            Assert.Same(expected, result.Exception);
        }

        [Fact]
        public void WhenInvokeThrowsExceptionReturn_ThenPreservesOriginalStackTrace()
        {
            static Exception CreateCapturedException()
            {
                try { ThrowOriginMarker(); }
                catch (Exception ex) { return ex; }
                throw new InvalidOperationException();
            }

            static void ThrowOriginMarker() => throw new InvalidOperationException("origin");

            var captured = CreateCapturedException();
            var pipeline = new BehaviorPipeline(
                new ExecuteHandler((m, n) => m.CreateExceptionReturn(captured)));

            Action a = WhenInvokeThrowsExceptionReturn_ThenPreservesOriginalStackTrace;
            var thrown = Assert.Throws<InvalidOperationException>(() =>
                pipeline.Invoke(MethodInvocation.Create(this, a.GetMethodInfo()), throwOnException: true));

            Assert.Same(captured, thrown);
            Assert.Contains(nameof(ThrowOriginMarker), thrown.StackTrace);
        }

        [Fact]
        public async Task WhenMutatingBehaviorsConcurrentlyWithInvoke_ThenDoesNotThrow()
        {
            var pipeline = new BehaviorPipeline();
            var method = ((Func<Task>)WhenMutatingBehaviorsConcurrentlyWithInvoke_ThenDoesNotThrow).GetMethodInfo();
            var behavior = new TestBehavior();
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));

            var writer = Task.Run(() =>
            {
                while (!cts.IsCancellationRequested)
                {
                    pipeline.Behaviors.Add(behavior);
                    pipeline.Behaviors.Remove(behavior);
                }
            });

            var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                while (!cts.IsCancellationRequested)
                    pipeline.Invoke(MethodInvocation.Create(this, method, (_, m) => m.CreateReturn()), throwOnException: true);
            })).ToArray();

            await Task.WhenAll(readers.Append(writer));
        }

        [Fact]
        public async Task WhenRecordingBehaviorRecordsConcurrently_ThenPreservesAllInvocations()
        {
            var recorder = new RecordingBehavior();
            var pipeline = new BehaviorPipeline(recorder);
            var method = ((Func<Task>)WhenRecordingBehaviorRecordsConcurrently_ThenPreservesAllInvocations).GetMethodInfo();

            const int workers = 8;
            const int perWorker = 100;
            await Task.WhenAll(Enumerable.Range(0, workers).Select(_ => Task.Run(() =>
            {
                for (var i = 0; i < perWorker; i++)
                    pipeline.Invoke(MethodInvocation.Create(this, method, (_, m) => m.CreateReturn()));
            })));

            Assert.Equal(workers * perWorker, recorder.Invocations.Count);
        }

        [Fact]
        public async Task WhenAsyncRegistryBadCastOccurs_ThenTaskFaultsInsteadOfHanging()
        {
            AsyncRegistry.Register<int>();
            var tcs = new TaskCompletionSource<ProceedOutcome>();
            var result = AsyncRegistry.Start(typeof(Task<int>), tcs.Task);
            tcs.SetResult(ProceedOutcome.FromValue("not-an-int"));

            var task = Assert.IsType<Task<int>>(result);
            await Assert.ThrowsAsync<InvalidCastException>(() => task);
        }

        class TestBehaviorPipelineFactory : IBehaviorPipelineFactory
        {
            public BehaviorPipeline CreatePipeline<TStunt>()
                => new BehaviorPipeline(new RecordingBehavior());
        }

        class TestBehavior : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => true;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                return invocation.CreateValueReturn(new object());
            }
        }

        delegate object? NonVoidMethodWithArgRefDelegate(object arg1, ref object arg2);
        delegate object? NonVoidMethodWithArgOutDelegate(object arg1, out object arg2);
        delegate object? NonVoidMethodWithArgRefOutDelegate(object arg1, ref object arg2, out object arg3);

        object? NonVoidMethod() => null;
        object? NonVoidMethodWithArg(object arg) => null;
        object? NonVoidMethodWithArgRef(object arg1, ref object arg2) => null;
        object? NonVoidMethodWithArgOut(object arg1, out object arg2) { arg2 = new object(); return null; }
        object? NonVoidMethodWithArgRefOut(object arg1, ref object arg2, out object arg3) { arg3 = new object(); return null; }
    }
}
