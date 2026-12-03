#pragma warning disable IDE0079
#pragma warning disable CS0436
using System;
using Xunit;

namespace Stunts.Scenarios.HasImplementation
{
    public interface ICalculator
    {
        int Add(int x, int y);
        int Count();
        bool TryAdd(int x, int y, out int z);
        string Name { get; set; }
        int this[int index] { get; }
        event EventHandler Changed;
        T Echo<T>(T value);
        int Sum(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9,
            int a10, int a11, int a12, int a13, int a14, int a15, int a16, int a17);
        int Twice(int x) => x * 2;
    }

    public abstract class CalculatorBase
    {
        public abstract int Add(int x, int y);
        public abstract bool TryAdd(int x, int y, out int z);
        public virtual int Subtract(int x, int y) => x - y;
    }

    public class Calculator : CalculatorBase, ICalculator
    {
        public override int Add(int x, int y) => x + y;
        public int Count() => 42;
        public override bool TryAdd(int x, int y, out int z)
        {
            z = x + y;
            return true;
        }
        public string Name { get; set; } = "";
        public int this[int index] => index * 10;
        public event EventHandler Changed = (_, _) => { };
        public T Echo<T>(T value) => value;
        public int Sum(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8, int a9,
            int a10, int a11, int a12, int a13, int a14, int a15, int a16, int a17)
            => a1 + a2 + a3 + a4 + a5 + a6 + a7 + a8 + a9 + a10 + a11 + a12 + a13 + a14 + a15 + a16 + a17;
        public override int Subtract(int x, int y) => y - x;
        public bool HasHandlers => Changed.GetInvocationList().Length > 1;
    }

    public class Test : IRunnable
    {
        public void Run()
        {
            InterfaceMembersHaveNoImplementation();
            InterfaceMembersForwardToAnotherTarget();
            DefaultInterfaceMemberHasImplementation();
            AbstractMembersHaveNoImplementation();
            VirtualMemberHasImplementation();
            PipelineWithoutBehaviorsStillThrows();
        }

        // Records the invocation and ends it with a default value.
        static (T Stunt, Func<IMethodInvocation> Last) Record<T>() where T : class
        {
            IMethodInvocation last = null;
            var reference = Stunt.For<T>()
                .AddBehavior((invocation, next) =>
                {
                    last = invocation;
                    return next(invocation, next);
                })
                .AddBehavior(new DefaultValueBehavior());

            return (reference.ToObject(), () => last);
        }

        public void InterfaceMembersHaveNoImplementation()
        {
            var (stunt, last) = Record<ICalculator>();

            void NoBody(Action call)
            {
                call();
                Assert.False(last().HasImplementation, last().ToString());
                Assert.Throws<NotImplementedException>(() => last().Invoke(stunt));
                Assert.Throws<NotImplementedException>(() => last().CreateInvokeReturn());
            }

            NoBody(() => stunt.Add(2, 3));
            NoBody(() => stunt.Count());
            NoBody(() => stunt.TryAdd(2, 3, out _));
            NoBody(() => _ = stunt.Name);
            NoBody(() => stunt.Name = "stunt");
            NoBody(() => _ = stunt[1]);
            NoBody(() => stunt.Changed += (_, _) => { });
            NoBody(() => stunt.Echo("hi"));
            NoBody(() => stunt.Sum(1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1));
        }

        public void InterfaceMembersForwardToAnotherTarget()
        {
            var (stunt, last) = Record<ICalculator>();
            var target = new Calculator();

            stunt.Add(2, 3);
            Assert.Equal(5, last().Invoke(target).ReturnValue);

            stunt.Count();
            Assert.Equal(42, last().Invoke(target).ReturnValue);

            stunt.TryAdd(2, 3, out _);
            var tried = last().Invoke(target);
            Assert.Equal(true, tried.ReturnValue);
            Assert.Equal(5, tried.Outputs.Get<int>("z"));

            stunt.Name = "forwarded";
            last().Invoke(target);
            Assert.Equal("forwarded", target.Name);

            _ = stunt[2];
            Assert.Equal(20, last().Invoke(target).ReturnValue);

            stunt.Changed += (_, _) => { };
            last().Invoke(target);
            Assert.True(target.HasHandlers);

            stunt.Echo("hi");
            Assert.Equal("hi", last().Invoke(target).ReturnValue);

            stunt.Sum(1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1);
            Assert.Equal(17, last().Invoke(target).ReturnValue);
        }

        public void DefaultInterfaceMemberHasImplementation()
        {
            var (stunt, last) = Record<ICalculator>();

            stunt.Twice(4);

            Assert.True(last().HasImplementation);
            Assert.Equal(8, last().Invoke(stunt).ReturnValue);
            Assert.Equal(8, last().CreateInvokeReturn().ReturnValue);
            Assert.Equal(8, last().Invoke(new Calculator()).ReturnValue);
        }

        public void AbstractMembersHaveNoImplementation()
        {
            var (stunt, last) = Record<CalculatorBase>();
            var target = new Calculator();

            stunt.Add(2, 3);
            Assert.False(last().HasImplementation);
            Assert.Throws<NotImplementedException>(() => last().Invoke(stunt));
            Assert.Equal(5, last().Invoke(target).ReturnValue);

            stunt.TryAdd(2, 3, out _);
            Assert.False(last().HasImplementation);
            Assert.Throws<NotImplementedException>(() => last().Invoke(stunt));
            Assert.Equal(5, last().Invoke(target).Outputs.Get<int>("z"));
        }

        public void VirtualMemberHasImplementation()
        {
            var (stunt, last) = Record<CalculatorBase>();

            stunt.Subtract(5, 3);

            Assert.True(last().HasImplementation);
            Assert.Equal(2, last().Invoke(stunt).ReturnValue);
            Assert.Equal(-2, last().Invoke(new Calculator()).ReturnValue);
        }

        public void PipelineWithoutBehaviorsStillThrows()
        {
            ICalculator calculator = Stunt.Of<ICalculator>();
            CalculatorBase calculatorBase = Stunt.Of<CalculatorBase>();

            Assert.Throws<NotImplementedException>(() => calculator.Add(2, 3));
            Assert.Throws<NotImplementedException>(() => calculatorBase.Add(2, 3));
            Assert.Equal(8, calculator.Twice(4));
            Assert.Equal(2, calculatorBase.Subtract(5, 3));
        }
    }
}
