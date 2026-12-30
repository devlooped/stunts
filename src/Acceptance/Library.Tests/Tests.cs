using System.Collections.Generic;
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
        public void BuildsItsOwnStunts()
        {
            StuntBuilder builder = Stunt.Builder().AddBehavior(new DefaultValueBehavior());
            ICalculator calculator = builder.Build<ICalculator>();

            Assert.Equal(0, calculator.Add(1, 2));
            Assert.Same(typeof(Tests).Assembly, calculator.GetType().Assembly);
        }

        [Fact]
        public void SharesBuildersAndReferencesWithTheLibrary()
        {
            // Each project builds its own stunts, also with the builder of the other one.
            StuntBuilder builder = Calculators.Builder();
            ICalculator calculator = builder.Build<ICalculator>();
            Assert.Equal(0, calculator.Add(1, 2));
            Assert.Same(typeof(Tests).Assembly, calculator.GetType().Assembly);
            Assert.Same(typeof(Calculators).Assembly, Calculators.Build(builder).GetType().Assembly);

            StuntReference<ICalculator> reference = Calculators.Reference();
            reference.InsertBehavior(0, (invocation, next) => invocation.CreateValueReturn(42));
            Assert.Equal(42, reference.ToObject().Add(1, 2));
            Assert.Same(typeof(Calculators).Assembly, reference.ToObject().GetType().Assembly);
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
