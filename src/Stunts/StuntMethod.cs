using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Stunts
{
    /// <summary>
    /// Forwards an intercepted invocation to another target instance by slot index.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public delegate IMethodReturn StuntForwardHandler(int slot, object target, IMethodInvocation invocation);

    /// <summary>
    /// Cached metadata and forwarding descriptor for a generated stunt member.
    /// </summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public sealed class StuntMethod
    {
        const byte FlagHasOutputs = 1 << 1;

        readonly StuntForwardHandler? forward;
        readonly InvokeHandler? implementation;
        readonly int slot;

        internal StuntMethod(MethodBase method, MethodMetadata metadata, InvokeHandler implementation, bool hasImplementation)
        {
            Method = method;
            Metadata = metadata;
            this.implementation = implementation;
            HasImplementation = hasImplementation;
            InitialFlags = metadata.OutputIndices.Length > 0 ? FlagHasOutputs : (byte)0;
            DirectTargetFast = !metadata.SkipTargetBehavior && metadata.DisposeKind == MethodMetadata.DisposeNone;
            AsyncAdapter = metadata.AwaitableType is { } awaitable ? AsyncRegistry.TryGet(awaitable) : null;
        }

        internal StuntMethod(MethodBase method, MethodMetadata metadata, StuntForwardHandler forward, int slot, bool hasImplementation = false)
        {
            Method = method;
            Metadata = metadata;
            this.forward = forward;
            this.slot = slot;
            HasImplementation = hasImplementation;
            InitialFlags = metadata.OutputIndices.Length > 0 ? FlagHasOutputs : (byte)0;
            DirectTargetFast = !metadata.SkipTargetBehavior && metadata.DisposeKind == MethodMetadata.DisposeNone;
            AsyncAdapter = metadata.AwaitableType is { } awaitable ? AsyncRegistry.TryGet(awaitable) : null;
        }

        internal MethodBase Method { get; }

        internal MethodMetadata Metadata { get; }

        internal bool HasImplementation { get; }

        internal byte InitialFlags { get; }

        internal bool DirectTargetFast { get; }

        internal ArgSlotLayout? ArgLayout;

        internal AsyncRegistry.Adapter? AsyncAdapter;

        [MethodImpl(HotPath.InlineOpt)]
        internal IMethodReturn Invoke(object target, IMethodInvocation invocation)
            => forward != null
                ? forward(slot, target, invocation)
                : implementation!(target, invocation);

        /// <summary>
        /// Resolves and caches <see cref="StuntMethod"/> descriptors for uniquely named
        /// methods of <paramref name="stuntType"/> declared by <paramref name="contractType"/>.
        /// </summary>
        public static StuntMethod[] Create(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type stuntType,
            Type contractType,
            StuntForwardHandler forward,
            params string[] names)
            => Create(stuntType, contractType, forward, hasImplementation: false, names);

        /// <summary>
        /// Resolves and caches <see cref="StuntMethod"/> descriptors for uniquely named
        /// methods of <paramref name="stuntType"/> declared by <paramref name="contractType"/>,
        /// specifying whether the stunt supplies a base implementation for each slot.
        /// </summary>
        public static StuntMethod[] Create(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type stuntType,
            Type contractType,
            StuntForwardHandler forward,
            bool hasImplementation,
            params string[] names)
        {
            if (stuntType == null)
                throw new ArgumentNullException(nameof(stuntType));
            if (contractType == null)
                throw new ArgumentNullException(nameof(contractType));
            if (forward == null)
                throw new ArgumentNullException(nameof(forward));
            if (names == null)
                throw new ArgumentNullException(nameof(names));

            var declared = stuntType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            var lookup = BuildLookup(declared, names.Length);
            var result = new StuntMethod[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                var method = FindMethod(declared, lookup, names[i], stuntType);
                var metadata = MethodMetadata.Get(method);
                metadata.ContractType = contractType;
                result[i] = new StuntMethod(method, metadata, forward, i, hasImplementation);
            }

            return result;
        }

        /// <summary>
        /// Resolves and caches <see cref="StuntMethod"/> descriptors for uniquely named
        /// methods of <paramref name="stuntType"/> across multiple contract interfaces.
        /// </summary>
        public static StuntMethod[] Create(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type stuntType,
            Type[] contractTypes,
            int[] contractIndices,
            StuntForwardHandler forward,
            params string[] names)
            => Create(stuntType, contractTypes, contractIndices, hasImplementations: null, forward, names);

        /// <summary>
        /// Resolves and caches <see cref="StuntMethod"/> descriptors for uniquely named
        /// methods of <paramref name="stuntType"/> across multiple contracts, with per-slot
        /// base-implementation flags.
        /// </summary>
        public static StuntMethod[] Create(
            [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.NonPublicMethods)] Type stuntType,
            Type[] contractTypes,
            int[] contractIndices,
            bool[]? hasImplementations,
            StuntForwardHandler forward,
            params string[] names)
        {
            if (stuntType == null)
                throw new ArgumentNullException(nameof(stuntType));
            if (contractTypes == null)
                throw new ArgumentNullException(nameof(contractTypes));
            if (contractIndices == null)
                throw new ArgumentNullException(nameof(contractIndices));
            if (forward == null)
                throw new ArgumentNullException(nameof(forward));
            if (names == null)
                throw new ArgumentNullException(nameof(names));
            if (contractIndices.Length != names.Length)
                throw new ArgumentException("Contract index count must match method name count.", nameof(contractIndices));
            if (hasImplementations != null && hasImplementations.Length != names.Length)
                throw new ArgumentException("Implementation flag count must match method name count.", nameof(hasImplementations));

            var declared = stuntType.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            var lookup = BuildLookup(declared, names.Length);
            var result = new StuntMethod[names.Length];
            for (var i = 0; i < names.Length; i++)
            {
                var method = FindMethod(declared, lookup, names[i], stuntType);
                var metadata = MethodMetadata.Get(method);
                metadata.ContractType = contractTypes[contractIndices[i]];
                var hasImpl = hasImplementations != null && hasImplementations[i];
                result[i] = new StuntMethod(method, metadata, forward, i, hasImpl);
            }

            return result;
        }

        static Dictionary<string, MethodInfo>? BuildLookup(MethodInfo[] declared, int nameCount)
        {
            if (nameCount < 6 && declared.Length < 12)
                return null;

            var map = new Dictionary<string, MethodInfo>(declared.Length, StringComparer.Ordinal);
            for (var i = 0; i < declared.Length; i++)
            {
                var method = declared[i];
                if (!map.ContainsKey(method.Name))
                    map.Add(method.Name, method);
            }

            return map;
        }

        static MethodInfo FindMethod(MethodInfo[] declared, Dictionary<string, MethodInfo>? lookup, string name, Type stuntType)
        {
            if (lookup != null)
            {
                if (lookup.TryGetValue(name, out var found))
                    return found;
            }
            else
            {
                for (var i = 0; i < declared.Length; i++)
                {
                    if (string.Equals(declared[i].Name, name, StringComparison.Ordinal))
                        return declared[i];
                }
            }

            throw new MissingMethodException(stuntType.FullName, name);
        }
    }
}
