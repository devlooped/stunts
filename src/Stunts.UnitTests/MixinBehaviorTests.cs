using System;
using System.Reflection;
using System.Threading.Tasks;
using Xunit;

namespace Stunts.UnitTests
{
    public class MixinBehaviorTests
    {
        static readonly MethodInfo BaseMethod = typeof(IBase).GetMethod(nameof(IBase.BaseCall))!;
        static readonly MethodInfo DerivedMethod = typeof(IDerived).GetMethod(nameof(IDerived.DerivedCall))!;
        static readonly MethodInfo UnrelatedMethod = typeof(IOther).GetMethod(nameof(IOther.OtherCall))!;
        static readonly MethodInfo ClassMethod = typeof(BaseClass).GetMethod(nameof(BaseClass.ClassCall))!;
        static readonly ConstructorInfo ClassCtor = typeof(BaseClass).GetConstructor(Type.EmptyTypes)!;
        static readonly MethodInfo DisposeMethod = typeof(IDisposable).GetMethod(nameof(IDisposable.Dispose))!;
        static readonly MethodInfo DisposeAsyncMethod = typeof(IAsyncDisposable).GetMethod(nameof(IAsyncDisposable.DisposeAsync))!;

        [Fact]
        public void RejectsNonInterfaceContractAndNullArguments()
        {
            Assert.Throws<ArgumentException>(() => new MixinBehavior<BaseClass>(new BaseClass()));
            Assert.Throws<ArgumentException>(() => new MixinBehavior<BaseClass>(() => new BaseClass()));
            Assert.Throws<ArgumentException>(() => new MixinBehavior<object>(new object()));

            var target = Assert.Throws<ArgumentNullException>(() => new MixinBehavior<IBase>((IBase)null!));
            var targetFlag = Assert.Throws<ArgumentNullException>(() => new MixinBehavior<IBase>((IBase)null!, forwardDispose: false));
            var factory = Assert.Throws<ArgumentNullException>(() => new MixinBehavior<IBase>((Func<IBase?>)null!));
            var factoryFlag = Assert.Throws<ArgumentNullException>(() => new MixinBehavior<IBase>((Func<IBase?>)null!, forwardDispose: false));

            Assert.Equal("target", target.ParamName);
            Assert.Equal("target", targetFlag.ParamName);
            Assert.Equal("factory", factory.ParamName);
            Assert.Equal("factory", factoryFlag.ParamName);
        }

        [Fact]
        public void AppliesToMatchesExactAndInheritedInterfacesOnlyWithoutRunningFactory()
        {
            var factoryRuns = 0;
            var derivedMixin = new MixinBehavior<IDerived>(() =>
            {
                factoryRuns++;
                return new DerivedImpl();
            });
            var baseMixin = new MixinBehavior<IBase>(() =>
            {
                factoryRuns++;
                return new BaseImpl();
            });

            var stunt = new object();

            // Exact and inherited interface slots match.
            Assert.True(derivedMixin.AppliesTo(MethodInvocation.Create(stunt, DerivedMethod)));
            Assert.True(derivedMixin.AppliesTo(MethodInvocation.Create(stunt, BaseMethod)));

            // Base-only mixin matches base slot, never derived slot.
            Assert.True(baseMixin.AppliesTo(MethodInvocation.Create(stunt, BaseMethod)));
            Assert.False(baseMixin.AppliesTo(MethodInvocation.Create(stunt, DerivedMethod)));

            // Unrelated interfaces, base class members, constructors, and System.Object never match.
            Assert.False(derivedMixin.AppliesTo(MethodInvocation.Create(stunt, UnrelatedMethod)));
            Assert.False(derivedMixin.AppliesTo(MethodInvocation.Create(stunt, ClassMethod)));
            Assert.False(derivedMixin.AppliesTo(MethodInvocation.Create(stunt, ClassCtor)));
            Assert.False(derivedMixin.AppliesTo(MethodInvocation.Create(stunt, typeof(object).GetMethod(nameof(object.ToString))!)));
            Assert.False(derivedMixin.AppliesTo(MethodInvocation.Create(stunt, typeof(object).GetMethod(nameof(object.Equals), new[] { typeof(object) })!, stunt)));
            Assert.False(derivedMixin.AppliesTo(MethodInvocation.Create(stunt, typeof(object).GetMethod(nameof(object.GetHashCode))!)));

            // Matching never materialized any lazy factory.
            Assert.Equal(0, factoryRuns);
            Assert.False(derivedMixin.IsTargetCreated);
            Assert.False(derivedMixin.TryGetTarget(out _));
        }

