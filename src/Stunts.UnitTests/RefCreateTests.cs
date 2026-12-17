using System;
using System.Collections.Generic;
using System.Reflection;
using Xunit;

namespace Stunts.UnitTests
{
    public class RefCreateTests
    {
        [Fact]
        public void CreatesTypedRefWithoutCasting()
        {
            Ref val = Ref.Create(typeof(int), 42);
            Ref str = Ref.Create(typeof(string), null);

            Assert.IsType<Ref<int>>(val);
            Assert.Equal(42, ((Ref<int>)val).Value);
            Assert.IsType<Ref<string>>(str);
            Assert.Null(((Ref<string>)str).Value);
        }

        [Fact]
        public void NullTypeThrows() => Assert.Throws<ArgumentNullException>(() => Ref.Create(null!, 1));

        [Fact]
        public void VoidTypeThrows() => Assert.Throws<ArgumentException>(() => Ref.Create(typeof(void), null));

        [Fact]
        public void IncompatibleValueThrows() => Assert.Throws<ArgumentException>(() => Ref.Create(typeof(int), "foo"));

        [Fact]
        public void SatisfiesRefIntReturn()
        {
            var stunt = new CounterStunt();
            stunt.AddBehavior((invocation, next) =>
                invocation.CreateValueReturn(Ref.Create(typeof(int), 99), invocation.Arguments));

            ICounter counter = stunt;
            ref int value = ref counter.Current();

            Assert.Equal(99, value);
        }

        public interface ICounter
        {
            ref int Current();
        }

        class CounterStunt : ICounter, IStunt
        {
            BehaviorPipeline pipeline = new();

            public IList<IStuntBehavior> Behaviors => pipeline.Behaviors;

            public ref int Current()
            {
                var returns = pipeline.Execute(MethodInvocation.Create(this, MethodBase.GetCurrentMethod()!));
                return ref ((Ref<int>)returns.ReturnValue!).Value;
            }
        }
    }
}
