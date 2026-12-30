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
        public void OnlyExplicitInternalsAreEnabled()
        {
            Assert.Equal(-1, new Contracts.Counter().Read());
            var access = Assert.Single(typeof(Tests).Assembly.CustomAttributes,
                attribute => attribute.AttributeType.FullName == "System.Runtime.CompilerServices.IgnoresAccessChecksToAttribute");
            Assert.Equal("InternalContracts", access.ConstructorArguments[0].Value);
        }

        [Fact]
        public void LibraryCreatesItsStunts()
            => Assert.Equal(0, Calculators.Create().Add(1, 2));

        [Fact]
        public void GenericWrapperClosesHere()
        {
            IDictionary<string, Contracts.Counter> lookup = Calculators.Lookup<Contracts.Counter>();

            Assert.False(lookup.TryGetValue("missing", out var counter));
            Assert.Null(counter);
            Assert.Same(typeof(Tests).Assembly, lookup.GetType().Assembly);
        }

        [Fact]
        public void LibraryAndTestsCloseTheSameStunt()
        {
            // Both register it under the assembly of the library, and either one works.
            Calculators.Lookup<int>().Add("count", 1);
            Calculators.CreateLookup(1).Add("count", 1);
        }
    }
}
