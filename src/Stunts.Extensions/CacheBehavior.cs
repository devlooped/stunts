using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Caching.Memory;

namespace Stunts
{
    /// <summary>
    /// Caches invocation results in an <see cref="IMemoryCache"/> or memoizes them per stunt instance.
    /// </summary>
    /// <remarks>
    /// The parameterless constructor and the constructor without an <see cref="IMemoryCache"/> memoize
    /// results per stunt instance: entries live on the stunt and are collected when the stunt is dropped.
    /// Passing an <see cref="IMemoryCache"/> stores entries in that cache so callers can share entries
    /// across stunts and configure expiration, eviction, or size limits.
    /// <para>
    /// Constructors, <see langword="void"/> methods, non-generic <see cref="Task"/> and
    /// <see cref="ValueTask"/> methods, property and event accessors, <see langword="ref"/>/<see langword="out"/>
    /// parameters, by-reference returns, and <see langword="ref struct"/> or pointer signatures are skipped.
    /// Async streams and cursors are skipped, including when returned through an awaitable.
    /// Read-only <see langword="in"/> parameters are supported.
    /// </para>
    /// <para>
    /// The default key is the invoked member and its argument values, excluding <see cref="CancellationToken"/>
    /// parameters so per-request tokens do not defeat caching. A custom key selector may return
    /// <see langword="null"/> to skip caching a specific invocation.
    /// </para>
    /// <para>
    /// Concurrent callers for the same key share a single execution of the rest of the pipeline.
    /// For <see cref="Task{TResult}"/> and <see cref="ValueTask{TResult}"/> members, the unwrapped result
    /// is stored, concurrent callers await the in-flight execution without blocking, and cache hits return
    /// a completed awaitable of the declared kind.
    /// </para>
    /// <para>
    /// Failures are not cached unless <c>cacheException</c> returns <see langword="true"/> for the thrown
    /// exception. A canceled call is cached only when the predicate returns <see langword="true"/> for its
    /// <see cref="OperationCanceledException"/>, and replays as canceled. Add this behavior inside retry attempts and right before the target so failed attempts are not
    /// stored and a later retry success is cached.
    /// </para>
    /// <para>
    /// <c>StuntBuilder</c> clones <see cref="ICloneable"/> registrations per stunt. Private memoization
    /// clones into a fresh store; an <see cref="IMemoryCache"/> stays shared.
    /// </para>
    /// </remarks>
    public sealed class CacheBehavior : IStuntBehavior, ICloneable
    {
        static readonly ConditionalWeakTable<IMemoryCache, ConcurrentDictionary<object, InFlight>> sharedInFlight = new();

        readonly IMemoryCache? cache;
        readonly ConcurrentDictionary<object, InFlight>? sharedInFlightMap;
        readonly ConditionalWeakTable<object, MemoStore>? memoStores;
        readonly ConcurrentDictionary<MethodBase, bool> applies = new();
        readonly Func<IMethodInvocation, object?>? keySelector;
        readonly Action<IMethodInvocation, ICacheEntry>? configureEntry;
        readonly Func<Exception, bool>? cacheException;

        /// <summary>
        /// Initializes the behavior to memoize results per stunt instance with the default key selector.
        /// </summary>
        public CacheBehavior()
            : this(null, null)
        {
        }

        /// <summary>
        /// Initializes the behavior to memoize results per stunt instance with a custom key selector.
        /// </summary>
        /// <param name="keySelector">
        /// Selector computing the cache key from the invocation. Returning <see langword="null"/>
        /// skips caching that call.
        /// </param>
        /// <exception cref="ArgumentNullException"><paramref name="keySelector"/> is <see langword="null"/>.</exception>
        public CacheBehavior(Func<IMethodInvocation, object?> keySelector)
            : this(keySelector ?? throw new ArgumentNullException(nameof(keySelector)), null)
        {
        }

        /// <summary>
        /// Initializes the behavior to memoize results per stunt instance.
        /// </summary>
        /// <param name="keySelector">
        /// Optional selector computing the cache key from the invocation. Returning <see langword="null"/>
        /// skips caching that call. When <see langword="null"/>, the member and argument values (excluding
        /// <see cref="CancellationToken"/>) form the key.
        /// </param>
        /// <param name="cacheException">
        /// Optional predicate deciding whether a failure should be cached. When <see langword="null"/>,
        /// failures are never cached.
        /// </param>
        public CacheBehavior(
            Func<IMethodInvocation, object?>? keySelector,
            Func<Exception, bool>? cacheException)
        {
            memoStores = new ConditionalWeakTable<object, MemoStore>();
            this.keySelector = keySelector;
            this.cacheException = cacheException;
        }

