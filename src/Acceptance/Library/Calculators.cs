using System.Collections.Generic;
using Castle.Core.Logging;
using Stunts;

namespace Library
{
    public interface ICalculator
    {
        int Add(int x, int y);
    }

    public static class Calculators
    {
        internal static LoggerLevel GetLevel(LoggerLevel level = LoggerLevel.Warn) => level;

        public static ICalculator Create()
            => Stunt.For<ICalculator>().AddBehavior(new DefaultValueBehavior()).ToObject();

        // StuntBuilder and StuntReference<T> are types of Stunts.dll, so other projects can use these.
        public static StuntBuilder Builder() => Stunt.Builder().AddBehavior(new DefaultValueBehavior());

        public static ICalculator Build(StuntBuilder builder) => builder.Build<ICalculator>();

        public static StuntReference<ICalculator> Reference()
            => Stunt.For<ICalculator>().AddBehavior(new DefaultValueBehavior());

        // Closed by the C# projects that reference the library too, so they generate the same stunts.
        public static IDictionary<string, int> CreateLookup(int count)
        {
            var lookup = Lookup<int>();
            lookup.Add("count", count);
            return lookup;
        }

        // A generic wrapper: the C# projects that call it generate the stunts it closes.
        [StuntGenerator]
        public static IDictionary<string, T> Lookup<T>()
            => Stunt.For<IDictionary<string, T>>().AddBehavior(new DefaultValueBehavior()).ToObject();
    }
}
