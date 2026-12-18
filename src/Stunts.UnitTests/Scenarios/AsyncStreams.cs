#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Stunts;
using Xunit;

namespace Stunts.Scenarios.Streams
{
    public class AsyncStreams : IRunnable
    {
        public void Run()
        {
            RunAsync(dynamic: false).GetAwaiter().GetResult();
            RunAsync(dynamic: true).GetAwaiter().GetResult();
        }

        static async Task RunAsync(bool dynamic)
        {
            using var factory = dynamic ? StuntFactory.UseAmbient(new DynamicStuntFactory()) : null;
            await Lifecycle();
            await StepHooks();
            await StepHookFailures();
            await Mapping();
            await Observability();
            await DefaultsAndCache();
        }

        static async Task Lifecycle()
        {
            using var caller = new Activity("caller").Start();
            using var canceled = new CancellationTokenSource();
            canceled.Cancel();
            var flow = new AsyncLocal<string>();
            var failure = new InvalidOperationException("source");
            var interceptor = new Probe(flow);
            var source = new StreamSource();
            var reference = Stunt.For<IStreamSource>()
                .AddBehavior((call, next) => call.ProceedStream(next, interceptor))
                .AddBehavior(new TargetBehavior(source));
            IStreamSource stunt = reference.ToObject();

            var sequence = stunt.Read(null);
            Assert.Equal(1, source.Calls);
            await using var first = sequence.GetAsyncEnumerator();
            await using var second = sequence.GetAsyncEnumerator();
            Assert.True(await first.MoveNextAsync());
            Assert.Equal(10, first.Current);
            Assert.Same(caller, Activity.Current);
            Assert.Null(flow.Value);
            Assert.True(await second.MoveNextAsync());
            Assert.Equal(10, second.Current);
            await first.DisposeAsync();
            Assert.True(await second.MoveNextAsync());
            Assert.Equal(20, second.Current);
            Assert.False(await second.MoveNextAsync());
            await second.DisposeAsync();
            Assert.Equal(1, source.Calls);
            Assert.Collection(interceptor.Outcomes,
                outcome => Check(outcome, 1, completed: false),
                outcome => Check(outcome, 2, completed: true));
            Assert.Equal(2, source.Disposals);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var item in stunt.Read(null).WithCancellation(canceled.Token))
                {
                    Assert.Same(caller, Activity.Current);
                    Assert.Null(flow.Value);
                    Assert.Equal(10, item);
                }
            });
            Check(interceptor.Outcomes[2], 1, completed: false);
            Assert.True(interceptor.Outcomes[2].IsCanceled);
            Assert.Equal(canceled.Token, interceptor.Outcomes[2].CancellationToken);

            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(async () => await Drain(stunt.Read(failure))));
            Check(interceptor.Outcomes[3], 1, completed: false);
            Assert.Same(failure, interceptor.Outcomes[3].Exception);

            await stunt.Read(null).GetAsyncEnumerator().DisposeAsync();
            Check(interceptor.Outcomes[4], 0, completed: false);
            Assert.Equal(5, interceptor.Outcomes.Count);
            Assert.Equal(5, interceptor.Starts);
            Assert.Equal(4, source.Disposals);
            Assert.Same(caller, Activity.Current);
            Assert.Null(flow.Value);
        }

        static void Check(StreamOutcome outcome, long count, bool completed)
        {
            Assert.Equal(count, outcome.Count);
            Assert.Equal(completed, outcome.IsCompleted);
            Assert.True(outcome.Elapsed >= TimeSpan.Zero);
        }

        static async Task StepHooks()
        {
            using var gate = new SemaphoreSlim(1);
            var ambient = new AsyncLocal<string> { Value = "consumer" };
            var probes = new List<StepProbe>();
            var source = new SteppedSource(gate, ambient);
            ISteppedSource stunt = Stunt.For<ISteppedSource>()
                .AddBehavior((call, next) => call.ProceedStream(next, () =>
                {
                    var probe = new StepProbe(gate, ambient);
                    probes.Add(probe);
                    return probe;
                }))
                .AddBehavior(new TargetBehavior(source)).ToObject();

            var stream = stunt.ReadAsync();
            Assert.Empty(probes);
            await foreach (var item in stream)
            {
                Assert.Equal("consumer", ambient.Value);
                await stunt.AckAsync(item);
                Assert.Equal("consumer", ambient.Value);
            }

            var completed = Assert.Single(probes);
            Assert.Equal(3, completed.Moves);
            Assert.Equal(1, completed.Disposals);
            Assert.Equal(2, source.Acknowledgments);

            await foreach (var item in stream)
            {
                Assert.Equal("consumer", ambient.Value);
                await stunt.AckAsync(item);
                break;
            }

            Assert.Equal("consumer", ambient.Value);
            Assert.Equal(2, probes.Count);
            Assert.Equal(1, probes[1].Moves);
            Assert.Equal(1, probes[1].Disposals);
            Assert.Equal(4, source.Moves);
            Assert.Equal(2, source.Disposals);
            Assert.Equal(3, source.Acknowledgments);
        }

        static async Task StepHookFailures()
        {
            foreach (var operation in new[] { "Omit move", "Repeat move", "Throw during move", "Omit dispose", "Throw during dispose" })
            {
                var source = new StreamSource();
                var probe = new FailingStep(operation);
                IStreamSource stunt = Stunt.For<IStreamSource>()
                    .AddBehavior((call, next) => call.ProceedStream(next, probe))
                    .AddBehavior(new TargetBehavior(source)).ToObject();

                var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () => await Drain(stunt.Read(null)));
                Assert.Same(failure, Assert.Single(probe.Outcomes).Exception);
                if (operation.StartsWith("Throw", StringComparison.Ordinal))
                    Assert.Same(probe.Failure, failure);
                else
                    Assert.Contains("continuation", failure.Message);
            }
        }

        static async Task Mapping()
        {
            var original = new InvalidOperationException("original");
            var replacement = new ArgumentException("replacement", original);
            IStreamSource mapped = Stunt.For<IStreamSource>()
                .AddBehavior(new ExceptionMappingBehavior(_ => replacement))
                .AddBehavior(new TargetBehavior(new StreamSource())).ToObject();
            Assert.Same(replacement, await Assert.ThrowsAsync<ArgumentException>(async () => await Drain(mapped.Read(original))));
            Assert.Same(replacement, Assert.Throws<ArgumentException>(() => mapped.Fail(original)));

            IStreamSource swallowed = Stunt.For<IStreamSource>()
                .AddBehavior(new ExceptionMappingBehavior(_ => null, swallow: true))
                .AddBehavior(new TargetBehavior(new StreamSource())).ToObject();
            Assert.Equal(new[] { 1 }, await Drain(swallowed.Read(original)));
            Assert.Empty(await Drain(swallowed.Fail(original)));
        }

        static async Task Observability()
        {
            using var meter = new Meter("AsyncStreams");
            using var activities = new ActivitySource("AsyncStreams");
            var stopped = new List<Activity>();
            using var listener = new ActivityListener
            {
                ShouldListenTo = source => source == activities,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
                ActivityStopped = stopped.Add,
            };
            ActivitySource.AddActivityListener(listener);
            var duration = meter.CreateHistogram<double>("stunts.invocation.duration", "s");
            var samples = new List<double>();
            using var metrics = new MeterListener();
            metrics.SetMeasurementEventCallback<double>((_, value, _, _) => samples.Add(value));
            metrics.EnableMeasurementEvents(duration);
            var source = new StreamSource();
            var reference = Stunt.For<IStreamSource>();
            IStreamSource stunt = reference.ToObject();
            reference
                .AddBehavior(new ObservabilityBehavior(NullLogger.Instance, duration, activities))
                .AddBehavior(new TargetBehavior(source));
            using var caller = new Activity("caller").Start();
            var sequence = stunt.Read(null);
            Assert.Empty(stopped);
            await foreach (var item in sequence)
            {
                Assert.Same(caller, Activity.Current);
                Assert.Equal("Read", source.StepActivity?.OperationName);
                Assert.Equal(caller.Id, source.StepActivity?.ParentId);
                break;
            }
            Assert.Same(source.StepActivity, source.DisposeActivity);
            Assert.Equal(ActivityStatusCode.Ok, Assert.Single(stopped).Status);
            Assert.Single(samples);
            Assert.Equal(new[] { 1, 2 }, await Drain(sequence));
            Assert.Equal(2, stopped.Count);
            Assert.NotSame(stopped[0], stopped[1]);

            var failure = new InvalidOperationException("stream");
            Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(async () => await Drain(stunt.Read(failure))));
            Assert.Same(failure, Assert.Throws<InvalidOperationException>(() => stunt.Fail(failure)));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            {
                await foreach (var item in sequence.WithCancellation(cancellation.Token))
                    Assert.Equal(1, item);
            });
            Assert.Equal(5, samples.Count);
            Assert.Equal(5, stopped.Count);
            Assert.Equal(ActivityStatusCode.Error, stopped[2].Status);
            Assert.Equal(ActivityStatusCode.Error, stopped[3].Status);
            Assert.Equal(typeof(InvalidOperationException).FullName, stopped[3].GetTagItem("error.type"));
            Assert.Equal(ActivityStatusCode.Unset, stopped[4].Status);
            Assert.Null(stopped[4].GetTagItem("error.type"));
            Assert.Same(caller, Activity.Current);
        }

        static async Task DefaultsAndCache()
        {
            var defaults = new DefaultValueProvider();
            IStreamSource empty = Stunt.For<IStreamSource>().AddBehavior(new DefaultValueBehavior(defaults)).ToObject();
            var stream = empty.Read(null);
            Assert.Empty(await Drain(stream));
            Assert.Same(stream, empty.Read(null));
            defaults.Register<IAsyncEnumerable<int>>(() => new StreamSource().Read(null));
            Assert.Equal(new[] { 1, 2 }, await Drain(empty.Read(null)));
            Assert.True(defaults.Unregister<IAsyncEnumerable<int>>());
            Assert.Same(stream, empty.Read(null));
            Assert.True(defaults.Unregister(typeof(IAsyncEnumerable<>)));
            Assert.Null(empty.Read(null));
            Assert.Null(new DefaultValueProvider(registerDefaults: false).GetDefault<IAsyncEnumerable<int>>());

            IStreamSource cached = Stunt.For<IStreamSource>()
                .AddBehavior(new CacheBehavior()).AddBehavior(new TargetBehavior(new StreamSource())).ToObject();
            Assert.NotSame(cached.Read(null), cached.Read(null));
            Assert.NotSame(cached.Cursor(), cached.Cursor());
            Assert.NotSame(cached.UntypedCursor(), cached.UntypedCursor());
            Assert.NotSame(await cached.PendingCursor(), await cached.PendingCursor());
            Assert.NotSame(await cached.PendingStream(), await cached.PendingStream());
            Assert.Same(cached.Materialized(), cached.Materialized());
        }

        static async Task<List<int>> Drain(IAsyncEnumerable<int> stream)
        {
            var items = new List<int>();
            await foreach (var item in stream)
                items.Add(item);
            return items;
        }

        sealed class Probe(AsyncLocal<string> flow) : AsyncStreamInterceptor
        {
            public List<StreamOutcome> Outcomes { get; } = new();
            public int Starts { get; private set; }

            public override ValueTask OnStartAsync(IMethodInvocation invocation, CancellationToken cancellationToken)
            {
                Starts++;
                return default;
            }

            public override ValueTask<T> OnItemAsync<T>(IMethodInvocation invocation, T item, CancellationToken cancellationToken)
            {
                flow.Value = "producer";
                return new((T)(object)((int)(object)item * 10));
            }

            public override ValueTask<StreamOutcome> OnCompletedAsync(IMethodInvocation invocation, StreamOutcome outcome)
            {
                Outcomes.Add(outcome);
                return new(outcome);
            }
        }

        sealed class StepProbe(SemaphoreSlim gate, AsyncLocal<string> ambient) : AsyncStreamInterceptor
        {
            public int Moves { get; private set; }
            public int Disposals { get; private set; }

            public override ValueTask<bool> OnMoveNextAsync(IMethodInvocation invocation, Func<ValueTask<bool>> moveNext)
            {
                Moves++;
                // Exercise a synchronous ambient write as well as changes made inside async hooks.
                ambient.Value = "move";
                return WithGate(moveNext);
            }

            async ValueTask<bool> WithGate(Func<ValueTask<bool>> moveNext)
            {
                await gate.WaitAsync();
                try
                {
                    return await moveNext();
                }
                finally
                {
                    gate.Release();
                }
            }

            public override async ValueTask OnDisposeAsync(IMethodInvocation invocation, Func<ValueTask> dispose)
            {
                await gate.WaitAsync();
                try
                {
                    Disposals++;
                    ambient.Value = "dispose";
                    await dispose();
                }
                finally
                {
                    gate.Release();
                }
            }
        }

        sealed class FailingStep(string operation) : AsyncStreamInterceptor
        {
            public Exception Failure { get; } = new InvalidOperationException(operation);
            public List<StreamOutcome> Outcomes { get; } = new();

            public override async ValueTask<bool> OnMoveNextAsync(IMethodInvocation invocation, Func<ValueTask<bool>> moveNext)
            {
                if (operation == "Omit move")
                    return false;
                if (operation == "Throw during move")
                    throw Failure;

                var moved = await moveNext();
                return operation == "Repeat move" ? await moveNext() : moved;
            }

            public override async ValueTask OnDisposeAsync(IMethodInvocation invocation, Func<ValueTask> dispose)
            {
                if (operation == "Omit dispose")
                    return;

                await dispose();
                if (operation == "Throw during dispose")
                    throw Failure;
            }

            public override ValueTask<StreamOutcome> OnCompletedAsync(IMethodInvocation invocation, StreamOutcome outcome)
            {
                Outcomes.Add(outcome);
                return new(outcome);
            }
        }
    }

    public interface ISteppedSource
    {
        IAsyncEnumerable<int> ReadAsync();
        Task AckAsync(int item);
    }

    sealed class SteppedSource(SemaphoreSlim gate, AsyncLocal<string> ambient) : ISteppedSource, IAsyncEnumerable<int>
    {
        public int Moves { get; private set; }
        public int Disposals { get; private set; }
        public int Acknowledgments { get; private set; }

        public IAsyncEnumerable<int> ReadAsync() => this;

        public Task AckAsync(int item)
        {
            Assert.True(gate.Wait(0));
            try
            {
                Assert.InRange(item, 1, 2);
                Assert.Equal("consumer", ambient.Value);
                Acknowledgments++;
                return Task.CompletedTask;
            }
            finally
            {
                gate.Release();
            }
        }

        public IAsyncEnumerator<int> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            => new Enumerator(this, gate, ambient);

        sealed class Enumerator(SteppedSource owner, SemaphoreSlim gate, AsyncLocal<string> ambient) : IAsyncEnumerator<int>
        {
            public int Current { get; private set; }

            public async ValueTask<bool> MoveNextAsync()
            {
                await Task.Yield();
                Assert.Equal("move", ambient.Value);
                Assert.Equal(0, gate.CurrentCount);
                owner.Moves++;
                return ++Current <= 2;
            }

            public async ValueTask DisposeAsync()
            {
                await Task.Yield();
                Assert.Equal("dispose", ambient.Value);
                Assert.Equal(0, gate.CurrentCount);
                owner.Disposals++;
            }
        }
    }

    public interface IStreamSource
    {
        IAsyncEnumerable<int> Read(Exception failure);
        IAsyncEnumerable<int> Fail(Exception failure);
        IAsyncEnumerator<int> Cursor();
        IEnumerator UntypedCursor();
        Task<IEnumerator<int>> PendingCursor();
        ValueTask<IAsyncEnumerable<int>> PendingStream();
        IEnumerable<int> Materialized();
    }

    sealed class StreamSource : IStreamSource
    {
        public int Calls { get; private set; }
        public int Disposals { get; private set; }
        public Activity StepActivity { get; private set; }
        public Activity DisposeActivity { get; private set; }

        public IAsyncEnumerable<int> Read(Exception failure)
        {
            Calls++;
            return Items(failure);
        }

        async IAsyncEnumerable<int> Items(Exception failure, [EnumeratorCancellation] CancellationToken token = default)
        {
            try
            {
                StepActivity = Activity.Current;
                yield return 1;
                await Task.Yield();
                token.ThrowIfCancellationRequested();
                if (failure != null)
                    throw failure;
                yield return 2;
            }
            finally
            {
                DisposeActivity = Activity.Current;
                Disposals++;
            }
        }

        public IAsyncEnumerable<int> Fail(Exception failure) => throw failure;
        public IAsyncEnumerator<int> Cursor() => Read(null).GetAsyncEnumerator();
        public IEnumerator UntypedCursor() => Materialized().GetEnumerator();
        public Task<IEnumerator<int>> PendingCursor() => Task.FromResult(Materialized().GetEnumerator());
        public ValueTask<IAsyncEnumerable<int>> PendingStream() => new(Read(null));
        public IEnumerable<int> Materialized() => new[] { 1, 2 };
    }
}
