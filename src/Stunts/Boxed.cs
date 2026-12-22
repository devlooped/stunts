using System.Runtime.CompilerServices;

namespace Stunts
{
    static class HotPath
    {
#if NET5_0_OR_GREATER
        public const MethodImplOptions AggressiveOpt = MethodImplOptions.AggressiveOptimization;
        public const MethodImplOptions InlineOpt = MethodImplOptions.AggressiveInlining | MethodImplOptions.AggressiveOptimization;
#else
        public const MethodImplOptions AggressiveOpt = (MethodImplOptions)0;
        public const MethodImplOptions InlineOpt = MethodImplOptions.AggressiveInlining;
#endif
    }

    /// <summary>
    /// Cached boxed primitives for common immutable value types to avoid repeated
    /// heap allocations when exposing typed values through <see cref="object"/> APIs.
    /// </summary>
    static class Boxed
    {
        const int MinInt = -16;
        const int MaxInt = 256;

        public static readonly object True = true;
        public static readonly object False = false;
        static readonly object[] Ints = CreateInts();

        static object[] CreateInts()
        {
            var values = new object[MaxInt - MinInt + 1];
            for (var i = 0; i < values.Length; i++)
                values[i] = i + MinInt;
            return values;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static object Box(bool value) => value ? True : False;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static object Box(int value)
            => (uint)(value - MinInt) <= (uint)(MaxInt - MinInt)
                ? Ints[value - MinInt]
                : value;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static object? Box<T>(T? value)
        {
            if (typeof(T) == typeof(int))
                return Box(Unsafe.As<T, int>(ref value!));
            if (typeof(T) == typeof(bool))
                return Box(Unsafe.As<T, bool>(ref value!));
            return value;
        }
    }
}
