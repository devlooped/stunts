using System;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace Stunts
{
    /// <summary>
    /// Base class of <see cref="Ref{T}"/>, with factory methods for <see cref="Ref{T}"/>.
    /// </summary>
    public abstract class Ref
    {
        private protected Ref() { }

        /// <summary>Allows generated alias checks to inspect an out slot without writing it.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [MethodImpl(HotPath.InlineOpt)]
        public static void SkipInit<T>(out T value) => Unsafe.SkipInit(out value);

        /// <summary>Rejects aliased parameters before interception would split them into independent values.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        [MethodImpl(HotPath.InlineOpt)]
        public static void ThrowIfAliased<T, U>(in T first, in U second)
        {
            if (Unsafe.AreSame(ref Unsafe.As<T, byte>(ref Unsafe.AsRef(in first)),
                ref Unsafe.As<U, byte>(ref Unsafe.AsRef(in second))))
                ThrowAliased();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void ThrowAliased()
            => throw new NotSupportedException(ThisAssembly.Strings.AliasedArguments);

        /// <summary>
        /// Creates an instance of the <see cref="Ref{T}"/> class with the given <paramref name="value"/>.
        /// </summary>
        public static Ref<T> Create<T>(T value) => new Ref<T>(value);

        /// <summary>
        /// Creates an instance of the <see cref="Ref{T}"/> class for the 
        /// given <paramref name="type"/> using the given <paramref name="value"/>.
        /// </summary>
        /// <exception cref="ArgumentException">The <paramref name="type"/> is <see langword="void"/> or the 
        /// <paramref name="value"/> cannot be casted to <paramref name="type"/>.</exception>
        [RequiresDynamicCode("Ref<T> must be instantiated at compile time for Native AOT. Use Ref.Create<T>(value) instead.")]
        [RequiresUnreferencedCode("Ref<T> constructor metadata may have been trimmed. Use Ref.Create<T>(value) instead.")]
        public static Ref Create(Type type, object? value)
        {
            if (type == typeof(void))
                throw new ArgumentException(ThisAssembly.Strings.RefVoid, nameof(type));

            try
            {
                var ctor = typeof(Ref<>).MakeGenericType(type).GetConstructors()[0];
                // By invoking the constructor directly we get proper InvalidCastException
                return (Ref)ctor.Invoke(new object?[] { value });
            }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
                throw;
            }
        }
    }

    /// <summary>
    /// A utility class to hold a value that can be used for 
    /// ref returns APIs.
    /// </summary>
    /// <remarks>
    /// An instance of this class can be set as the <see cref="IMethodReturn.ReturnValue"/> 
    /// (i.e. when calling <see cref="IMethodInvocation.CreateValueReturn"/>)
    /// for cases where the method signature uses ref returns.
    /// See https://docs.microsoft.com/en-us/dotnet/csharp/programming-guide/classes-and-structs/ref-returns.
    /// </remarks>
    /// <typeparam name="T">Type of reference to hold.</typeparam>
    public sealed class Ref<T> : Ref
    {
        T? value;

        /// <summary>
        /// Creates an instance of the wrapping class.
        /// </summary>
        /// <param name="value">The value to wrap.</param>
        public Ref(T? value) => this.value = value;

        /// <summary>
        /// Gets the wrapped value by reference.
        /// </summary>
        public ref T? Value => ref value;

        /// <summary>
        /// Implicitly converts a value to a wrapped <see cref="Ref{T}"/> with it 
        /// as its <see cref="Ref{T}.Value"/>.
        /// </summary>
        /// <param name="value"></param>
        public static implicit operator Ref<T>(T? value) => new Ref<T>(value);

        /// <summary>
        /// Implicitly converts a wrapped <see cref="Ref{T}"/> to <typeparamref name="T"/> 
        /// by retrieving its its <see cref="Ref{T}.Value"/>.
        /// </summary>
        /// <param name="ref"></param>
        public static implicit operator T?(Ref<T> @ref) => @ref.Value;
    }
}
