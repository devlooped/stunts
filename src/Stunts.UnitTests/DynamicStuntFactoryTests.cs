using System;
using System.Reflection;
using Sample;
using Xunit;

namespace Stunts.UnitTests
{
    public class DynamicStuntFactoryTests
    {
        public void test() => Console.WriteLine(typeof(DynamicStuntFactory).AssemblyQualifiedName);

        [Fact]
        public void TestFactory()
        {
            var factory = new DynamicStuntFactory();


            var stunt = new StuntReference<ICalculator>((ICalculator)factory.CreateStunt(Assembly.GetExecutingAssembly(),
                typeof(ICalculator), Array.Empty<Type>(), Array.Empty<object>()));

            ICalculator calculator = stunt.ToObject();

            var recorder = new RecordingBehavior();
            stunt.AddBehavior(recorder);

            stunt.AddBehavior(
                (m, n) => new MethodReturn(m, "foo", m.Arguments),
                m => m.MethodBase.Name == "ToString",
                "ToString");

            stunt.AddBehavior(
                (m, n) => new MethodReturn(m, 42, m.Arguments),
                m => m.MethodBase.Name == "GetHashCode",
                "GetHashCode");

            stunt.AddBehavior(
                (m, n) => new MethodReturn(m, true, m.Arguments),
                m => m.MethodBase.Name == "Equals",
                "Equals");

            Assert.Equal("foo", calculator.ToString());
            Assert.Equal(42, calculator.GetHashCode());
            Assert.True(calculator.Equals("foo"));
            Assert.Throws<NotImplementedException>(() => calculator.Add(2, 3));

            Assert.Equal(4, recorder.Invocations.Count);
            Assert.Equal(nameof(ICalculator.Add), recorder.Invocations[3].Invocation.MethodBase.Name);
            Assert.IsType<NotImplementedException>(recorder.Invocations[3].Return.Exception);
        }

        [Fact]
        public void DelegateForwardsToTheImplementation()
        {
            var factory = new DynamicStuntFactory();
            var called = false;
            Action implementation = () => called = true;

            var action = (Action)factory.CreateStunt(
                Assembly.GetExecutingAssembly(),
                typeof(Action),
                Array.Empty<Type>(),
                new object[] { implementation });

            action();

            Assert.True(called);
        }

        [Fact]
        public void DelegateWithoutImplementationThrows()
        {
            var factory = new DynamicStuntFactory();
            var action = (Action)factory.CreateStunt(
                Assembly.GetExecutingAssembly(),
                typeof(Action),
                Array.Empty<Type>(),
                Array.Empty<object>());

            Assert.Throws<NotImplementedException>(() => action());
        }

        [Fact]
        public void ConstructorInterceptionNotSupported()
        {
            using var ambient = BehaviorPipelineFactory.UseAmbient(new RecordingBehaviorPipelineFactory());
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());

            var stunt = Stunt.For<ICalculator>();
            _ = stunt.ToObject();

            Assert.Single(stunt.Behaviors);
            // Cannot record ctor call
            Assert.Empty(((RecordingBehavior)stunt.Behaviors[0]).Invocations);
        }

        [Fact]
        public void InterfaceMemberHasNoImplementation()
        {
            var (stunt, last) = Record<IDynamicCalculator>();
            var target = new DynamicCalculator();

            stunt.Add(2, 3);
            Assert.False(last().HasImplementation);
            Assert.Throws<NotImplementedException>(() => last().Invoke(stunt).ReturnValue);
            Assert.Equal(5, last().Invoke(target).ReturnValue);

            stunt.TryAdd(2, 3, out _);
            Assert.False(last().HasImplementation);
            var tried = last().Invoke(target);
            Assert.Equal(true, tried.ReturnValue);
            Assert.Equal(5, tried.Outputs.Get<int>("z"));

            stunt.Name = "forwarded";
            Assert.False(last().HasImplementation);
            last().Invoke(target);
            Assert.Equal("forwarded", target.Name);

            stunt.Echo("hi");
            Assert.False(last().HasImplementation);
            Assert.Equal("hi", last().Invoke(target).ReturnValue);
        }

        [Fact]
        public void DefaultInterfaceMemberHasImplementation()
        {
            var (stunt, last) = Record<IDynamicCalculator>();

            stunt.Twice(4);

            Assert.True(last().HasImplementation);
            Assert.Equal(8, last().Invoke(stunt).ReturnValue);
            Assert.Equal(8, last().Invoke(new DynamicCalculator()).ReturnValue);
        }

