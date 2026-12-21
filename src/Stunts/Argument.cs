using System;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Stunts
{
    /// <summary>
    /// Base class for arguments to an invocation, a tuple of the 
    /// declaring <see cref="ParameterInfo"/> and its value.
    /// </summary>
    /// <remarks>
    /// When using <see cref="RawValue"/> and <see cref="WithRawValue"/> 
    /// (to get a new changed record instance), the value is boxed correspondingly 
    /// to the .NET rules for structs. Therefore, it's always recommended to attempt 
    /// casting the base <see cref="Argument"/> to a <see cref="Argument{T}"/> if 
    /// you know the type ahead of time, to avoid unnecessary boxing.
    /// </remarks>
    public abstract record Argument
    {
        /// <summary>
        /// Creates a typed argument.
        /// </summary>
        /// <typeparam name="T">The type of the argument, typically inferred from the <paramref name="value"/> type.</typeparam>
        /// <param name="info">The <see cref="ParameterInfo"/> that declares the argument in a method or constructor.</param>
        /// <param name="value">The argument value.</param>
        public static Argument<T> Create<T>(ParameterInfo info, T value) => new Argument<T>(info, value);

        /// <summary>
        /// Creates a typed argument when <typeparamref name="T"/> fits the parameter type, 
        /// and an <see cref="ObjectArgument"/> that checks the run-time value otherwise 
        /// (such as a boxed <see langword="object"/> for an <c>int</c> parameter).
        /// </summary>
        internal static Argument Bind<T>(ParameterInfo info, T value)
        {
            var type = info.ParameterType;
            if (type.IsByRef && type.HasElementType)
                type = type.GetElementType()!;

            return type.IsAssignableFrom(typeof(T)) || AcceptsSignatureRef(type, typeof(T))
                ? new Argument<T>(info, value)
                : new ObjectArgument(info, value);
        }

        /// <summary>
        /// Creates the argument with the given <paramref name="parameter"/>.
        /// <param name="parameter">The <see cref="ParameterInfo"/> that declares the argument in a method or constructor.</param>
        /// </summary>
        private protected Argument(ParameterInfo parameter) => Parameter = parameter;

        /// <summary>
        /// Gets the name of the argument from <see cref="ParameterInfo.Name"/> 
        /// through the <see cref="Parameter"/> property, or an empty string when
        /// the parameter has no name in metadata.
        /// </summary>
        public string Name => Parameter.Name ?? string.Empty;

        /// <summary>
        /// The <see cref="ParameterInfo"/> that declares the argument in a method or constructor.
        /// </summary>
        public ParameterInfo Parameter { get; init; }

        /// <summary>
        /// Gets the raw, potentially boxed (for value types) value for the argument.
        /// </summary>
        public abstract object? RawValue { get; }

        /// <summary>
        /// Attemps to replace the argument value.
        /// </summary>
        /// <param name="rawValue">The new raw value to attempt setting.</param>
        /// <exception cref="ArgumentException">The new value is not compatible with the argument type.</exception>
        public abstract Argument WithRawValue(object? rawValue);

        // Prevents external assemblies from deriving from Argument via the synthesized protected record copy constructor.
        private protected abstract void Closed();

        /// <summary>
        /// Checks whether the given <paramref name="value"/> is compatible with 
        /// the declared <see cref="Parameter"/> type and nullability constraints.
        /// </summary>
        private protected object? CheckValue(object? value)
        {
            var type = Parameter.ParameterType;
            if (type.IsByRef && type.HasElementType)
                type = type.GetElementType()!;

            value = ValueConversion.Validate(value, Name, type);
            if (value != null)
            {
                if (type.IsAssignableFrom(value.GetType()) || AcceptsSignatureRef(type, value.GetType()))
                    return value;
                else
                    throw new ArgumentException(ThisAssembly.Strings.ValueNotCompatible(Parameter.Name, value.GetType().GetDisplayName(), type.GetDisplayName()));
            }

            return value;
        }

        /// <summary>
        /// A <see cref="StructRef"/> or <see cref="PointerRef"/> stands in for a <c>ref struct</c> or pointer parameter.
        /// </summary>
        private protected static bool AcceptsSignatureRef(Type parameterType, Type valueType)
        {
            if (!IsSignatureRef(valueType))
                return false;

            if (parameterType.IsByRef && parameterType.HasElementType)
                parameterType = parameterType.GetElementType()!;

            if (typeof(PointerRef).IsAssignableFrom(valueType))
                return parameterType.IsPointer || IsFunctionPointer(parameterType);

            return IsByRefLike(parameterType);
        }

        static bool IsSignatureRef(Type type)
        {
            for (var current = type; current != null; current = current.BaseType)
            {
                if (current == typeof(PointerRef) || current == typeof(StructRef))
                    return true;
            }

            return false;
        }

#if !NET8_0_OR_GREATER
        static readonly PropertyInfo? isByRefLikeProperty = typeof(Type).GetProperty("IsByRefLike");
        static readonly PropertyInfo? isFunctionPointerProperty = typeof(Type).GetProperty("IsFunctionPointer");
#endif

        internal static bool IsByRefLike(Type type)
#if NET8_0_OR_GREATER
            => type.IsByRefLike;
#else
            => isByRefLikeProperty?.GetValue(type) is true;
#endif

        internal static bool IsFunctionPointer(Type type)
#if NET8_0_OR_GREATER
            => type.IsFunctionPointer;
#else
            => isFunctionPointerProperty?.GetValue(type) is true;
#endif
    }

    /// <summary>
    /// A generic object-based argument, useful for cases where the type of the value 
    /// isn't known at compile-time.
    /// </summary>
    public sealed record ObjectArgument : Argument
    {
        readonly object? value;

        /// <summary>
        /// Creates the argument with the given <paramref name="parameter"/> and <paramref name="value"/>.
        /// </summary>
        public ObjectArgument(ParameterInfo parameter, object? value)
            : base(parameter) => this.value = CheckValue(value);

        /// <inheritdoc />
        public override object? RawValue => value;

        /// <inheritdoc />
        public override Argument WithRawValue(object? rawValue) => new ObjectArgument(Parameter, CheckValue(rawValue));

        private protected override void Closed() { }
    }

    /// <summary>
    /// A strong-typed argument, used when the argument type is known at compile-time, 
    /// which avoids unnecessary value type boxing. Typically created from <see cref="Argument.Create"/> 
    /// factory method.
    /// </summary>
    public sealed record Argument<T> : Argument
    {
        readonly T? value;

        /// <summary>
        /// Creates the argument with the given <paramref name="parameter"/> and <paramref name="value"/>.
        /// </summary>
        public Argument(ParameterInfo parameter, T? value)
            : base(parameter)
            => Value = value;

        internal Argument(ParameterInfo parameter, T? value, bool trusted)
            : base(parameter)
            => this.value = value;

        /// <summary>
        /// Gets the typed value of the argument.
        /// </summary>
        public T? Value
        {
            get => value;
            init
            {
                var type = Parameter.ParameterType;
                if (type.IsByRef && type.HasElementType)
                    type = type.GetElementType()!;

                ValueConversion.Validate(value, Name, type);
                if (!type.IsAssignableFrom(typeof(T)) && !AcceptsSignatureRef(type, typeof(T)))
                    throw new ArgumentException(ThisAssembly.Strings.TypeNotCompatible(
                        typeof(T).GetDisplayName(), type.GetDisplayName(), Parameter.Name));

                this.value = value;
            }
        }

        /// <inheritdoc />
        public override object? RawValue => Value;

        /// <summary>
        /// Gets a new <see cref="Argument{T}"/> with the given <paramref name="value"/>.
        /// </summary>
        public Argument<T> WithValue(T? value) => new Argument<T>(Parameter, value);

        /// <inheritdoc />
        public override Argument WithRawValue(object? rawValue)
            => rawValue is T value ? new Argument<T>(Parameter, value) : new Argument<T>(Parameter, (T?)CheckValue(rawValue));

        private protected override void Closed() { }

        /// <summary>
        /// Implicitly converts a typed argument to the type of its value.
        /// </summary>
        /// <example>
        /// <code>
        /// var arg = Argument.Create(parameter, 42);
        /// // implicit conversion allows direct assignment.
        /// int value = arg;
        /// </code>
        /// </example>
        public static implicit operator T?(Argument<T> argument) => argument.Value;

        /// <inheritdoc />
        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        public override string ToString() =>
            // Render as: [ref|out]? [type] [name]: [value|null]
            (Parameter.IsOut ? Parameter.ParameterType.GetDisplayName().Replace("ref ", "out ") : Parameter.ParameterType.GetDisplayName()) +
            " " + Parameter.Name + ": " +
            (Value == null ? "null" :
                (IsString(Parameter.ParameterType) ? "\"" + Value + "\"" :
                    // render boolean as lowercase to match C#
                    (Value is bool b) ? b.ToString().ToLowerInvariant() :
                    Value)
            );

        static bool IsString(Type type) => type == typeof(string) ||
            (type.IsByRef && type.HasElementType && type.GetElementType() == typeof(string));
    }
}
