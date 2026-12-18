using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Stunts
{
    /// <summary>
    /// Cached reflection metadata for a <see cref="MethodBase"/> to avoid repeated
    /// <see cref="MethodBase.GetParameters"/> allocations on the invocation hot path.
    /// </summary>
    sealed class MethodMetadata
    {
        static readonly ConditionalWeakTable<MethodBase, MethodMetadata> cache = new();

        MethodMetadata(MethodBase method)
        {
            ContractType = method switch
            {
                ConstructorInfo => null,
                MethodInfo { IsGenericMethod: true, IsGenericMethodDefinition: false } closed =>
                    Get(closed.GetGenericMethodDefinition()).ContractType,
                _ => method.DeclaringType,
            };

            var parameters = method.GetParameters();
            Parameters = new ParameterList(parameters);

            var outputCount = 0;
            var hasOut = false;
            for (var i = 0; i < parameters.Length; i++)
            {
                var p = parameters[i];
                if (p.IsOut)
                    hasOut = true;
                if (p.ParameterType.IsByRef && (!p.IsIn || p.IsOut))
                    outputCount++;
            }

            HasOut = hasOut;
            if (outputCount == 0)
            {
                OutputIndices = Array.Empty<int>();
            }
            else
            {
                var outputs = new int[outputCount];
                var slot = 0;
                for (var i = 0; i < parameters.Length; i++)
                {
                    var p = parameters[i];
                    if (p.ParameterType.IsByRef && (!p.IsIn || p.IsOut))
                        outputs[slot++] = i;
                }
                OutputIndices = outputs;
            }
        }

        public Type? ContractType { get; set; }

        public ParameterList Parameters { get; }

        public bool HasOut { get; }

        public int[] OutputIndices { get; }

        public static MethodMetadata Get(MethodBase method)
            => cache.GetValue(method, static m => new MethodMetadata(m));
    }

    // Array.AsReadOnly exposes its backing array via ICollection.SyncRoot on some runtimes.
    // Take ownership of a fresh array and expose only read operations.
    sealed class ParameterList(ParameterInfo[] items) : IReadOnlyList<ParameterInfo>
    {
        public int Count => items.Length;
        public ParameterInfo this[int index] => items[index];
        public IEnumerator<ParameterInfo> GetEnumerator() => ((IEnumerable<ParameterInfo>)items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
