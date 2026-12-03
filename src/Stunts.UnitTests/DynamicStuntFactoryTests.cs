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

            // Add has no body: the pipeline throws past the recorder, as for a compiled stunt.
            Assert.Equal(3, recorder.Invocations.Count);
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
        public void DelegateWithoutImplementationHasNoImplementation()
        {
            var (stunt, last) = Record<Action>();

            stunt();

            Assert.False(last().HasImplementation);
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
                return next(invocation, next);
            }));
            behaviors.Add(new DefaultValueBehavior());

            return (stunt, () => last!);
        }

        class RecordingBehaviorPipelineFactory : IBehaviorPipelineFactory
        {
            public BehaviorPipeline CreatePipeline<TStunt>() => new BehaviorPipeline(new RecordingBehavior());
        }
    }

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