        [Fact]
        public void AbstractMemberHasNoImplementation()
        {
            var (stunt, last) = Record<DynamicCalculatorBase>();

            stunt.Add(2, 3);

            Assert.False(last().HasImplementation);
            Assert.Throws<NotImplementedException>(() => last().Invoke(stunt).ReturnValue);
            Assert.Equal(5, last().Invoke(new DynamicCalculator()).ReturnValue);
        }

        [Fact]
        public void VirtualMemberHasImplementation()
        {
            var (stunt, last) = Record<DynamicCalculatorBase>();

            stunt.Subtract(5, 3);

            Assert.True(last().HasImplementation);
            Assert.Equal(2, last().Invoke(stunt).ReturnValue);
            Assert.Equal(-2, last().Invoke(new DynamicCalculator()).ReturnValue);
        }

        [Fact]
        public void ForwardedExceptionPropagates()
        {
            var (stunt, last) = Record<IDynamicCalculator>();

            stunt.Add(2, 3);

            Assert.Throws<InvalidOperationException>(() => last().Invoke(new DynamicCalculator { Broken = true }));
        }

        [Fact]
        public void RecordingBehaviorRecordsThrowingForwardedTarget()
        {
            var factory = new DynamicStuntFactory();
            var stunt = new StuntReference<IDynamicCalculator>((IDynamicCalculator)factory.CreateStunt(
                Assembly.GetExecutingAssembly(),
                typeof(IDynamicCalculator),
                Array.Empty<Type>(),
                Array.Empty<object>()));

            var recorder = new RecordingBehavior();
            var target = new DynamicCalculator { Broken = true };
            stunt.AddBehavior(recorder);
            stunt.AddBehavior(new TargetBehavior(target));

            IDynamicCalculator calculator = stunt.ToObject();

            var thrown = Assert.Throws<InvalidOperationException>(() => calculator.Add(2, 3));

            var recorded = Assert.Single(recorder.Invocations);
            Assert.Equal(nameof(IDynamicCalculator.Add), recorded.Invocation.MethodBase.Name);
            Assert.Same(thrown, recorded.Return.Exception);
        }

        [Fact]
        public void DelegateWithoutImplementationHasNoImplementation()
        {
            var (stunt, last) = Record<Action>();

            stunt();

            Assert.False(last().HasImplementation);
        }

        [Fact]
        public void DelegateForwardsToTargetBehavior()
        {
            var factory = new DynamicStuntFactory();
            var implCalled = false;
            DynamicTransform implementation = (int seed, ref int factor, out int total) =>
            {
                implCalled = true;
                total = -1;
                return -1;
            };
            DynamicTransform target = (int seed, ref int factor, out int total) =>
            {
                total = seed * factor;
                factor += 10;
                return total + 1;
            };

            foreach (var withBody in new[] { true, false })
            {
                var sole = (DynamicTransform)factory.CreateStunt(
                    Assembly.GetExecutingAssembly(),
                    typeof(DynamicTransform),
                    Array.Empty<Type>(),
                    withBody ? new object[] { implementation } : Array.Empty<object>());
                ((IStunt)sole.Target!).Behaviors.Add(new TargetBehavior(target));

                var soleFactor = 5;
                Assert.Equal(11, sole(2, ref soleFactor, out var soleTotal));
                Assert.Equal(15, soleFactor);
                Assert.Equal(10, soleTotal);

                var stunt = (DynamicTransform)factory.CreateStunt(
                    Assembly.GetExecutingAssembly(),
                    typeof(DynamicTransform),
                    Array.Empty<Type>(),
                    withBody ? new object[] { implementation } : Array.Empty<object>());

                bool? hasImpl = null;
                var behaviors = ((IStunt)stunt.Target!).Behaviors;
                behaviors.Add(new AnonymousBehavior((invocation, next) =>
                {
                    hasImpl = invocation.HasImplementation;
                    invocation.Arguments.SetValue("seed", 7);
                    invocation.Arguments.SetValue("factor", 3);
                    return next(invocation);
                }));
                behaviors.Add(new TargetBehavior(target));

                var factor = 2;
                Assert.Equal(22, stunt(1, ref factor, out var total));
                Assert.Equal(13, factor);
                Assert.Equal(21, total);
                Assert.Equal(withBody, hasImpl);
            }

            Assert.False(implCalled);

            var fallback = (Func<int>)factory.CreateStunt(
                Assembly.GetExecutingAssembly(),
                typeof(Func<int>),
                Array.Empty<Type>(),
                new object[] { (Func<int>)(() => 7) });
            ((IStunt)fallback.Target!).Behaviors.Add(new TargetBehavior(() => null));
            Assert.Equal(7, fallback());

            var missing = (Func<int>)factory.CreateStunt(
                Assembly.GetExecutingAssembly(),
                typeof(Func<int>),
                Array.Empty<Type>(),
                Array.Empty<object>());
            ((IStunt)missing.Target!).Behaviors.Add(new TargetBehavior(() => null));
            Assert.Throws<NotImplementedException>(() => missing());
        }

