using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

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
            DeferBlocker = GetDeferBlocker(method, parameters);
            CancellationTokenIndex = GetCancellationTokenIndex(parameters);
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

        public static MethodMetadata Get(MethodBase method)
            => cache.GetValue(method, static m => new MethodMetadata(m));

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
