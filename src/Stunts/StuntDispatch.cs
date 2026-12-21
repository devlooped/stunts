using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Stunts
{
    /// <summary>
    /// Compact dispatch helpers for compile-time generated stunts.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class StuntDispatch
    {
        // A generated proxy can belong to a collectible assembly.
        static readonly ConditionalWeakTable<Type, StuntMethod> constructorMethods = new();
        static readonly InvokeHandler returnEmpty = static (_, invocation) => invocation.CreateReturn();
        static readonly InvokeHandler equalsHandler = InvokeEquals;
        static readonly InvokeHandler getHashCodeHandler = InvokeGetHashCode;
        static readonly InvokeHandler toStringHandler = InvokeToString;

        static StuntMethod? equalsMethod;
        static StuntMethod? getHashCodeMethod;
        static StuntMethod? toStringMethod;

        /// <summary>Executes parameterless constructor interception for a generated stunt.</summary>
        public static void ExecuteConstructor(BehaviorPipeline? pipeline, object target)
        {
            if (pipeline == null || pipeline.IsEmpty)
                return;

            var method = GetConstructorMethod(target.GetType());
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.Empty));
        }

        /// <summary>Executes <see cref="object.Equals(object?)"/> interception for an interface stunt.</summary>
        public static bool ExecuteEquals(BehaviorPipeline? pipeline, object target, object? obj)
        {
            if (pipeline == null || pipeline.IsEmpty)
                return ReferenceEquals(target, obj);

            var method = equalsMethod ??= CreateObjectMethod(nameof(Equals), new[] { typeof(object) }, equalsHandler);
            return pipeline.Execute<bool>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, obj)));
        }

        /// <summary>Executes <see cref="object.GetHashCode"/> interception for an interface stunt.</summary>
        public static int ExecuteGetHashCode(BehaviorPipeline? pipeline, object target)
        {
            if (pipeline == null || pipeline.IsEmpty)
                return RuntimeHelpers.GetHashCode(target);

            var method = getHashCodeMethod ??= CreateObjectMethod(nameof(GetHashCode), Type.EmptyTypes, getHashCodeHandler);
            return pipeline.Execute<int>(new MethodInvocation(target, method, ArgumentCollection.Empty));
        }

        /// <summary>Executes <see cref="object.ToString"/> interception for an interface stunt.</summary>
        public static string? ExecuteToString(BehaviorPipeline? pipeline, object target)
        {
            if (pipeline == null || pipeline.IsEmpty)
                return target.GetType().ToString();

            var method = toStringMethod ??= CreateObjectMethod(nameof(ToString), Type.EmptyTypes, toStringHandler);
            return pipeline.Execute<string?>(new MethodInvocation(target, method, ArgumentCollection.Empty));
        }

        static IMethodReturn InvokeEquals(object target, IMethodInvocation invocation)
        {
            var arg = invocation.Arguments.GetNullable<object?>(0);
            var result = ReferenceEquals(target, invocation.Target)
                ? ReferenceEquals(target, arg)
                : target.Equals(arg);
            return invocation.CreateValueReturn(result);
        }

        static IMethodReturn InvokeGetHashCode(object target, IMethodInvocation invocation)
        {
            var result = ReferenceEquals(target, invocation.Target)
                ? RuntimeHelpers.GetHashCode(target)
                : target.GetHashCode();
            return invocation.CreateValueReturn(result);
        }

        static IMethodReturn InvokeToString(object target, IMethodInvocation invocation)
        {
            var result = ReferenceEquals(target, invocation.Target)
                ? target.GetType().ToString()
                : target.ToString();
            return invocation.CreateValueReturn(result);
        }

        [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "CompiledStuntFactory.Register preserves all members of registered stunts.")]
        [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "CompiledStuntFactory.Register preserves all members of registered stunts.")]
        static StuntMethod GetConstructorMethod(Type stuntType)
            => constructorMethods.GetValue(stuntType, static type =>
            {
                var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, Type.EmptyTypes, null)
                    ?? typeof(object).GetConstructor(Type.EmptyTypes)!;
                return new StuntMethod(ctor, MethodMetadata.Get(ctor), returnEmpty, hasImplementation: true);
            });

        [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "System.Object declares Equals, GetHashCode, and ToString.")]
        static StuntMethod CreateObjectMethod(string name, Type[] parameterTypes, InvokeHandler implementation)
        {
            var method = typeof(object).GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly, null, parameterTypes, null)!;
            var metadata = MethodMetadata.Get(method);
            metadata.ContractType = typeof(object);
            return new StuntMethod(method, metadata, implementation, hasImplementation: true);
        }

        #region Void Execute

        /// <summary>Executes a void interface member with no arguments.</summary>
        public static void Execute(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.Empty));
        }

        /// <summary>Executes a void interface member with 1 argument.</summary>
        public static void Execute<T1>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1)));
        }

        /// <summary>Executes a void interface member with 2 arguments.</summary>
        public static void Execute<T1, T2>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2)));
        }

        /// <summary>Executes a void interface member with 3 arguments.</summary>
        public static void Execute<T1, T2, T3>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3)));
        }

        /// <summary>Executes a void interface member with 4 arguments.</summary>
        public static void Execute<T1, T2, T3, T4>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4)));
        }

        /// <summary>Executes a void interface member with 5 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5)));
        }

        /// <summary>Executes a void interface member with 6 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6)));
        }

        /// <summary>Executes a void interface member with 7 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7)));
        }

        /// <summary>Executes a void interface member with 8 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8)));
        }

        /// <summary>Executes a void interface member with 9 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9)));
        }

        /// <summary>Executes a void interface member with 10 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10)));
        }

        /// <summary>Executes a void interface member with 11 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11)));
        }

        /// <summary>Executes a void interface member with 12 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12)));
        }

        /// <summary>Executes a void interface member with 13 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13)));
        }

        /// <summary>Executes a void interface member with 14 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14)));
        }

        /// <summary>Executes a void interface member with 15 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15)));
        }

        /// <summary>Executes a void interface member with 16 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15, T16 arg16)
        {
            var method = methods[slot];
            pipeline.Execute(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16)));
        }

        #endregion

        #region Returning Execute

        /// <summary>Executes a returning interface member with no arguments.</summary>
        public static TResult? Execute<TResult>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.Empty));
        }

        /// <summary>Executes a returning interface member with 1 argument.</summary>
        public static TResult? Execute<TResult, T1>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1)));
        }

        /// <summary>Executes a returning interface member with 2 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2)));
        }

        /// <summary>Executes a returning interface member with 3 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3)));
        }

        /// <summary>Executes a returning interface member with 4 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4)));
        }

        /// <summary>Executes a returning interface member with 5 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5)));
        }

        /// <summary>Executes a returning interface member with 6 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6)));
        }

        /// <summary>Executes a returning interface member with 7 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7)));
        }

        /// <summary>Executes a returning interface member with 8 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8)));
        }

        /// <summary>Executes a returning interface member with 9 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9)));
        }

        /// <summary>Executes a returning interface member with 10 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10)));
        }

        /// <summary>Executes a returning interface member with 11 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11)));
        }

        /// <summary>Executes a returning interface member with 12 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12)));
        }

        /// <summary>Executes a returning interface member with 13 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13)));
        }

        /// <summary>Executes a returning interface member with 14 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14)));
        }

        /// <summary>Executes a returning interface member with 15 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15)));
        }

        /// <summary>Executes a returning interface member with 16 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15, T16 arg16)
        {
            var method = methods[slot];
            return pipeline.Execute<TResult>(new MethodInvocation(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16)));
        }

        #endregion
    }
}
