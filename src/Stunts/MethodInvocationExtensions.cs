using System;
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
        /// Creates an invocation whose arguments are a copy of the current ones, changed by 
        /// <paramref name="configure"/>, that keeps the target, the member body, <see cref="IMethodInvocation.ContractType"/>,
        /// <see cref="IMethodInvocation.HasImplementation"/>, <see cref="IMethodInvocation.Context"/> and 
        /// <see cref="IMethodInvocation.SkipBehaviors"/>. The arguments of this invocation are not changed.
        /// </summary>
        /// <param name="invocation">The invocation to copy.</param>
        /// <param name="configure">Changes the copy of the arguments.</param>
        /// <example>
        /// <code>
        /// return next(call.WithArguments(args => args.Set("pageSize", 50)));
        /// </code>
        /// </example>
        /// <exception cref="NotSupportedException">The invocation is not a <see cref="MethodInvocation"/>.</exception>
        public static IMethodInvocation WithArguments(this IMethodInvocation invocation, Action<IArgumentCollection> configure)
        {
            if (invocation is null)
                throw new ArgumentNullException(nameof(invocation));
            if (configure is null)
                throw new ArgumentNullException(nameof(configure));
            if (invocation is not MethodInvocation concrete)
                throw new NotSupportedException(ThisAssembly.Strings.WithArgumentsNotSupported(invocation.GetType().FullName));

            var arguments = ArgumentCollection.CopyOf(invocation.Arguments);
            configure(arguments);
            return concrete.WithArguments(arguments);
        }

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
            var values = new ReturnValues(invocation, 1);
            values.Set(0, arg);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2)
        {
            var values = new ReturnValues(invocation, 2);
            values.Set(0, arg1);
            values.Set(1, arg2);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3)
        {
            var values = new ReturnValues(invocation, 3);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
        {
            var values = new ReturnValues(invocation, 4);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
        {
            var values = new ReturnValues(invocation, 5);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6)
        {
            var values = new ReturnValues(invocation, 6);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7)
        {
            var values = new ReturnValues(invocation, 7);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            values.Set(6, arg7);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8)
        {
            var values = new ReturnValues(invocation, 8);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            values.Set(6, arg7);
            values.Set(7, arg8);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9)
        {
            var values = new ReturnValues(invocation, 9);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            values.Set(6, arg7);
            values.Set(7, arg8);
            values.Set(8, arg9);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10)
        {
            var values = new ReturnValues(invocation, 10);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            values.Set(6, arg7);
            values.Set(7, arg8);
            values.Set(8, arg9);
            values.Set(9, arg10);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11)
        {
            var values = new ReturnValues(invocation, 11);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            values.Set(6, arg7);
            values.Set(7, arg8);
            values.Set(8, arg9);
            values.Set(9, arg10);
            values.Set(10, arg11);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12)
        {
            var values = new ReturnValues(invocation, 12);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            values.Set(6, arg7);
            values.Set(7, arg8);
            values.Set(8, arg9);
            values.Set(9, arg10);
            values.Set(10, arg11);
            values.Set(11, arg12);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13)
        {
            var values = new ReturnValues(invocation, 13);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            values.Set(6, arg7);
            values.Set(7, arg8);
            values.Set(8, arg9);
            values.Set(9, arg10);
            values.Set(10, arg11);
            values.Set(11, arg12);
            values.Set(12, arg13);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14)
        {
            var values = new ReturnValues(invocation, 14);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            values.Set(6, arg7);
            values.Set(7, arg8);
            values.Set(8, arg9);
            values.Set(9, arg10);
            values.Set(10, arg11);
            values.Set(11, arg12);
            values.Set(12, arg13);
            values.Set(13, arg14);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15)
        {
            var values = new ReturnValues(invocation, 15);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            values.Set(6, arg7);
            values.Set(7, arg8);
            values.Set(8, arg9);
            values.Set(9, arg10);
            values.Set(10, arg11);
            values.Set(11, arg12);
            values.Set(12, arg13);
            values.Set(13, arg14);
            values.Set(14, arg15);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// Creates the method invocation return that ends the current invocation for a non-void method.
        /// </summary>
        public static IMethodReturn CreateValueReturn<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(this IMethodInvocation invocation, TResult result, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15, T16 arg16)
        {
            var values = new ReturnValues(invocation, 16);
            values.Set(0, arg1);
            values.Set(1, arg2);
            values.Set(2, arg3);
            values.Set(3, arg4);
            values.Set(4, arg5);
            values.Set(5, arg6);
            values.Set(6, arg7);
            values.Set(7, arg8);
            values.Set(8, arg9);
            values.Set(9, arg10);
            values.Set(10, arg11);
            values.Set(11, arg12);
            values.Set(12, arg13);
            values.Set(13, arg14);
            values.Set(14, arg15);
            values.Set(15, arg16);
            return invocation.CreateValueReturn(result, values.ToArguments());
        }

        /// <summary>
        /// The arguments of a return built from typed values: all the arguments when there 
        /// is one value per parameter, otherwise the writable outputs, with the input 
        /// arguments of the invocation.
        /// </summary>
        readonly struct ReturnValues
        {
            readonly MethodMetadata meta;
            readonly Argument?[] values;
            readonly bool full;

            public ReturnValues(IMethodInvocation invocation, int count)
            {
                meta = MethodMetadata.Get(invocation.MethodBase);
                full = meta.Parameters.Count == count;
                if (full)
                {
                    values = new Argument?[count];
                    return;
                }

                if (meta.OutputIndices.Length != count)
                    throw new TargetParameterCountException(ThisAssembly.Strings.MethodArgumentsMismatch(invocation.MethodBase.Name, meta.Parameters.Count, count));

                values = new Argument?[meta.Parameters.Count];
                for (var i = 0; i < values.Length; i++)
                    values[i] = invocation.Arguments[i];
            }

            public void Set<T>(int slot, T value)
            {
                var index = full ? slot : meta.OutputIndices[slot];
                values[index] = Argument.Bind(meta.Parameters[index], value);
            }

            public ArgumentCollection ToArguments() => new(meta.Parameters, values);
        }
    }
}