        /// <summary>
        /// Initializes the behavior backed by <paramref name="cache"/>.
        /// </summary>
        /// <param name="cache">The memory cache storing invocation results.</param>
        /// <param name="keySelector">
        /// Optional selector computing the cache key from the invocation. Returning <see langword="null"/>
        /// skips caching that call. When <see langword="null"/>, the member and argument values (excluding
        /// <see cref="CancellationToken"/>) form the key.
        /// </param>
        /// <param name="configureEntry">
        /// Optional callback invoked when creating a cache entry, to set expiration, size, priority, or change tokens.
        /// </param>
        /// <param name="cacheException">
        /// Optional predicate deciding whether a failure should be cached. When <see langword="null"/>,
        /// failures are never cached.
        /// </param>
        /// <exception cref="ArgumentNullException"><paramref name="cache"/> is <see langword="null"/>.</exception>
        public CacheBehavior(
            IMemoryCache cache,
            Func<IMethodInvocation, object?>? keySelector = null,
            Action<IMethodInvocation, ICacheEntry>? configureEntry = null,
            Func<Exception, bool>? cacheException = null)
            : this(
                cache ?? throw new ArgumentNullException(nameof(cache)),
                sharedInFlight.GetValue(cache, static _ => new ConcurrentDictionary<object, InFlight>()),
                keySelector,
                configureEntry,
                cacheException)
        {
        }

        CacheBehavior(
            IMemoryCache cache,
            ConcurrentDictionary<object, InFlight> inFlight,
            Func<IMethodInvocation, object?>? keySelector,
            Action<IMethodInvocation, ICacheEntry>? configureEntry,
            Func<Exception, bool>? cacheException)
        {
            this.cache = cache;
            sharedInFlightMap = inFlight;
            this.keySelector = keySelector;
            this.configureEntry = configureEntry;
            this.cacheException = cacheException;
        }

        /// <summary>
        /// Returns a behavior with the same configuration. A private memoization store is fresh on each clone;
        /// an explicit <see cref="IMemoryCache"/> stays shared.
        /// </summary>
        public CacheBehavior Clone()
            => cache != null
                ? new CacheBehavior(cache, sharedInFlightMap!, keySelector, configureEntry, cacheException)
                : new CacheBehavior(keySelector, cacheException);

        object ICloneable.Clone() => Clone();

        /// <summary>
        /// Returns <see langword="true"/> for value-returning methods (including <see cref="Task{TResult}"/> and
        /// <see cref="ValueTask{TResult}"/>) without <see langword="ref"/>/<see langword="out"/> parameters,
        /// by-reference returns, or <see langword="ref struct"/>/pointer signatures.
        /// </summary>
        public bool AppliesTo(IMethodInvocation invocation)
            => invocation != null && applies.GetOrAdd(invocation.MethodBase, IsCacheable);

        /// <summary>
        /// Returns a cached result when present, coalesces concurrent callers for the same key into a single
        /// execution, or invokes <paramref name="next"/> and stores the result.
        /// </summary>
        /// <exception cref="ArgumentNullException"><paramref name="invocation"/> or <paramref name="next"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">The current thread synchronously re-entered the same cache key it is computing.</exception>
        public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        {
            ArgumentNullException.ThrowIfNull(invocation);
            ArgumentNullException.ThrowIfNull(next);

            var key = keySelector != null ? keySelector(invocation) : CreateDefaultKey(invocation);
            if (key == null)
                return next(invocation);

            var awaitable = AsyncRegistry.GetAwaitableType(invocation.MethodBase);
            ConcurrentDictionary<object, object?>? memoEntries;
            ConcurrentDictionary<object, InFlight> inFlight;
            if (cache != null)
            {
                memoEntries = null;
                inFlight = sharedInFlightMap!;
            }
            else
            {
                var store = memoStores!.GetValue(invocation.Target, static _ => new MemoStore());
                memoEntries = store.Entries;
                inFlight = store.InFlight;
            }

            if (TryGetCached(memoEntries, key, out var cached))
                return CreateReturn(invocation, awaitable, cached);

            var candidate = new InFlight();
            var active = inFlight.GetOrAdd(key, candidate);
            if (!ReferenceEquals(active, candidate))
                return JoinInFlight(invocation, awaitable, active);

            // Re-check after claiming leadership in case a previous leader populated the cache
            // and removed its in-flight entry between our initial lookup and GetOrAdd.
            if (TryGetCached(memoEntries, key, out cached))
            {
                inFlight.TryRemove(new KeyValuePair<object, InFlight>(key, candidate));
                candidate.Completion.TrySetResult(cached);
                return CreateReturn(invocation, awaitable, cached);
            }

            return ExecuteLeader(invocation, next, memoEntries, inFlight, key, candidate);
        }

