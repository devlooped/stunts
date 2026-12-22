using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;

namespace Stunts
{
    interface IIndexedArgumentCollection
    {
        int IndexOf(string? name);
    }

    /// <summary>
    /// Precomputed per-closed-type field types and byte offsets relative to
    /// <see cref="CompactArguments.primary"/> for zero-VSD, zero-GVM typed argument access.
    /// </summary>
    sealed class ArgSlotLayout
    {
        public static readonly ArgSlotLayout Empty = new();

        public readonly Type? Type0;
        public readonly Type? Type1;
        public readonly Type? Type2;
        public readonly Type? Type3;
        public readonly nint Offset0;
        public readonly nint Offset1;
        public readonly nint Offset2;
        public readonly nint Offset3;

        ArgSlotLayout() { }

        public ArgSlotLayout(Type t0, nint o0)
            => (Type0, Offset0) = (t0, o0);

        public ArgSlotLayout(Type t0, nint o0, Type t1, nint o1)
            => (Type0, Offset0, Type1, Offset1) = (t0, o0, t1, o1);

        public ArgSlotLayout(Type t0, nint o0, Type t1, nint o1, Type t2, nint o2)
            => (Type0, Offset0, Type1, Offset1, Type2, Offset2) = (t0, o0, t1, o1, t2, o2);

        public ArgSlotLayout(Type t0, nint o0, Type t1, nint o1, Type t2, nint o2, Type t3, nint o3)
            => (Type0, Offset0, Type1, Offset1, Type2, Offset2, Type3, Offset3) = (t0, o0, t1, o1, t2, o2, t3, o3);
    }

    /// <summary>
    /// Shared base for all internal non-exceptional <see cref="IMethodReturn"/> implementations.
    /// Enables a single class check in <see cref="BehaviorPipeline.InvokeFast"/> and
    /// <see cref="MethodReturnExtensions.WithReturnValue"/> without interface dispatch on <see cref="IMethodReturn.Exception"/>.
    /// </summary>
    abstract class CompactReturn : IMethodReturn
    {
        public virtual IArgumentCollection Outputs => ArgumentCollection.Empty;

        public abstract object? ReturnValue { get; }

        public Exception? Exception
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => null;
        }

