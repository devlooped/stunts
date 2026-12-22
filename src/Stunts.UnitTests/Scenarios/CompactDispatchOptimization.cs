#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.Scenarios.CompactDispatchOptimization
{
    public class Test : IRunnable
    {
        public void Run()
        {
            DirectTarget_DynamicMutation_Exceptions_And_BorrowedDispose().GetAwaiter().GetResult();
            GetDirectTarget_MultiInterfaceMixin_InheritedContract_And_PropertyAccessors();
            DirectTarget_IsNotUsedForLazyRoutedOrScopedTargets();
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
    }
}
