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
        [MethodImpl(HotPath.AggressiveOpt)]
        public static void ExecuteConstructor(BehaviorPipeline? pipeline, object target)
        {
            if (pipeline == null || pipeline.IsEmpty)
                return;

            var method = GetConstructorMethod(target.GetType());
            pipeline.InvokeFast(new StuntVoidInvocation(target, method));
        }

        /// <summary>Executes <see cref="object.Equals(object?)"/> interception for an interface stunt.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static bool ExecuteEquals(BehaviorPipeline? pipeline, object target, object? obj)
        {
            if (pipeline == null || pipeline.IsEmpty)
                return ReferenceEquals(target, obj);

            var method = equalsMethod ??= CreateObjectMethod(nameof(Equals), new[] { typeof(object) }, equalsHandler);
            var inv = new StuntInvocation<bool, object?>(target, method, obj);
            var ret = pipeline.InvokeFastRaw(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ExtractReturnOrThrow<bool>(ret);
        }

        /// <summary>Executes <see cref="object.GetHashCode"/> interception for an interface stunt.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static int ExecuteGetHashCode(BehaviorPipeline? pipeline, object target)
        {
            if (pipeline == null || pipeline.IsEmpty)
                return RuntimeHelpers.GetHashCode(target);

            var method = getHashCodeMethod ??= CreateObjectMethod(nameof(GetHashCode), Type.EmptyTypes, getHashCodeHandler);
            var inv = new StuntInvocation<int>(target, method);
            var ret = pipeline.InvokeFastRaw(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ExtractReturnOrThrow<int>(ret);
        }

        /// <summary>Executes <see cref="object.ToString"/> interception for an interface stunt.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static string? ExecuteToString(BehaviorPipeline? pipeline, object target)
        {
            if (pipeline == null || pipeline.IsEmpty)
                return target.GetType().ToString();

            var method = toStringMethod ??= CreateObjectMethod(nameof(ToString), Type.EmptyTypes, toStringHandler);
            var inv = new StuntInvocation<string?>(target, method);
            var ret = pipeline.InvokeFastRaw(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ExtractReturnOrThrow<string?>(ret);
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

        /// <summary>Returns whether <paramref name="target"/> is the stunt itself for <paramref name="invocation"/>.</summary>
        [MethodImpl(HotPath.InlineOpt)]
        public static bool IsSelf(object target, IMethodInvocation invocation)
            => invocation is StuntInvocationBase fast
                ? ReferenceEquals(target, fast.primary)
                : ReferenceEquals(target, invocation.Target);

        /// <summary>Reads typed argument 0 from a compact invocation without interface dispatch.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static T? Arg0<T>(IMethodInvocation invocation)
        {
            if (invocation is StuntInvocationBase fast && (fast.flags & StuntInvocationBase.FlagHasArgsObject) == 0 &&
                fast.Method.ArgLayout is { } layout && layout.Type0 == typeof(T))
                return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref fast.primary), layout.Offset0));

            return ArgSlow<T>(invocation, 0);
        }

        /// <summary>Reads typed argument 1 from a compact invocation without interface dispatch.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static T? Arg1<T>(IMethodInvocation invocation)
        {
            if (invocation is StuntInvocationBase fast && (fast.flags & StuntInvocationBase.FlagHasArgsObject) == 0 &&
                fast.Method.ArgLayout is { } layout && layout.Type1 == typeof(T))
                return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref fast.primary), layout.Offset1));

            return ArgSlow<T>(invocation, 1);
        }

        /// <summary>Reads typed argument 2 from a compact invocation without interface dispatch.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static T? Arg2<T>(IMethodInvocation invocation)
        {
            if (invocation is StuntInvocationBase fast && (fast.flags & StuntInvocationBase.FlagHasArgsObject) == 0 &&
                fast.Method.ArgLayout is { } layout && layout.Type2 == typeof(T))
                return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref fast.primary), layout.Offset2));

            return ArgSlow<T>(invocation, 2);
        }

        /// <summary>Reads typed argument 3 from a compact invocation without interface dispatch.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static T? Arg3<T>(IMethodInvocation invocation)
        {
            if (invocation is StuntInvocationBase fast && (fast.flags & StuntInvocationBase.FlagHasArgsObject) == 0 &&
                fast.Method.ArgLayout is { } layout && layout.Type3 == typeof(T))
                return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref fast.primary), layout.Offset3));

            return ArgSlow<T>(invocation, 3);
        }

        /// <summary>Reads a typed argument from a compact invocation without interface dispatch.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static T? Arg<T>(IMethodInvocation invocation, int index)
        {
            if (invocation is StuntInvocationBase fast && (fast.flags & StuntInvocationBase.FlagHasArgsObject) == 0 &&
                fast.Method.ArgLayout is { } layout)
            {
                switch (index)
                {
                    case 0 when layout.Type0 == typeof(T):
                        return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref fast.primary), layout.Offset0));
                    case 1 when layout.Type1 == typeof(T):
                        return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref fast.primary), layout.Offset1));
                    case 2 when layout.Type2 == typeof(T):
                        return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref fast.primary), layout.Offset2));
                    case 3 when layout.Type3 == typeof(T):
                        return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref fast.primary), layout.Offset3));
                }
            }

            return ArgSlow<T>(invocation, index);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static T? ArgSlow<T>(IMethodInvocation invocation, int index)
            => invocation.Arguments.GetNullable<T>(index);

        /// <summary>Creates a void return for a generated forwarding helper.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn ReturnVoid(IMethodInvocation invocation)
            => invocation is StuntVoidInvocation fast
                ? fast.CreateVoidReturn()
                : invocation.CreateValueReturn(null, invocation.Arguments);

        /// <summary>Creates a typed value return for a generated forwarding helper.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn Return<TResult>(IMethodInvocation invocation, TResult value)
            => invocation is StuntInvocation<TResult> fast
                ? fast.CreateTypedValueReturn(value)
                : invocation.CreateValueReturn(Boxed.Box(value), invocation.Arguments);

        /// <summary>Creates a void return carrying 1 output value for generated forwarding helpers.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn ReturnVoidOutputs<TOut0>(IMethodInvocation invocation, TOut0 out0)
            => new TypedOutputsReturn<object?, TOut0>(invocation, null, out0);

        /// <summary>Creates a void return carrying 2 output values for generated forwarding helpers.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn ReturnVoidOutputs<TOut0, TOut1>(IMethodInvocation invocation, TOut0 out0, TOut1 out1)
            => new TypedOutputsReturn<object?, TOut0, TOut1>(invocation, null, out0, out1);

        /// <summary>Creates a void return carrying 3 output values for generated forwarding helpers.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn ReturnVoidOutputs<TOut0, TOut1, TOut2>(IMethodInvocation invocation, TOut0 out0, TOut1 out1, TOut2 out2)
            => new TypedOutputsReturn<object?, TOut0, TOut1, TOut2>(invocation, null, out0, out1, out2);

        /// <summary>Creates a void return carrying 4 output values for generated forwarding helpers.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn ReturnVoidOutputs<TOut0, TOut1, TOut2, TOut3>(IMethodInvocation invocation, TOut0 out0, TOut1 out1, TOut2 out2, TOut3 out3)
            => new TypedOutputsReturn<object?, TOut0, TOut1, TOut2, TOut3>(invocation, null, out0, out1, out2, out3);

        /// <summary>Creates a value return carrying 1 output value for generated forwarding helpers.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn ReturnValueOutputs<TResult, TOut0>(IMethodInvocation invocation, TResult? result, TOut0 out0)
            => new TypedOutputsReturn<TResult, TOut0>(invocation, result, out0);

        /// <summary>Creates a value return carrying 2 output values for generated forwarding helpers.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn ReturnValueOutputs<TResult, TOut0, TOut1>(IMethodInvocation invocation, TResult? result, TOut0 out0, TOut1 out1)
            => new TypedOutputsReturn<TResult, TOut0, TOut1>(invocation, result, out0, out1);

        /// <summary>Creates a value return carrying 3 output values for generated forwarding helpers.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn ReturnValueOutputs<TResult, TOut0, TOut1, TOut2>(IMethodInvocation invocation, TResult? result, TOut0 out0, TOut1 out1, TOut2 out2)
            => new TypedOutputsReturn<TResult, TOut0, TOut1, TOut2>(invocation, result, out0, out1, out2);

        /// <summary>Creates a value return carrying 4 output values for generated forwarding helpers.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn ReturnValueOutputs<TResult, TOut0, TOut1, TOut2, TOut3>(IMethodInvocation invocation, TResult? result, TOut0 out0, TOut1 out1, TOut2 out2, TOut3 out3)
            => new TypedOutputsReturn<TResult, TOut0, TOut1, TOut2, TOut3>(invocation, result, out0, out1, out2, out3);

        /// <summary>Extracts 1 output value from a void invocation return.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static void ExtractVoid<TOut0>(IMethodReturn result, out TOut0 out0)
        {
            if (result is TypedOutputsReturn<object?, TOut0> typed)
            {
                out0 = typed.out0;
                return;
            }

            var outputs = result.Outputs;
            out0 = outputs.GetNullable<TOut0>(0)!;
        }

        /// <summary>Extracts 2 output values from a void invocation return.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static void ExtractVoid<TOut0, TOut1>(IMethodReturn result, out TOut0 out0, out TOut1 out1)
        {
            if (result is TypedOutputsReturn<object?, TOut0, TOut1> typed)
            {
                out0 = typed.out0;
                out1 = typed.out1;
                return;
            }

            var outputs = result.Outputs;
            out0 = outputs.GetNullable<TOut0>(0)!;
            out1 = outputs.GetNullable<TOut1>(1)!;
        }

        /// <summary>Extracts 3 output values from a void invocation return.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static void ExtractVoid<TOut0, TOut1, TOut2>(IMethodReturn result, out TOut0 out0, out TOut1 out1, out TOut2 out2)
        {
            if (result is TypedOutputsReturn<object?, TOut0, TOut1, TOut2> typed)
            {
                out0 = typed.out0;
                out1 = typed.out1;
                out2 = typed.out2;
                return;
            }

            var outputs = result.Outputs;
            out0 = outputs.GetNullable<TOut0>(0)!;
            out1 = outputs.GetNullable<TOut1>(1)!;
            out2 = outputs.GetNullable<TOut2>(2)!;
        }

        /// <summary>Extracts 4 output values from a void invocation return.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static void ExtractVoid<TOut0, TOut1, TOut2, TOut3>(IMethodReturn result, out TOut0 out0, out TOut1 out1, out TOut2 out2, out TOut3 out3)
        {
            if (result is TypedOutputsReturn<object?, TOut0, TOut1, TOut2, TOut3> typed)
            {
                out0 = typed.out0;
                out1 = typed.out1;
                out2 = typed.out2;
                out3 = typed.out3;
                return;
            }

            var outputs = result.Outputs;
            out0 = outputs.GetNullable<TOut0>(0)!;
            out1 = outputs.GetNullable<TOut1>(1)!;
            out2 = outputs.GetNullable<TOut2>(2)!;
            out3 = outputs.GetNullable<TOut3>(3)!;
        }

        /// <summary>Extracts the return value and 1 output value from an invocation return.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static TResult? ExtractValue<TResult, TOut0>(IMethodReturn result, out TOut0 out0)
        {
            if (result is TypedOutputsReturn<object?, TOut0> objTyped)
            {
                out0 = objTyped.out0;
                return MethodReturnExtensions.UnboxReturn<TResult>(objTyped.Value);
            }
            if (result is TypedOutputsReturn<TResult, TOut0> exact)
            {
                out0 = exact.out0;
                return exact.Value;
            }

            var outputs = result.Outputs;
            out0 = outputs.GetNullable<TOut0>(0)!;
            return result.GetReturnValue<TResult>();
        }

        /// <summary>Extracts the return value and 2 output values from an invocation return.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static TResult? ExtractValue<TResult, TOut0, TOut1>(IMethodReturn result, out TOut0 out0, out TOut1 out1)
        {
            if (result is TypedOutputsReturn<object?, TOut0, TOut1> objTyped)
            {
                out0 = objTyped.out0;
                out1 = objTyped.out1;
                return MethodReturnExtensions.UnboxReturn<TResult>(objTyped.Value);
            }
            if (result is TypedOutputsReturn<TResult, TOut0, TOut1> exact)
            {
                out0 = exact.out0;
                out1 = exact.out1;
                return exact.Value;
            }

            var outputs = result.Outputs;
            out0 = outputs.GetNullable<TOut0>(0)!;
            out1 = outputs.GetNullable<TOut1>(1)!;
            return result.GetReturnValue<TResult>();
        }

        /// <summary>Extracts the return value and 3 output values from an invocation return.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static TResult? ExtractValue<TResult, TOut0, TOut1, TOut2>(IMethodReturn result, out TOut0 out0, out TOut1 out1, out TOut2 out2)
        {
            if (result is TypedOutputsReturn<object?, TOut0, TOut1, TOut2> objTyped)
            {
                out0 = objTyped.out0;
                out1 = objTyped.out1;
                out2 = objTyped.out2;
                return MethodReturnExtensions.UnboxReturn<TResult>(objTyped.Value);
            }
            if (result is TypedOutputsReturn<TResult, TOut0, TOut1, TOut2> exact)
            {
                out0 = exact.out0;
                out1 = exact.out1;
                out2 = exact.out2;
                return exact.Value;
            }

            var outputs = result.Outputs;
            out0 = outputs.GetNullable<TOut0>(0)!;
            out1 = outputs.GetNullable<TOut1>(1)!;
            out2 = outputs.GetNullable<TOut2>(2)!;
            return result.GetReturnValue<TResult>();
        }

        /// <summary>Extracts the return value and 4 output values from an invocation return.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static TResult? ExtractValue<TResult, TOut0, TOut1, TOut2, TOut3>(IMethodReturn result, out TOut0 out0, out TOut1 out1, out TOut2 out2, out TOut3 out3)
        {
            if (result is TypedOutputsReturn<object?, TOut0, TOut1, TOut2, TOut3> objTyped)
            {
                out0 = objTyped.out0;
                out1 = objTyped.out1;
                out2 = objTyped.out2;
                out3 = objTyped.out3;
                return MethodReturnExtensions.UnboxReturn<TResult>(objTyped.Value);
            }
            if (result is TypedOutputsReturn<TResult, TOut0, TOut1, TOut2, TOut3> exact)
            {
                out0 = exact.out0;
                out1 = exact.out1;
                out2 = exact.out2;
                out3 = exact.out3;
                return exact.Value;
            }

            var outputs = result.Outputs;
            out0 = outputs.GetNullable<TOut0>(0)!;
            out1 = outputs.GetNullable<TOut1>(1)!;
            out2 = outputs.GetNullable<TOut2>(2)!;
            out3 = outputs.GetNullable<TOut3>(3)!;
            return result.GetReturnValue<TResult>();
        }

        [MethodImpl(HotPath.InlineOpt)]
        static TResult? ExtractReturnOrThrow<TResult>(IMethodReturn ret)
        {
            if (ret is ReplacedMethodReturn replaced)
                return MethodReturnExtensions.UnboxReturn<TResult>(replaced.Value);
            if (ret is TypedMethodReturn<TResult> typed)
                return typed.Value;

            return ExtractReturnOrThrowSlow<TResult>(ret);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static TResult? ExtractReturnOrThrowSlow<TResult>(IMethodReturn ret)
        {
            if (ret is not CompactReturn && ret.Exception is { } ex)
                BehaviorPipeline.Rethrow(ex);

            return ret.GetReturnValue<TResult>();
        }

        #region Void Execute

        /// <summary>Executes a void member with no arguments.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static void Execute(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot)
            => pipeline.InvokeFast(new StuntVoidInvocation(target, methods[slot]));

        /// <summary>Executes a void member with 1 argument.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static void Execute<T1>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1)
            => pipeline.InvokeFast(new StuntVoidInvocation<T1>(target, methods[slot], arg1));

        /// <summary>Executes a void member with 2 arguments.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static void Execute<T1, T2>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2)
            => pipeline.InvokeFast(new StuntVoidInvocation<T1, T2>(target, methods[slot], arg1, arg2));

        /// <summary>Executes a void member with 3 arguments.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static void Execute<T1, T2, T3>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3)
            => pipeline.InvokeFast(new StuntVoidInvocation<T1, T2, T3>(target, methods[slot], arg1, arg2, arg3));

        /// <summary>Executes a void member with 4 arguments.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static void Execute<T1, T2, T3, T4>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
            => pipeline.InvokeFast(new StuntVoidInvocation<T1, T2, T3, T4>(target, methods[slot], arg1, arg2, arg3, arg4));

        /// <summary>Executes a void member with 5 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5)));
        }

        /// <summary>Executes a void member with 6 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6)));
        }

        /// <summary>Executes a void member with 7 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7)));
        }

        /// <summary>Executes a void member with 8 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8)));
        }

        /// <summary>Executes a void member with 9 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9)));
        }

        /// <summary>Executes a void member with 10 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10)));
        }

        /// <summary>Executes a void member with 11 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11)));
        }

        /// <summary>Executes a void member with 12 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12)));
        }

        /// <summary>Executes a void member with 13 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13)));
        }

        /// <summary>Executes a void member with 14 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14)));
        }

        /// <summary>Executes a void member with 15 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15)));
        }

        /// <summary>Executes a void member with 16 arguments.</summary>
        public static void Execute<T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15, T16 arg16)
        {
            var method = methods[slot];
            pipeline.InvokeFast(new StuntVoidInvocationWithArgs(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16)));
        }

        #endregion

        #region Returning Execute

        /// <summary>Executes a returning member with no arguments.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static TResult? Execute<TResult>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot)
        {
            var inv = new StuntInvocation<TResult>(target, methods[slot]);
            var ret = pipeline.InvokeFastRaw(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ExtractReturnOrThrow<TResult>(ret);
        }

        /// <summary>Executes a returning member with 1 argument.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static TResult? Execute<TResult, T1>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1)
        {
            var inv = new StuntInvocation<TResult, T1>(target, methods[slot], arg1);
            var ret = pipeline.InvokeFastRaw(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ExtractReturnOrThrow<TResult>(ret);
        }

        /// <summary>Executes a returning member with 2 arguments.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static TResult? Execute<TResult, T1, T2>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2)
        {
            var inv = new StuntInvocation<TResult, T1, T2>(target, methods[slot], arg1, arg2);
            var ret = pipeline.InvokeFastRaw(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ExtractReturnOrThrow<TResult>(ret);
        }

        /// <summary>Executes a returning member with 3 arguments.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static TResult? Execute<TResult, T1, T2, T3>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3)
        {
            var inv = new StuntInvocation<TResult, T1, T2, T3>(target, methods[slot], arg1, arg2, arg3);
            var ret = pipeline.InvokeFastRaw(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ExtractReturnOrThrow<TResult>(ret);
        }

        /// <summary>Executes a returning member with 4 arguments.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static TResult? Execute<TResult, T1, T2, T3, T4>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
        {
            var inv = new StuntInvocation<TResult, T1, T2, T3, T4>(target, methods[slot], arg1, arg2, arg3, arg4);
            var ret = pipeline.InvokeFastRaw(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ExtractReturnOrThrow<TResult>(ret);
        }

        /// <summary>Executes a returning member with 5 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 6 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 7 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 8 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 9 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 10 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 11 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 12 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 13 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 14 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 15 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        /// <summary>Executes a returning member with 16 arguments.</summary>
        public static TResult? Execute<TResult, T1, T2, T3, T4, T5, T6, T7, T8, T9, T10, T11, T12, T13, T14, T15, T16>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4, T5 arg5, T6 arg6, T7 arg7, T8 arg8, T9 arg9, T10 arg10, T11 arg11, T12 arg12, T13 arg13, T14 arg14, T15 arg15, T16 arg16)
        {
            var method = methods[slot];
            var inv = new StuntInvocationWithArgs<TResult>(target, method, ArgumentCollection.CreateTrusted(method.Metadata.Parameters, arg1, arg2, arg3, arg4, arg5, arg6, arg7, arg8, arg9, arg10, arg11, arg12, arg13, arg14, arg15, arg16));
            var ret = pipeline.InvokeFast(inv);
            return ReferenceEquals(ret, inv) ? inv.result : ret.GetReturnValue<TResult>();
        }

        #endregion

        #region Output-Bearing Invoke

        /// <summary>Invokes a void member with 1 argument and returns the <see cref="IMethodReturn"/> for output write-back.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn Invoke<T1>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1)
            => pipeline.InvokeFast(new StuntVoidInvocation<T1>(target, methods[slot], arg1, StuntInvocationBase.FlagHasOutputs));

        /// <summary>Invokes a void member with 2 arguments and returns the <see cref="IMethodReturn"/> for output write-back.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn Invoke<T1, T2>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2)
            => pipeline.InvokeFast(new StuntVoidInvocation<T1, T2>(target, methods[slot], arg1, arg2, StuntInvocationBase.FlagHasOutputs));

        /// <summary>Invokes a void member with 3 arguments and returns the <see cref="IMethodReturn"/> for output write-back.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn Invoke<T1, T2, T3>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3)
            => pipeline.InvokeFast(new StuntVoidInvocation<T1, T2, T3>(target, methods[slot], arg1, arg2, arg3, StuntInvocationBase.FlagHasOutputs));

        /// <summary>Invokes a void member with 4 arguments and returns the <see cref="IMethodReturn"/> for output write-back.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn Invoke<T1, T2, T3, T4>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
            => pipeline.InvokeFast(new StuntVoidInvocation<T1, T2, T3, T4>(target, methods[slot], arg1, arg2, arg3, arg4, StuntInvocationBase.FlagHasOutputs));

        /// <summary>Invokes a returning member with 1 argument and returns the <see cref="IMethodReturn"/> for output write-back.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn Invoke<TResult, T1>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1)
            => pipeline.InvokeFast(new StuntInvocation<TResult, T1>(target, methods[slot], arg1, StuntInvocationBase.FlagHasOutputs));

        /// <summary>Invokes a returning member with 2 arguments and returns the <see cref="IMethodReturn"/> for output write-back.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn Invoke<TResult, T1, T2>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2)
            => pipeline.InvokeFast(new StuntInvocation<TResult, T1, T2>(target, methods[slot], arg1, arg2, StuntInvocationBase.FlagHasOutputs));

        /// <summary>Invokes a returning member with 3 arguments and returns the <see cref="IMethodReturn"/> for output write-back.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn Invoke<TResult, T1, T2, T3>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3)
            => pipeline.InvokeFast(new StuntInvocation<TResult, T1, T2, T3>(target, methods[slot], arg1, arg2, arg3, StuntInvocationBase.FlagHasOutputs));

        /// <summary>Invokes a returning member with 4 arguments and returns the <see cref="IMethodReturn"/> for output write-back.</summary>
        [MethodImpl(HotPath.AggressiveOpt)]
        public static IMethodReturn Invoke<TResult, T1, T2, T3, T4>(BehaviorPipeline pipeline, object target, StuntMethod[] methods, int slot, T1 arg1, T2 arg2, T3 arg3, T4 arg4)
            => pipeline.InvokeFast(new StuntInvocation<TResult, T1, T2, T3, T4>(target, methods[slot], arg1, arg2, arg3, arg4, StuntInvocationBase.FlagHasOutputs));

        #endregion
    }
}