        IMethodReturn ExecuteLeader(
            IMethodInvocation invocation,
            NextHandler next,
            ConcurrentDictionary<object, object?>? memoEntries,
            ConcurrentDictionary<object, InFlight> inFlight,
            object key,
            InFlight active)
        {
            var settled = false;
            active.EnterSync();
            try
            {
                return invocation.Proceed(next, (outcome, _) =>
                {
                    Settle(outcome);
                    return new ValueTask<ProceedOutcome>(outcome);
                });
            }
            catch (Exception ex)
            {
                Settle(ProceedOutcome.FromException(ex));
                throw;
            }
            finally
            {
                active.LeaveSync();
            }

            void Settle(ProceedOutcome outcome)
            {
                if (settled)
                    return;

                settled = true;

                var normalized = Normalize(outcome);
                try
                {
                    if (normalized.IsCanceled)
                    {
                        if (normalized.Exception is OperationCanceledException canceled && cacheException != null && cacheException(canceled))
                            Store(memoEntries, key, new CachedException(canceled, isCanceled: true), invocation);
                    }
                    else if (normalized.Exception == null)
                    {
                        Store(memoEntries, key, normalized.Value, invocation);
                    }
                    else if (cacheException != null && cacheException(normalized.Exception))
                    {
                        Store(memoEntries, key, new CachedException(normalized.Exception, isCanceled: false), invocation);
                    }
                }
                catch (Exception ex)
                {
                    normalized = ProceedOutcome.FromException(ex);
                    throw;
                }
                finally
                {
                    inFlight.TryRemove(new KeyValuePair<object, InFlight>(key, active));
                    active.Completion.TrySetResult(normalized);
                }
            }
        }

        static IMethodReturn JoinInFlight(IMethodInvocation invocation, Type? awaitable, InFlight active)
        {
            if (awaitable != null)
                return invocation.CreateValueReturn(AsyncRegistry.Start(awaitable, active.Completion.Task), invocation.Arguments);

            if (active.IsOwnedByCurrentThread)
                throw new InvalidOperationException(ThisAssembly.Strings.ReentrantCacheCall);

            var outcome = active.Completion.Task.GetAwaiter().GetResult();
            return CreateReturn(invocation, null, outcome);
        }

        bool TryGetCached(ConcurrentDictionary<object, object?>? memoEntries, object key, out ProceedOutcome outcome)
        {
            var found = memoEntries != null
                ? memoEntries.TryGetValue(key, out var raw)
                : cache!.TryGetValue(key, out raw);

            if (!found)
            {
                outcome = default;
                return false;
            }

            outcome = raw is CachedException cachedException
                ? cachedException.ToOutcome()
                : ProceedOutcome.FromValue(raw);
            return true;
        }

        void Store(ConcurrentDictionary<object, object?>? memoEntries, object key, object? value, IMethodInvocation invocation)
        {
            if (memoEntries != null)
            {
                memoEntries[key] = value;
                return;
            }

            var entry = cache!.CreateEntry(key);
            var configured = false;
            try
            {
                entry.Value = value;
                configureEntry?.Invoke(invocation, entry);
                configured = true;
            }
            finally
            {
                if (configured)
                    entry.Dispose();
            }
        }

        static ProceedOutcome Normalize(ProceedOutcome outcome)
        {
            if (outcome.IsCanceled)
            {
                return outcome.Exception is OperationCanceledException canceled
                    ? ProceedOutcome.FromCanceled(canceled)
                    : ProceedOutcome.FromCanceled(outcome.CancellationToken);
            }

            return outcome.Exception != null
                ? ProceedOutcome.FromException(outcome.Exception)
                : ProceedOutcome.FromValue(outcome.Value);
        }

