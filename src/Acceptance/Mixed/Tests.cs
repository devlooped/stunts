using System.Collections.Generic;
using Library;
using Stunts;
using Xunit;

namespace Mixed
{
    public class Tests
    {
        [Fact]
        public void WrapperOfTheLibraryFallsBackToRunTimeStunts()
        {
            IDictionary<string, long> lookup = Calculators.Lookup<long>();

            Assert.True(lookup.GetType().Assembly.IsDynamic);
            // The library configured the behaviors before it created the stunt.
            Assert.IsType<DefaultValueBehavior>(Assert.Single(((IStunt)lookup).Behaviors));
            Assert.False(lookup.TryGetValue("missing", out _));
        }

        [Fact]
        public void LibraryKeepsItsCompileTimeStunts()
        {
            Assert.Same(typeof(Calculators).Assembly, Calculators.Create().GetType().Assembly);
            Assert.Same(typeof(Calculators).Assembly, Calculators.Lookup<int>().GetType().Assembly);
        }

        [Fact]
        public void ProjectCreatesRunTimeStunts()
        {
            ICalculator calculator = Stunt.For<ICalculator>().AddBehavior(new DefaultValueBehavior()).ToObject();

            Assert.True(calculator.GetType().Assembly.IsDynamic);
            Assert.Equal(0, calculator.Add(1, 2));
        }
    }
}
