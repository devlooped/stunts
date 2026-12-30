using System.Collections.Generic;
using Stunts;
using Xunit;

namespace Library.Tests
{
    public class Tests
    {
        [Fact]
        public void EachProjectCreatesItsStunts()
        {
            StuntReference<ICalculator> stunt = Stunt.For<ICalculator>();
            ICalculator calculator = stunt.ToObject();
            stunt.AddBehavior((invocation, next) => invocation.CreateValueReturn(42));

            Assert.Equal(42, calculator.Add(1, 2));
            Assert.Same(typeof(Tests).Assembly, calculator.GetType().Assembly);
            Assert.Same(typeof(Calculators).Assembly, Calculators.Create().GetType().Assembly);
        }

        [Fact]
        public void BuilderIsTheOneOfThisProject()
        {
            StuntBuilder builder = Stunt.Builder().AddBehavior(new DefaultValueBehavior());

            Assert.Equal(0, builder.Build<ICalculator>().Add(1, 2));
            Assert.Same(typeof(Tests).Assembly, builder.GetType().Assembly);
        }

        [Fact]
        public void ClosesTheGenericMethodOfTheLibrary()
        {
            IDictionary<string, long> lookup = Calculators.Lookup<long>();

            Assert.False(lookup.TryGetValue("missing", out _));
            Assert.Same(typeof(Tests).Assembly, lookup.GetType().Assembly);
        }
    }
}
