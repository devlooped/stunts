using System.Collections.Generic;
using Stunts;

namespace Library
{
    public interface ICalculator
    {
        int Add(int x, int y);
    }

    public static class Calculators
    {
        public static ICalculator Create()
            => Stunt.For<ICalculator>().AddBehavior(new DefaultValueBehavior()).ToObject();

        // A generic wrapper: the C# projects that call it generate the stunts it closes.
        [StuntGenerator]
        public static IDictionary<string, T> Lookup<T>()
            => Stunt.For<IDictionary<string, T>>().AddBehavior(new DefaultValueBehavior()).ToObject();
    }
}
