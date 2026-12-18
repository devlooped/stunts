#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.UnitTests
{
    /// <summary>
    /// A synchronized behavior excludes overlapping calls, holds the lock until an awaitable settles
    /// without blocking a thread while it waits, takes it for each step of an async stream, and fails
    /// a call from the flow that holds it.
    /// </summary>
    public class SynchronizedBehaviorTests : IRunnable
    {
        static readonly TimeSpan WaitTimeout = TimeSpan.FromSeconds(30);

        public void Run()
        {
            Run(dynamic: false);
            Run(dynamic: true);
        }

        void Run(bool dynamic)
        {
            using var factory = dynamic ? StuntFactory.UseAmbient(new DynamicStuntFactory()) : null;

            OverlappingSyncCalls_RunOneAtATime();
            OverlappingAsyncCalls_RunOneAtATime();
            OverlappingValueTaskCalls_RunOneAtATime();
            SameThreadAsyncCalls_QueueWithoutBlocking();
            CallerResumesAfterTheLockIsReleased();
            ReentrantCall_Throws_ThenALaterCallEnters();
            ReentrantCallAfterAwait_Fails();
            FlowAfterRelease_WaitsLikeAnyCaller();
            SameThreadSyncCallWhileAsyncIsInFlight_Waits();
            CanceledWait_DoesNotRunOrLeakTheLock();
            FailedHolder_LetsTheWaiterRun();
            NonDeferrableAwaitable_HoldsTheLockAndReturnsOutputs();
            FaultedAwaitable_PreservesTheException_AndReleases();
            CanceledAwaitable_Releases();
            NullAwaitable_Releases();
            SyncException_Releases();
            StreamConsumerCallsTheStuntBetweenSteps();
            StreamSteps_ExcludeOtherCalls();
            ReentrantCallFromStreamStep_Fails();
            SharedLock_BlocksTheOtherStunt();
            DefaultLock_DoesNotBlockTheOtherStunt();
            SyncRootIsNotLocked();
            BuilderClonesPrivateLocks();
            BuilderKeepsAnExplicitSharedLock();
        }

        public void OverlappingSyncCalls_RunOneAtATime()
        {
            var target = new GateTarget();
            var worker = Create(new SynchronizedBehavior(), target);

            Exclude(static worker => Task.FromResult(worker.Work(1)), worker, worker, target);
        }

        public void OverlappingAsyncCalls_RunOneAtATime()
        {
            var target = new GateTarget();
            var worker = Create(new SynchronizedBehavior(), target);

            Exclude(static worker => worker.WorkAsync(1), worker, worker, target);
        }

        public void OverlappingValueTaskCalls_RunOneAtATime()
        {
            var target = new GateTarget();
            var worker = Create(new SynchronizedBehavior(), target);

            Exclude(static worker => worker.WorkValueAsync(1).AsTask(), worker, worker, target);
        }

        public void SameThreadAsyncCalls_QueueWithoutBlocking()
        {
            var target = new GateTarget();
            var worker = Create(new SynchronizedBehavior(), target);

            // The second call would block the thread that started the first, which only the release
            // below completes: a blocking implementation times out here.
            var calls = Dedicated(() =>
            {
                var first = worker.WorkAsync(1);
                var second = worker.WorkValueAsync(2).AsTask();
                return (first, second, all: Task.WhenAll(first, second));
            });
            Assert.True(calls.Wait(WaitTimeout), "The second call blocked the calling thread.");
            var (first, second, all) = calls.Result;

            Assert.True(target.FirstEntered.Task.IsCompleted);
            Assert.False(second.IsCompleted);
            Assert.Equal(1, target.Entered);

            target.Release(7);
            Assert.Equal([7, 7], Await(all));
            Assert.Equal(2, target.Entered);
        }

        public void CallerResumesAfterTheLockIsReleased()
        {
            Resume(
                static worker => worker.WorkAsync(1),
                static (invocation, hold) => invocation.MethodBase.Name == nameof(IWorker.WorkAsync)
                    ? invocation.CreateValueReturn(hold.Task)
                    : invocation.CreateValueReturn(1));
            Resume(
                static worker => worker.WorkValueAsync(1).AsTask(),
                static (invocation, hold) => invocation.MethodBase.Name == nameof(IWorker.WorkValueAsync)
                    ? invocation.CreateValueReturn(new ValueTask<int>(hold.Task))
                    : invocation.CreateValueReturn(1));
        }

        public void ReentrantCall_Throws_ThenALaterCallEnters()
        {
            IWorker? worker = null;
            var stunt = Stunt.For<IWorker>();
            stunt.AddBehavior(new SynchronizedBehavior());
            stunt.AddBehavior(new Script(invocation =>
            {
                if (invocation.MethodBase.Name == nameof(IWorker.Call))
                    worker!.Work(1);
                if (invocation.MethodBase.Name == nameof(IWorker.WorkValueAsync))
                    return invocation.CreateValueReturn(new ValueTask<int>(worker!.WorkAsync(1)));

                return invocation.MethodBase.Name == nameof(IWorker.WorkAsync)
                    ? invocation.CreateValueReturn(Task.FromResult(1))
                    : invocation.CreateValueReturn(1);
            }));
            worker = stunt.ToObject();

            var exception = Assert.Throws<InvalidOperationException>(() => worker.Call());
            Assert.Contains("Re-entrant", exception.Message, StringComparison.Ordinal);
            Assert.Equal(1, worker.Work(1));

            // A synchronous callback into an awaitable member gets a faulted awaitable.
            exception = Assert.Throws<InvalidOperationException>(() => Await(worker.WorkValueAsync(1).AsTask()));
            Assert.Contains("Re-entrant", exception.Message, StringComparison.Ordinal);
            Assert.Equal(1, Await(worker.WorkAsync(1)));
        }

        public void ReentrantCallAfterAwait_Fails()
        {
            IWorker? worker = null;
            var stunt = Stunt.For<IWorker>();
            stunt.AddBehavior(new SynchronizedBehavior());
            stunt.AddBehavior(new Script(invocation =>
            {
                if (invocation.MethodBase.Name != nameof(IWorker.WorkAsync))
                    return invocation.CreateValueReturn(1);

                var id = (int)invocation.Arguments.GetValue(0)!;
                return invocation.CreateValueReturn(id switch
                {
                    1 => CallAsyncAfterAwait(worker!),
                    2 => CallSyncAfterAwait(worker!),
                    _ => Task.FromResult(id),
                });
            }));
            worker = stunt.ToObject();

            // Each callback resumes on a thread-pool thread: it is the flow, not the thread, that holds the lock.
            var exception = Assert.Throws<InvalidOperationException>(() => Await(worker.WorkAsync(1)));
            Assert.Contains("Re-entrant", exception.Message, StringComparison.Ordinal);
            exception = Assert.Throws<InvalidOperationException>(() => Await(worker.WorkAsync(2)));
            Assert.Contains("Re-entrant", exception.Message, StringComparison.Ordinal);

            Assert.Equal(3, Await(worker.WorkAsync(3)));
            Assert.Equal(1, worker.Work(1));

            static async Task<int> CallAsyncAfterAwait(IWorker worker)
            {
                await Task.Yield();
                return await worker.WorkAsync(3);
            }

            static async Task<int> CallSyncAfterAwait(IWorker worker)
            {
                await Task.Yield();
                return worker.Work(1);
            }
        }

        public void FlowAfterRelease_WaitsLikeAnyCaller()
        {
            IWorker? worker = null;
            var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<int>? started = null;
            Task<int>? continued = null;
            var stunt = Stunt.For<IWorker>();
            stunt.AddBehavior(new SynchronizedBehavior());
            stunt.AddBehavior(new Script(invocation =>
            {
                if (invocation.MethodBase.Name != nameof(IWorker.WorkAsync))
                    return invocation.CreateValueReturn(5);

                var id = (int)invocation.Arguments.GetValue(0)!;
                if (id == 1)
                {
                    // Both flow the context of this call, and call the stunt after it released the lock.
                    started = Task.Run(async () =>
                    {
                        await released.Task;
                        return await worker!.WorkAsync(2);
                    });
                    continued = released.Task.ContinueWith(_ => worker!.Work(3), TaskScheduler.Default);
                }

                return invocation.CreateValueReturn(Task.FromResult(id));
            }));
            worker = stunt.ToObject();

            Assert.Equal(1, Await(worker.WorkAsync(1)));
            released.SetResult();

            Assert.Equal(2, Await(started!));
            Assert.Equal(5, Await(continued!));
        }

        public void SameThreadSyncCallWhileAsyncIsInFlight_Waits()
        {
            var hold = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var asyncStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var settledBeforeSync = false;
            var worker = Create(new SynchronizedBehavior(), new Script(invocation =>
            {
                if (invocation.MethodBase.Name == nameof(IWorker.WorkAsync))
                    return invocation.CreateValueReturn(hold.Task);

                settledBeforeSync = hold.Task.IsCompleted;
                return invocation.CreateValueReturn(1);
            }));

            // The thread that started the async call is not its owner: its synchronous call waits for the lock.
            var calls = Dedicated(() =>
            {
                var pending = worker.WorkAsync(1);
                asyncStarted.SetResult();
                return (pending, value: worker.Work(1));
            });
            Assert.True(asyncStarted.Task.Wait(WaitTimeout));

            hold.SetResult(4);
            Assert.True(calls.Wait(WaitTimeout), "The synchronous call was not released.");
            Assert.Equal(4, Await(calls.Result.pending));
            Assert.Equal(1, calls.Result.value);
            Assert.True(settledBeforeSync);
        }

        public void CanceledWait_DoesNotRunOrLeakTheLock()
        {
            var target = new GateTarget();
            var worker = Create(new SynchronizedBehavior(), target);
            var first = worker.WorkAsync(1);

            using var cancellation = new CancellationTokenSource();
            var waiting = worker.WorkAsync(2, cancellation.Token);
            Assert.False(waiting.IsCompleted);

            cancellation.Cancel();
            Assert.ThrowsAny<OperationCanceledException>(() => Await(waiting));
            Assert.True(waiting.IsCanceled);
            Assert.True(worker.WorkAsync(3, new CancellationToken(true)).IsCanceled);
            Assert.Equal(1, target.Entered);

            target.Release(7);
            Assert.Equal(7, Await(first));
            Assert.Equal(7, Await(worker.WorkAsync(4, CancellationToken.None)));
            Assert.Equal(2, target.Entered);
        }

        public void FailedHolder_LetsTheWaiterRun()
        {
            var hold = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = Create(new SynchronizedBehavior(), new Script(invocation =>
            {
                var id = (int)invocation.Arguments.GetValue(0)!;
                return invocation.CreateValueReturn(id == 1 ? hold.Task : Task.FromResult(id));
            }));

            var first = worker.WorkAsync(1);
            var second = worker.WorkAsync(2);
            Assert.False(second.IsCompleted);

            hold.SetException(new InvalidOperationException("boom"));
            Assert.Equal("boom", Assert.Throws<InvalidOperationException>(() => Await(first)).Message);
            Assert.Equal(2, Await(second));
        }

        public void NonDeferrableAwaitable_HoldsTheLockAndReturnsOutputs()
        {
            var hold = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = 0;
            var worker = Create(new SynchronizedBehavior(), new Script(invocation =>
            {
                if (invocation.MethodBase.Name == nameof(IWorker.WorkRefAsync))
                    return invocation.CreateValueReturn(hold.Task, (int)invocation.Arguments.GetValue(0)! * 2);

                Interlocked.Increment(ref entered);
                return invocation.CreateValueReturn(Task.FromResult(1));
            }));

            // A ref argument is only valid until the call returns, so the call runs before it returns
            // and keeps the lock until its task settles.
            var value = 3;
            var pending = worker.WorkRefAsync(ref value);
            Assert.Equal(6, value);

            var other = worker.WorkAsync(1);
            Assert.False(other.IsCompleted);
            Assert.Equal(0, Volatile.Read(ref entered));

            hold.SetResult(4);
            Assert.Equal(4, Await(pending));
            Assert.Equal(1, Await(other));
        }

        public void FaultedAwaitable_PreservesTheException_AndReleases()
        {
            var boom = new InvalidOperationException("boom");
            var worker = Create(new SynchronizedBehavior(), new Script(invocation =>
                invocation.MethodBase.Name == nameof(IWorker.WorkValueAsync)
                    ? invocation.CreateValueReturn(ValueTask.FromException<int>(boom))
                    : invocation.CreateValueReturn(1)));

            var exception = Assert.Throws<InvalidOperationException>(() => worker.WorkValueAsync(1).GetAwaiter().GetResult());
            Assert.Same(boom, exception);
            Assert.Equal(1, worker.Work(1));
        }

        public void CanceledAwaitable_Releases()
        {
            var worker = Create(new SynchronizedBehavior(), new Script(invocation =>
                invocation.MethodBase.Name == nameof(IWorker.WorkAsync)
                    ? invocation.CreateValueReturn(Task.FromCanceled<int>(new CancellationToken(true)))
                    : invocation.CreateValueReturn(1)));

            Assert.ThrowsAny<OperationCanceledException>(() => worker.WorkAsync(1).GetAwaiter().GetResult());
            Assert.Equal(1, worker.Work(1));
        }

        public void NullAwaitable_Releases()
        {
            var worker = Create(new SynchronizedBehavior(), new Script(invocation =>
                invocation.MethodBase.Name == nameof(IWorker.WorkAsync)
                    ? invocation.CreateValueReturn(default(Task<int>))
                    : invocation.CreateValueReturn(1)));

            Assert.Throws<InvalidOperationException>(() => worker.WorkAsync(1).GetAwaiter().GetResult());
            Assert.Equal(1, worker.Work(1));
        }

        public void SyncException_Releases()
        {
            var worker = Create(new SynchronizedBehavior(), new Script(invocation =>
            {
                if (invocation.MethodBase.Name == nameof(IWorker.Call))
                    throw new InvalidOperationException("boom");

                return invocation.CreateValueReturn(1);
            }));

            var exception = Assert.Throws<InvalidOperationException>(() => worker.Call());
            Assert.Equal("boom", exception.Message);
            Assert.Equal(1, worker.Work(1));
        }

        public void StreamConsumerCallsTheStuntBetweenSteps()
        {
            var active = 0;
            var maxActive = 0;
            var acks = new ConcurrentQueue<int>();
            var worker = Create(new SynchronizedBehavior(), new Script(invocation =>
                invocation.MethodBase.Name switch
                {
                    nameof(IWorker.ReadAsync) => invocation.CreateValueReturn(Read((int)invocation.Arguments.GetValue(0)!)),
                    nameof(IWorker.AckAsync) => invocation.CreateValueReturn(Ack((int)invocation.Arguments.GetValue(0)!)),
                    _ => invocation.CreateValueReturn(1),
                }));

            Assert.Equal(3, Await(Task.Run(async () =>
            {
                var count = 0;
                await foreach (var item in worker.ReadAsync(3))
                {
                    await worker.AckAsync(item);
                    count++;
                }
                return count;
            })));

            Assert.Equal([0, 1, 2], acks.ToArray());
            Assert.Equal(1, maxActive);

            async IAsyncEnumerable<int> Read(int count)
            {
                for (var i = 0; i < count; i++)
                {
                    Enter();
                    await Task.Yield();
                    Exit();
                    yield return i;
                }
            }

            async Task Ack(int item)
            {
                Enter();
                await Task.Yield();
                acks.Enqueue(item);
                Exit();
            }

            void Enter()
            {
                var now = Interlocked.Increment(ref active);
                if (now > maxActive)
                    maxActive = now;
            }

            void Exit() => Interlocked.Decrement(ref active);
        }

        public void StreamSteps_ExcludeOtherCalls()
        {
            var inStep = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hold = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var sourceDisposed = false;
            var workEntered = 0;
            var worker = Create(new SynchronizedBehavior(), new Script(invocation =>
            {
                if (invocation.MethodBase.Name == nameof(IWorker.ReadAsync))
                    return invocation.CreateValueReturn(Read());

                var id = (int)invocation.Arguments.GetValue(0)!;
                Interlocked.Increment(ref workEntered);
                return invocation.CreateValueReturn(id == 1 ? hold.Task : Task.FromResult(id));
            }));

            var enumerator = worker.ReadAsync(2).GetAsyncEnumerator();

            // A step holds the lock while the source runs.
            var moved = enumerator.MoveNextAsync().AsTask();
            Assert.True(inStep.Task.Wait(WaitTimeout));
            var work = worker.WorkAsync(5);
            Assert.False(work.IsCompleted);
            Assert.Equal(0, Volatile.Read(ref workEntered));

            resume.SetResult();
            Assert.True(Await(moved));
            Assert.Equal(10, enumerator.Current);
            Assert.Equal(5, Await(work));

            // Between steps, nothing is held; disposal waits for the call that holds the lock.
            var holder = worker.WorkAsync(1);
            var disposing = enumerator.DisposeAsync().AsTask();
            Assert.False(disposing.IsCompleted);
            Assert.False(Volatile.Read(ref sourceDisposed));

            hold.SetResult(1);
            Assert.Equal(1, Await(holder));
            Await(disposing);
            Assert.True(Volatile.Read(ref sourceDisposed));

            async IAsyncEnumerable<int> Read()
            {
                try
                {
                    inStep.SetResult();
                    await resume.Task;
                    yield return 10;
                    yield return 20;
                }
                finally
                {
                    Volatile.Write(ref sourceDisposed, true);
                }
            }
        }

        public void ReentrantCallFromStreamStep_Fails()
        {
            IWorker? worker = null;
            var stunt = Stunt.For<IWorker>();
            stunt.AddBehavior(new SynchronizedBehavior());
            stunt.AddBehavior(new Script(invocation => invocation.MethodBase.Name switch
            {
                nameof(IWorker.ReadAsync) => invocation.CreateValueReturn(Read((int)invocation.Arguments.GetValue(0)!)),
                nameof(IWorker.WorkAsync) => invocation.CreateValueReturn(Task.FromResult(2)),
                _ => invocation.CreateValueReturn(1),
            }));
            worker = stunt.ToObject();

            // The source runs in the flow of the step that holds the lock, before and after its awaits.
            var exception = Assert.Throws<InvalidOperationException>(() => Await(Count(worker.ReadAsync(1))));
            Assert.Contains("Re-entrant", exception.Message, StringComparison.Ordinal);
            exception = Assert.Throws<InvalidOperationException>(() => Await(Count(worker.ReadAsync(2))));
            Assert.Contains("Re-entrant", exception.Message, StringComparison.Ordinal);

            Assert.Equal(1, worker.Work(1));
            Assert.Equal(0, Await(Count(worker.ReadAsync(0))));

            async IAsyncEnumerable<int> Read(int callback)
            {
                if (callback == 1)
                    yield return worker!.Work(1);
                if (callback == 2)
                {
                    await Task.Yield();
                    yield return await worker!.WorkAsync(1);
                }
            }

            static Task<int> Count(IAsyncEnumerable<int> stream) => Task.Run(async () =>
            {
                var count = 0;
                await foreach (var _ in stream)
                    count++;
                return count;
            });
        }

        public void SharedLock_BlocksTheOtherStunt()
        {
            var root = new object();
            var target = new GateTarget();
            var first = Create(new SynchronizedBehavior(root), target);
            var second = Create(new SynchronizedBehavior(root), target);

            Exclude(static worker => worker.WorkAsync(1), first, second, target);
        }

        public void DefaultLock_DoesNotBlockTheOtherStunt()
        {
            var target = new GateTarget();
            var first = Create(new SynchronizedBehavior(), target);
            var second = Create(new SynchronizedBehavior(), target);

            Overlap(static worker => worker.WorkAsync(1), first, second, target);
        }

        public void SyncRootIsNotLocked()
        {
            var root = new object();
            var held = new ManualResetEventSlim(false);
            var leave = new ManualResetEventSlim(false);
            var external = Dedicated(() =>
            {
                lock (root)
                {
                    held.Set();
                    Assert.True(leave.Wait(WaitTimeout));
                }
            });
            Assert.True(held.Wait(WaitTimeout));

            var worker = Create(new SynchronizedBehavior(root), new Script(invocation => invocation.CreateValueReturn(1)));
            var call = Dedicated(() => worker.Work(1));
            Assert.True(call.Wait(WaitTimeout), "The call blocked on the caller's sync root.");

            leave.Set();
            Assert.True(external.Wait(WaitTimeout));
            Assert.Equal(1, call.Result);
            Assert.Throws<ArgumentNullException>("syncRoot", () => new SynchronizedBehavior(null!));
        }

        public void BuilderClonesPrivateLocks()
        {
            var target = new GateTarget();
            var builder = Stunt.Builder();
            builder.AddBehavior(new SynchronizedBehavior());
            builder.AddBehavior(target);

            Overlap(static worker => worker.WorkAsync(1), builder.Build<IWorker>(), builder.Build<IWorker>(), target);
        }

        public void BuilderKeepsAnExplicitSharedLock()
        {
            var target = new GateTarget();
            var builder = Stunt.Builder();
            builder.AddBehavior(new SynchronizedBehavior(new object()));
            builder.AddBehavior(target);

            Exclude(static worker => worker.WorkAsync(1), builder.Build<IWorker>(), builder.Build<IWorker>(), target);
        }

        static void Resume(Func<IWorker, Task<int>> start, Func<IMethodInvocation, TaskCompletionSource<int>, IMethodReturn> execute)
        {
            var hold = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var worker = Create(new SynchronizedBehavior(), new Script(invocation => execute(invocation, hold)));
            var pending = start(worker);
            hold.SetResult(4);
            Assert.Equal(4, pending.GetAwaiter().GetResult());
            Assert.Equal(1, worker.Work(1));
        }

        static void Exclude(Func<IWorker, Task<int>> call, IWorker firstWorker, IWorker secondWorker, GateTarget target)
        {
            using var start = new Barrier(3);
            var first = Start(start, firstWorker, call);
            var second = Start(start, secondWorker, call);
            Assert.True(start.SignalAndWait(WaitTimeout));

            Assert.True(target.FirstEntered.Task.Wait(WaitTimeout));
            Assert.False(target.SecondEntered.Task.Wait(TimeSpan.FromMilliseconds(200)));
            Assert.Equal(1, target.Entered);

            target.Release(7);
            Assert.Equal(7, Await(first));
            Assert.Equal(7, Await(second));
        }

        static void Overlap(Func<IWorker, Task<int>> call, IWorker firstWorker, IWorker secondWorker, GateTarget target)
        {
            using var start = new Barrier(3);
            var first = Start(start, firstWorker, call);
            var second = Start(start, secondWorker, call);
            Assert.True(start.SignalAndWait(WaitTimeout));

            Assert.True(target.FirstEntered.Task.Wait(WaitTimeout));
            Assert.True(target.SecondEntered.Task.Wait(WaitTimeout));
            Assert.Equal(2, target.Entered);

            target.Release(7);
            Assert.Equal(7, Await(first));
            Assert.Equal(7, Await(second));
        }

        static Task<int> Start(Barrier start, IWorker worker, Func<IWorker, Task<int>> call)
            => Dedicated(() =>
            {
                Assert.True(start.SignalAndWait(WaitTimeout));
                return call(worker);
            }).Unwrap();

        // Callers that block run on threads of their own: the other tests running in parallel
        // can exhaust the thread pool for longer than the timeouts of these scenarios.
        static Task Dedicated(Action action)
            => Task.Factory.StartNew(action, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        static Task<T> Dedicated<T>(Func<T> func)
            => Task.Factory.StartNew(func, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        // Waits for the task to settle, then returns its result or throws its exception as is.
        static T Await<T>(Task<T> task)
        {
            Await((Task)task);
            return task.GetAwaiter().GetResult();
        }

        static void Await(Task task)
        {
            Assert.True(task.ContinueWith(static _ => { }, TaskScheduler.Default).Wait(WaitTimeout), "Timed out waiting for the call to finish.");
            task.GetAwaiter().GetResult();
        }

        static IWorker Create(IStuntBehavior synchronized, IStuntBehavior inner)
        {
            var stunt = Stunt.For<IWorker>();
            stunt.AddBehavior(synchronized);
            stunt.AddBehavior(inner);
            return stunt.ToObject();
        }

        sealed class GateTarget : IStuntBehavior
        {
            readonly TaskCompletionSource<int> result = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int entered;

            public int Entered => Volatile.Read(ref entered);

            public TaskCompletionSource FirstEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public TaskCompletionSource SecondEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public void Release(int value) => result.TrySetResult(value);

            public bool AppliesTo(IMethodInvocation invocation)
            {
                var name = invocation.MethodBase.Name;
                return name == nameof(IWorker.Work)
                    || name == nameof(IWorker.WorkAsync)
                    || name == nameof(IWorker.WorkValueAsync);
            }

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                var call = Interlocked.Increment(ref entered);
                (call == 1 ? FirstEntered : SecondEntered).TrySetResult();

                var name = invocation.MethodBase.Name;
                if (name == nameof(IWorker.WorkAsync))
                    return invocation.CreateValueReturn(result.Task);
                if (name == nameof(IWorker.WorkValueAsync))
                    return invocation.CreateValueReturn(new ValueTask<int>(result.Task));

                if (!result.Task.Wait(WaitTimeout))
                    throw new TimeoutException("The synchronized call was not released.");

                return invocation.CreateValueReturn(result.Task.Result);
            }
        }

        sealed class Script(Func<IMethodInvocation, IMethodReturn> execute) : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => invocation.MethodBase is not ConstructorInfo;

            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
                => execute(invocation);
        }
    }

    public interface IWorker
    {
        int Work(int id);

        int Call();

        Task<int> WorkAsync(int id);

        Task<int> WorkAsync(int id, CancellationToken cancellation);

        ValueTask<int> WorkValueAsync(int id);

        Task<int> WorkRefAsync(ref int value);

        IAsyncEnumerable<int> ReadAsync(int count);

        Task AckAsync(int item);
    }
}
