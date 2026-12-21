using System.Reflection;

namespace Stunts
{
    partial class ArgumentCollection
    {
        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T>(ParameterInfo[] parameters, T arg)
            => Create(CopyParameters(parameters), arg);

        internal static ArgumentCollection Create<T>(ParameterList parameters, T arg)
            => parameters.Count != 1 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg),
            });

        internal static ArgumentCollection CreateTrusted<T>(ParameterList parameters, T arg)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T>(parameters[0], arg, trusted: true),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2>(ParameterInfo[] parameters, T1 arg1, T2 arg2)
            => Create(CopyParameters(parameters), arg1, arg2);

        internal static ArgumentCollection Create<T1, T2>(ParameterList parameters, T1 arg1, T2 arg2)
            => parameters.Count != 2 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3)
            => Create(CopyParameters(parameters), arg1, arg2, arg3);

        internal static ArgumentCollection Create<T1, T2, T3>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3)
            => parameters.Count != 3 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4);

        internal static ArgumentCollection Create<T1, T2, T3, T4>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
            => parameters.Count != 4 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
            => parameters.Count != 5 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6)
            => parameters.Count != 6 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6, arg7);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7)
            => parameters.Count != 7 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
                Argument.Create(parameters[6], arg7),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8)
            => parameters.Count != 8 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
                Argument.Create(parameters[6], arg7),
                Argument.Create(parameters[7], arg8),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9)
            => parameters.Count != 9 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
                Argument.Create(parameters[6], arg7),
                Argument.Create(parameters[7], arg8),
                Argument.Create(parameters[8], arg9),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10)
            => parameters.Count != 10 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
                Argument.Create(parameters[6], arg7),
                Argument.Create(parameters[7], arg8),
                Argument.Create(parameters[8], arg9),
                Argument.Create(parameters[9], arg10),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11)
            => parameters.Count != 11 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
                Argument.Create(parameters[6], arg7),
                Argument.Create(parameters[7], arg8),
                Argument.Create(parameters[8], arg9),
                Argument.Create(parameters[9], arg10),
                Argument.Create(parameters[10], arg11),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12)
            => parameters.Count != 12 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
                Argument.Create(parameters[6], arg7),
                Argument.Create(parameters[7], arg8),
                Argument.Create(parameters[8], arg9),
                Argument.Create(parameters[9], arg10),
                Argument.Create(parameters[10], arg11),
                Argument.Create(parameters[11], arg12),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13)
            => parameters.Count != 13 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
                Argument.Create(parameters[6], arg7),
                Argument.Create(parameters[7], arg8),
                Argument.Create(parameters[8], arg9),
                Argument.Create(parameters[9], arg10),
                Argument.Create(parameters[10], arg11),
                Argument.Create(parameters[11], arg12),
                Argument.Create(parameters[12], arg13),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14)
            => parameters.Count != 14 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
                Argument.Create(parameters[6], arg7),
                Argument.Create(parameters[7], arg8),
                Argument.Create(parameters[8], arg9),
                Argument.Create(parameters[9], arg10),
                Argument.Create(parameters[10], arg11),
                Argument.Create(parameters[11], arg12),
                Argument.Create(parameters[12], arg13),
                Argument.Create(parameters[13], arg14),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15)
            => parameters.Count != 15 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
                Argument.Create(parameters[6], arg7),
                Argument.Create(parameters[7], arg8),
                Argument.Create(parameters[8], arg9),
                Argument.Create(parameters[9], arg10),
                Argument.Create(parameters[10], arg11),
                Argument.Create(parameters[11], arg12),
                Argument.Create(parameters[12], arg13),
                Argument.Create(parameters[13], arg14),
                Argument.Create(parameters[14], arg15),
            });

        /// <summary>
        /// Creates an argument collection with the given parameter(s) and argument value(s).
        /// </summary>
        /// <exception cref="TargetParameterCountException">The <paramref name="parameters"/> does not contain 
        /// the same number of parameters for the given argument(s).</exception>
        public static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(ParameterInfo[] parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15, T16 arg16)
            => Create(CopyParameters(parameters), arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16);

        internal static ArgumentCollection Create<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15, T16 arg16)
            => parameters.Count != 16 ? throw new TargetParameterCountException() : new ArgumentCollection(parameters, new Argument?[]
            {
                Argument.Create(parameters[0], arg1),
                Argument.Create(parameters[1], arg2),
                Argument.Create(parameters[2], arg3),
                Argument.Create(parameters[3], arg4),
                Argument.Create(parameters[4], arg5),
                Argument.Create(parameters[5], arg6),
                Argument.Create(parameters[6], arg7),
                Argument.Create(parameters[7], arg8),
                Argument.Create(parameters[8], arg9),
                Argument.Create(parameters[9], arg10),
                Argument.Create(parameters[10], arg11),
                Argument.Create(parameters[11], arg12),
                Argument.Create(parameters[12], arg13),
                Argument.Create(parameters[13], arg14),
                Argument.Create(parameters[14], arg15),
                Argument.Create(parameters[15], arg16),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2>(ParameterList parameters, T1 arg1, T2 arg2)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6, T7>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
                new Argument<T7>(parameters[6], arg7, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6, T7, T8>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
                new Argument<T7>(parameters[6], arg7, trusted: true),
                new Argument<T8>(parameters[7], arg8, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6, T7, T8, T9>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
                new Argument<T7>(parameters[6], arg7, trusted: true),
                new Argument<T8>(parameters[7], arg8, trusted: true),
                new Argument<T9>(parameters[8], arg9, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
                new Argument<T7>(parameters[6], arg7, trusted: true),
                new Argument<T8>(parameters[7], arg8, trusted: true),
                new Argument<T9>(parameters[8], arg9, trusted: true),
                new Argument<T10>(parameters[9], arg10, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
                new Argument<T7>(parameters[6], arg7, trusted: true),
                new Argument<T8>(parameters[7], arg8, trusted: true),
                new Argument<T9>(parameters[8], arg9, trusted: true),
                new Argument<T10>(parameters[9], arg10, trusted: true),
                new Argument<T11>(parameters[10], arg11, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
                new Argument<T7>(parameters[6], arg7, trusted: true),
                new Argument<T8>(parameters[7], arg8, trusted: true),
                new Argument<T9>(parameters[8], arg9, trusted: true),
                new Argument<T10>(parameters[9], arg10, trusted: true),
                new Argument<T11>(parameters[10], arg11, trusted: true),
                new Argument<T12>(parameters[11], arg12, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
                new Argument<T7>(parameters[6], arg7, trusted: true),
                new Argument<T8>(parameters[7], arg8, trusted: true),
                new Argument<T9>(parameters[8], arg9, trusted: true),
                new Argument<T10>(parameters[9], arg10, trusted: true),
                new Argument<T11>(parameters[10], arg11, trusted: true),
                new Argument<T12>(parameters[11], arg12, trusted: true),
                new Argument<T13>(parameters[12], arg13, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
                new Argument<T7>(parameters[6], arg7, trusted: true),
                new Argument<T8>(parameters[7], arg8, trusted: true),
                new Argument<T9>(parameters[8], arg9, trusted: true),
                new Argument<T10>(parameters[9], arg10, trusted: true),
                new Argument<T11>(parameters[10], arg11, trusted: true),
                new Argument<T12>(parameters[11], arg12, trusted: true),
                new Argument<T13>(parameters[12], arg13, trusted: true),
                new Argument<T14>(parameters[13], arg14, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
                new Argument<T7>(parameters[6], arg7, trusted: true),
                new Argument<T8>(parameters[7], arg8, trusted: true),
                new Argument<T9>(parameters[8], arg9, trusted: true),
                new Argument<T10>(parameters[9], arg10, trusted: true),
                new Argument<T11>(parameters[10], arg11, trusted: true),
                new Argument<T12>(parameters[11], arg12, trusted: true),
                new Argument<T13>(parameters[12], arg13, trusted: true),
                new Argument<T14>(parameters[13], arg14, trusted: true),
                new Argument<T15>(parameters[14], arg15, trusted: true),
            });

        internal static ArgumentCollection CreateTrusted<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(ParameterList parameters, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15, T16 arg16)
            => new ArgumentCollection(parameters, new Argument?[]
            {
                new Argument<T1>(parameters[0], arg1, trusted: true),
                new Argument<T2>(parameters[1], arg2, trusted: true),
                new Argument<T3>(parameters[2], arg3, trusted: true),
                new Argument<T4>(parameters[3], arg4, trusted: true),
                new Argument<T5>(parameters[4], arg5, trusted: true),
                new Argument<T6>(parameters[5], arg6, trusted: true),
                new Argument<T7>(parameters[6], arg7, trusted: true),
                new Argument<T8>(parameters[7], arg8, trusted: true),
                new Argument<T9>(parameters[8], arg9, trusted: true),
                new Argument<T10>(parameters[9], arg10, trusted: true),
                new Argument<T11>(parameters[10], arg11, trusted: true),
                new Argument<T12>(parameters[11], arg12, trusted: true),
                new Argument<T13>(parameters[12], arg13, trusted: true),
                new Argument<T14>(parameters[13], arg14, trusted: true),
                new Argument<T15>(parameters[14], arg15, trusted: true),
                new Argument<T16>(parameters[15], arg16, trusted: true),
            });
    }
}
