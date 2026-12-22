using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Stunts
{
    /// <summary>
    /// Cached reflection metadata for a <see cref="MethodBase"/> to avoid repeated
    /// <see cref="MethodBase.GetParameters"/> allocations on the invocation hot path.
    /// </summary>
    sealed class MethodMetadata
    {
        public const byte DisposeNone = 0;
        public const byte DisposeSync = 1;
        public const byte DisposeAsync = 2;

        static readonly ConditionalWeakTable<MethodBase, MethodMetadata> cache = new();
        readonly MethodBase method;
        Type? contractType;
        AsyncRegistry.Adapter? asyncAdapter;
        bool associatedResolved;
        MemberInfo? associatedMember;

        MethodMetadata(MethodBase method)
        {
            this.method = method;
            IsConstructor = method.IsConstructor;
            IsObjectIdentityMethod = method is MethodInfo info
                && !info.IsGenericMethod
                && info.Name is nameof(Equals) or nameof(GetHashCode) or nameof(ToString)
                && info.GetBaseDefinition().DeclaringType == typeof(object);
            SkipTargetBehavior = IsConstructor || IsObjectIdentityMethod;
            AwaitableType = ComputeAwaitableType(method);

            contractType = method switch
            {
                ConstructorInfo => null,
                MethodInfo { IsGenericMethod: true, IsGenericMethodDefinition: false } closed =>
                    Get(closed.GetGenericMethodDefinition()).ContractType,
                _ => method.DeclaringType,
            };

            var parameters = method.GetParameters();
            Parameters = parameters.Length == 0 ? ParameterList.Empty : new ParameterList(parameters);

            if (parameters.Length == 0)
            {
                ParameterElementTypes = Type.EmptyTypes;
                OutputIndices = Array.Empty<int>();
                OutputParameters = ParameterList.Empty;
                OutputElementTypes = Type.EmptyTypes;
                HasOut = false;
                CancellationTokenIndex = -1;
            }
            else
            {
                var elementTypes = new Type[parameters.Length];
                var outputCount = 0;
                var hasOut = false;
                for (var i = 0; i < parameters.Length; i++)
                {
                    var p = parameters[i];
                    var pType = p.ParameterType;
                    var isByRef = pType.IsByRef;
                    elementTypes[i] = isByRef && pType.HasElementType ? pType.GetElementType()! : pType;
                    if (p.IsOut)
                        hasOut = true;
                    if (isByRef && (!p.IsIn || p.IsOut))
                        outputCount++;
                }

                ParameterElementTypes = elementTypes;
                HasOut = hasOut;
                CancellationTokenIndex = GetCancellationTokenIndex(parameters);
                if (outputCount == 0)
                {
                    OutputIndices = Array.Empty<int>();
                    OutputParameters = ParameterList.Empty;
                    OutputElementTypes = Type.EmptyTypes;
                }
                else
                {
                    var outputs = new int[outputCount];
                    var outParams = new ParameterInfo[outputCount];
                    var outTypes = new Type[outputCount];
                    var slot = 0;
                    for (var i = 0; i < parameters.Length; i++)
                    {
                        var p = parameters[i];
                        if (p.ParameterType.IsByRef && (!p.IsIn || p.IsOut))
                        {
                            outputs[slot] = i;
                            outParams[slot] = p;
                            outTypes[slot] = elementTypes[i];
                            slot++;
                        }
                    }
                    OutputIndices = outputs;
                    OutputParameters = new ParameterList(outParams);
                    OutputElementTypes = outTypes;
                }
            }

            DeferBlocker = GetDeferBlocker(method, parameters);
            DisposeKind = ComputeDisposeKind(method, parameters.Length, contractType);
        }

        public Type? ContractType
        {
            get => contractType;
            set
            {
                contractType = value;
                DisposeKind = ComputeDisposeKind(method, Parameters.Count, value);
            }
        }

        public ParameterList Parameters { get; }

        public Type[] ParameterElementTypes { get; }

        public bool HasOut { get; }

        public int[] OutputIndices { get; }

        public ParameterList OutputParameters { get; }

        public Type[] OutputElementTypes { get; }

        public bool IsConstructor { get; }

        public bool IsObjectIdentityMethod { get; }

        public bool SkipTargetBehavior { get; }

        public byte DisposeKind { get; private set; }

        public Type? AwaitableType { get; }

        /// <summary>
        /// What makes an attempt unable to run after the member returned to its caller: a writable
        /// <c>ref</c>/<c>out</c> parameter (its write-back happened at the return), a <c>ref struct</c>,
        /// pointer or function pointer parameter (its holder is invalidated at the return), or a
        /// by-reference, pointer or <c>ref struct</c> return. <see langword="null"/> when nothing does.
        /// </summary>
        public string? DeferBlocker { get; }

        /// <summary>
        /// The position of the only by-value <see cref="CancellationToken"/> parameter, -1 when there is
        /// none, and -2 when there are several.
        /// </summary>
        public int CancellationTokenIndex { get; }

        public MemberInfo? AssociatedMember
        {
            get
            {
                if (!Volatile.Read(ref associatedResolved))
                {
                    associatedMember = FindAssociatedMember(method);
                    Volatile.Write(ref associatedResolved, true);
                }
                return associatedMember;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public AsyncRegistry.Adapter? GetAsyncAdapter()
        {
            if (AwaitableType == null)
                return null;

            return asyncAdapter ?? ResolveAsyncAdapter();
        }

        AsyncRegistry.Adapter ResolveAsyncAdapter()
        {
            var resolved = AsyncRegistry.Require(AwaitableType!);
            asyncAdapter = resolved;
            return resolved;
        }

        public static MethodMetadata Get(MethodBase method)
            => cache.GetValue(method, static m => new MethodMetadata(m));

        static Type? ComputeAwaitableType(MethodBase method)
        {
            if (method is not MethodInfo info || info.ReturnType == typeof(void) || info.ReturnType.IsByRef)
                return null;

            var type = info.ReturnType;
            if (type == typeof(Task) || type == typeof(ValueTask))
                return type;
            if (!type.IsGenericType)
                return null;

            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(Task<>) || definition == typeof(ValueTask<>))
                return type;

            return null;
        }

        internal static byte ComputeDisposeKind(MethodBase method, int parameterCount, Type? contractType)
        {
            if (method is not MethodInfo info || info.IsGenericMethod || parameterCount != 0)
                return DisposeNone;

            if (info.ReturnType == typeof(void)
                && HasMemberName(info.Name, nameof(IDisposable.Dispose))
                && contractType != null
                && typeof(IDisposable).IsAssignableFrom(contractType))
                return DisposeSync;

            if (info.ReturnType == typeof(ValueTask)
                && HasMemberName(info.Name, "DisposeAsync")
                && IsAsyncDisposableType(contractType))
                return DisposeAsync;

            return DisposeNone;
        }

        static bool HasMemberName(string methodName, string memberName)
            => methodName == memberName
                || (methodName.Length > memberName.Length
                    && methodName[methodName.Length - memberName.Length - 1] == '.'
                    && methodName.EndsWith(memberName, StringComparison.Ordinal));

        static bool IsAsyncDisposableType(Type? type)
        {
            if (type == null)
                return false;
#if NET8_0_OR_GREATER
            return typeof(IAsyncDisposable).IsAssignableFrom(type);
#else
            if (type.FullName == "System.IAsyncDisposable")
                return true;

            foreach (var iface in type.GetInterfaces())
                if (iface.FullName == "System.IAsyncDisposable")
                    return true;

            return false;
#endif
        }

        static string? GetDeferBlocker(MethodBase method, ParameterInfo[] parameters)
        {
            foreach (var p in parameters)
            {
                var type = p.ParameterType;
                if (type.IsByRef && (!p.IsIn || p.IsOut))
                    return $"{(p.IsOut ? "out" : "ref")} parameter '{p.Name}'";

                if (type.IsByRef && type.HasElementType)
                    type = type.GetElementType()!;

                if (IsStackOnly(type))
                    return $"parameter '{p.Name}'";
            }

            if (method is MethodInfo info && (info.ReturnType.IsByRef || IsStackOnly(info.ReturnType)))
                return "return value";

            return null;
        }

        static bool IsStackOnly(Type type)
            => type.IsPointer || Argument.IsFunctionPointer(type) || Argument.IsByRefLike(type);

        static int GetCancellationTokenIndex(ParameterInfo[] parameters)
        {
            var index = -1;
            for (var i = 0; i < parameters.Length; i++)
            {
                if (parameters[i].ParameterType != typeof(CancellationToken))
                    continue;
                if (index != -1)
                    return -2;
                index = i;
            }

            return index;
        }

        [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "Compiled stunt types are preserved with DynamicallyAccessedMemberTypes.All by CompiledStuntFactory.Register.")]
        static MemberInfo? FindAssociatedMember(MethodBase method)
        {
            if (method is not MethodInfo { IsSpecialName: true } info || info.DeclaringType is not Type declaringType)
                return null;

            var name = info.Name;
            if (AppliesTo.HasAccessorPrefix(name, "get_") || AppliesTo.HasAccessorPrefix(name, "set_"))
            {
                foreach (var property in declaringType.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (Equals(property.GetGetMethod(nonPublic: true), info) || Equals(property.GetSetMethod(nonPublic: true), info))
                        return property;
                }
            }
            else if (AppliesTo.HasAccessorPrefix(name, "add_") || AppliesTo.HasAccessorPrefix(name, "remove_"))
            {
                foreach (var @event in declaringType.GetEvents(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (Equals(@event.GetAddMethod(nonPublic: true), info) || Equals(@event.GetRemoveMethod(nonPublic: true), info))
                        return @event;
                }
            }

            return null;
        }
    }

    // Array.AsReadOnly exposes its backing array via ICollection.SyncRoot on some runtimes.
    // Take ownership of a fresh array and expose only read operations.
    sealed class ParameterList(ParameterInfo[] items) : IReadOnlyList<ParameterInfo>
    {
        public static readonly ParameterList Empty = new(Array.Empty<ParameterInfo>());

        public int Count => items.Length;
        public ParameterInfo this[int index] => items[index];
        public IEnumerator<ParameterInfo> GetEnumerator() => ((IEnumerable<ParameterInfo>)items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
