using System;
using Stunts;
using Xunit;

namespace DynamicOnly
{
    public interface ICalculator
    {
        int Add(int x, int y);
    }

    public class Named
    {
        public Named(string? name, string value) => (Name, Value) = (name, value);
        public string? Name { get; }
        public string Value { get; }
        public virtual string Describe() => Name + Value;
    }

    public class Tests
    {
        // The only test of this assembly, so the builder is the first Stunts call of the process.
        [Fact]
        public void CreatesStunts()
        {
            var built = new StuntBuilder().AddBehavior(new DefaultValueBehavior()).Build<ICalculator>();
            Assert.Equal(0, built.Add(1, 2));
            Assert.IsType<DynamicStuntFactory>(StuntFactory.GetFactory(typeof(Tests).Assembly));

            // Nullable is enabled and warnings are errors: a null constructor argument must not warn (CS8625).
            Assert.Equal("value", Stunt.Of<Named>(null, "value").Value);

            ICalculator calculator = Stunt.For<ICalculator, IDisposable>().AddBehavior(new DefaultValueBehavior()).ToObject();
            Assert.Equal(0, calculator.Add(1, 2));
        }
    }
}