        public abstract IDictionary<string, object> Context { get; }
    }

    /// <summary>
    /// Shared base for compact typed argument collections (<see cref="StuntInvocationBase"/> and
    /// <see cref="TypedOutputsReturnBase{TResult}"/>), enabling direct non-virtual typed reads via
    /// <see cref="ArgSlotLayout"/> without generic interface casts or virtual stub dispatch.
    /// </summary>
    abstract class CompactArguments : CompactReturn, IArgumentCollection, IIndexedArgumentCollection
    {
        // Shared first reference field (target for StuntInvocationBase, Invocation for
        // TypedOutputsReturnBase) used as the stable base address for ArgSlotLayout byte offsets.
        internal object primary;

        protected CompactArguments(object primary) => this.primary = primary;

        internal virtual ArgSlotLayout Layout => ArgSlotLayout.Empty;

        public abstract int Count { get; }

        public abstract bool Contains(string name);

        public abstract Argument this[int index] { get; }

        public abstract Argument this[string name] { get; }

        public abstract object? GetValue(int index);

        public abstract object? GetValue(string name);

        public abstract IArgumentCollection SetValue(int index, object? value);

        public abstract IArgumentCollection SetValue(string name, object? value);

        public abstract int IndexOf(string? name);

        public abstract IEnumerator<Argument> GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>
    /// Compact single-object implementation of <see cref="IMethodInvocation"/>,
    /// <see cref="IArgumentCollection"/>, and (for the first return of output-free methods)
    /// <see cref="IMethodReturn"/> used by compile-time <see cref="StuntDispatch"/>.
    /// </summary>
    abstract class StuntInvocationBase : CompactArguments, IMethodInvocation
    {
        internal const byte FlagReturnClaimed = 1 << 0;
        internal const byte FlagHasOutputs = 1 << 1;
        internal const byte FlagTrackInitialArgs = 1 << 2;
        internal const byte FlagHasExtra = 1 << 3;
        internal const byte FlagHasArgsObject = 1 << 4;

        internal object methodOrExtra;
        internal byte flags;

        protected StuntInvocationBase()
            : base(null!)
        {
            methodOrExtra = null!;
        }

        [MethodImpl(HotPath.InlineOpt)]
        protected StuntInvocationBase(object target, StuntMethod method, byte initialFlags)
            : base(target)
        {
            methodOrExtra = method;
            flags = initialFlags;
        }

        protected StuntInvocationBase(StuntInvocationBase source)
            : base(source.primary)
        {
            var sourceMethod = source.Method;
            var owner = source.TryGetExtra()?.SharedOwner ?? source;
            methodOrExtra = new ExtraState(sourceMethod) { SharedOwner = owner };
            flags = (byte)(sourceMethod.InitialFlags | FlagHasExtra | FlagHasArgsObject);
        }

        internal object target => primary;

        internal StuntMethod Method
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => methodOrExtra is StuntMethod m ? m : Unsafe.As<ExtraState>(methodOrExtra).Method;
        }

        internal MethodMetadata Metadata
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => Method.Metadata;
        }

        [MethodImpl(HotPath.InlineOpt)]
        internal ExtraState? TryGetExtra()
            => methodOrExtra as ExtraState;

        internal bool HasSkipBehaviors
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => methodOrExtra is ExtraState && HasSkipBehaviorsSlow();
        }

        bool HasSkipBehaviorsSlow()
        {
            var state = TryGetExtra();
            if (state == null)
                return false;

            var shared = (state.SharedOwner?.TryGetExtra() ?? state).SkipBehaviors;
            return shared != null && shared.Count > 0;
        }

        [MethodImpl(HotPath.InlineOpt)]
        internal IMethodReturn InvokeDirect(object forwardTarget)
            => Method.Invoke(forwardTarget, this);

        [MethodImpl(HotPath.InlineOpt)]
        internal void EnableInitialArgTracking()
        {
            if (TryGetExtra()?.InitialArguments == null)
                flags |= FlagTrackInitialArgs;
        }

        internal IArgumentCollection? TryGetInitialArguments() => TryGetExtra()?.InitialArguments;

        protected ExtraState GetExtra()
        {
            if (methodOrExtra is ExtraState state)
                return state;

            var created = new ExtraState((StuntMethod)methodOrExtra);
            methodOrExtra = created;
            flags |= FlagHasExtra;
            return created;
        }

        ExtraState GetSharedExtra()
        {
            if (TryGetExtra()?.SharedOwner is { } owner)
                return owner.GetExtra();

            return GetExtra();
        }

        protected void OnBeforeMutateArg(int index)
        {
            if ((flags & FlagTrackInitialArgs) != 0)
            {
                flags = (byte)(flags & ~FlagTrackInitialArgs);
                GetExtra().InitialArguments = SnapshotArguments();
            }

            if (TryGetExtra()?.CachedArguments is { } cached)
                cached[index] = null;
        }

        internal abstract ArgumentCollection SnapshotArguments();

        protected static T ValidateAndConvert<T>(ParameterInfo parameter, Type elementType, object? value)
        {
            value = ValueConversion.Validate(value, parameter.Name ?? string.Empty, elementType);
            if (value == null)
                return default!;

            if (value is T typed)
                return typed;

            if (elementType.IsAssignableFrom(value.GetType()))
                return (T)value;

            throw new ArgumentException(ThisAssembly.Strings.ValueNotCompatible(
                parameter.Name, value.GetType().GetDisplayName(), elementType.GetDisplayName()));
        }

        #region IMethodInvocation

        public virtual IArgumentCollection Arguments => ArgumentCollection.Empty;

        public override IDictionary<string, object> Context => GetSharedExtra().Context ??= new Dictionary<string, object>();

        public Type? ContractType => Method.Metadata.ContractType;

        public MethodBase MethodBase => Method.Method;

        public object Target => target;

        public ISet<Type> SkipBehaviors => GetSharedExtra().SkipBehaviors ??= new HashSet<Type>();

        public bool HasImplementation => Method.HasImplementation;

        public IMethodReturn CreateExceptionReturn(Exception exception)
            => new MethodReturn(this, exception);

        public abstract IMethodReturn CreateValueReturn(object? returnValue, IArgumentCollection arguments);

        public IMethodReturn CreateInvokeReturn(IArgumentCollection? arguments = null)
        {
            var m = Method;
            if (arguments == null || ReferenceEquals(arguments, Arguments))
                return m.Invoke(target, this);

            var expected = m.Metadata.Parameters.Count;
            if (arguments.Count != expected)
                throw new TargetParameterCountException(ThisAssembly.Strings.MethodArgumentsMismatch(m.Method.Name, expected, arguments.Count));

            return m.Invoke(target, CloneWithArguments(arguments));
        }

        public IMethodReturn Invoke(object target)
        {
            if (target == null)
                throw new ArgumentNullException(nameof(target));

            return Method.Invoke(target, this);
        }

        internal abstract StuntInvocationBase CloneWithArguments(IArgumentCollection arguments);

        #endregion

        #region IMethodReturn

        public override object? ReturnValue => null;

        #endregion

        #region IArgumentCollection

        public override bool Contains(string name) => IndexOf(name) >= 0;

        public override Argument this[int index]
        {
            get
            {
                if ((uint)index >= (uint)Count)
                    throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

                var state = GetExtra();
                var cached = state.CachedArguments ??= new Argument?[Count];
                return cached[index] ??= CreateArgument(index);
            }
        }

        public override Argument this[string name]
        {
            get
            {
                var index = IndexOf(name);
                if (index < 0)
                    throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
                return this[index];
            }
        }

        public override object? GetValue(string name)
        {
            var index = IndexOf(name);
            if (index < 0)
                throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
            return GetValue(index);
        }

        public override IArgumentCollection SetValue(string name, object? value)
        {
            var index = IndexOf(name);
            if (index < 0)
                throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
            return SetValue(index, value);
        }

        public override int IndexOf(string? name)
        {
            if (name == null)
                return -1;

            var parameters = Method.Metadata.Parameters;
            var count = parameters.Count;
            for (var i = 0; i < count; i++)
            {
                if (string.Equals(parameters[i].Name, name, StringComparison.Ordinal))
                    return i;
            }

            return -1;
        }

        protected abstract Argument CreateArgument(int index);

        public override IEnumerator<Argument> GetEnumerator()
        {
            var count = Count;
            for (var i = 0; i < count; i++)
                yield return this[i];
        }

        #endregion

        #region Equality & Formatting

        public bool Equals(IMethodInvocation? other)
            => other != null
                && ReferenceEquals(target, other.Target)
                && Method.Method.Equals(other.MethodBase)
                && ArgumentsEqual(other.Arguments);

        public override bool Equals(object? obj)
        {
            if (obj is IMethodInvocation other)
                return Equals(other);
            if (obj is IArgumentCollection args)
                return ArgumentsEqual(args);
            return false;
        }

        bool ArgumentsEqual(IArgumentCollection other)
        {
            if (ReferenceEquals(this, other))
                return true;

            var count = Count;
            if (count != other.Count)
                return false;

            for (var i = 0; i < count; i++)
            {
                if (!this[i].Equals(other[i]))
                    return false;
            }

            return true;
        }

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(RuntimeHelpers.GetHashCode(target));
            hash.Add(Method.Method);
            var count = Count;
            for (var i = 0; i < count; i++)
                hash.Add(this[i]);
            return hash.ToHashCode();
        }

        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        public override string ToString()
        {
            var text = FormatInvocation(this);
            if ((flags & FlagReturnClaimed) != 0 && Method.Method is MethodInfo r && r.ReturnType != typeof(void))
            {
                var value = ReturnValue;
                text += " => " + (value == null ? "null" :
                    r.ReturnType == typeof(string) ? $"\"{value}\"" :
                    r.ReturnType == typeof(bool) ? value.ToString()?.ToLowerInvariant() :
                    value);
            }
            return text;
        }

        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        internal static string FormatInvocation(IMethodInvocation invocation)
        {
            var result = new StringBuilder();
            var mb = invocation.MethodBase;
            if (mb is MethodInfo info)
                result.Append(info.ReturnType != typeof(void) ? info.ReturnType.GetDisplayName() + " " : "void ");

            var isEvent = false;
            if (mb.IsSpecialName)
            {
                if (mb.Name is "get_Item" or "set_Item")
                    result.Append("this");
                else if (mb.Name.StartsWith("get_", StringComparison.Ordinal))
                    result.Append(mb.Name.Substring(4));
                else if (mb.Name.StartsWith("set_", StringComparison.Ordinal))
                    result.Append(mb.Name.Substring(4)).Append(" = ").Append(invocation.Arguments.GetValue(0)?.ToString() ?? "null");
                else if (mb.Name.StartsWith("add_", StringComparison.Ordinal))
                {
                    isEvent = true;
                    result.Append(mb.Name.Substring(4)).Append(" += ");
                }
                else if (mb.Name.StartsWith("remove_", StringComparison.Ordinal))
                {
                    isEvent = true;
                    result.Append(mb.Name.Substring(7)).Append(" -= ");
                }
            }
            else
            {
                result.Append(mb.Name);
            }

            if (mb.IsGenericMethod)
            {
                var generic = ((MethodInfo)mb).GetGenericMethodDefinition();
                result.Append('<').Append(string.Join(", ", generic.GetGenericArguments().Select(static t => t.Name))).Append('>');
            }

            if (!mb.IsSpecialName)
                return result.Append('(').Append(FormatArguments(invocation.Arguments)).Append(')').ToString();
            if (mb.Name is "get_Item" or "set_Item")
                return result.Append('[').Append(FormatArguments(invocation.Arguments)).Append(']').ToString();
            if (isEvent)
            {
                var handler = invocation.Arguments.Count > 0 ? invocation.Arguments.GetValue(0) as Delegate : null;
                return result.Append(handler?.GetMethodInfo().Name ?? "null").ToString();
            }

            return result.ToString();
        }

        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        static string FormatArguments(IArgumentCollection arguments)
            => arguments is ArgumentCollection ac ? ac.ToString() : string.Join(", ", arguments.Select(static a => a.ToString()));

        #endregion

        internal sealed class ExtraState(StuntMethod method)
        {
            public readonly StuntMethod Method = method;
            public Dictionary<string, object>? Context;
            public HashSet<Type>? SkipBehaviors;
            public ArgumentCollection? InitialArguments;
            public Argument?[]? CachedArguments;
            public StuntInvocationBase? SharedOwner;
        }
    }

    #region Void Invocations

    class StuntVoidInvocation : StuntInvocationBase
    {
        protected StuntVoidInvocation()
        {
        }

        [MethodImpl(HotPath.InlineOpt)]
        public StuntVoidInvocation(object target, StuntMethod method)
            : base(target, method, 0)
        {
        }

        [MethodImpl(HotPath.InlineOpt)]
        protected StuntVoidInvocation(object target, StuntMethod method, byte initialFlags)
            : base(target, method, initialFlags)
        {
        }

        protected StuntVoidInvocation(StuntInvocationBase source)
            : base(source)
        {
        }

        public override int Count => 0;

        internal override ArgumentCollection SnapshotArguments() => ArgumentCollection.Empty;

        internal override StuntInvocationBase CloneWithArguments(IArgumentCollection arguments)
            => new StuntVoidInvocationWithArgs(this, arguments);

        [MethodImpl(HotPath.InlineOpt)]
        internal IMethodReturn CreateVoidReturn()
        {
            if ((flags & (FlagReturnClaimed | FlagHasOutputs)) == 0)
            {
                flags |= FlagReturnClaimed;
                return this;
            }

            return CreateVoidReturnSlow();
        }

        IMethodReturn CreateVoidReturnSlow()
            => (flags & FlagHasOutputs) == 0
                ? new TypedMethodReturn<object?>(this, null)
                : new MethodReturn(this, null, Arguments);

        public override IMethodReturn CreateValueReturn(object? returnValue, IArgumentCollection arguments)
        {
            if (arguments is null)
                throw new ArgumentNullException(nameof(arguments), ThisAssembly.Strings.NullArgumentCollection);

            if ((flags & (FlagReturnClaimed | FlagHasOutputs)) == 0 && returnValue is null)
            {
                var expected = Method.Metadata.Parameters.Count;
                if (ReferenceEquals(arguments, Arguments) || arguments.Count == expected)
                {
                    flags |= FlagReturnClaimed;
                    return this;
                }
            }

            return new MethodReturn(this, returnValue, arguments);
        }

        public override object? GetValue(int index)
            => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

        public override IArgumentCollection SetValue(int index, object? value)
            => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

        protected override Argument CreateArgument(int index)
            => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
    }

    sealed class StuntVoidInvocation<T1> : StuntVoidInvocation
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal T1 arg0;

        StuntVoidInvocation() => arg0 = default!;

        static ArgSlotLayout ComputeLayout()
        {
            var s = new StuntVoidInvocation<T1>();
            return new ArgSlotLayout(typeof(T1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T1, byte>(ref s.arg0)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public StuntVoidInvocation(object target, StuntMethod method, T1 arg0, byte initialFlags = 0)
            : base(target, method, initialFlags)
        {
            this.arg0 = arg0;
            if (method.ArgLayout == null)
                InitLayout(method);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InitLayout(StuntMethod method) => method.ArgLayout = SharedLayout;

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override IArgumentCollection Arguments
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => this;
        }

        public override int Count => 1;

        internal override ArgumentCollection SnapshotArguments()
            => ArgumentCollection.CreateTrusted(Method.Metadata.Parameters, arg0);

        public override object? GetValue(int index)
            => index == 0 ? Boxed.Box(arg0) : throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

        public override IArgumentCollection SetValue(int index, object? value)
        {
            if (index != 0)
                throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

            OnBeforeMutateArg(0);
            if (value is T1 typed)
                arg0 = typed;
            else if (value is null && default(T1) is null)
                arg0 = default!;
            else
                arg0 = ValidateAndConvert<T1>(Method.Metadata.Parameters[0], Method.Metadata.ParameterElementTypes[0], value);

            return this;
        }

        protected override Argument CreateArgument(int index)
            => new Argument<T1>(Method.Metadata.Parameters[0], arg0, trusted: true);
    }

    sealed class StuntVoidInvocation<T1, T2> : StuntVoidInvocation
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal T1 arg0;
        internal T2 arg1;

        StuntVoidInvocation() => (arg0, arg1) = (default!, default!);

        static ArgSlotLayout ComputeLayout()
        {
            var s = new StuntVoidInvocation<T1, T2>();
            return new ArgSlotLayout(
                typeof(T1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T1, byte>(ref s.arg0)),
                typeof(T2), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T2, byte>(ref s.arg1)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public StuntVoidInvocation(object target, StuntMethod method, T1 arg0, T2 arg1, byte initialFlags = 0)
            : base(target, method, initialFlags)
        {
            this.arg0 = arg0;
            this.arg1 = arg1;
            if (method.ArgLayout == null)
                InitLayout(method);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InitLayout(StuntMethod method) => method.ArgLayout = SharedLayout;

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override IArgumentCollection Arguments
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => this;
        }

        public override int Count => 2;

        internal override ArgumentCollection SnapshotArguments()
            => ArgumentCollection.CreateTrusted(Method.Metadata.Parameters, arg0, arg1);

        public override object? GetValue(int index) => index switch
        {
            0 => Boxed.Box(arg0),
            1 => Boxed.Box(arg1),
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index)),
        };

        public override IArgumentCollection SetValue(int index, object? value)
        {
            switch (index)
            {
                case 0:
                    OnBeforeMutateArg(0);
                    arg0 = value is T1 t0 ? t0 : value is null && default(T1) is null ? default! : ValidateAndConvert<T1>(Method.Metadata.Parameters[0], Method.Metadata.ParameterElementTypes[0], value);
                    return this;
                case 1:
                    OnBeforeMutateArg(1);
                    arg1 = value is T2 t1 ? t1 : value is null && default(T2) is null ? default! : ValidateAndConvert<T2>(Method.Metadata.Parameters[1], Method.Metadata.ParameterElementTypes[1], value);
                    return this;
                default:
                    throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
            }
        }

        protected override Argument CreateArgument(int index) => index switch
        {
            0 => new Argument<T1>(Method.Metadata.Parameters[0], arg0, trusted: true),
            _ => new Argument<T2>(Method.Metadata.Parameters[1], arg1, trusted: true),
        };
    }

    sealed class StuntVoidInvocation<T1, T2, T3> : StuntVoidInvocation
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal T1 arg0;
        internal T2 arg1;
        internal T3 arg2;

        StuntVoidInvocation() => (arg0, arg1, arg2) = (default!, default!, default!);

        static ArgSlotLayout ComputeLayout()
        {
            var s = new StuntVoidInvocation<T1, T2, T3>();
            return new ArgSlotLayout(
                typeof(T1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T1, byte>(ref s.arg0)),
                typeof(T2), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T2, byte>(ref s.arg1)),
                typeof(T3), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T3, byte>(ref s.arg2)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public StuntVoidInvocation(object target, StuntMethod method, T1 arg0, T2 arg1, T3 arg2, byte initialFlags = 0)
            : base(target, method, initialFlags)
        {
            this.arg0 = arg0;
            this.arg1 = arg1;
            this.arg2 = arg2;
            if (method.ArgLayout == null)
                InitLayout(method);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InitLayout(StuntMethod method) => method.ArgLayout = SharedLayout;

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override IArgumentCollection Arguments
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => this;
        }

        public override int Count => 3;

        internal override ArgumentCollection SnapshotArguments()
            => ArgumentCollection.CreateTrusted(Method.Metadata.Parameters, arg0, arg1, arg2);

        public override object? GetValue(int index) => index switch
        {
            0 => Boxed.Box(arg0),
            1 => Boxed.Box(arg1),
            2 => Boxed.Box(arg2),
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index)),
        };

        public override IArgumentCollection SetValue(int index, object? value)
        {
            switch (index)
            {
                case 0:
                    OnBeforeMutateArg(0);
                    arg0 = value is T1 t0 ? t0 : value is null && default(T1) is null ? default! : ValidateAndConvert<T1>(Method.Metadata.Parameters[0], Method.Metadata.ParameterElementTypes[0], value);
                    return this;
                case 1:
                    OnBeforeMutateArg(1);
                    arg1 = value is T2 t1 ? t1 : value is null && default(T2) is null ? default! : ValidateAndConvert<T2>(Method.Metadata.Parameters[1], Method.Metadata.ParameterElementTypes[1], value);
                    return this;
                case 2:
                    OnBeforeMutateArg(2);
                    arg2 = value is T3 t2 ? t2 : value is null && default(T3) is null ? default! : ValidateAndConvert<T3>(Method.Metadata.Parameters[2], Method.Metadata.ParameterElementTypes[2], value);
                    return this;
                default:
                    throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
            }
        }

        protected override Argument CreateArgument(int index) => index switch
        {
            0 => new Argument<T1>(Method.Metadata.Parameters[0], arg0, trusted: true),
            1 => new Argument<T2>(Method.Metadata.Parameters[1], arg1, trusted: true),
            _ => new Argument<T3>(Method.Metadata.Parameters[2], arg2, trusted: true),
        };
    }

    sealed class StuntVoidInvocation<T1, T2, T3, T4> : StuntVoidInvocation
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal T1 arg0;
        internal T2 arg1;
        internal T3 arg2;
        internal T4 arg3;

        StuntVoidInvocation() => (arg0, arg1, arg2, arg3) = (default!, default!, default!, default!);

        static ArgSlotLayout ComputeLayout()
        {
            var s = new StuntVoidInvocation<T1, T2, T3, T4>();
            return new ArgSlotLayout(
                typeof(T1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T1, byte>(ref s.arg0)),
                typeof(T2), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T2, byte>(ref s.arg1)),
                typeof(T3), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T3, byte>(ref s.arg2)),
                typeof(T4), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T4, byte>(ref s.arg3)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public StuntVoidInvocation(object target, StuntMethod method, T1 arg0, T2 arg1, T3 arg2, T4 arg3, byte initialFlags = 0)
            : base(target, method, initialFlags)
        {
            this.arg0 = arg0;
            this.arg1 = arg1;
            this.arg2 = arg2;
            this.arg3 = arg3;
            if (method.ArgLayout == null)
                InitLayout(method);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InitLayout(StuntMethod method) => method.ArgLayout = SharedLayout;

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override IArgumentCollection Arguments
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => this;
        }

        public override int Count => 4;

        internal override ArgumentCollection SnapshotArguments()
            => ArgumentCollection.CreateTrusted(Method.Metadata.Parameters, arg0, arg1, arg2, arg3);

        public override object? GetValue(int index) => index switch
        {
            0 => Boxed.Box(arg0),
            1 => Boxed.Box(arg1),
            2 => Boxed.Box(arg2),
            3 => Boxed.Box(arg3),
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index)),
        };

        public override IArgumentCollection SetValue(int index, object? value)
        {
            switch (index)
            {
                case 0:
                    OnBeforeMutateArg(0);
                    arg0 = value is T1 t0 ? t0 : value is null && default(T1) is null ? default! : ValidateAndConvert<T1>(Method.Metadata.Parameters[0], Method.Metadata.ParameterElementTypes[0], value);
                    return this;
                case 1:
                    OnBeforeMutateArg(1);
                    arg1 = value is T2 t1 ? t1 : value is null && default(T2) is null ? default! : ValidateAndConvert<T2>(Method.Metadata.Parameters[1], Method.Metadata.ParameterElementTypes[1], value);
                    return this;
                case 2:
                    OnBeforeMutateArg(2);
                    arg2 = value is T3 t2 ? t2 : value is null && default(T3) is null ? default! : ValidateAndConvert<T3>(Method.Metadata.Parameters[2], Method.Metadata.ParameterElementTypes[2], value);
                    return this;
                case 3:
                    OnBeforeMutateArg(3);
                    arg3 = value is T4 t3 ? t3 : value is null && default(T4) is null ? default! : ValidateAndConvert<T4>(Method.Metadata.Parameters[3], Method.Metadata.ParameterElementTypes[3], value);
                    return this;
                default:
                    throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
            }
        }

        protected override Argument CreateArgument(int index) => index switch
        {
            0 => new Argument<T1>(Method.Metadata.Parameters[0], arg0, trusted: true),
            1 => new Argument<T2>(Method.Metadata.Parameters[1], arg1, trusted: true),
            2 => new Argument<T3>(Method.Metadata.Parameters[2], arg2, trusted: true),
            _ => new Argument<T4>(Method.Metadata.Parameters[3], arg3, trusted: true),
        };
    }

    sealed class StuntVoidInvocationWithArgs : StuntVoidInvocation
    {
        readonly IArgumentCollection arguments;

        public StuntVoidInvocationWithArgs(object target, StuntMethod method, IArgumentCollection arguments)
            : base(target, method, (byte)(method.InitialFlags | FlagHasArgsObject))
            => this.arguments = arguments;

        public StuntVoidInvocationWithArgs(StuntInvocationBase source, IArgumentCollection arguments)
            : base(source)
            => this.arguments = arguments;

        public override IArgumentCollection Arguments => arguments;

        public override int Count => arguments.Count;

        internal override ArgumentCollection SnapshotArguments()
            => arguments is ArgumentCollection ac ? ac.Clone() : new ArgumentCollection(arguments.ToArray());

        public override object? GetValue(int index) => arguments.GetValue(index);

        public override IArgumentCollection SetValue(int index, object? value) => arguments.SetValue(index, value);

        protected override Argument CreateArgument(int index) => arguments[index];
    }

    #endregion

    #region Returning Invocations

    class StuntInvocation<TResult> : StuntInvocationBase
    {
        internal TResult? result;

        protected StuntInvocation()
        {
        }

        [MethodImpl(HotPath.InlineOpt)]
        public StuntInvocation(object target, StuntMethod method)
            : base(target, method, 0)
        {
        }

        [MethodImpl(HotPath.InlineOpt)]
        protected StuntInvocation(object target, StuntMethod method, byte initialFlags)
            : base(target, method, initialFlags)
        {
        }

        protected StuntInvocation(StuntInvocationBase source)
            : base(source)
        {
        }

        public override int Count => 0;

        public override object? ReturnValue
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => Boxed.Box(result);
        }

        internal override ArgumentCollection SnapshotArguments() => ArgumentCollection.Empty;

        internal override StuntInvocationBase CloneWithArguments(IArgumentCollection arguments)
            => new StuntInvocationWithArgs<TResult>(this, arguments);

        [MethodImpl(HotPath.InlineOpt)]
        internal IMethodReturn CreateTypedValueReturn(TResult? value)
        {
            if ((flags & (FlagReturnClaimed | FlagHasOutputs)) == 0)
            {
                flags |= FlagReturnClaimed;
                result = value;
                return this;
            }

            return CreateTypedValueReturnSlow(value);
        }

        IMethodReturn CreateTypedValueReturnSlow(TResult? value)
            => (flags & FlagHasOutputs) == 0
                ? new TypedMethodReturn<TResult>(this, value)
                : new MethodReturn(this, Boxed.Box(value), Arguments);

        public override IMethodReturn CreateValueReturn(object? returnValue, IArgumentCollection arguments)
        {
            if (arguments is null)
                throw new ArgumentNullException(nameof(arguments), ThisAssembly.Strings.NullArgumentCollection);

            if ((flags & (FlagReturnClaimed | FlagHasOutputs)) == 0)
            {
                var expected = Method.Metadata.Parameters.Count;
                if (ReferenceEquals(arguments, Arguments) || arguments.Count == expected)
                {
                    if (returnValue is TResult typed)
                    {
                        flags |= FlagReturnClaimed;
                        result = typed;
                        return this;
                    }

                    if (returnValue is null && default(TResult) is null)
                    {
                        flags |= FlagReturnClaimed;
                        result = default;
                        return this;
                    }
                }
            }

            return new MethodReturn(this, returnValue, arguments);
        }

        public override object? GetValue(int index)
            => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

        public override IArgumentCollection SetValue(int index, object? value)
            => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

        protected override Argument CreateArgument(int index)
            => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
    }

    sealed class StuntInvocation<TResult, T1> : StuntInvocation<TResult>
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal T1 arg0;

        StuntInvocation() => arg0 = default!;

        static ArgSlotLayout ComputeLayout()
        {
            var s = new StuntInvocation<TResult, T1>();
            return new ArgSlotLayout(typeof(T1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T1, byte>(ref s.arg0)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public StuntInvocation(object target, StuntMethod method, T1 arg0, byte initialFlags = 0)
            : base(target, method, initialFlags)
        {
            this.arg0 = arg0;
            if (method.ArgLayout == null)
                InitLayout(method);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InitLayout(StuntMethod method) => method.ArgLayout = SharedLayout;

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override IArgumentCollection Arguments
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => this;
        }

        public override int Count => 1;

        internal override ArgumentCollection SnapshotArguments()
            => ArgumentCollection.CreateTrusted(Method.Metadata.Parameters, arg0);

        public override object? GetValue(int index)
            => index == 0 ? Boxed.Box(arg0) : throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

        public override IArgumentCollection SetValue(int index, object? value)
        {
            if (index != 0)
                throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

            OnBeforeMutateArg(0);
            if (value is T1 typed)
                arg0 = typed;
            else if (value is null && default(T1) is null)
                arg0 = default!;
            else
                arg0 = ValidateAndConvert<T1>(Method.Metadata.Parameters[0], Method.Metadata.ParameterElementTypes[0], value);

            return this;
        }

        protected override Argument CreateArgument(int index)
            => new Argument<T1>(Method.Metadata.Parameters[0], arg0, trusted: true);
    }

    sealed class StuntInvocation<TResult, T1, T2> : StuntInvocation<TResult>
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal T1 arg0;
        internal T2 arg1;

        StuntInvocation() => (arg0, arg1) = (default!, default!);

        static ArgSlotLayout ComputeLayout()
        {
            var s = new StuntInvocation<TResult, T1, T2>();
            return new ArgSlotLayout(
                typeof(T1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T1, byte>(ref s.arg0)),
                typeof(T2), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T2, byte>(ref s.arg1)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public StuntInvocation(object target, StuntMethod method, T1 arg0, T2 arg1, byte initialFlags = 0)
            : base(target, method, initialFlags)
        {
            this.arg0 = arg0;
            this.arg1 = arg1;
            if (method.ArgLayout == null)
                InitLayout(method);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InitLayout(StuntMethod method) => method.ArgLayout = SharedLayout;

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override IArgumentCollection Arguments
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => this;
        }

        public override int Count => 2;

        internal override ArgumentCollection SnapshotArguments()
            => ArgumentCollection.CreateTrusted(Method.Metadata.Parameters, arg0, arg1);

        public override object? GetValue(int index) => index switch
        {
            0 => Boxed.Box(arg0),
            1 => Boxed.Box(arg1),
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index)),
        };

        public override IArgumentCollection SetValue(int index, object? value)
        {
            switch (index)
            {
                case 0:
                    OnBeforeMutateArg(0);
                    arg0 = value is T1 t0 ? t0 : value is null && default(T1) is null ? default! : ValidateAndConvert<T1>(Method.Metadata.Parameters[0], Method.Metadata.ParameterElementTypes[0], value);
                    return this;
                case 1:
                    OnBeforeMutateArg(1);
                    arg1 = value is T2 t1 ? t1 : value is null && default(T2) is null ? default! : ValidateAndConvert<T2>(Method.Metadata.Parameters[1], Method.Metadata.ParameterElementTypes[1], value);
                    return this;
                default:
                    throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
            }
        }

        protected override Argument CreateArgument(int index) => index switch
        {
            0 => new Argument<T1>(Method.Metadata.Parameters[0], arg0, trusted: true),
            _ => new Argument<T2>(Method.Metadata.Parameters[1], arg1, trusted: true),
        };
    }

    sealed class StuntInvocation<TResult, T1, T2, T3> : StuntInvocation<TResult>
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal T1 arg0;
        internal T2 arg1;
        internal T3 arg2;

        StuntInvocation() => (arg0, arg1, arg2) = (default!, default!, default!);

        static ArgSlotLayout ComputeLayout()
        {
            var s = new StuntInvocation<TResult, T1, T2, T3>();
            return new ArgSlotLayout(
                typeof(T1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T1, byte>(ref s.arg0)),
                typeof(T2), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T2, byte>(ref s.arg1)),
                typeof(T3), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T3, byte>(ref s.arg2)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public StuntInvocation(object target, StuntMethod method, T1 arg0, T2 arg1, T3 arg2, byte initialFlags = 0)
            : base(target, method, initialFlags)
        {
            this.arg0 = arg0;
            this.arg1 = arg1;
            this.arg2 = arg2;
            if (method.ArgLayout == null)
                InitLayout(method);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InitLayout(StuntMethod method) => method.ArgLayout = SharedLayout;

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override IArgumentCollection Arguments
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => this;
        }

        public override int Count => 3;

        internal override ArgumentCollection SnapshotArguments()
            => ArgumentCollection.CreateTrusted(Method.Metadata.Parameters, arg0, arg1, arg2);

        public override object? GetValue(int index) => index switch
        {
            0 => Boxed.Box(arg0),
            1 => Boxed.Box(arg1),
            2 => Boxed.Box(arg2),
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index)),
        };

        public override IArgumentCollection SetValue(int index, object? value)
        {
            switch (index)
            {
                case 0:
                    OnBeforeMutateArg(0);
                    arg0 = value is T1 t0 ? t0 : value is null && default(T1) is null ? default! : ValidateAndConvert<T1>(Method.Metadata.Parameters[0], Method.Metadata.ParameterElementTypes[0], value);
                    return this;
                case 1:
                    OnBeforeMutateArg(1);
                    arg1 = value is T2 t1 ? t1 : value is null && default(T2) is null ? default! : ValidateAndConvert<T2>(Method.Metadata.Parameters[1], Method.Metadata.ParameterElementTypes[1], value);
                    return this;
                case 2:
                    OnBeforeMutateArg(2);
                    arg2 = value is T3 t2 ? t2 : value is null && default(T3) is null ? default! : ValidateAndConvert<T3>(Method.Metadata.Parameters[2], Method.Metadata.ParameterElementTypes[2], value);
                    return this;
                default:
                    throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
            }
        }

        protected override Argument CreateArgument(int index) => index switch
        {
            0 => new Argument<T1>(Method.Metadata.Parameters[0], arg0, trusted: true),
            1 => new Argument<T2>(Method.Metadata.Parameters[1], arg1, trusted: true),
            _ => new Argument<T3>(Method.Metadata.Parameters[2], arg2, trusted: true),
        };
    }

    sealed class StuntInvocation<TResult, T1, T2, T3, T4> : StuntInvocation<TResult>
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal T1 arg0;
        internal T2 arg1;
        internal T3 arg2;
        internal T4 arg3;

        StuntInvocation() => (arg0, arg1, arg2, arg3) = (default!, default!, default!, default!);

        static ArgSlotLayout ComputeLayout()
        {
            var s = new StuntInvocation<TResult, T1, T2, T3, T4>();
            return new ArgSlotLayout(
                typeof(T1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T1, byte>(ref s.arg0)),
                typeof(T2), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T2, byte>(ref s.arg1)),
                typeof(T3), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T3, byte>(ref s.arg2)),
                typeof(T4), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<T4, byte>(ref s.arg3)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public StuntInvocation(object target, StuntMethod method, T1 arg0, T2 arg1, T3 arg2, T4 arg3, byte initialFlags = 0)
            : base(target, method, initialFlags)
        {
            this.arg0 = arg0;
            this.arg1 = arg1;
            this.arg2 = arg2;
            this.arg3 = arg3;
            if (method.ArgLayout == null)
                InitLayout(method);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static void InitLayout(StuntMethod method) => method.ArgLayout = SharedLayout;

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override IArgumentCollection Arguments
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => this;
        }

        public override int Count => 4;

        internal override ArgumentCollection SnapshotArguments()
            => ArgumentCollection.CreateTrusted(Method.Metadata.Parameters, arg0, arg1, arg2, arg3);

        public override object? GetValue(int index) => index switch
        {
            0 => Boxed.Box(arg0),
            1 => Boxed.Box(arg1),
            2 => Boxed.Box(arg2),
            3 => Boxed.Box(arg3),
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index)),
        };

        public override IArgumentCollection SetValue(int index, object? value)
        {
            switch (index)
            {
                case 0:
                    OnBeforeMutateArg(0);
                    arg0 = value is T1 t0 ? t0 : value is null && default(T1) is null ? default! : ValidateAndConvert<T1>(Method.Metadata.Parameters[0], Method.Metadata.ParameterElementTypes[0], value);
                    return this;
                case 1:
                    OnBeforeMutateArg(1);
                    arg1 = value is T2 t1 ? t1 : value is null && default(T2) is null ? default! : ValidateAndConvert<T2>(Method.Metadata.Parameters[1], Method.Metadata.ParameterElementTypes[1], value);
                    return this;
                case 2:
                    OnBeforeMutateArg(2);
                    arg2 = value is T3 t2 ? t2 : value is null && default(T3) is null ? default! : ValidateAndConvert<T3>(Method.Metadata.Parameters[2], Method.Metadata.ParameterElementTypes[2], value);
                    return this;
                case 3:
                    OnBeforeMutateArg(3);
                    arg3 = value is T4 t3 ? t3 : value is null && default(T4) is null ? default! : ValidateAndConvert<T4>(Method.Metadata.Parameters[3], Method.Metadata.ParameterElementTypes[3], value);
                    return this;
                default:
                    throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
            }
        }

        protected override Argument CreateArgument(int index) => index switch
        {
            0 => new Argument<T1>(Method.Metadata.Parameters[0], arg0, trusted: true),
            1 => new Argument<T2>(Method.Metadata.Parameters[1], arg1, trusted: true),
            2 => new Argument<T3>(Method.Metadata.Parameters[2], arg2, trusted: true),
            _ => new Argument<T4>(Method.Metadata.Parameters[3], arg3, trusted: true),
        };
    }

    sealed class StuntInvocationWithArgs<TResult> : StuntInvocation<TResult>
    {
        readonly IArgumentCollection arguments;

        public StuntInvocationWithArgs(object target, StuntMethod method, IArgumentCollection arguments)
            : base(target, method, (byte)(method.InitialFlags | FlagHasArgsObject))
            => this.arguments = arguments;

        public StuntInvocationWithArgs(StuntInvocationBase source, IArgumentCollection arguments)
            : base(source)
            => this.arguments = arguments;

        public override IArgumentCollection Arguments => arguments;

        public override int Count => arguments.Count;

        internal override ArgumentCollection SnapshotArguments()
            => arguments is ArgumentCollection ac ? ac.Clone() : new ArgumentCollection(arguments.ToArray());

        public override object? GetValue(int index) => arguments.GetValue(index);

        public override IArgumentCollection SetValue(int index, object? value) => arguments.SetValue(index, value);

        protected override Argument CreateArgument(int index) => arguments[index];
    }

    #endregion

    #region Compact Method Returns

    abstract class TypedMethodReturnBase(IMethodInvocation invocation) : CompactReturn
    {
        internal readonly IMethodInvocation Invocation = invocation;

        public override IDictionary<string, object> Context => Invocation.Context;

        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        public override string ToString()
        {
            var text = Invocation.ToString() ?? string.Empty;
            if (Invocation.MethodBase is MethodInfo r && r.ReturnType != typeof(void))
            {
                var value = ReturnValue;
                text += " => " + (value == null ? "null" :
                    r.ReturnType == typeof(string) ? $"\"{value}\"" :
                    r.ReturnType == typeof(bool) ? value.ToString()?.ToLowerInvariant() :
                    value);
            }
            return text;
        }
    }

    sealed class TypedMethodReturn<TResult>(IMethodInvocation invocation, TResult? value) : TypedMethodReturnBase(invocation)
    {
        internal readonly TResult? Value = value;

        public override object? ReturnValue => Boxed.Box(Value);
    }

    sealed class ReplacedMethodReturn : CompactReturn
    {
        readonly IMethodReturn inner;
        internal readonly object? Value;

        [MethodImpl(HotPath.InlineOpt)]
        public ReplacedMethodReturn(IMethodReturn inner, object? returnValue)
        {
            this.inner = inner;
            Value = returnValue;
        }

        public override IArgumentCollection Outputs => inner.Outputs;

        public override object? ReturnValue
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => Value;
        }

        public override IDictionary<string, object> Context => inner.Context;

        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        public override string ToString() => inner.ToString() ?? string.Empty;
    }

    abstract class TypedOutputsReturnBase<TResult> : CompactArguments
    {
        internal readonly TResult? Value;

        protected TypedOutputsReturnBase()
            : base(null!)
            => Value = default;

        [MethodImpl(HotPath.InlineOpt)]
        protected TypedOutputsReturnBase(IMethodInvocation invocation, TResult? value)
            : base(invocation)
            => Value = value;

        internal IMethodInvocation Invocation => (IMethodInvocation)primary;

        public override IArgumentCollection Outputs
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => this;
        }

        public override object? ReturnValue
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => Boxed.Box(Value);
        }

        public override IDictionary<string, object> Context => Invocation.Context;

        protected MethodMetadata Metadata
            => Invocation is StuntInvocationBase fast ? fast.Metadata
             : Invocation is MethodInvocation mi ? mi.Metadata
             : MethodMetadata.Get(Invocation.MethodBase);

        public override bool Contains(string name) => IndexOf(name) >= 0;

        public override Argument this[int index]
            => (uint)index < (uint)Count
                ? CreateArgument(index)
                : throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

        public override Argument this[string name]
        {
            get
            {
                var index = IndexOf(name);
                if (index < 0)
                    throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
                return CreateArgument(index);
            }
        }

        public override object? GetValue(string name)
        {
            var index = IndexOf(name);
            if (index < 0)
                throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
            return GetValue(index);
        }

        public override IArgumentCollection SetValue(string name, object? value)
        {
            var index = IndexOf(name);
            if (index < 0)
                throw new KeyNotFoundException(ThisAssembly.Strings.ArgumentNotFound(name));
            return SetValue(index, value);
        }

        public override int IndexOf(string? name)
        {
            if (name == null)
                return -1;

            var parameters = Metadata.OutputParameters;
            var count = parameters.Count;
            for (var i = 0; i < count; i++)
            {
                if (string.Equals(parameters[i].Name, name, StringComparison.Ordinal))
                    return i;
            }

            return -1;
        }

        protected abstract Argument CreateArgument(int index);

        public override IEnumerator<Argument> GetEnumerator()
        {
            var count = Count;
            for (var i = 0; i < count; i++)
                yield return CreateArgument(i);
        }

        public override bool Equals(object? obj)
            => obj is IArgumentCollection other && this.SequenceEqual(other);

        public override int GetHashCode()
        {
            var hash = new HashCode();
            var count = Count;
            for (var i = 0; i < count; i++)
                hash.Add(CreateArgument(i));
            return hash.ToHashCode();
        }

        protected static T ValidateOutput<T>(ParameterInfo parameter, Type elementType, object? value)
        {
            value = ValueConversion.Validate(value, parameter.Name ?? string.Empty, elementType);
            if (value == null)
                return default!;
            if (value is T typed)
                return typed;
            if (elementType.IsAssignableFrom(value.GetType()))
                return (T)value;
            throw new ArgumentException(ThisAssembly.Strings.ValueNotCompatible(
                parameter.Name, value.GetType().GetDisplayName(), elementType.GetDisplayName()));
        }

        [ExcludeFromCodeCoverage]
        [DebuggerNonUserCode]
        public override string ToString()
        {
            var text = Invocation.ToString() ?? string.Empty;
            if (Invocation.MethodBase is MethodInfo r && r.ReturnType != typeof(void))
            {
                var value = ReturnValue;
                text += " => " + (value == null ? "null" :
                    r.ReturnType == typeof(string) ? $"\"{value}\"" :
                    r.ReturnType == typeof(bool) ? value.ToString()?.ToLowerInvariant() :
                    value);
            }
            return text;
        }
    }

    sealed class TypedOutputsReturn<TResult, TOut0> : TypedOutputsReturnBase<TResult>
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal TOut0 out0;

        TypedOutputsReturn() => out0 = default!;

        static ArgSlotLayout ComputeLayout()
        {
            var s = new TypedOutputsReturn<TResult, TOut0>();
            return new ArgSlotLayout(typeof(TOut0), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<TOut0, byte>(ref s.out0)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public TypedOutputsReturn(IMethodInvocation invocation, TResult? value, TOut0 out0)
            : base(invocation, value)
            => this.out0 = out0;

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override int Count => 1;

        public override object? GetValue(int index)
            => index == 0 ? Boxed.Box(out0) : throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));

        public override IArgumentCollection SetValue(int index, object? value)
        {
            if (index != 0)
                throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
            var meta = Metadata;
            out0 = value is TOut0 t0 ? t0 : value is null && default(TOut0) is null ? default! : ValidateOutput<TOut0>(meta.OutputParameters[0], meta.OutputElementTypes[0], value);
            return this;
        }

        protected override Argument CreateArgument(int index)
            => new Argument<TOut0>(Metadata.OutputParameters[0], out0, trusted: true);
    }

    sealed class TypedOutputsReturn<TResult, TOut0, TOut1> : TypedOutputsReturnBase<TResult>
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal TOut0 out0;
        internal TOut1 out1;

        TypedOutputsReturn() => (out0, out1) = (default!, default!);

        static ArgSlotLayout ComputeLayout()
        {
            var s = new TypedOutputsReturn<TResult, TOut0, TOut1>();
            return new ArgSlotLayout(
                typeof(TOut0), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<TOut0, byte>(ref s.out0)),
                typeof(TOut1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<TOut1, byte>(ref s.out1)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public TypedOutputsReturn(IMethodInvocation invocation, TResult? value, TOut0 out0, TOut1 out1)
            : base(invocation, value)
        {
            this.out0 = out0;
            this.out1 = out1;
        }

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override int Count => 2;

        public override object? GetValue(int index) => index switch
        {
            0 => Boxed.Box(out0),
            1 => Boxed.Box(out1),
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index)),
        };

        public override IArgumentCollection SetValue(int index, object? value)
        {
            var meta = Metadata;
            switch (index)
            {
                case 0:
                    out0 = value is TOut0 t0 ? t0 : value is null && default(TOut0) is null ? default! : ValidateOutput<TOut0>(meta.OutputParameters[0], meta.OutputElementTypes[0], value);
                    return this;
                case 1:
                    out1 = value is TOut1 t1 ? t1 : value is null && default(TOut1) is null ? default! : ValidateOutput<TOut1>(meta.OutputParameters[1], meta.OutputElementTypes[1], value);
                    return this;
                default:
                    throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
            }
        }

        protected override Argument CreateArgument(int index) => index switch
        {
            0 => new Argument<TOut0>(Metadata.OutputParameters[0], out0, trusted: true),
            _ => new Argument<TOut1>(Metadata.OutputParameters[1], out1, trusted: true),
        };
    }

    sealed class TypedOutputsReturn<TResult, TOut0, TOut1, TOut2> : TypedOutputsReturnBase<TResult>
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal TOut0 out0;
        internal TOut1 out1;
        internal TOut2 out2;

        TypedOutputsReturn() => (out0, out1, out2) = (default!, default!, default!);

        static ArgSlotLayout ComputeLayout()
        {
            var s = new TypedOutputsReturn<TResult, TOut0, TOut1, TOut2>();
            return new ArgSlotLayout(
                typeof(TOut0), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<TOut0, byte>(ref s.out0)),
                typeof(TOut1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<TOut1, byte>(ref s.out1)),
                typeof(TOut2), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<TOut2, byte>(ref s.out2)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public TypedOutputsReturn(IMethodInvocation invocation, TResult? value, TOut0 out0, TOut1 out1, TOut2 out2)
            : base(invocation, value)
        {
            this.out0 = out0;
            this.out1 = out1;
            this.out2 = out2;
        }

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override int Count => 3;

        public override object? GetValue(int index) => index switch
        {
            0 => Boxed.Box(out0),
            1 => Boxed.Box(out1),
            2 => Boxed.Box(out2),
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index)),
        };

        public override IArgumentCollection SetValue(int index, object? value)
        {
            var meta = Metadata;
            switch (index)
            {
                case 0:
                    out0 = value is TOut0 t0 ? t0 : value is null && default(TOut0) is null ? default! : ValidateOutput<TOut0>(meta.OutputParameters[0], meta.OutputElementTypes[0], value);
                    return this;
                case 1:
                    out1 = value is TOut1 t1 ? t1 : value is null && default(TOut1) is null ? default! : ValidateOutput<TOut1>(meta.OutputParameters[1], meta.OutputElementTypes[1], value);
                    return this;
                case 2:
                    out2 = value is TOut2 t2 ? t2 : value is null && default(TOut2) is null ? default! : ValidateOutput<TOut2>(meta.OutputParameters[2], meta.OutputElementTypes[2], value);
                    return this;
                default:
                    throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
            }
        }

        protected override Argument CreateArgument(int index) => index switch
        {
            0 => new Argument<TOut0>(Metadata.OutputParameters[0], out0, trusted: true),
            1 => new Argument<TOut1>(Metadata.OutputParameters[1], out1, trusted: true),
            _ => new Argument<TOut2>(Metadata.OutputParameters[2], out2, trusted: true),
        };
    }

    sealed class TypedOutputsReturn<TResult, TOut0, TOut1, TOut2, TOut3> : TypedOutputsReturnBase<TResult>
    {
        static readonly ArgSlotLayout SharedLayout = ComputeLayout();

        internal TOut0 out0;
        internal TOut1 out1;
        internal TOut2 out2;
        internal TOut3 out3;

        TypedOutputsReturn() => (out0, out1, out2, out3) = (default!, default!, default!, default!);

        static ArgSlotLayout ComputeLayout()
        {
            var s = new TypedOutputsReturn<TResult, TOut0, TOut1, TOut2, TOut3>();
            return new ArgSlotLayout(
                typeof(TOut0), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<TOut0, byte>(ref s.out0)),
                typeof(TOut1), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<TOut1, byte>(ref s.out1)),
                typeof(TOut2), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<TOut2, byte>(ref s.out2)),
                typeof(TOut3), Unsafe.ByteOffset(ref Unsafe.As<object, byte>(ref s.primary), ref Unsafe.As<TOut3, byte>(ref s.out3)));
        }

        [MethodImpl(HotPath.InlineOpt)]
        public TypedOutputsReturn(IMethodInvocation invocation, TResult? value, TOut0 out0, TOut1 out1, TOut2 out2, TOut3 out3)
            : base(invocation, value)
        {
            this.out0 = out0;
            this.out1 = out1;
            this.out2 = out2;
            this.out3 = out3;
        }

        internal override ArgSlotLayout Layout
        {
            [MethodImpl(HotPath.InlineOpt)]
            get => SharedLayout;
        }

        public override int Count => 4;

        public override object? GetValue(int index) => index switch
        {
            0 => Boxed.Box(out0),
            1 => Boxed.Box(out1),
            2 => Boxed.Box(out2),
            3 => Boxed.Box(out3),
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index)),
        };

        public override IArgumentCollection SetValue(int index, object? value)
        {
            var meta = Metadata;
            switch (index)
            {
                case 0:
                    out0 = value is TOut0 t0 ? t0 : value is null && default(TOut0) is null ? default! : ValidateOutput<TOut0>(meta.OutputParameters[0], meta.OutputElementTypes[0], value);
                    return this;
                case 1:
                    out1 = value is TOut1 t1 ? t1 : value is null && default(TOut1) is null ? default! : ValidateOutput<TOut1>(meta.OutputParameters[1], meta.OutputElementTypes[1], value);
                    return this;
                case 2:
                    out2 = value is TOut2 t2 ? t2 : value is null && default(TOut2) is null ? default! : ValidateOutput<TOut2>(meta.OutputParameters[2], meta.OutputElementTypes[2], value);
                    return this;
                case 3:
                    out3 = value is TOut3 t3 ? t3 : value is null && default(TOut3) is null ? default! : ValidateOutput<TOut3>(meta.OutputParameters[3], meta.OutputElementTypes[3], value);
                    return this;
                default:
                    throw new ArgumentOutOfRangeException(nameof(index), index, ThisAssembly.Strings.ArgumentIndexNotFound(index));
            }
        }

        protected override Argument CreateArgument(int index) => index switch
        {
            0 => new Argument<TOut0>(Metadata.OutputParameters[0], out0, trusted: true),
            1 => new Argument<TOut1>(Metadata.OutputParameters[1], out1, trusted: true),
            2 => new Argument<TOut2>(Metadata.OutputParameters[2], out2, trusted: true),
            _ => new Argument<TOut3>(Metadata.OutputParameters[3], out3, trusted: true),
        };
    }

    #endregion
}
