using System.Collections.Generic;
using Library;
using Xunit;

namespace Transitive.OptOut
{
    public class Tests
    {
        [Fact]
        public void CompilesNoStuntClass()
            => Assert.Null(typeof(Tests).Assembly.GetType("Stunts.Stunt"));

        [Fact]
        public void LibraryCreatesItsStunts()
            => Assert.Equal(0, Calculators.Create().Add(1, 2));

        // The generator still runs, for the generic methods of the library.
        [Fact]
        public void GenericWrapperClosesHere()
        {
            IDictionary<string, long> lookup = Calculators.Lookup<long>();

            Assert.False(lookup.TryGetValue("missing", out _));
            Assert.Same(typeof(Tests).Assembly, lookup.GetType().Assembly);
        }
    }
}
