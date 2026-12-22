#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.Scenarios.CompactDispatchOptimization
{
    public class Test : IRunnable
    {
        public void Run()
        {
            CompactArguments_MixedLayouts_GcCompaction_And_ExtraStateTransition();
            CompactArguments_WithArguments_ClonesArgumentsAndSharesContextAndSkipBehaviors();
            DirectTarget_DynamicMutation_Exceptions_And_BorrowedDispose().GetAwaiter().GetResult();
            GetDirectTarget_MultiInterfaceMixin_InheritedContract_And_PropertyAccessors();
            DirectTarget_IsNotUsedForLazyRoutedOrScopedTargets();
            CompactClassProxy_BaseVirtualAbstractDynamicRefOutAndForwarding();
            CompactRefOut_AllArities_OutputMutation_FallbackReturn_And_Aliasing();
            ProceedFastPath_AllAwaitableKinds_OverwriteIsolation_Reentrancy_And_Retry().GetAwaiter().GetResult();
            InvokeFast_BehaviorZeroEdgeCases();
        }

        public readonly struct CustomPair(int id, string label)
        {
            public int Id { get; } = id;
            public string Label { get; } = label;
        }

        public class Animal { }
        public sealed class Dog : Animal { }

        public interface IMixedArgsService
        {
            void VoidOne(int a);
            void VoidTwo(bool a, string? b);
            void VoidThree(Guid a, int? b, CustomPair c);
            void VoidFour(byte a, long b, string? c, DateTime d);
            string FormatFour(byte a, CustomPair b, int? c, string? d);
            Animal EchoAnimal(Animal value);
            int Value { get; set; }
        }

        sealed class MixedArgsImpl : IMixedArgsService
        {
            public int Value { get; set; }
            public int VoidCount { get; private set; }

            public void VoidOne(int a) => VoidCount += a;
            public void VoidTwo(bool a, string? b) => VoidCount += (a ? 10 : 1) + (b?.Length ?? 0);
            public void VoidThree(Guid a, int? b, CustomPair c) => VoidCount += (a != Guid.Empty ? 1 : 0) + (b ?? 0) + c.Id;
            public void VoidFour(byte a, long b, string? c, DateTime d) => VoidCount += a + (int)b + (c?.Length ?? 0) + d.Year;
            public string FormatFour(byte a, CustomPair b, int? c, string? d) => $"{a}:{b.Id}:{b.Label}:{c?.ToString() ?? "null"}:{d ?? "null"}";
            public Animal EchoAnimal(Animal value) => value;
        }

        public interface IDisposableService : IDisposable, IAsyncDisposable
        {
            int Ping(int value);
        }

        sealed class DisposableServiceImpl : IDisposableService
        {
            public int DisposedCount { get; private set; }
            public int AsyncDisposedCount { get; private set; }
            public bool ThrowOnPing { get; set; }

            public int Ping(int value)
            {
                if (ThrowOnPing)
                    throw new InvalidOperationException("ping-boom");
                return value + 10;
            }

            public void Dispose() => DisposedCount++;

            public ValueTask DisposeAsync()
            {
                AsyncDisposedCount++;
                return default;
            }
        }

        public interface IBaseMixin
        {
            int BaseOp(int x);
        }

        public interface IDerivedMixin : IBaseMixin
        {
            int DerivedOp(int x);
        }

        public interface IPrimaryContract
        {
            int MainOp(int x);
            int Count { get; set; }
        }

        sealed class DerivedMixinImpl : IDerivedMixin
        {
            public int BaseOp(int x) => x + 100;
            public int DerivedOp(int x) => x + 200;
        }

        sealed class PrimaryImpl : IPrimaryContract
        {
            public int Count { get; set; }
            public int MainOp(int x) => x + 1;
        }

        public abstract class CompactClassBase
        {
            public virtual int Compute(int x) => x * 2;
            public virtual void Record(string text) => Last = text;
            public virtual string DescribeDynamic(dynamic value) => "base:" + value;
            public virtual bool TryDouble(int input, ref int state, out int doubled)
            {
                state += input;
                doubled = input * 2;
                return input > 0;
            }
            public abstract int AbstractValue(int x);
            public string? Last { get; private set; }
        }

        sealed class ConcreteCompactClass : CompactClassBase
        {
            public override int Compute(int x) => x * 3;
            public override int AbstractValue(int x) => x + 42;
        }

        public interface IRefOutMatrixService
        {
            void OutOne(out int a);
            void OutTwo(int k, ref int a, out string? b);
            void OutThree(ref int a, ref long b, out CustomPair c);
            void OutFour(ref int a, ref int b, out int c, out int d);
            bool RetOne(int k, out int a);
            int RetTwo(int k, ref int a, out int b);
            string? RetThree(ref int a, out string? b, out int c);
            bool RetFour(ref int a, ref int b, out int c, out int d);
        }

        sealed class RefOutMatrixImpl : IRefOutMatrixService
        {
            public void OutOne(out int a) => a = 7;
            public void OutTwo(int k, ref int a, out string? b) { a += k; b = $"v{a}"; }
            public void OutThree(ref int a, ref long b, out CustomPair c) { a += 1; b += 2; c = new CustomPair(a, $"L{b}"); }
            public void OutFour(ref int a, ref int b, out int c, out int d) { a++; b += 2; c = a + b; d = c * 2; }
            public bool RetOne(int k, out int a) { a = k * 5; return k >= 0; }
            public int RetTwo(int k, ref int a, out int b) { a += k; b = a + 1; return a + b; }
            public string? RetThree(ref int a, out string? b, out int c) { a += 3; b = a > 5 ? "hi" : null; c = a * 2; return b; }
            public bool RetFour(ref int a, ref int b, out int c, out int d) { a += 1; b += 2; c = a + b; d = a * b; return true; }
        }

        public interface IAsyncProceedService
        {
            Task PlainTaskAsync(int x);
            ValueTask PlainValueTaskAsync(int x);
            Task<int> IntTaskAsync(int x);
            ValueTask<int> IntValueTaskAsync(int x);
            Task<string?> StringTaskAsync(string? s);
            ValueTask<string?> StringValueTaskAsync(string? s);
        }

        sealed class AsyncProceedImpl : IAsyncProceedService
        {
            public int Calls { get; private set; }
            public bool Incomplete { get; set; }
            public bool ThrowSync { get; set; }
            public bool FaultAsync { get; set; }
            public CancellationToken CancelToken { get; set; }

            public Task PlainTaskAsync(int x)
            {
                Calls++;
                if (ThrowSync) throw new InvalidOperationException("sync-plain");
                if (CancelToken.IsCancellationRequested) return Task.FromCanceled(CancelToken);
                if (FaultAsync) return Task.FromException(new InvalidOperationException("async-plain"));
                return Incomplete ? CompletePlainAsync() : Task.CompletedTask;
            }

            public ValueTask PlainValueTaskAsync(int x)
            {
                Calls++;
                if (ThrowSync) throw new InvalidOperationException("sync-vt-plain");
                if (CancelToken.IsCancellationRequested) return new ValueTask(Task.FromCanceled(CancelToken));
                if (FaultAsync) return new ValueTask(Task.FromException(new InvalidOperationException("async-vt-plain")));
                return Incomplete ? new ValueTask(CompletePlainAsync()) : default;
            }

            public Task<int> IntTaskAsync(int x)
            {
                Calls++;
                if (ThrowSync) throw new InvalidOperationException("sync-int");
                if (CancelToken.IsCancellationRequested) return Task.FromCanceled<int>(CancelToken);
                if (FaultAsync) return Task.FromException<int>(new InvalidOperationException("async-int"));
                return Incomplete ? CompleteIntAsync(x) : Task.FromResult(x + 1);
            }

            public ValueTask<int> IntValueTaskAsync(int x)
            {
                Calls++;
                if (ThrowSync) throw new InvalidOperationException("sync-vt-int");
                if (CancelToken.IsCancellationRequested) return new ValueTask<int>(Task.FromCanceled<int>(CancelToken));
                if (FaultAsync) return new ValueTask<int>(Task.FromException<int>(new InvalidOperationException("async-vt-int")));
                return Incomplete ? new ValueTask<int>(CompleteIntAsync(x)) : new ValueTask<int>(x + 1);
            }

            public Task<string?> StringTaskAsync(string? s)
            {
                Calls++;
                return Task.FromResult(s == null ? null : s + "!");
            }

            public ValueTask<string?> StringValueTaskAsync(string? s)
            {
                Calls++;
                return new ValueTask<string?>(s == null ? null : s + "!");
            }

            static async Task CompletePlainAsync() => await Task.Yield();
            static async Task<int> CompleteIntAsync(int x) { await Task.Yield(); return x + 1; }
        }

        public class AsyncVirtualBase
        {
            public virtual Task<int> ComputeAsync(int x) => Task.FromResult(x + 10);
            public virtual ValueTask<int> ComputeValueAsync(int x) => new(x + 20);
        }

        void CompactArguments_MixedLayouts_GcCompaction_And_ExtraStateTransition()
        {
            var impl = new MixedArgsImpl();
            var stunt = Stunt.For<IMixedArgsService>();
            var observedContext = false;

            stunt.AddBehavior((call, next) =>
            {
                if (call.MethodBase.IsConstructor)
                    return next(call);

                // Transition methodOrExtra from StuntMethod -> ExtraState mid-pipeline.
                call.Context["step"] = 1;
                observedContext = (int)call.Context["step"] == 1 && call.ContractType == typeof(IMixedArgsService);

                // Force compacting GC while compact invocation and ArgSlotLayout offsets are live.
                GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);

                if (call.MethodBase.Name == nameof(IMixedArgsService.FormatFour))
                {
                    Assert.Equal((byte)5, call.Arguments.Get<byte>(0));
                    Assert.Equal(42, call.Arguments.Get<CustomPair>(1).Id);
                    Assert.Equal("hello", call.Arguments.Get<CustomPair>(1).Label);
                    Assert.Null(call.Arguments.GetNullable<int?>(2));
                    Assert.Null(call.Arguments.GetNullable<string?>(3));
                    Assert.Throws<ArgumentNullException>(() => call.Arguments.Get<string>(3));
                    Assert.Throws<ArgumentOutOfRangeException>(() => call.Arguments.GetValue(4));
                    Assert.Throws<KeyNotFoundException>(() => call.Arguments.GetValue("missing"));
                    Assert.True(call.Arguments.Contains("d"));
                    Assert.False(call.Arguments.Contains("missing"));

                    call.Arguments.Set(0, (byte)9);
                    call.Arguments.Set("c", (int?)7);
                    call.Arguments.Set("d", "updated");
                }
                else if (call.MethodBase.Name == nameof(IMixedArgsService.EchoAnimal))
                {
                    // Covariant Set<Dog> on Animal parameter goes through SetValue validation path.
                    call.Arguments.Set(0, new Dog());
                    Assert.Throws<ArgumentException>(() => call.Arguments.SetValue(0, "not-an-animal"));
                }

                return next(call);
            });
            stunt.AddBehavior(new TargetBehavior(impl));

            IMixedArgsService svc = stunt.ToObject();
            svc.VoidOne(3);
            svc.VoidTwo(true, "ab");
            svc.VoidThree(Guid.NewGuid(), 4, new CustomPair(2, "p"));
            svc.VoidFour(1, 2L, "xyz", new DateTime(2025, 1, 1));
            Assert.Equal(3 + 12 + 7 + 2031, impl.VoidCount);

            var formatted = svc.FormatFour(5, new CustomPair(42, "hello"), null, null);
            Assert.Equal("9:42:hello:7:updated", formatted);
            Assert.True(observedContext);

            var animal = svc.EchoAnimal(new Animal());
            Assert.IsType<Dog>(animal);
        }

        void CompactArguments_WithArguments_ClonesArgumentsAndSharesContextAndSkipBehaviors()
        {
            var impl = new MixedArgsImpl();
            var skippedCalls = 0;
            var stunt = Stunt.For<IMixedArgsService>();

            stunt.AddBehavior((call, next) =>
            {
                if (call.MethodBase.IsConstructor)
                    return next(call);

                call.Context["origin"] = "outer";
                var cloned = call.WithArguments(args => args.Set("d", "from-clone"));
                cloned.Context["cloned"] = true;
                cloned.SkipBehavior<SkippableBehavior>();

                // Original arguments stay untouched while Context & SkipBehaviors are shared.
                Assert.Equal("orig", call.Arguments.Get<string>(3));
                Assert.Equal("from-clone", cloned.Arguments.Get<string>(3));
                Assert.True((bool)call.Context["cloned"]);
                Assert.Equal("outer", cloned.Context["origin"]);
                Assert.Contains(typeof(SkippableBehavior), call.SkipBehaviors);

                return next(cloned);
            });
            stunt.AddBehavior(new SkippableBehavior(() => skippedCalls++));
            stunt.AddBehavior(new TargetBehavior(impl));

            IMixedArgsService svc = stunt.ToObject();
            var result = svc.FormatFour(1, new CustomPair(2, "x"), 3, "orig");
            Assert.Equal("1:2:x:3:from-clone", result);
            Assert.Equal(0, skippedCalls);
        }

        sealed class SkippableBehavior(Action onExecute) : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => !invocation.MethodBase.IsConstructor;
            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
            {
                onExecute();
                return next(invocation);
            }
        }

        sealed class DelegateBehavior(ExecuteHandler handler) : IStuntBehavior
        {
            public bool AppliesTo(IMethodInvocation invocation) => !invocation.MethodBase.IsConstructor;
            public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next) => handler(invocation, next);
        }

        async Task DirectTarget_DynamicMutation_Exceptions_And_BorrowedDispose()
        {
            var impl = new DisposableServiceImpl();
            var stunt = Stunt.For<IDisposableService>();
            stunt.AddBehavior(TargetBehavior.Borrowed(impl));
            IDisposableService svc = stunt.ToObject();

            // Direct fast path works for ordinary methods and propagates target exceptions.
            Assert.Equal(15, svc.Ping(5));
            impl.ThrowOnPing = true;
            var ex = Assert.Throws<InvalidOperationException>(() => svc.Ping(1));
            Assert.Equal("ping-boom", ex.Message);
            impl.ThrowOnPing = false;

            // Borrowed target consumes Dispose & DisposeAsync instead of bypassing through DirectTarget.
            svc.Dispose();
            await svc.DisposeAsync();
            Assert.Equal(0, impl.DisposedCount);
            Assert.Equal(0, impl.AsyncDisposedCount);

            // Adding another behavior disables DirectTarget dynamically; removing restores it.
            var intercepted = 0;
            IStuntBehavior counter = new DelegateBehavior((call, next) =>
            {
                intercepted++;
                var r = next(call);
                return r.WithReturnValue((int)r.ReturnValue! + 100);
            });
            ((IStunt)svc).Behaviors.Insert(0, counter);
            Assert.Equal(115, svc.Ping(5));
            Assert.Equal(1, intercepted);

            ((IStunt)svc).Behaviors.Remove(counter);
            Assert.Equal(15, svc.Ping(5));
            Assert.Equal(1, intercepted);
        }

        void GetDirectTarget_MultiInterfaceMixin_InheritedContract_And_PropertyAccessors()
        {
            var primary = new PrimaryImpl();
            var mixin = new DerivedMixinImpl();

            var stunt = Stunt.For<IPrimaryContract, IDerivedMixin>();
            stunt.AddBehavior(new MixinBehavior<IDerivedMixin>(mixin));
            stunt.AddBehavior(new TargetBehavior(primary));

            var svc = stunt.ToObject();
            var asDerived = (IDerivedMixin)svc;
            var asBase = (IBaseMixin)svc;

            Assert.Equal(6, svc.MainOp(5));
            svc.Count = 42;
            Assert.Equal(42, svc.Count);
            Assert.Equal(42, primary.Count);
            Assert.Equal(105, asBase.BaseOp(5));
            Assert.Equal(205, asDerived.DerivedOp(5));

            // Mixin-only without fallback target throws NotImplementedException on primary contract.
            var mixinOnly = Stunt.For<IPrimaryContract, IDerivedMixin>()
                .AddBehavior(new MixinBehavior<IDerivedMixin>(mixin))
                .ToObject();
            Assert.Equal(207, ((IDerivedMixin)mixinOnly).DerivedOp(7));
            Assert.Equal(107, ((IBaseMixin)mixinOnly).BaseOp(7));
            Assert.Throws<NotImplementedException>(() => mixinOnly.MainOp(7));
        }

        void DirectTarget_IsNotUsedForLazyRoutedOrScopedTargets()
        {
            var lazyCalls = 0;
            var lazyTarget = new PrimaryImpl();
            var lazy = Stunt.For<IPrimaryContract>()
                .AddBehavior(new TargetBehavior(() => { lazyCalls++; return lazyTarget; }))
                .ToObject();
            Assert.Equal(0, lazyCalls);
            Assert.Equal(8, lazy.MainOp(7));
            Assert.Equal(1, lazyCalls);

            var routeA = new PrimaryImpl { Count = 10 };
            var routeB = new PrimaryImpl { Count = 20 };
            var useB = false;
            var routed = Stunt.For<IPrimaryContract>()
                .AddBehavior(TargetBehavior.Route(_ => useB ? routeB : routeA))
                .ToObject();
            Assert.Equal(10, routed.Count);
            useB = true;
            Assert.Equal(20, routed.Count);

            var scopedTarget = new PrimaryImpl { Count = 99 };
            var scoped = Stunt.For<IPrimaryContract>()
                .AddBehavior(new TargetBehavior(scopedTarget), AppliesTo.PropertyGetters)
                .ToObject();
            Assert.Equal(99, scoped.Count);
            Assert.Throws<NotImplementedException>(() => scoped.MainOp(1));
        }

        void CompactClassProxy_BaseVirtualAbstractDynamicRefOutAndForwarding()
        {
            var calls = 0;
            var stunt = Stunt.For<CompactClassBase>()
                .AddBehavior((call, next) =>
                {
                    if (call.MethodBase.IsConstructor)
                        return next(call);

                    calls++;
                    if (call.MethodBase.Name == nameof(CompactClassBase.AbstractValue))
                        return call.CreateValueReturn(call.Arguments.Get<int>(0) + 100);
                    var r = next(call);
                    if (call.MethodBase.Name == nameof(CompactClassBase.Compute) && r.Exception == null)
                        return r.WithReturnValue((int)r.ReturnValue! + 1);
                    return r;
                });

            CompactClassBase proxy = stunt.ToObject();
            Assert.Equal(11, proxy.Compute(5));
            proxy.Record("hello");
            Assert.Equal("hello", proxy.Last);
            Assert.Equal("base:123", proxy.DescribeDynamic(123));
            Assert.Equal(107, proxy.AbstractValue(7));

            var state = 10;
            Assert.True(proxy.TryDouble(4, ref state, out var doubled));
            Assert.Equal(14, state);
            Assert.Equal(8, doubled);
            Assert.Equal(5, calls);

            // Forwarding a class stunt to a concrete derived instance routes through __stunt_fwd.
            var concrete = new ConcreteCompactClass();
            CompactClassBase forwarded = Stunt.For<CompactClassBase>()
                .AddBehavior(new TargetBehavior(concrete))
                .ToObject();
            Assert.Equal(15, forwarded.Compute(5));
            Assert.Equal(47, forwarded.AbstractValue(5));
        }

        void CompactRefOut_AllArities_OutputMutation_FallbackReturn_And_Aliasing()
        {
            var impl = new RefOutMatrixImpl();
            var stunt = Stunt.For<IRefOutMatrixService>()
                .AddBehavior((call, next) =>
                {
                    var r = next(call);
                    if (r.Exception != null || call.MethodBase.IsConstructor)
                        return r;

                    return call.MethodBase.Name switch
                    {
                        nameof(IRefOutMatrixService.OutOne) => call.CreateReturn(r.Outputs.Get<int>(0) + 1),
                        nameof(IRefOutMatrixService.OutTwo) => call.CreateReturn(r.Outputs.Get<int>(0) + 1, r.Outputs.Get<string>(1) + "!"),
                        nameof(IRefOutMatrixService.OutThree) => call.CreateReturn(
                            r.Outputs.Get<int>(0) + 10,
                            r.Outputs.Get<long>(1) + 20,
                            new CustomPair(r.Outputs.Get<CustomPair>(2).Id + 1, "mod")),
                        nameof(IRefOutMatrixService.OutFour) => call.CreateReturn(
                            r.Outputs.Get<int>(0) + 1,
                            r.Outputs.Get<int>(1) + 1,
                            r.Outputs.Get<int>(2) + 1,
                            r.Outputs.Get<int>(3) + 1),
                        nameof(IRefOutMatrixService.RetOne) => call.CreateValueReturn(r.ReturnValue, r.Outputs.Get<int>(0) + 1),
                        nameof(IRefOutMatrixService.RetTwo) => call.CreateValueReturn((int)r.ReturnValue! + 100, r.Outputs.Get<int>(0) + 1, r.Outputs.Get<int>(1) + 1),
                        nameof(IRefOutMatrixService.RetThree) => call.CreateValueReturn(r.ReturnValue, r.Outputs.Get<int>(0) + 1, r.Outputs.GetNullable<string?>(1), r.Outputs.Get<int>(2) + 1),
                        nameof(IRefOutMatrixService.RetFour) => call.CreateValueReturn(r.ReturnValue,
                            r.Outputs.Get<int>(0) + 1,
                            r.Outputs.Get<int>(1) + 1,
                            r.Outputs.Get<int>(2) + 1,
                            r.Outputs.Get<int>(3) + 1),
                        _ => r,
                    };
                })
                .AddBehavior(new TargetBehavior(impl));

            IRefOutMatrixService svc = stunt.ToObject();

            svc.OutOne(out var a1);
            Assert.Equal(8, a1);

            var a2 = 3;
            svc.OutTwo(2, ref a2, out var b2);
            Assert.Equal(6, a2);
            Assert.Equal("v5!", b2);

            var a3 = 1;
            var b3 = 2L;
            svc.OutThree(ref a3, ref b3, out var c3);
            Assert.Equal(12, a3);
            Assert.Equal(24L, b3);
            Assert.Equal(3, c3.Id);
            Assert.Equal("mod", c3.Label);

            int f1 = 1, f2 = 2;
            svc.OutFour(ref f1, ref f2, out var f3, out var f4);
            Assert.Equal((3, 5, 7, 13), (f1, f2, f3, f4));

            Assert.True(svc.RetOne(3, out var r1));
            Assert.Equal(16, r1);

            var r2a = 4;
            var r2ret = svc.RetTwo(2, ref r2a, out var r2b);
            Assert.Equal((113, 7, 8), (r2ret, r2a, r2b));

            var r3a = 1;
            var r3ret = svc.RetThree(ref r3a, out var r3b, out var r3c);
            Assert.Null(r3ret);
            Assert.Null(r3b);
            Assert.Equal((5, 9), (r3a, r3c));

            int rf1 = 2, rf2 = 3;
            Assert.True(svc.RetFour(ref rf1, ref rf2, out var rf3, out var rf4));
            Assert.Equal((4, 6, 9, 16), (rf1, rf2, rf3, rf4));

            // Aliased ref/out arguments are rejected when pipeline runs.
            var aliased = 5;
            Assert.Throws<NotSupportedException>(() => svc.RetTwo(1, ref aliased, out aliased));

            // Null return value for value-type return throws ArgumentNullException.
            IRefOutMatrixService nullRet = Stunt.For<IRefOutMatrixService>()
                .AddBehavior((call, _) => call.CreateValueReturn((object?)null, 1, 2), AppliesTo.Methods)
                .ToObject();
            var s = 1;
            Assert.Throws<ArgumentNullException>(() => nullRet.RetTwo(1, ref s, out _));

            // Non-TypedOutputsReturn (MethodReturn) fallback extracts outputs cleanly too.
            IRefOutMatrixService fallback = Stunt.For<IRefOutMatrixService>()
                .AddBehavior((call, _) =>
                {
                    var args = call.Arguments;
                    args.Set(1, 50);
                    args.Set(2, 60);
                    return call.CreateValueReturn((object?)999, args);
                }, AppliesTo.Methods)
                .ToObject();
            var fbA = 0;
            Assert.Equal(999, fallback.RetTwo(1, ref fbA, out var fbB));
            Assert.Equal((50, 60), (fbA, fbB));
        }

        async Task ProceedFastPath_AllAwaitableKinds_OverwriteIsolation_Reentrancy_And_Retry()
        {
            var impl = new AsyncProceedImpl();
            var stunt = Stunt.For<IAsyncProceedService>()
                .AddBehavior((call, next) => call.Proceed(next, static (outcome, _) => ValueTask.FromResult(
                    outcome.Exception == null && !outcome.IsCanceled && outcome.Value is int n
                        ? ProceedOutcome.FromValue(n + 10)
                        : outcome)), AppliesTo.Awaitables)
                .AddBehavior(new TargetBehavior(impl));

            IAsyncProceedService svc = stunt.ToObject();

            // Completed Task, ValueTask, Task<int>, ValueTask<int>, Task<string?>, ValueTask<string?>
            await svc.PlainTaskAsync(1);
            await svc.PlainValueTaskAsync(1);
            Assert.Equal(16, await svc.IntTaskAsync(5));
            Assert.Equal(16, await svc.IntValueTaskAsync(5));
            Assert.Equal("ok!", await svc.StringTaskAsync("ok"));
            Assert.Null(await svc.StringTaskAsync(null));
            Assert.Equal("ok!", await svc.StringValueTaskAsync("ok"));
            Assert.Null(await svc.StringValueTaskAsync(null));

            // Incomplete (truly async) path
            impl.Incomplete = true;
            await svc.PlainTaskAsync(1);
            await svc.PlainValueTaskAsync(1);
            Assert.Equal(18, await svc.IntTaskAsync(7));
            Assert.Equal(18, await svc.IntValueTaskAsync(7));
            impl.Incomplete = false;

            // Faulted & canceled awaitables + synchronous throws
            impl.FaultAsync = true;
            await Assert.ThrowsAsync<InvalidOperationException>(() => svc.IntTaskAsync(1));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await svc.IntValueTaskAsync(1));
            impl.FaultAsync = false;

            using var cts = new CancellationTokenSource();
            cts.Cancel();
            impl.CancelToken = cts.Token;
            var canceledTask = svc.IntTaskAsync(1);
            Assert.True(canceledTask.IsCanceled);
            var canceledVt = svc.IntValueTaskAsync(1);
            Assert.True(canceledVt.IsCanceled);
            impl.CancelToken = default;

            impl.ThrowSync = true;
            Assert.Throws<InvalidOperationException>(() => { _ = svc.IntTaskAsync(1); });
            Assert.Throws<InvalidOperationException>(() => { _ = svc.IntValueTaskAsync(1); });
            impl.ThrowSync = false;

            // TerminalNext fast path on virtual base class async methods
            var virtualBase = Stunt.For<AsyncVirtualBase>()
                .AddBehavior((call, next) => call.Proceed(next, static (outcome, _) => ValueTask.FromResult(
                    ProceedOutcome.FromValue((int)outcome.Value! + 1))), AppliesTo.Awaitables)
                .ToObject();
            Assert.Equal(16, await virtualBase.ComputeAsync(5));
            Assert.Equal(26, await virtualBase.ComputeValueAsync(5));

            // Overwrite isolation: inner behavior captures IMethodReturn from next; outer Proceed must NOT mutate it!
            IMethodReturn? capturedByInner = null;
            var isolated = Stunt.For<IAsyncProceedService>()
                .AddBehavior((call, next) => call.Proceed(next, static (outcome, _) => ValueTask.FromResult(
                    ProceedOutcome.FromValue((int)outcome.Value! + 100))), AppliesTo.Awaitables)
                .AddBehavior((call, next) =>
                {
                    capturedByInner = next(call);
                    return capturedByInner;
                }, AppliesTo.Awaitables)
                .AddBehavior(new TargetBehavior(impl))
                .ToObject();
            Assert.Equal(106, await isolated.IntTaskAsync(5));
            Assert.NotNull(capturedByInner);
            Assert.Equal(6, await (Task<int>)capturedByInner!.ReturnValue!);

            // Re-entrant Proceed on the same thread (nested call inside Proceed callback)
            IAsyncProceedService? reentrant = null;
            reentrant = Stunt.For<IAsyncProceedService>()
                .AddBehavior((call, next) => call.Proceed(next, (outcome, _) =>
                {
                    var value = (int)outcome.Value!;
                    if (call.Arguments.Get<int>(0) == 10)
                    {
                        var nested = reentrant!.IntValueTaskAsync(1).GetAwaiter().GetResult();
                        return ValueTask.FromResult(ProceedOutcome.FromValue(value + nested));
                    }
                    return ValueTask.FromResult(ProceedOutcome.FromValue(value + 1));
                }), AppliesTo.Awaitables)
                .AddBehavior(new TargetBehavior(impl))
                .ToObject();
            // Inner IntValueTaskAsync(1) -> target 2, +1 = 3. Outer IntTaskAsync(10) -> target 11, +3 = 14.
            Assert.Equal(14, await reentrant.IntTaskAsync(10));

            // Sync retry + async retry restoring initial arguments after DetachThreadCall
            var seenArgs = new List<int>();
            var retryTarget = new AsyncProceedImpl();
            var retryStunt = Stunt.For<IAsyncProceedService>()
                .AddBehavior((call, next) => call.Proceed(next, async (outcome, again) =>
                {
                    if (seenArgs.Count == 1)
                    {
                        await Task.Yield();
                        var second = await again();
                        return ProceedOutcome.FromValue((int)second.Value! + 50);
                    }
                    return outcome;
                }), AppliesTo.Awaitables)
                .AddBehavior((call, next) =>
                {
                    var x = call.Arguments.Get<int>(0);
                    seenArgs.Add(x);
                    call.Arguments.Set(0, x + 1000);
                    return next(call);
                }, AppliesTo.Awaitables)
                .AddBehavior(new TargetBehavior(retryTarget))
                .ToObject();
            Assert.Equal(1056, await retryStunt.IntTaskAsync(5));
            Assert.Equal(new[] { 5, 5 }, seenArgs);

            // Callback throwing synchronously faults the returned awaitable.
            var throwingCb = Stunt.For<IAsyncProceedService>()
                .AddBehavior((call, next) => call.Proceed(next, (_, _) => throw new InvalidOperationException("cb-boom")), AppliesTo.Awaitables)
                .AddBehavior(new TargetBehavior(impl))
                .ToObject();
            await Assert.ThrowsAsync<InvalidOperationException>(() => throwingCb.IntTaskAsync(1));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await throwingCb.IntValueTaskAsync(1));
        }

        void InvokeFast_BehaviorZeroEdgeCases()
        {
            var thrown = new InvalidOperationException("b0-throw");
            var returnedEx = new InvalidOperationException("b0-ret-ex");

            // Throwing directly from Execute propagates unchanged.
            IPrimaryContract throwDirect = Stunt.For<IPrimaryContract>()
                .AddBehavior((_, _) => throw thrown, AppliesTo.Methods)
                .ToObject();
            Assert.Same(thrown, Assert.Throws<InvalidOperationException>(() => throwDirect.MainOp(1)));

            // Returning CreateExceptionReturn rethrows the exact same exception instance.
            IPrimaryContract returnEx = Stunt.For<IPrimaryContract>()
                .AddBehavior((call, _) => call.CreateExceptionReturn(returnedEx), AppliesTo.Methods)
                .ToObject();
            Assert.Same(returnedEx, Assert.Throws<InvalidOperationException>(() => returnEx.MainOp(1)));

            // AppliesTo == false falls through to base implementation (class) or NotImplementedException (interface).
            CompactClassBase skipBase = Stunt.For<CompactClassBase>()
                .AddBehavior((call, _) => call.CreateValueReturn(999), _ => false)
                .ToObject();
            Assert.Equal(10, skipBase.Compute(5));

            IPrimaryContract skipIface = Stunt.For<IPrimaryContract>()
                .AddBehavior((call, _) => call.CreateValueReturn(999), _ => false)
                .ToObject();
            Assert.Throws<NotImplementedException>(() => skipIface.MainOp(5));
        }
    }
}
