using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;

namespace Stunts
{
    /// <summary>
    /// Remembers the result of a member for each set of argument values, so later calls with
    /// the same key skip the rest of the pipeline and reuse the remembered value.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Entries are a field of the behavior, so they live and die with the stunt whose pipeline
    /// holds them. The behavior implements <see cref="ICloneable"/>, which <c>StuntBuilder</c>
    /// uses to give every stunt it builds its own entries. There is deliberately no process-wide
    /// store: a shared cache leaks values across unrelated objects.
    /// </para>
    /// <para>
    /// Each key is materialized once. Concurrent callers for the same key wait for a single
    /// execution of the rest of the pipeline and share its result (a stampede lock). Async
    /// members are awaited before the result is remembered; a cache hit returns a completed
    /// awaitable of the same declared kind. A failure is not remembered, so a later call runs
    /// the target again. Members returning <see langword="void"/>, by-reference values or ref
    /// structs, taking ref/out or ref-struct parameters, or written by a property/event accessor,
    /// always reach the target.
    /// </para>
    /// </remarks>
    public sealed class MemoizeBehavior : IStuntBehavior, ICloneable
    {
        readonly ConcurrentDictionary<MethodBase, bool> applies = new();
        readonly ConcurrentDictionary<CallKey, Lazy<IMethodReturn>> entries;
        readonly Func<IMethodInvocation, object?[]> keySelector;

        /// <summary>
        /// Initializes a memoizer that keys entries by the invoked member and its argument values.
        /// </summary>
        public MemoizeBehavior()
            : this(null)
        {
        }

        /// <summary>
        /// Initializes a memoizer with a selector that computes the cache key parts from an
        /// invocation. The member is always part of the key; the returned values identify the
        /// arguments. Pass <see langword="null"/> to use every argument's raw value.
        /// </summary>
        /// <param name="keySelector">Computes the argument key parts for an invocation.</param>
        public MemoizeBehavior(Func<IMethodInvocation, object?[]>? keySelector)
        {
            this.keySelector = keySelector ?? new Func<IMethodInvocation, object?[]>(
                static invocation => invocation.Arguments.Select(x => x.RawValue).ToArray());
            entries = new ConcurrentDictionary<CallKey, Lazy<IMethodReturn>>();
        }

        MemoizeBehavior(Func<IMethodInvocation, object?[]> keySelector, ConcurrentDictionary<CallKey, Lazy<IMethodReturn>> entries)
        {
            this.keySelector = keySelector;
            this.entries = entries;
        }

        /// <summary>
        /// Returns a memoizer with fresh, empty entries. Used by <c>StuntBuilder</c> so each
        /// built stunt gets its own cache while sharing the configured key selector.
        /// </summary>
        public MemoizeBehavior Clone()
            => new(keySelector, new ConcurrentDictionary<CallKey, Lazy<IMethodReturn>>());

        object ICloneable.Clone() => Clone();

        /// <inheritdoc />
        public bool AppliesTo(IMethodInvocation invocation)
            => applies.GetOrAdd(invocation.MethodBase, IsMemoizable);

        /// <inheritdoc />
        public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next)
        {
            var key = new CallKey(invocation.MethodBase, keySelector(invocation));
            // ExecutionAndPublication makes concurrent callers for one key wait for a single
            // execution of the rest of the pipeline and share its result.
            var entry = entries.GetOrAdd(key, _ => new Lazy<IMethodReturn>(
                () => next(invocation, next), LazyThreadSafetyMode.ExecutionAndPublication));

            IMethodReturn result;
            try
            {
                result = entry.Value;
            }
            catch
            {
                // A throwing factory must not poison the cache with a failed entry.
                entries.TryRemove(new KeyValuePair<CallKey, Lazy<IMethodReturn>>(key, entry));
                throw;
            }

            if (result.Exception is { } exception)
            {
                // Failures are not remembered: the next call runs the target again.
                entries.TryRemove(new KeyValuePair<CallKey, Lazy<IMethodReturn>>(key, entry));
                return invocation.CreateExceptionReturn(exception);
            }

            // The stored return belongs to the invocation that ran it, so each caller gets
            // a return of its own carrying the shared (completed) awaitable or value.
            return invocation.CreateValueReturn(result.ReturnValue, invocation.Arguments);
        }

        static bool IsMemoizable(MethodBase method)
        {
            if (method is not MethodInfo info)
                return false;

            // Property and event accessors read or change state: a setter would not
            // invalidate a remembered getter.
            if (info.IsSpecialName)
                return false;

            // A void member has nothing to remember. A by-ref return or ref struct cannot be
            // stored and reused as a single value.
            if (info.ReturnType == typeof(void) || info.ReturnType.IsByRef || info.ReturnType.IsByRefLike)
                return false;

            // Writing back to ref/out (or ref-struct) parameters means the result is not a
            // pure function of the input values, so memoizing it would be wrong.
            if (info.GetParameters().Any(p => p.ParameterType.IsByRef || p.ParameterType.IsByRefLike))
                return false;

            return true;
        }

        sealed class CallKey : IEquatable<CallKey>
        {
            readonly MethodBase method;
            readonly object?[] arguments;
            readonly int hashCode;

            public CallKey(MethodBase method, object?[] arguments)
            {
                this.method = method;
                this.arguments = arguments;

                var hash = new HashCode();
                hash.Add(method);
                foreach (var argument in arguments)
                    hash.Add(argument);

                hashCode = hash.ToHashCode();
            }

            public bool Equals(CallKey? other)
                => other is not null &&
                   method.Equals(other.method) &&
                   arguments.SequenceEqual(other.arguments);

            public override bool Equals(object? obj) => obj is CallKey other && Equals(other);

            public override int GetHashCode() => hashCode;
        }
    }
}
