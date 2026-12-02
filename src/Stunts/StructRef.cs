using System;
#if NET9_0_OR_GREATER
using System.Runtime.CompilerServices;
#endif

namespace Stunts
{
    /// <summary>
    /// Refers to a live <c>ref struct</c> for the duration of an intercepted call.
    /// A class cannot store a <c>ref struct</c>, so this keeps the address of that stack slot.
    /// The generic <c>StructRef&lt;T&gt;</c>, <c>SpanRef&lt;T&gt;</c> and <c>ReadOnlySpanRef&lt;T&gt;</c> are in the
    /// .NET 9 and later builds of this assembly, since they need the <c>allows ref struct</c> constraint.
    /// </summary>
    public unsafe class StructRef
    {
        readonly Type type;
        nint address;

        /// <summary>Refers to the value at <paramref name="ptr"/>.</summary>
        protected StructRef(Type type, void* ptr)
        {
            if (ptr == null)
                throw new ArgumentNullException(nameof(ptr));

            this.type = type;
            address = (nint)ptr;
        }

        /// <summary>
        /// Returns the address when <paramref name="checkType"/> is the type this ref was created for.
        /// </summary>
        protected void* GetPtr(Type checkType)
        {
            if (checkType != type)
                throw new InvalidOperationException();

            return GetPtr();
        }

        /// <summary>Returns the address of the live <c>ref struct</c>.</summary>
        protected void* GetPtr()
        {
            var ptr = (void*)System.Threading.Volatile.Read(ref address);
            if (ptr == null)
                throw new InvalidOperationException();

            return ptr;
        }

        /// <summary>
        /// Drops the address. Generated code calls this before the intercepted method returns.
        /// </summary>
        protected void Invalidate(void* checkPtr)
        {
            var ptr = (void*)System.Threading.Interlocked.CompareExchange(ref address, (nint)0, (nint)checkPtr);
            if (ptr == null || checkPtr != ptr)
                throw new InvalidOperationException();
        }
    }

    /// <summary>
    /// Holds a pointer value from an intercepted signature.
    /// The pointer itself is an unmanaged value, so it is stored directly.
    /// </summary>
    public sealed unsafe class PointerRef
    {
        /// <summary>Holds <paramref name="value"/>.</summary>
        public PointerRef(void* value) => Value = value;

        /// <summary>The pointer value.</summary>
        public void* Value { get; set; }
    }

#if NET9_0_OR_GREATER
    /// <summary>Refers to a live <typeparamref name="T"/> ref struct.</summary>
    public unsafe class StructRef<T> : StructRef
        where T : allows ref struct
    {
        /// <summary>Refers to <paramref name="value"/>.</summary>
        public StructRef(ref T value)
            : base(typeof(T), Unsafe.AsPointer(ref value))
        {
        }

        /// <summary>The ref struct this ref points at.</summary>
        public ref T Value => ref Unsafe.AsRef<T>(GetPtr(typeof(T)));

        /// <summary>Drops the address when it still points at <paramref name="value"/>.</summary>
        public void Invalidate(ref T value) => Invalidate(Unsafe.AsPointer(ref value));
    }

    /// <summary>Refers to a live <see cref="Span{T}"/>.</summary>
    public sealed class SpanRef<T> : StructRef<Span<T>>
    {
        /// <summary>Refers to <paramref name="value"/>.</summary>
        public SpanRef(ref Span<T> value) : base(ref value) { }
    }

    /// <summary>Refers to a live <see cref="ReadOnlySpan{T}"/>.</summary>
    public sealed class ReadOnlySpanRef<T> : StructRef<ReadOnlySpan<T>>
    {
        /// <summary>Refers to <paramref name="value"/>.</summary>
        public ReadOnlySpanRef(ref ReadOnlySpan<T> value) : base(ref value) { }
    }
#endif
}
