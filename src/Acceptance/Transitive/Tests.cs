using System.Collections.Generic;
using Library;
using Xunit;

namespace Transitive
{
    public class Tests
    {
        [Fact]
        public void CompilesNoStuntClass()
            => Assert.Null(typeof(Tests).Assembly.GetType("Stunts.Stunt"));

        [Fact]
        public void LibraryCreatesItsStunts()
            => Assert.Equal(0, Calculators.Create().Add(1, 2));

        [Fact]
        public void GenericWrapperClosesHere()
        {
            IDictionary<string, int> lookup = Calculators.Lookup<int>();

            Assert.Equal(0, lookup.Count);
            Assert.Same(typeof(Tests).Assembly, lookup.GetType().Assembly);
        }
    }
}
