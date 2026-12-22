using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Stunts
{
    /// <summary>
    /// Usability overloads for working with <see cref="IMethodReturn"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class MethodReturnExtensions
    {
        /// <summary>
        /// Returns the <see cref="IMethodReturn.ReturnValue"/> after validating that
        /// <see langword="null"/> is valid for the expected type.
        /// </summary>
        /// <exception cref="ArgumentNullException">
        /// The return value is <see langword="null"/> and <paramref name="expectedType"/> is a non-nullable value type.
        /// </exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static object? GetReturnValue(this IMethodReturn @return, Type expectedType)
            => ValueConversion.Validate(@return.ReturnValue, nameof(IMethodReturn.ReturnValue), expectedType);

        /// <summary>
        /// Returns the <see cref="IMethodReturn.ReturnValue"/> converted to the expected type.
        /// </summary>
        /// <exception cref="ArgumentNullException">
        /// The return value is <see langword="null"/> and <typeparamref name="T"/> is a non-nullable value type.
        /// </exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [MethodImpl(HotPath.InlineOpt)]
        public static T? GetReturnValue<T>(this IMethodReturn @return)
        {
            if (@return is StuntInvocation<T> inv)
                return inv.result;
            if (@return is ReplacedMethodReturn replaced)
                return UnboxReturn<T>(replaced.Value);
            if (@return is TypedMethodReturn<T> typed)
                return typed.Value;
            if (@return is TypedOutputsReturnBase<T> outputs)
                return outputs.Value;
            if (@return is TypedOutputsReturnBase<object?> objOutputs)
                return UnboxReturn<T>(objOutputs.Value);

            return UnboxReturn<T>(@return.ReturnValue);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static T? UnboxReturn<T>(object? value)
        {
            if (value is not null)
                return (T)value;

            if (default(T) is not null)
                ThrowNullReturn(typeof(T));

            return default;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowNullReturn(Type expectedType)
            => throw new ArgumentNullException(
                nameof(IMethodReturn.ReturnValue),
                ThisAssembly.Strings.ValueTypeIsNull(nameof(IMethodReturn.ReturnValue), expectedType.GetDisplayName()));

        /// <summary>
        /// Returns the <see cref="IMethodReturn.ReturnValue"/> as a 
        /// <see cref="Ref{T}"/>.
        /// </summary>
        /// <remarks>
        /// If the <see cref="IMethodReturn.ReturnValue"/> is already an 
        /// instance of <see cref="Ref{T}"/>, it's returned as-is. Otherwise, 
        /// the value is wrapped in a new <see cref="Ref{T}"/>.
        /// </remarks>
        [EditorBrowsable(EditorBrowsableState.Advanced)]
        public static Ref<T> AsRef<T>(this IMethodReturn @return)
        {
            if (@return.ReturnValue is Ref<T> wrapped)
                return wrapped;

            return new Ref<T>((T)@return.GetReturnValue(typeof(T))!);
        }

        /// <summary>
        /// Creates a return with another <see cref="IMethodReturn.ReturnValue"/> that keeps the 
        /// <see cref="IMethodReturn.Outputs"/> and <see cref="IMethodReturn.Context"/> of this one.
        /// </summary>
        /// <param name="return">The successful return to change.</param>
        /// <param name="returnValue">The new return value.</param>
        /// <exception cref="InvalidOperationException">
        /// The return has an <see cref="IMethodReturn.Exception"/>: recovering from a failure is 
        /// explicit, by creating a new return from the invocation.
        /// </exception>
        /// <exception cref="NotSupportedException">The return is not a <see cref="MethodReturn"/>.</exception>
        [MethodImpl(HotPath.InlineOpt)]
        public static IMethodReturn WithReturnValue(this IMethodReturn @return, object? returnValue)
        {
            if (@return is CompactReturn)
                return new ReplacedMethodReturn(@return, returnValue);

            return WithReturnValueSlow(@return, returnValue);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static IMethodReturn WithReturnValueSlow(IMethodReturn @return, object? returnValue)
        {
            if (@return is null)
                throw new ArgumentNullException(nameof(@return));
            if (@return is MethodReturn concrete)
            {
                if (concrete.Exception != null)
                    throw new InvalidOperationException(ThisAssembly.Strings.WithReturnValueOnException);
                return concrete with { ReturnValue = returnValue };
            }

            if (@return.Exception != null)
                throw new InvalidOperationException(ThisAssembly.Strings.WithReturnValueOnException);

            throw new NotSupportedException(ThisAssembly.Strings.WithReturnValueNotSupported(@return.GetType().FullName));
        }
    }
}
