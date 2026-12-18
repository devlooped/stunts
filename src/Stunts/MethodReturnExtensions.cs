using System;
using System.ComponentModel;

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
        public static T? GetReturnValue<T>(this IMethodReturn @return)
            => (T?)@return.GetReturnValue(typeof(T));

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
        public static IMethodReturn WithReturnValue(this IMethodReturn @return, object? returnValue)
        {
            if (@return is null)
                throw new ArgumentNullException(nameof(@return));
            if (@return.Exception != null)
                throw new InvalidOperationException(ThisAssembly.Strings.WithReturnValueOnException);
            if (@return is not MethodReturn concrete)
                throw new NotSupportedException(ThisAssembly.Strings.WithReturnValueNotSupported(@return.GetType().FullName));

            return concrete with { ReturnValue = returnValue };
        }
    }
}
