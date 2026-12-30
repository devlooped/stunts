using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Stunts
{
    readonly struct UnwrappedOutcome
    {
        public UnwrappedOutcome(object? value, Exception? error, bool isCanceled, CancellationToken cancellationToken)
        {
            Value = value;
            Error = error;
            IsCanceled = isCanceled;
            CancellationToken = cancellationToken;
        }

        public object? Value { get; }
        public Exception? Error { get; }
        public bool IsCanceled { get; }
        public CancellationToken CancellationToken { get; }
    }

    enum UnwrapStatus : byte
    {
        Pending = 0,
        Succeeded = 1,
        FailedOrCanceled = 2,
        NullAwaitable = 3,
    }

    /// <summary>
    /// Typed adapters that await and rebuild <see cref="Task{TResult}"/> and <see cref="ValueTask{TResult}"/>.
    /// The source generator calls <see cref="Register{T}"/> for every closed awaitable a stunt returns.
    /// </summary>
    public static class AsyncRegistry
    {
        static readonly ConcurrentDictionary<Type, Adapter> adapters = new();

#if NET8_0_OR_GREATER
        static readonly ConcurrentDictionary<Type, StreamAdapter> streams = new();

        /// <summary>Registers typed adapters for an async stream's element type.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void RegisterStream<T>() => streams.TryAdd(typeof(T), StreamAdapter<T>.Instance);

        /// <summary>Gets the element type of a closed <see cref="IAsyncEnumerable{T}"/> return, or null.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Type? GetStreamElementType(MethodBase method)
        {
            ArgumentNullException.ThrowIfNull(method);
            if (method is MethodInfo { ReturnType: { IsConstructedGenericType: true } type } &&
                type.GetGenericTypeDefinition() == typeof(IAsyncEnumerable<>) && !type.ContainsGenericParameters)
                return type.GenericTypeArguments[0];

            return null;
        }

        /// <summary>Returns the cached empty sequence for an async stream's element type.</summary>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static IAsyncEnumerable<T> EmptyStream<T>() => StreamAdapter<T>.Empty;

        internal static object GetEmptyStream(Type stream) => RequireStream(stream.GenericTypeArguments[0]).GetEmpty();

        internal static object DecorateStream(Type elementType, object source, IMethodInvocation invocation,
            Func<AsyncStreamInterceptor> createInterceptor)
            => RequireStream(elementType).Decorate(source, invocation, createInterceptor);

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "RegisterStream<T> is preserved and reflection runs only when dynamic code is supported.")]
        [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection runs only when dynamic code is supported.")]
        static StreamAdapter RequireStream(Type elementType)
        {
            if (streams.TryGetValue(elementType, out var adapter))
                return adapter;

            if (!RuntimeFeature.IsDynamicCodeSupported)
                throw new NotSupportedException($"No stream adapter is registered for '{elementType}'. Call AsyncRegistry.RegisterStream<T>() for Native AOT.");

            RegisterStreamDynamic(elementType);
            return streams[elementType];
        }

        [DynamicDependency(nameof(RegisterStream), typeof(AsyncRegistry))]
        [RequiresDynamicCode("Closed stream adapters are generated. Call AsyncRegistry.RegisterStream<T>() for Native AOT.")]
        [RequiresUnreferencedCode("Closed stream adapters are generated. Call AsyncRegistry.RegisterStream<T>() for Native AOT.")]
        static void RegisterStreamDynamic(Type elementType)
            => typeof(AsyncRegistry).GetMethod(nameof(RegisterStream))!.MakeGenericMethod(elementType).Invoke(null, null);

        abstract class StreamAdapter
        {
            public abstract object GetEmpty();
            public abstract object Decorate(object source, IMethodInvocation invocation,
                Func<AsyncStreamInterceptor> createInterceptor);
        }

        sealed class StreamAdapter<T> : StreamAdapter
        {
            public static readonly StreamAdapter<T> Instance = new();
            public static readonly IAsyncEnumerable<T> Empty = new EmptySequence();

            public override object GetEmpty() => Empty;

            public override object Decorate(object source, IMethodInvocation invocation,
                Func<AsyncStreamInterceptor> createInterceptor)
                => new ProceedStreamExtensions.Stream<T>((IAsyncEnumerable<T>)source, invocation, createInterceptor);

            sealed class EmptySequence : IAsyncEnumerable<T>, IAsyncEnumerator<T>
            {
                public T Current => default!;
                public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) => this;
                public ValueTask<bool> MoveNextAsync() => new(false);
                public ValueTask DisposeAsync() => default;
            }
        }