        [Fact]
        public void ExcludedFromTryGetDirectTarget()
        {
            var pipeline = new BehaviorPipeline(new MixinBehavior<IBase>(new BaseImpl()));

            Assert.False(pipeline.TryGetDirectTarget(out var target));
            Assert.Null(target);
        }

        [Fact]
        public void ForwardsAndExposesTargetInspection()
        {
            var runs = 0;
            var mixin = new MixinBehavior<IBase>(() =>
            {
                runs++;
                return new BaseImpl();
            });

            Assert.False(mixin.IsTargetCreated);
            Assert.False(mixin.TryGetTarget(out var before));
            Assert.Null(before);

            var invocation = MethodInvocation.Create(new object(), BaseMethod,
                (target, call) => call.CreateValueReturn(((IBase)target).BaseCall()));

            var result = mixin.Execute(invocation, _ => throw new InvalidOperationException("next"));

            Assert.Equal("base", result.ReturnValue);
            Assert.Equal(1, runs);
            Assert.True(mixin.IsTargetCreated);
            Assert.True(mixin.TryGetTarget(out var after));
            Assert.IsType<BaseImpl>(after);
        }

        [Fact]
        public void NullLazyFactoryFallsThroughToNext()
        {
            var mixin = new MixinBehavior<IBase>(() => null);
            var invocation = MethodInvocation.Create(new object(), BaseMethod,
                (target, call) => call.CreateValueReturn(((IBase)target).BaseCall()));

            var result = mixin.Execute(invocation, call => call.CreateValueReturn("fallback"));

            Assert.Equal("fallback", result.ReturnValue);
            Assert.True(mixin.IsTargetCreated);
            Assert.False(mixin.TryGetTarget(out _));
        }

        [Fact]
        public async Task DisposableMixinRespectsForwardDisposeAndLazyCreation()
        {
            var owned = new DisposableContractImpl();
            var borrowedMixin = new MixinBehavior<IDisposableContract>(owned, forwardDispose: false);

            Assert.True(borrowedMixin.AppliesTo(MethodInvocation.Create(new object(), DisposeMethod)));
            Assert.True(borrowedMixin.AppliesTo(MethodInvocation.Create(new object(), DisposeAsyncMethod)));

            var syncReturn = borrowedMixin.Execute(
                MethodInvocation.Create(new object(), DisposeMethod, (t, c) =>
                {
                    ((IDisposable)t).Dispose();
                    return c.CreateReturn();
                }),
                _ => throw new InvalidOperationException("next"));
            Assert.Null(syncReturn.Exception);
            Assert.Equal(0, owned.Disposes);

            var asyncReturn = borrowedMixin.Execute(
                MethodInvocation.Create(new object(), DisposeAsyncMethod, (t, c) =>
                    c.CreateValueReturn(((IAsyncDisposable)t).DisposeAsync(), c.Arguments)),
                _ => throw new InvalidOperationException("next"));
            await Assert.IsType<ValueTask>(asyncReturn.ReturnValue);
            Assert.Equal(0, owned.AsyncDisposes);

            var lazyRuns = 0;
            var lazyMixin = new MixinBehavior<IDisposableContract>(() =>
            {
                lazyRuns++;
                return new DisposableContractImpl();
            });

            var uncreatedDispose = lazyMixin.Execute(
                MethodInvocation.Create(new object(), DisposeMethod, (t, c) =>
                {
                    ((IDisposable)t).Dispose();
                    return c.CreateReturn();
                }),
                _ => throw new InvalidOperationException("next"));
            Assert.Null(uncreatedDispose.Exception);
            Assert.Equal(0, lazyRuns);
            Assert.False(lazyMixin.IsTargetCreated);
        }

        public interface IBase
        {
            string BaseCall();
        }

        public interface IDerived : IBase
        {
            string DerivedCall();
        }

        public interface IOther
        {
            string OtherCall();
        }

        public interface IDisposableContract : IDisposable, IAsyncDisposable
        {
            string Ping();
        }

        public class BaseImpl : IBase
        {
            public string BaseCall() => "base";
        }

        public class DerivedImpl : IDerived
        {
            public string BaseCall() => "derived-base";
            public string DerivedCall() => "derived";
        }

        public class BaseClass
        {
            public virtual string ClassCall() => "class";
        }

        public class DisposableContractImpl : IDisposableContract
        {
            public int Disposes { get; private set; }
            public int AsyncDisposes { get; private set; }
            public string Ping() => "pong";
            public void Dispose() => Disposes++;
            public ValueTask DisposeAsync()
            {
                AsyncDisposes++;
                return default;
            }
        }
    }
}