        [Fact]
        public void DelegateInvocationInvokeForwardsToTargetDelegate()
        {
            var factory = new DynamicStuntFactory();
            var implCalled = false;
            DynamicTransform implementation = (int seed, ref int factor, out int total) =>
            {
                implCalled = true;
                total = seed + factor;
                factor += 1;
                return total;
            };
            DynamicTransform target = (int seed, ref int factor, out int total) =>
            {
                total = seed * factor;
                factor += 10;
                return total + 1;
            };
            DynamicTransform broken = (int seed, ref int factor, out int total) => throw new InvalidOperationException();

            var (withoutBody, lastWithoutBody) = Record<DynamicTransform>();
            var factor = 5;
            withoutBody(2, ref factor, out _);

            Assert.False(lastWithoutBody().HasImplementation);
            Assert.Throws<NotImplementedException>(() => lastWithoutBody().Invoke(lastWithoutBody().Target));
            var forwarded = lastWithoutBody().Invoke(target);
            Assert.Equal(11, forwarded.ReturnValue);
            Assert.Equal(15, forwarded.Outputs.Get<int>("factor"));
            Assert.Equal(10, forwarded.Outputs.Get<int>("total"));
            Assert.Throws<InvalidOperationException>(() => lastWithoutBody().Invoke(broken));

            IMethodInvocation? lastWithBody = null;
            var withBody = (DynamicTransform)factory.CreateStunt(
                Assembly.GetExecutingAssembly(),
                typeof(DynamicTransform),
                Array.Empty<Type>(),
                new object[] { implementation });
            var behaviors = ((IStunt)withBody.Target!).Behaviors;
            behaviors.Add(new AnonymousBehavior((invocation, next) =>
            {
                lastWithBody = invocation;
                return next(invocation);
            }));
            behaviors.Add(new DefaultValueBehavior());

            factor = 5;
            withBody(2, ref factor, out _);

            Assert.True(lastWithBody!.HasImplementation);
            var forwardedWithBody = lastWithBody.Invoke(target);
            Assert.Equal(11, forwardedWithBody.ReturnValue);
            Assert.Equal(15, forwardedWithBody.Outputs.Get<int>("factor"));
            Assert.Equal(10, forwardedWithBody.Outputs.Get<int>("total"));
            Assert.False(implCalled);

            var selfResult = lastWithBody.Invoke(lastWithBody.Target);
            Assert.Equal(7, selfResult.ReturnValue);
            Assert.Equal(6, selfResult.Outputs.Get<int>("factor"));
            Assert.Equal(7, selfResult.Outputs.Get<int>("total"));
            Assert.True(implCalled);
        }

        // Records the invocation and ends it with a default value.
        static (T Stunt, Func<IMethodInvocation> Last) Record<T>() where T : class
        {
            IMethodInvocation? last = null;
            var stunt = (T)new DynamicStuntFactory().CreateStunt(
                Assembly.GetExecutingAssembly(), typeof(T), Array.Empty<Type>(), Array.Empty<object>());
            var behaviors = stunt is Delegate action ? ((IStunt)action.Target!).Behaviors : ((IStunt)stunt).Behaviors;

            behaviors.Add(new AnonymousBehavior((invocation, next) =>
            {
                last = invocation;
                return next(invocation);
            }));
            behaviors.Add(new DefaultValueBehavior());

            return (stunt, () => last!);
        }

        class RecordingBehaviorPipelineFactory : IBehaviorPipelineFactory
        {
            public BehaviorPipeline CreatePipeline<TStunt>() => new BehaviorPipeline(new RecordingBehavior());
        }
    }

    public delegate int DynamicTransform(int seed, ref int factor, out int total);

    public interface IDynamicCalculator
    {
        int Add(int x, int y);
        bool TryAdd(int x, int y, out int z);
        string Name { get; set; }
        T Echo<T>(T value);
        int Twice(int x) => x * 2;
    }

    public abstract class DynamicCalculatorBase
    {
        public abstract int Add(int x, int y);
        public virtual int Subtract(int x, int y) => x - y;
    }

    public class DynamicCalculator : DynamicCalculatorBase, IDynamicCalculator
    {
        public bool Broken { get; set; }
        public override int Add(int x, int y) => Broken ? throw new InvalidOperationException() : x + y;
        public bool TryAdd(int x, int y, out int z)
        {
            z = x + y;
            return true;
        }
        public string Name { get; set; } = "";
        public T Echo<T>(T value) => value;
        public override int Subtract(int x, int y) => y - x;
    }
}
