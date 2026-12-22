using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Stunts
{
    /// <summary>
    /// Usability overloads for <see cref="IArgumentCollection"/>.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static class ArgumentCollectionExtensions
    {
        /// <summary>
        /// Sets a typed argument on the <paramref name="arguments"/> collection 
        /// with the given <paramref name="name"/>.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IArgumentCollection Set<T>(this IArgumentCollection arguments, string name, T value)
        {
            if (arguments is IIndexedArgumentCollection indexed)
            {
                var index = indexed.IndexOf(name);
                if (index >= 0)
                    return Set(arguments, index, value);

                throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
            }

            return arguments.SetValue(name, value);
        }

        /// <summary>
        /// Sets a typed argument on the <paramref name="arguments"/> collection 
        /// with the given <paramref name="index"/>.
        /// </summary>
        [MethodImpl(HotPath.InlineOpt)]
        public static IArgumentCollection Set<T>(this IArgumentCollection arguments, int index, T value)
        {
            ArgSlotLayout? layout;
            CompactArguments compact;
            if (arguments is StuntInvocationBase fast)
            {
                if ((fast.flags & (StuntInvocationBase.FlagTrackInitialArgs | StuntInvocationBase.FlagHasArgsObject)) != 0 ||
                    fast.methodOrExtra is not StuntMethod fastMethod)
                    return arguments.SetValue(index, value);
                layout = fastMethod.ArgLayout;
                compact = fast;
            }
            else if (arguments is CompactArguments other)
            {
                layout = other.Layout;
                compact = other;
            }
            else
            {
                return arguments.SetValue(index, value);
            }

            if (layout != null)
            {
                switch (index)
                {
                    case 0 when layout.Type0 == typeof(T):
                        Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset0)) = value;
                        return arguments;
                    case 1 when layout.Type1 == typeof(T):
                        Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset1)) = value;
                        return arguments;
                    case 2 when layout.Type2 == typeof(T):
                        Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset2)) = value;
                        return arguments;
                    case 3 when layout.Type3 == typeof(T):
                        Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset3)) = value;
                        return arguments;
                }
            }

            return arguments.SetValue(index, value);
        }

        /// <summary>
        /// Gets a typed argument from the <paramref name="arguments"/> collection 
        /// with the given <paramref name="name"/>.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value in the collection was <see langword="null"/>.</exception>
        [MethodImpl(HotPath.InlineOpt)]
        public static T Get<T>(this IArgumentCollection arguments, string name) where T : notnull
        {
            if (arguments is IIndexedArgumentCollection indexed)
            {
                var index = indexed.IndexOf(name);
                if (index >= 0)
                    return Get<T>(arguments, index);

                throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
            }

            return Get<T>(arguments[name]);
        }

        /// <summary>
        /// Gets a typed argument from the <paramref name="arguments"/> collection 
        /// with the given <paramref name="index"/>.
        /// </summary>
        /// <exception cref="ArgumentNullException">The value in the collection was <see langword="null"/>.</exception>
        [MethodImpl(HotPath.InlineOpt)]
        public static T Get<T>(this IArgumentCollection arguments, int index) where T : notnull
        {
            ArgSlotLayout? layout;
            CompactArguments compact;
            if (arguments is StuntInvocationBase fast)
            {
                layout = (fast.flags & StuntInvocationBase.FlagHasArgsObject) == 0 ? fast.Method.ArgLayout : null;
                compact = fast;
            }
            else if (arguments is CompactArguments other)
            {
                layout = other.Layout;
                compact = other;
            }
            else
            {
                return GetSlow<T>(arguments, index);
            }

            if (layout != null)
            {
                switch (index)
                {
                    case 0 when layout.Type0 == typeof(T):
                        var v0 = Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset0));
                        if (v0 is not null)
                            return v0;
                        break;
                    case 1 when layout.Type1 == typeof(T):
                        var v1 = Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset1));
                        if (v1 is not null)
                            return v1;
                        break;
                    case 2 when layout.Type2 == typeof(T):
                        var v2 = Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset2));
                        if (v2 is not null)
                            return v2;
                        break;
                    case 3 when layout.Type3 == typeof(T):
                        var v3 = Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset3));
                        if (v3 is not null)
                            return v3;
                        break;
                }
            }

            return GetSlow<T>(arguments, index);
        }

        /// <summary>
        /// Gets an optional (nullable) typed argument from the <paramref name="arguments"/> collection 
        /// with the given <paramref name="name"/>.
        /// </summary>
        [MethodImpl(HotPath.InlineOpt)]
        public static T? GetNullable<T>(this IArgumentCollection arguments, string name)
        {
            if (arguments is IIndexedArgumentCollection indexed)
            {
                var index = indexed.IndexOf(name);
                if (index >= 0)
                    return GetNullable<T>(arguments, index);

                throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
            }

            return GetNullable<T>(arguments[name]);
        }

        /// <summary>
        /// Gets an optional (nullable) typed argument from the <paramref name="arguments"/> collection 
        /// with the given <paramref name="index"/>.
        /// </summary>
        [MethodImpl(HotPath.InlineOpt)]
        public static T? GetNullable<T>(this IArgumentCollection arguments, int index)
        {
            ArgSlotLayout? layout;
            CompactArguments compact;
            if (arguments is StuntInvocationBase fast)
            {
                layout = (fast.flags & StuntInvocationBase.FlagHasArgsObject) == 0 ? fast.Method.ArgLayout : null;
                compact = fast;
            }
            else if (arguments is CompactArguments other)
            {
                layout = other.Layout;
                compact = other;
            }
            else
            {
                return GetNullableSlow<T>(arguments, index);
            }

            if (layout != null)
            {
                switch (index)
                {
                    case 0 when layout.Type0 == typeof(T):
                        return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset0));
                    case 1 when layout.Type1 == typeof(T):
                        return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset1));
                    case 2 when layout.Type2 == typeof(T):
                        return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset2));
                    case 3 when layout.Type3 == typeof(T):
                        return Unsafe.As<byte, T>(ref Unsafe.AddByteOffset(ref Unsafe.As<object, byte>(ref compact.primary), layout.Offset3));
                }
            }

            return GetNullableSlow<T>(arguments, index);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static T GetSlow<T>(IArgumentCollection arguments, int index) where T : notnull
            => Get<T>(arguments[index]);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static T? GetNullableSlow<T>(IArgumentCollection arguments, int index)
            => GetNullable<T>(arguments[index]);

        static T Get<T>(Argument argument) where T : notnull
        {
            // A null typed value goes through the same checks as a raw one, so a
            // reference type throws whether the stunt is compiled or dynamic.
            if (argument is Argument<T> typed && typed.Value is not null)
                return typed.Value;

            var type = typeof(T);
            var value = argument.RawValue;
            if (value == null)
            {
                // Nullable<T> can handle a null return, and in that case 
                // the caller explicitly opted-in to nulls. This could only 
                // happen if the caller does not have nullable turned on.
                if (type.IsValueType &&
                    type.IsGenericType &&
                    type.GetGenericTypeDefinition() == typeof(Nullable<>))
                    return default!;
                else if (type.IsValueType)
                    return (T)ValueConversion.Validate(value, argument.Name, type)!;

                throw new ArgumentNullException(argument.Parameter.Name, ThisAssembly.Strings.ValueIsNull(argument.Parameter.Name));
            }

            if (type.IsAssignableFrom(value.GetType()))
                return (T)value;

            throw new ArgumentException(ThisAssembly.Strings.ValueNotCompatible(argument.Parameter.Name, value.GetType().GetDisplayName(), type.GetDisplayName()));
        }

        static T? GetNullable<T>(Argument argument)
        {
            if (argument is Argument<T> typed)
                return typed.Value;

            var type = typeof(T);
            var value = argument.RawValue;
            if (value == null)
            {
                // non-value type or Nullable<T> can handle a null return.
                if (!type.IsValueType ||
                    type.IsGenericType && type.GetGenericTypeDefinition() == typeof(Nullable<>))
                    return default;

                return (T?)ValueConversion.Validate(value, argument.Name, type);
            }

            if (type.IsAssignableFrom(value.GetType()))
                return (T)value;

            throw new ArgumentException(ThisAssembly.Strings.ValueNotCompatible(argument.Parameter.Name, value.GetType().GetDisplayName(), type.GetDisplayName()));
        }
    }
}