        static IMethodReturn CreateReturn(IMethodInvocation invocation, Type? awaitable, ProceedOutcome outcome)
        {
            if (awaitable != null)
                return invocation.CreateValueReturn(AsyncRegistry.FromOutcome(awaitable, outcome), invocation.Arguments);

            if (outcome.IsCanceled)
                return invocation.CreateExceptionReturn(outcome.Exception ?? new OperationCanceledException(outcome.CancellationToken));

            if (outcome.Exception != null)
                return invocation.CreateExceptionReturn(outcome.Exception);

            return invocation.CreateValueReturn(outcome.Value, invocation.Arguments);
        }

        static bool IsCacheable(MethodBase method)
        {
            if (method is not MethodInfo info || info.IsSpecialName)
                return false;

            var returnType = info.ReturnType;
            if (returnType == typeof(void) ||
                returnType == typeof(Task) ||
                returnType == typeof(ValueTask) ||
                returnType.IsByRef ||
                returnType.IsByRefLike ||
                returnType.IsPointer ||
                returnType.IsFunctionPointer ||
                IsStreamOrCursor(returnType))
            {
                return false;
            }

            foreach (var parameter in info.GetParameters())
            {
                var parameterType = parameter.ParameterType;
                if (parameterType.IsByRef && (!parameter.IsIn || parameter.IsOut))
                    return false;

                var elementType = parameterType.IsByRef ? parameterType.GetElementType()! : parameterType;
                if (elementType.IsByRefLike || elementType.IsPointer || elementType.IsFunctionPointer)
                    return false;
            }

            return true;
        }

        static bool IsStreamOrCursor(Type type)
        {
            while (type.IsGenericType)
            {
                var definition = type.GetGenericTypeDefinition();
                if (definition == typeof(IAsyncEnumerable<>) || definition == typeof(IAsyncEnumerator<>))
                    return true;
                if (definition != typeof(Task<>) && definition != typeof(ValueTask<>))
                    break;

                type = type.GenericTypeArguments[0];
            }

            return typeof(IEnumerator).IsAssignableFrom(type);
        }

        static object CreateDefaultKey(IMethodInvocation invocation)
        {
            var arguments = invocation.Arguments;
            var count = arguments.Count;
            if (count == 0)
                return new CallKey(invocation.MethodBase, Array.Empty<object?>());

            var keyCount = 0;
            for (var i = 0; i < count; i++)
            {
                if (!IsCancellationToken(arguments[i].Parameter))
                    keyCount++;
            }

            if (keyCount == 0)
                return new CallKey(invocation.MethodBase, Array.Empty<object?>());

            var values = new object?[keyCount];
            var index = 0;
            for (var i = 0; i < count; i++)
            {
                var argument = arguments[i];
                if (!IsCancellationToken(argument.Parameter))
                    values[index++] = argument.RawValue;
            }

            return new CallKey(invocation.MethodBase, values);
        }

        static bool IsCancellationToken(ParameterInfo parameter)
        {
            var type = parameter.ParameterType;
            if (type.IsByRef && type.HasElementType)
                type = type.GetElementType()!;

            return type == typeof(CancellationToken) || type == typeof(CancellationToken?);
        }

        sealed class MemoStore
        {
            public ConcurrentDictionary<object, object?> Entries { get; } = new();

            public ConcurrentDictionary<object, InFlight> InFlight { get; } = new();
        }

        sealed class InFlight
        {
            int ownerThread;

            public TaskCompletionSource<ProceedOutcome> Completion { get; } =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public bool IsOwnedByCurrentThread => Volatile.Read(ref ownerThread) == Environment.CurrentManagedThreadId;

            public void EnterSync() => Volatile.Write(ref ownerThread, Environment.CurrentManagedThreadId);

            public void LeaveSync() => Volatile.Write(ref ownerThread, 0);
        }

        sealed class CachedException(Exception exception, bool isCanceled)
        {
            public ProceedOutcome ToOutcome()
                => isCanceled && exception is OperationCanceledException canceled
                    ? ProceedOutcome.FromCanceled(canceled)
                    : ProceedOutcome.FromException(exception);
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
            {
                if (other is null || !method.Equals(other.method) || arguments.Length != other.arguments.Length)
                    return false;

                for (var i = 0; i < arguments.Length; i++)
                {
                    if (!Equals(arguments[i], other.arguments[i]))
                        return false;
                }

                return true;
            }

            public override bool Equals(object? obj) => Equals(obj as CallKey);

            public override int GetHashCode() => hashCode;
        }
    }
}
