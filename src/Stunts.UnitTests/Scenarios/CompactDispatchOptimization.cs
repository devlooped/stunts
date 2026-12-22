#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using System.Collections.Generic;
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
            public int VoidCount { get; private set; }
            public int Value { get; set; }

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

            IPrimaryContract skipIface = Stunt.For<IPrimaryContract>()
                .AddBehavior((call, _) => call.CreateValueReturn(999), _ => false)
                .ToObject();
            Assert.Throws<NotImplementedException>(() => skipIface.MainOp(5));
        }
    }
}
