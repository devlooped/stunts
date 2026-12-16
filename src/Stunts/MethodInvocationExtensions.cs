using System.ComponentModel;
using System.Reflection;

namespace Stunts
{
    /// <summary>
    /// Usability overloads for working with <see cref="IMethodInvocation"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class MethodInvocationExtensions
    {
        /// <summary>
        /// Registers a behavior in the pipeline that should be skipped during this invocation 
        /// by adding it to the <see cref="IMethodInvocation.SkipBehaviors"/> list.
        /// </summary>
        public static void SkipBehavior<TBehavior>(this IMethodInvocation invocation)
            => invocation.SkipBehaviors.Add(typeof(TBehavior));

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn(this IMethodInvocation invocation)
            => invocation.CreateValueReturn(null, invocation.Arguments);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T>(this IMethodInvocation invocation, T arg)
            => invocation.CreateValueReturn<object?, T>(null, arg);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2>(this IMethodInvocation invocation, T1 arg1, T2 arg2)
            => invocation.CreateValueReturn<object?, T1, T2>(null, arg1, arg2);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3)
            => invocation.CreateValueReturn<object?, T1, T2, T3>(null, arg1, arg2, arg3);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4>(null, arg1, arg2, arg3, arg4);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5>(null, arg1, arg2, arg3, arg4, arg5);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6>(null, arg1, arg2, arg3, arg4, arg5, arg6);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6, T7>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6, T7>(null, arg1, arg2, arg3, arg4, arg5, arg6, arg7);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6, T7, T8>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6, T7, T8>(null, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6, T7, T8, T9>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6, T7, T8, T9>(null, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(null, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(null, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(null, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(null, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(null, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(null, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation.
        /// </summary>
        public static IMethodReturn CreateReturn<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(this IMethodInvocation invocation, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15, T16 arg16)
            => invocation.CreateValueReturn<object?, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(null, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult>(this IMethodInvocation invocation, TResult result)
            => invocation.CreateValueReturn(result, invocation.Arguments);

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T>(this IMethodInvocation invocation, TResult result, T arg)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 1)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg));

            var values = BeginOutputsOnly(invocation, meta, 1);
            SetOutput(meta, values, 0, arg);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 2)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2));

            var values = BeginOutputsOnly(invocation, meta, 2);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 3)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3));

            var values = BeginOutputsOnly(invocation, meta, 3);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 4)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4));

            var values = BeginOutputsOnly(invocation, meta, 4);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 5)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5));

            var values = BeginOutputsOnly(invocation, meta, 5);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 6)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6));

            var values = BeginOutputsOnly(invocation, meta, 6);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 7)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7));

            var values = BeginOutputsOnly(invocation, meta, 7);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            SetOutput(meta, values, 6, arg7);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 8)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8));

            var values = BeginOutputsOnly(invocation, meta, 8);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            SetOutput(meta, values, 6, arg7);
            SetOutput(meta, values, 7, arg8);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 9)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9));

            var values = BeginOutputsOnly(invocation, meta, 9);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            SetOutput(meta, values, 6, arg7);
            SetOutput(meta, values, 7, arg8);
            SetOutput(meta, values, 8, arg9);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 10)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10));

            var values = BeginOutputsOnly(invocation, meta, 10);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            SetOutput(meta, values, 6, arg7);
            SetOutput(meta, values, 7, arg8);
            SetOutput(meta, values, 8, arg9);
            SetOutput(meta, values, 9, arg10);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 11)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11));

            var values = BeginOutputsOnly(invocation, meta, 11);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            SetOutput(meta, values, 6, arg7);
            SetOutput(meta, values, 7, arg8);
            SetOutput(meta, values, 8, arg9);
            SetOutput(meta, values, 9, arg10);
            SetOutput(meta, values, 10, arg11);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 12)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12));

            var values = BeginOutputsOnly(invocation, meta, 12);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            SetOutput(meta, values, 6, arg7);
            SetOutput(meta, values, 7, arg8);
            SetOutput(meta, values, 8, arg9);
            SetOutput(meta, values, 9, arg10);
            SetOutput(meta, values, 10, arg11);
            SetOutput(meta, values, 11, arg12);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 13)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13));

            var values = BeginOutputsOnly(invocation, meta, 13);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            SetOutput(meta, values, 6, arg7);
            SetOutput(meta, values, 7, arg8);
            SetOutput(meta, values, 8, arg9);
            SetOutput(meta, values, 9, arg10);
            SetOutput(meta, values, 10, arg11);
            SetOutput(meta, values, 11, arg12);
            SetOutput(meta, values, 12, arg13);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 14)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14));

            var values = BeginOutputsOnly(invocation, meta, 14);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            SetOutput(meta, values, 6, arg7);
            SetOutput(meta, values, 7, arg8);
            SetOutput(meta, values, 8, arg9);
            SetOutput(meta, values, 9, arg10);
            SetOutput(meta, values, 10, arg11);
            SetOutput(meta, values, 11, arg12);
            SetOutput(meta, values, 12, arg13);
            SetOutput(meta, values, 13, arg14);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 15)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15));

            var values = BeginOutputsOnly(invocation, meta, 15);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            SetOutput(meta, values, 6, arg7);
            SetOutput(meta, values, 7, arg8);
            SetOutput(meta, values, 8, arg9);
            SetOutput(meta, values, 9, arg10);
            SetOutput(meta, values, 10, arg11);
            SetOutput(meta, values, 11, arg12);
            SetOutput(meta, values, 12, arg13);
            SetOutput(meta, values, 13, arg14);
            SetOutput(meta, values, 14, arg15);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15, T16 arg16)
        {
            var meta = MethodMetadata.Get(invocation.MethodBase);
            if (meta.Parameters.Count == 16)
                return invocation.CreateValueReturn(result, ArgumentCollection.Create(meta.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16));

            var values = BeginOutputsOnly(invocation, meta, 16);
            SetOutput(meta, values, 0, arg1);
            SetOutput(meta, values, 1, arg2);
            SetOutput(meta, values, 2, arg3);
            SetOutput(meta, values, 3, arg4);
            SetOutput(meta, values, 4, arg5);
            SetOutput(meta, values, 5, arg6);
            SetOutput(meta, values, 6, arg7);
            SetOutput(meta, values, 7, arg8);
            SetOutput(meta, values, 8, arg9);
            SetOutput(meta, values, 9, arg10);
            SetOutput(meta, values, 10, arg11);
            SetOutput(meta, values, 11, arg12);
            SetOutput(meta, values, 12, arg13);
            SetOutput(meta, values, 13, arg14);
            SetOutput(meta, values, 14, arg15);
            SetOutput(meta, values, 15, arg16);
            return invocation.CreateValueReturn(result, new ArgumentCollection(meta.Parameters, values));
        }

        static Argument?[] BeginOutputsOnly(IMethodInvocation invocation, MethodMetadata meta, int outputCount)
        {
            if (meta.OutputIndices.Length != outputCount)
                throw new TargetParameterCountException(ThisAssembly.Strings.MethodArgumentsMismatch(invocation.MethodBase.Name, meta.Parameters.Count, outputCount));

            var count = meta.Parameters.Count;
            var values = new Argument?[count];
            for (var i = 0; i < count; i++)
                values[i] = invocation.Arguments[i];
            return values;
        }

        static void SetOutput<T>(MethodMetadata meta, Argument?[] values, int outputSlot, T value)
        {
            var index = meta.OutputIndices[outputSlot];
            values[index] = Argument.Create(meta.Parameters[index], value);
        }
    }
}