#endif

        static AsyncRegistry()
        {
            adapters[typeof(Task)] = PlainTaskAdapter.Instance;
            adapters[typeof(ValueTask)] = PlainValueTaskAdapter.Instance;
        }

        /// <summary>
        /// Registers await and wrap adapters for <see cref="Task{TResult}"/> and <see cref="ValueTask{TResult}"/>.
        /// </summary>
        /// <typeparam name="T">The result type carried by the awaitable.</typeparam>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void Register<T>()
        {
            adapters.TryAdd(typeof(Task<T>), TaskAdapter<T>.Instance);
            adapters.TryAdd(typeof(ValueTask<T>), ValueTaskAdapter<T>.Instance);
        }

        /// <summary>
        /// Gets the awaitable type a method returns: <see cref="Task"/>, <see cref="ValueTask"/>,
        /// or a closed <see cref="Task{TResult}"/> or <see cref="ValueTask{TResult}"/>.
        /// </summary>
        /// <param name="method">The method or constructor to inspect.</param>
        /// <returns>
        /// The return type of <paramref name="method"/> when it is one of those awaitables, or
        /// <see langword="null"/> for a constructor, a <see langword="void"/>, by-reference or other return type.
        /// </returns>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static Type? GetAwaitableType(MethodBase method)
        {
            if (method == null)
                throw new ArgumentNullException(nameof(method));

            return MethodMetadata.Get(method).AwaitableType;
        }

        internal static ValueTask<UnwrappedOutcome> Unwrap(Type awaitable, object instance)
            => Require(awaitable).Unwrap(instance);

        /// <summary>
        /// Creates an awaitable of type <paramref name="awaitable"/> that settles with the result of <paramref name="pending"/>.
        /// </summary>
        /// <param name="awaitable">
        /// The awaitable type to create, as returned by <see cref="GetAwaitableType(MethodBase)"/>.
        /// A closed <see cref="Task{TResult}"/> or <see cref="ValueTask{TResult}"/> uses the adapters the
        /// source generator registers with <see cref="Register{T}"/>, or creates them where dynamic code runs.
        /// </param>
        /// <param name="pending">The pending outcome that completes the returned awaitable.</param>
        /// <returns>The awaitable, boxed.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="awaitable"/> or <paramref name="pending"/> is <see langword="null"/>.</exception>
        /// <exception cref="NotSupportedException">
        /// No adapters are registered for <paramref name="awaitable"/> and they cannot be created at run time (Native AOT).
        /// </exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static object Start(Type awaitable, Task<ProceedOutcome> pending)
        {
            if (awaitable == null)
                throw new ArgumentNullException(nameof(awaitable));
            if (pending == null)
                throw new ArgumentNullException(nameof(pending));

            return Require(awaitable).Start(pending);
        }

        /// <summary>
        /// Creates a completed <paramref name="awaitable"/> carrying <paramref name="outcome"/>.
        /// </summary>
        /// <param name="awaitable">
        /// The awaitable type to create, as returned by <see cref="GetAwaitableType(MethodBase)"/>.
        /// A closed <see cref="Task{TResult}"/> or <see cref="ValueTask{TResult}"/> uses the adapters the
        /// source generator registers with <see cref="Register{T}"/>, or creates them where dynamic code runs.
        /// </param>
        /// <param name="outcome">The settled value or exception to wrap.</param>
        /// <returns>The completed awaitable, boxed.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="awaitable"/> is <see langword="null"/>.</exception>
        /// <exception cref="NotSupportedException">
        /// No adapters are registered for <paramref name="awaitable"/> and they cannot be created at run time (Native AOT).
        /// </exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static object FromOutcome(Type awaitable, ProceedOutcome outcome)
        {
            if (awaitable == null)
                throw new ArgumentNullException(nameof(awaitable));

            return Require(awaitable).Complete(outcome);
        }

        /// <summary>
        /// Creates a faulted <paramref name="awaitable"/> carrying <paramref name="exception"/>.
        /// An <see cref="OperationCanceledException"/> faults it too, with that instance, instead of canceling it.
        /// </summary>
        /// <param name="awaitable">
        /// The awaitable type to create, as returned by <see cref="GetAwaitableType(MethodBase)"/>.
        /// A closed <see cref="Task{TResult}"/> or <see cref="ValueTask{TResult}"/> uses the adapters the
        /// source generator registers with <see cref="Register{T}"/>, or creates them where dynamic code runs.
        /// </param>
        /// <param name="exception">The exception the awaitable faults with.</param>
        /// <returns>The faulted awaitable, boxed.</returns>
        /// <exception cref="NotSupportedException">
        /// No adapters are registered for <paramref name="awaitable"/> and they cannot be created at run time (Native AOT).
        /// </exception>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static object FromException(Type awaitable, Exception exception)
        {
            if (awaitable == null)
                throw new ArgumentNullException(nameof(awaitable));
            if (exception == null)
                throw new ArgumentNullException(nameof(exception));

            return Require(awaitable).Fault(exception);
        }

        /// <summary>
        /// Creates a canceled <paramref name="awaitable"/> carrying <paramref name="cancellationToken"/> when signaled.
        /// </summary>
        /// <param name="awaitable">
        /// The awaitable type to create, as returned by <see cref="GetAwaitableType(MethodBase)"/>.
        /// </param>
        /// <param name="cancellationToken">The token associated with cancellation, or <see cref="CancellationToken.None"/>.</param>
        /// <returns>The canceled awaitable, boxed.</returns>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static object FromCanceled(Type awaitable, CancellationToken cancellationToken = default)
        {
            if (awaitable == null)
                throw new ArgumentNullException(nameof(awaitable));

            return Require(awaitable).Cancel(cancellationToken);
        }

        internal static Adapter? TryGet(Type awaitable)
            => adapters.TryGetValue(awaitable, out var adapter) ? adapter : null;

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "RegisterDynamic preserves Register<T> via DynamicDependency and runs only when dynamic code is supported.")]
        [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection runs only when dynamic code is supported.")]
        internal static Adapter Require(Type awaitable)
        {
            if (adapters.TryGetValue(awaitable, out var adapter))
                return adapter;

#if NET8_0_OR_GREATER
            if (!RuntimeFeature.IsDynamicCodeSupported)
                throw NotRegistered(awaitable);
#endif
            RegisterDynamic(awaitable);
            return adapters[awaitable];
        }

#if NET5_0_OR_GREATER
        [DynamicDependency(nameof(Register), typeof(AsyncRegistry))]
#endif
        [RequiresDynamicCode("Closed task adapters are generated. Call AsyncRegistry.Register<T>() for Native AOT.")]
        [RequiresUnreferencedCode("Closed task adapters are generated. Call AsyncRegistry.Register<T>() for Native AOT.")]
        static void RegisterDynamic(Type awaitable)
        {
            var argument = awaitable.GenericTypeArguments[0];
            if (argument.ContainsGenericParameters)
                throw NotRegistered(awaitable);

            var open = typeof(AsyncRegistry).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Single(method => method.Name == nameof(Register) && method.IsGenericMethodDefinition);
            open.MakeGenericMethod(argument).Invoke(null, null);
        }

        static NotSupportedException NotRegistered(Type awaitable)
        {
            var argument = awaitable.IsGenericType ? awaitable.GenericTypeArguments[0] : awaitable;
            return new NotSupportedException(ThisAssembly.Strings.AsyncAdapterNotRegistered(
                CSharpTypeName.Format(awaitable),
                CSharpTypeName.Format(argument)));
        }

        internal abstract class Adapter
        {
            public abstract IMethodReturn? TryProceedSyncFast(
                StuntInvocationBase fastInv,
                long started,
                NextHandler next,
                ProceedHandler callback,
                bool canOverwrite);

            public abstract UnwrapStatus TryUnwrapCompleted(IMethodReturn result, out object? value, ref UnwrappedOutcome failure);

            public abstract ValueTask<UnwrappedOutcome> Unwrap(object instance);

            public abstract object Start(Task<ProceedOutcome> pending);

            public abstract object Complete(ProceedOutcome outcome);

            public abstract IMethodReturn CreateFastReturn(IMethodInvocation invocation, in ProceedOutcome outcome);

            public abstract IMethodReturn OverwriteFastReturn(StuntInvocationBase invocation, in ProceedOutcome outcome);

            public abstract IMethodReturn CreateReturn(IMethodInvocation invocation, ProceedOutcome outcome, IArgumentCollection arguments);

            public abstract object Fault(Exception exception);

            public abstract object Cancel(CancellationToken cancellationToken);

            protected static Task CanceledTask(CancellationToken token)
            {
                if (token.IsCancellationRequested)
                    return Task.FromCanceled(token);

                var source = new TaskCompletionSource<bool>();
                source.TrySetCanceled();
                return source.Task;
            }

            protected static Task<T> CanceledTask<T>(CancellationToken token)
            {
                if (token.IsCancellationRequested)
                    return Task.FromCanceled<T>(token);

                var source = new TaskCompletionSource<T>();
                source.TrySetCanceled();
                return source.Task;
            }

            protected static UnwrappedOutcome UnwrapCompletedFailedOrCanceled(Task task)
            {
                var canceled = task.IsCanceled;
                try
                {
                    task.GetAwaiter().GetResult();
                    return default;
                }
                catch (Exception exception)
                {
                    var token = canceled && exception is OperationCanceledException oce ? oce.CancellationToken : default;
                    return new UnwrappedOutcome(null, exception, canceled, token);
                }
            }

            protected static UnwrappedOutcome UnwrapInvalidCast<TExpected>(object raw)
            {
                try
                {
                    _ = (TExpected)raw;
                    return default;
                }
                catch (Exception exception)
                {
                    return new UnwrappedOutcome(null, exception, false, default);
                }
            }

            protected static async ValueTask<UnwrappedOutcome> UnwrapTaskAsync(object instance)
            {
                Task? task = null;
                try
                {
                    task = (Task)instance;
                    await task.ConfigureAwait(false);
                    return default;
                }
                catch (Exception exception)
                {
                    var canceled = task?.IsCanceled == true;
                    var token = canceled && exception is OperationCanceledException oce ? oce.CancellationToken : default;
                    return new UnwrappedOutcome(null, exception, canceled, token);
                }
            }

            protected static async ValueTask<UnwrappedOutcome> UnwrapTaskOfAsync<T>(object instance)
            {
                Task<T>? task = null;
                try
                {
                    task = (Task<T>)instance;
                    return new UnwrappedOutcome(Boxed.Box(await task.ConfigureAwait(false)), null, false, default);
                }
                catch (Exception exception)
                {
                    var canceled = task?.IsCanceled == true;
                    var token = canceled && exception is OperationCanceledException oce ? oce.CancellationToken : default;
                    return new UnwrappedOutcome(null, exception, canceled, token);
                }
            }

            protected static void CompletePlain(TaskCompletionSource<bool> source, ProceedOutcome outcome)
            {
                if (outcome.IsCanceled)
                {
                    if (outcome.CancellationToken.IsCancellationRequested)
                        source.TrySetCanceled(outcome.CancellationToken);
                    else
                        source.TrySetCanceled();
                    return;
                }

                if (outcome.Exception != null)
                    source.TrySetException(outcome.Exception);
                else
                    source.TrySetResult(false);
            }

            protected static void CompleteTyped<T>(TaskCompletionSource<T> source, ProceedOutcome outcome)
            {
                if (outcome.IsCanceled)
                {
                    if (outcome.CancellationToken.IsCancellationRequested)
                        source.TrySetCanceled(outcome.CancellationToken);
                    else
                        source.TrySetCanceled();
                    return;
                }

                if (outcome.Exception != null)
                    source.TrySetException(outcome.Exception);
                else
                    source.TrySetResult((T)outcome.Value!);
            }
        }

        sealed class PlainTaskAdapter : Adapter
        {
            public static readonly PlainTaskAdapter Instance = new();

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn? TryProceedSyncFast(
                StuntInvocationBase fastInv,
                long started,
                NextHandler next,
                ProceedHandler callback,
                bool canOverwrite)
            {
                if (fastInv is StuntInvocation<Task> inv && inv.result is { Status: TaskStatus.RanToCompletion })
                {
                    var outcome = ProceedOutcome.Success(null, ProceedExtensions.Elapsed(started), null);
                    if (ProceedExtensions.RunSyncCallbackFast(fastInv, next, callback, this, in outcome, canOverwrite, out var decided, out var overwrite) is { } asyncReturn)
                        return asyncReturn;

                    var task = BoxTask(in decided);
                    if (overwrite)
                    {
                        inv.result = task;
                        return inv;
                    }

                    return new TypedMethodReturn<Task>(fastInv, task);
                }

                return null;
            }

            [MethodImpl(HotPath.AggressiveOpt)]
            public override UnwrapStatus TryUnwrapCompleted(IMethodReturn result, out object? value, ref UnwrappedOutcome failure)
            {
                value = null;
                Task? task;
                if (result is StuntInvocation<Task> inv)
                    task = inv.result;
                else if (result is TypedMethodReturn<Task> typed)
                    task = typed.Value;
                else
                {
                    var raw = result.ReturnValue;
                    if (raw is null)
                        return UnwrapStatus.NullAwaitable;

                    if (raw is not Task castTask)
                    {
                        failure = UnwrapInvalidCast<Task>(raw);
                        return UnwrapStatus.FailedOrCanceled;
                    }

                    task = castTask;
                }

                if (task == null)
                    return UnwrapStatus.NullAwaitable;

                // The status is final only once the task is completed, so it is read after.
                if (!task.IsCompleted)
                    return UnwrapStatus.Pending;

                if (task.Status == TaskStatus.RanToCompletion)
                    return UnwrapStatus.Succeeded;

                failure = UnwrapCompletedFailedOrCanceled(task);
                return UnwrapStatus.FailedOrCanceled;
            }

            public override ValueTask<UnwrappedOutcome> Unwrap(object instance)
            {
                // The status is final only once the task is completed, so it is read after.
                if (instance is Task { IsCompleted: true } task)
                {
                    return task.Status == TaskStatus.RanToCompletion
                        ? default
                        : new ValueTask<UnwrappedOutcome>(UnwrapCompletedFailedOrCanceled(task));
                }

                return UnwrapTaskAsync(instance);
            }

            public override object Start(Task<ProceedOutcome> pending)
            {
                if (pending.Status == TaskStatus.RanToCompletion)
                    return BoxTask(pending.Result);

                var source = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending.ContinueWith(task =>
                {
                    try
                    {
                        if (task.IsFaulted)
                            source.TrySetException(task.Exception!.InnerExceptions);
                        else if (task.IsCanceled)
                            source.TrySetCanceled();
                        else
                            CompletePlain(source, task.Result);
                    }
                    catch (Exception ex)
                    {
                        source.TrySetException(ex);
                    }
                }, TaskScheduler.Default);
                return source.Task;
            }

            public override object Complete(ProceedOutcome outcome) => BoxTask(in outcome);

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn CreateFastReturn(IMethodInvocation invocation, in ProceedOutcome outcome)
                => new TypedMethodReturn<Task>(invocation, BoxTask(in outcome));

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn OverwriteFastReturn(StuntInvocationBase invocation, in ProceedOutcome outcome)
            {
                var task = BoxTask(in outcome);
                if (invocation is StuntInvocation<Task> typed)
                {
                    typed.result = task;
                    return typed;
                }

                return new TypedMethodReturn<Task>(invocation, task);
            }

            public override IMethodReturn CreateReturn(IMethodInvocation invocation, ProceedOutcome outcome, IArgumentCollection arguments)
            {
                var task = BoxTask(in outcome);
                if (invocation is StuntInvocationBase fast && fast.Metadata.OutputIndices.Length == 0 && ReferenceEquals(arguments, fast.Arguments))
                    return new TypedMethodReturn<Task>(fast, task);

                return invocation.CreateValueReturn(task, arguments);
            }

            public override object Fault(Exception exception) => Task.FromException(exception);

            public override object Cancel(CancellationToken cancellationToken) => CanceledTask(cancellationToken);

            [MethodImpl(HotPath.InlineOpt)]
            static Task BoxTask(in ProceedOutcome outcome)
            {
                if (outcome.IsCanceled)
                    return CanceledTask(outcome.CancellationToken);
                if (outcome.Exception != null)
                    return Task.FromException(outcome.Exception);
                return Task.CompletedTask;
            }
        }

        sealed class PlainValueTaskAdapter : Adapter
        {
            public static readonly PlainValueTaskAdapter Instance = new();

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn? TryProceedSyncFast(
                StuntInvocationBase fastInv,
                long started,
                NextHandler next,
                ProceedHandler callback,
                bool canOverwrite)
            {
                if (fastInv is StuntInvocation<ValueTask> inv)
                {
                    var vt = inv.result;
                    try
                    {
                        if (!vt.IsCompletedSuccessfully)
                            return null;
                        vt.GetAwaiter().GetResult();
                    }
                    catch
                    {
                        return null;
                    }

                    var outcome = ProceedOutcome.Success(null, ProceedExtensions.Elapsed(started), null);
                    if (ProceedExtensions.RunSyncCallbackFast(fastInv, next, callback, this, in outcome, canOverwrite, out var decided, out var overwrite) is { } asyncReturn)
                        return asyncReturn;

                    var nextVt = BoxValueTask(in decided);
                    if (overwrite)
                    {
                        inv.result = nextVt;
                        return inv;
                    }

                    return new TypedMethodReturn<ValueTask>(fastInv, nextVt);
                }

                return null;
            }

            [MethodImpl(HotPath.AggressiveOpt)]
            public override UnwrapStatus TryUnwrapCompleted(IMethodReturn result, out object? value, ref UnwrappedOutcome failure)
            {
                value = null;
                ValueTask vt;
                if (result is StuntInvocation<ValueTask> inv)
                {
                    vt = inv.result;
                }
                else if (result is TypedMethodReturn<ValueTask> typed)
                {
                    vt = typed.Value;
                }
                else
                {
                    var raw = result.ReturnValue;
                    if (raw is null)
                        return UnwrapStatus.NullAwaitable;

                    if (raw is not ValueTask castVt)
                    {
                        failure = UnwrapInvalidCast<ValueTask>(raw);
                        return UnwrapStatus.FailedOrCanceled;
                    }

                    vt = castVt;
                }

                try
                {
                    if (vt.IsCompletedSuccessfully)
                    {
                        vt.GetAwaiter().GetResult();
                        return UnwrapStatus.Succeeded;
                    }

                    if (vt.IsCompleted)
                    {
                        var canceled = vt.IsCanceled;
                        try
                        {
                            vt.GetAwaiter().GetResult();
                            return UnwrapStatus.Succeeded;
                        }
                        catch (Exception ex)
                        {
                            var token = canceled && ex is OperationCanceledException oce ? oce.CancellationToken : default;
                            failure = new UnwrappedOutcome(null, ex, canceled, token);
                            return UnwrapStatus.FailedOrCanceled;
                        }
                    }
                }
                catch (Exception exception)
                {
                    failure = new UnwrappedOutcome(null, exception, false, default);
                    return UnwrapStatus.FailedOrCanceled;
                }

                return UnwrapStatus.Pending;
            }

            public override ValueTask<UnwrappedOutcome> Unwrap(object instance)
            {
                try
                {
                    var vt = (ValueTask)instance;
                    if (vt.IsCompletedSuccessfully)
                    {
                        vt.GetAwaiter().GetResult();
                        return default;
                    }

                    return UnwrapTaskAsync(vt.AsTask());
                }
                catch (Exception exception)
                {
                    return new ValueTask<UnwrappedOutcome>(new UnwrappedOutcome(null, exception, false, default));
                }
            }

            public override object Start(Task<ProceedOutcome> pending)
            {
                if (pending.Status == TaskStatus.RanToCompletion)
                {
                    var result = pending.Result;
                    return BoxValueTask(in result);
                }

                return new ValueTask((Task)PlainTaskAdapter.Instance.Start(pending));
            }

            public override object Complete(ProceedOutcome outcome) => BoxValueTask(in outcome);

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn CreateFastReturn(IMethodInvocation invocation, in ProceedOutcome outcome)
                => new TypedMethodReturn<ValueTask>(invocation, BoxValueTask(in outcome));

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn OverwriteFastReturn(StuntInvocationBase invocation, in ProceedOutcome outcome)
            {
                var vt = BoxValueTask(in outcome);
                if (invocation is StuntInvocation<ValueTask> typed)
                {
                    typed.result = vt;
                    return typed;
                }

                return new TypedMethodReturn<ValueTask>(invocation, vt);
            }

            public override IMethodReturn CreateReturn(IMethodInvocation invocation, ProceedOutcome outcome, IArgumentCollection arguments)
            {
                var vt = BoxValueTask(in outcome);
                if (invocation is StuntInvocationBase fast && fast.Metadata.OutputIndices.Length == 0 && ReferenceEquals(arguments, fast.Arguments))
                    return new TypedMethodReturn<ValueTask>(fast, vt);

                return invocation.CreateValueReturn(vt, arguments);
            }

            public override object Fault(Exception exception) => new ValueTask(Task.FromException(exception));

            public override object Cancel(CancellationToken cancellationToken) => new ValueTask(CanceledTask(cancellationToken));

            [MethodImpl(HotPath.InlineOpt)]
            static ValueTask BoxValueTask(in ProceedOutcome outcome)
                => !outcome.IsCanceled && outcome.Exception == null
                    ? default
                    : new ValueTask((Task)PlainTaskAdapter.Instance.Complete(outcome));
        }

        sealed class TaskAdapter<T> : Adapter
        {
            public static readonly TaskAdapter<T> Instance = new();

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn? TryProceedSyncFast(
                StuntInvocationBase fastInv,
                long started,
                NextHandler next,
                ProceedHandler callback,
                bool canOverwrite)
            {
                if (fastInv is StuntInvocation<Task<T>> inv && inv.result is { Status: TaskStatus.RanToCompletion } task)
                {
                    var outcome = ProceedOutcome.Success(Boxed.Box(task.Result), ProceedExtensions.Elapsed(started), null);
                    if (ProceedExtensions.RunSyncCallbackFast(fastInv, next, callback, this, in outcome, canOverwrite, out var decided, out var overwrite) is { } asyncReturn)
                        return asyncReturn;

                    var nextTask = BoxTask(in decided);
                    if (overwrite)
                    {
                        inv.result = nextTask;
                        return inv;
                    }

                    return new TypedMethodReturn<Task<T>>(fastInv, nextTask);
                }

                return null;
            }

            [MethodImpl(HotPath.AggressiveOpt)]
            public override UnwrapStatus TryUnwrapCompleted(IMethodReturn result, out object? value, ref UnwrappedOutcome failure)
            {
                Task<T>? task;
                if (result is StuntInvocation<Task<T>> inv)
                    task = inv.result;
                else if (result is TypedMethodReturn<Task<T>> typed)
                    task = typed.Value;
                else
                {
                    var raw = result.ReturnValue;
                    if (raw is null)
                    {
                        value = null;
                        return UnwrapStatus.NullAwaitable;
                    }

                    if (raw is not Task<T> castTask)
                    {
                        value = null;
                        failure = UnwrapInvalidCast<Task<T>>(raw);
                        return UnwrapStatus.FailedOrCanceled;
                    }

                    task = castTask;
                }

                if (task == null)
                {
                    value = null;
                    return UnwrapStatus.NullAwaitable;
                }

                // The status is final only once the task is completed, so it is read after.
                if (!task.IsCompleted)
                {
                    value = null;
                    return UnwrapStatus.Pending;
                }

                if (task.Status == TaskStatus.RanToCompletion)
                {
                    value = Boxed.Box(task.Result);
                    return UnwrapStatus.Succeeded;
                }

                value = null;
                failure = UnwrapCompletedFailedOrCanceled(task);
                return UnwrapStatus.FailedOrCanceled;
            }

            public override ValueTask<UnwrappedOutcome> Unwrap(object instance)
            {
                // The status is final only once the task is completed, so it is read after.
                if (instance is Task<T> { IsCompleted: true } task)
                {
                    return new ValueTask<UnwrappedOutcome>(task.Status == TaskStatus.RanToCompletion
                        ? new UnwrappedOutcome(Boxed.Box(task.Result), null, false, default)
                        : UnwrapCompletedFailedOrCanceled(task));
                }

                return UnwrapTaskOfAsync<T>(instance);
            }

            public override object Start(Task<ProceedOutcome> pending)
            {
                if (pending.Status == TaskStatus.RanToCompletion)
                {
                    var result = pending.Result;
                    return BoxTask(in result);
                }

                var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
                pending.ContinueWith(task =>
                {
                    try
                    {
                        if (task.IsFaulted)
                            source.TrySetException(task.Exception!.InnerExceptions);
                        else if (task.IsCanceled)
                            source.TrySetCanceled();
                        else
                            CompleteTyped(source, task.Result);
                    }
                    catch (Exception ex)
                    {
                        source.TrySetException(ex);
                    }
                }, TaskScheduler.Default);
                return source.Task;
            }

            public override object Complete(ProceedOutcome outcome) => BoxTask(in outcome);

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn CreateFastReturn(IMethodInvocation invocation, in ProceedOutcome outcome)
                => new TypedMethodReturn<Task<T>>(invocation, BoxTask(in outcome));

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn OverwriteFastReturn(StuntInvocationBase invocation, in ProceedOutcome outcome)
            {
                var task = BoxTask(in outcome);
                if (invocation is StuntInvocation<Task<T>> typed)
                {
                    typed.result = task;
                    return typed;
                }

                return new TypedMethodReturn<Task<T>>(invocation, task);
            }

            public override IMethodReturn CreateReturn(IMethodInvocation invocation, ProceedOutcome outcome, IArgumentCollection arguments)
            {
                var task = BoxTask(in outcome);
                if (invocation is StuntInvocationBase fast && fast.Metadata.OutputIndices.Length == 0 && ReferenceEquals(arguments, fast.Arguments))
                    return new TypedMethodReturn<Task<T>>(fast, task);

                return invocation.CreateValueReturn(task, arguments);
            }

            public override object Fault(Exception exception) => Task.FromException<T>(exception);

            public override object Cancel(CancellationToken cancellationToken) => CanceledTask<T>(cancellationToken);

            [MethodImpl(HotPath.InlineOpt)]
            internal static Task<T> BoxTask(in ProceedOutcome outcome)
            {
                if (outcome.IsCanceled)
                    return CanceledTask<T>(outcome.CancellationToken);
                if (outcome.Exception != null)
                    return Task.FromException<T>(outcome.Exception);
                return Task.FromResult((T)outcome.Value!);
            }
        }

        sealed class ValueTaskAdapter<T> : Adapter
        {
            public static readonly ValueTaskAdapter<T> Instance = new();

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn? TryProceedSyncFast(
                StuntInvocationBase fastInv,
                long started,
                NextHandler next,
                ProceedHandler callback,
                bool canOverwrite)
            {
                if (fastInv is StuntInvocation<ValueTask<T>> inv)
                {
                    var vt = inv.result;
                    T value;
                    try
                    {
                        if (!vt.IsCompletedSuccessfully)
                            return null;
                        value = vt.Result;
                    }
                    catch
                    {
                        return null;
                    }

                    var outcome = ProceedOutcome.Success(Boxed.Box(value), ProceedExtensions.Elapsed(started), null);
                    if (ProceedExtensions.RunSyncCallbackFast(fastInv, next, callback, this, in outcome, canOverwrite, out var decided, out var overwrite) is { } asyncReturn)
                        return asyncReturn;

                    var nextVt = BoxValueTask(in decided);
                    if (overwrite)
                    {
                        inv.result = nextVt;
                        return inv;
                    }

                    return new TypedMethodReturn<ValueTask<T>>(fastInv, nextVt);
                }

                return null;
            }

            [MethodImpl(HotPath.AggressiveOpt)]
            public override UnwrapStatus TryUnwrapCompleted(IMethodReturn result, out object? value, ref UnwrappedOutcome failure)
            {
                ValueTask<T> vt;
                if (result is StuntInvocation<ValueTask<T>> inv)
                {
                    vt = inv.result;
                }
                else if (result is TypedMethodReturn<ValueTask<T>> typed)
                {
                    vt = typed.Value;
                }
                else
                {
                    var raw = result.ReturnValue;
                    if (raw is null)
                    {
                        value = null;
                        return UnwrapStatus.NullAwaitable;
                    }

                    if (raw is not ValueTask<T> castVt)
                    {
                        value = null;
                        failure = UnwrapInvalidCast<ValueTask<T>>(raw);
                        return UnwrapStatus.FailedOrCanceled;
                    }

                    vt = castVt;
                }

                try
                {
                    if (vt.IsCompletedSuccessfully)
                    {
                        value = Boxed.Box(vt.GetAwaiter().GetResult());
                        return UnwrapStatus.Succeeded;
                    }

                    if (vt.IsCompleted)
                    {
                        var canceled = vt.IsCanceled;
                        try
                        {
                            value = Boxed.Box(vt.GetAwaiter().GetResult());
                            return UnwrapStatus.Succeeded;
                        }
                        catch (Exception ex)
                        {
                            var token = canceled && ex is OperationCanceledException oce ? oce.CancellationToken : default;
                            value = null;
                            failure = new UnwrappedOutcome(null, ex, canceled, token);
                            return UnwrapStatus.FailedOrCanceled;
                        }
                    }
                }
                catch (Exception exception)
                {
                    value = null;
                    failure = new UnwrappedOutcome(null, exception, false, default);
                    return UnwrapStatus.FailedOrCanceled;
                }

                value = null;
                return UnwrapStatus.Pending;
            }

            public override ValueTask<UnwrappedOutcome> Unwrap(object instance)
            {
                try
                {
                    var vt = (ValueTask<T>)instance;
                    if (vt.IsCompletedSuccessfully)
                        return new ValueTask<UnwrappedOutcome>(new UnwrappedOutcome(Boxed.Box(vt.GetAwaiter().GetResult()), null, false, default));

                    return UnwrapTaskOfAsync<T>(vt.AsTask());
                }
                catch (Exception exception)
                {
                    return new ValueTask<UnwrappedOutcome>(new UnwrappedOutcome(null, exception, false, default));
                }
            }

            public override object Start(Task<ProceedOutcome> pending)
            {
                if (pending.Status == TaskStatus.RanToCompletion)
                {
                    var result = pending.Result;
                    return BoxValueTask(in result);
                }

                return new ValueTask<T>((Task<T>)TaskAdapter<T>.Instance.Start(pending));
            }

            public override object Complete(ProceedOutcome outcome) => BoxValueTask(in outcome);

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn CreateFastReturn(IMethodInvocation invocation, in ProceedOutcome outcome)
                => new TypedMethodReturn<ValueTask<T>>(invocation, BoxValueTask(in outcome));

            [MethodImpl(HotPath.AggressiveOpt)]
            public override IMethodReturn OverwriteFastReturn(StuntInvocationBase invocation, in ProceedOutcome outcome)
            {
                var vt = BoxValueTask(in outcome);
                if (invocation is StuntInvocation<ValueTask<T>> typed)
                {
                    typed.result = vt;
                    return typed;
                }

                return new TypedMethodReturn<ValueTask<T>>(invocation, vt);
            }

            public override IMethodReturn CreateReturn(IMethodInvocation invocation, ProceedOutcome outcome, IArgumentCollection arguments)
            {
                var vt = BoxValueTask(in outcome);
                if (invocation is StuntInvocationBase fast && fast.Metadata.OutputIndices.Length == 0 && ReferenceEquals(arguments, fast.Arguments))
                    return new TypedMethodReturn<ValueTask<T>>(fast, vt);

                return invocation.CreateValueReturn(vt, arguments);
            }

            public override object Fault(Exception exception) => new ValueTask<T>(Task.FromException<T>(exception));

            public override object Cancel(CancellationToken cancellationToken) => new ValueTask<T>(CanceledTask<T>(cancellationToken));

            [MethodImpl(HotPath.InlineOpt)]
            static ValueTask<T> BoxValueTask(in ProceedOutcome outcome)
                => !outcome.IsCanceled && outcome.Exception == null
                    ? new ValueTask<T>((T)outcome.Value!)
                    : new ValueTask<T>(TaskAdapter<T>.BoxTask(in outcome));
        }
    }
}
