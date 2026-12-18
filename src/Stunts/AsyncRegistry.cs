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
            adapters[typeof(Task)] = Adapter.PlainTask();
            adapters[typeof(ValueTask)] = Adapter.PlainValueTask();
        }

        /// <summary>
        /// Registers await and wrap adapters for <see cref="Task{TResult}"/> and <see cref="ValueTask{TResult}"/>.
        /// </summary>
        /// <typeparam name="T">The result type carried by the awaitable.</typeparam>
        [EditorBrowsable(EditorBrowsableState.Never)]
        public static void Register<T>()
        {
            adapters.TryAdd(typeof(Task<T>), Adapter.TaskOf<T>());
            adapters.TryAdd(typeof(ValueTask<T>), Adapter.ValueTaskOf<T>());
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

        [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "RegisterDynamic preserves Register<T> via DynamicDependency and runs only when dynamic code is supported.")]
        [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Reflection runs only when dynamic code is supported.")]
        static Adapter Require(Type awaitable)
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

        sealed class Adapter
        {
            readonly Func<object, ValueTask<UnwrappedOutcome>> unwrap;
            readonly Func<Task<ProceedOutcome>, object> start;
            readonly Func<ProceedOutcome, object> complete;
            readonly Func<Exception, object> fault;
            readonly Func<CancellationToken, object> cancel;

            Adapter(
                Func<object, ValueTask<UnwrappedOutcome>> unwrap,
                Func<Task<ProceedOutcome>, object> start,
                Func<ProceedOutcome, object> complete,
                Func<Exception, object> fault,
                Func<CancellationToken, object> cancel)
            {
                this.unwrap = unwrap;
                this.start = start;
                this.complete = complete;
                this.fault = fault;
                this.cancel = cancel;
            }

            public ValueTask<UnwrappedOutcome> Unwrap(object instance) => unwrap(instance);

            public object Start(Task<ProceedOutcome> pending) => start(pending);

            public object Complete(ProceedOutcome outcome) => complete(outcome);

            public object Fault(Exception exception) => fault(exception);

            public object Cancel(CancellationToken cancellationToken) => cancel(cancellationToken);

            public static Adapter PlainTask() => new(
                UnwrapTask,
                StartPlainTask,
                static outcome => Box(outcome),
                static exception => Task.FromException(exception),
                static token => CanceledTask(token));

            public static Adapter PlainValueTask() => new(
                UnwrapValueTask,
                StartPlainValueTask,
                static outcome => BoxValueTask(outcome),
                static exception => new ValueTask(Task.FromException(exception)),
                static token => new ValueTask(CanceledTask(token)));

            public static Adapter TaskOf<T>() => new(
                UnwrapTaskOf<T>,
                StartTask<T>,
                static outcome => Box<T>(outcome),
                static exception => Task.FromException<T>(exception),
                static token => CanceledTask<T>(token));

            public static Adapter ValueTaskOf<T>() => new(
                UnwrapValueTaskOf<T>,
                StartValueTask<T>,
                static outcome => BoxValueTask<T>(outcome),
                static exception => new ValueTask<T>(Task.FromException<T>(exception)),
                static token => new ValueTask<T>(CanceledTask<T>(token)));

            static async ValueTask<UnwrappedOutcome> UnwrapTask(object instance)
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

            static ValueTask<UnwrappedOutcome> UnwrapValueTask(object instance)
            {
                try
                {
                    var vt = (ValueTask)instance;
                    if (vt.IsCompletedSuccessfully)
                    {
                        vt.GetAwaiter().GetResult();
                        return default;
                    }

                    return UnwrapTask(vt.AsTask());
                }
                catch (Exception exception)
                {
                    return new ValueTask<UnwrappedOutcome>(new UnwrappedOutcome(null, exception, false, default));
                }
            }

            static async ValueTask<UnwrappedOutcome> UnwrapTaskOf<T>(object instance)
            {
                Task<T>? task = null;
                try
                {
                    task = (Task<T>)instance;
                    return new UnwrappedOutcome(await task.ConfigureAwait(false), null, false, default);
                }
                catch (Exception exception)
                {
                    var canceled = task?.IsCanceled == true;
                    var token = canceled && exception is OperationCanceledException oce ? oce.CancellationToken : default;
                    return new UnwrappedOutcome(null, exception, canceled, token);
                }
            }

            static ValueTask<UnwrappedOutcome> UnwrapValueTaskOf<T>(object instance)
            {
                try
                {
                    var vt = (ValueTask<T>)instance;
                    if (vt.IsCompletedSuccessfully)
                        return new ValueTask<UnwrappedOutcome>(new UnwrappedOutcome(vt.GetAwaiter().GetResult(), null, false, default));

                    return UnwrapTaskOf<T>(vt.AsTask());
                }
                catch (Exception exception)
                {
                    return new ValueTask<UnwrappedOutcome>(new UnwrappedOutcome(null, exception, false, default));
                }
            }

            static object StartPlainTask(Task<ProceedOutcome> pending)
            {
                if (pending.Status == TaskStatus.RanToCompletion)
                    return Box(pending.Result);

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
                            Complete(source, task.Result, false);
                    }
                    catch (Exception ex)
                    {
                        source.TrySetException(ex);
                    }
                }, TaskScheduler.Default);
                return source.Task;
            }

            static object StartPlainValueTask(Task<ProceedOutcome> pending)
                => pending.Status == TaskStatus.RanToCompletion
                    ? BoxValueTask(pending.Result)
                    : new ValueTask((Task)StartPlainTask(pending));

            static object StartTask<T>(Task<ProceedOutcome> pending)
            {
                if (pending.Status == TaskStatus.RanToCompletion)
                    return Box<T>(pending.Result);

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
                            Complete(source, task.Result);
                    }
                    catch (Exception ex)
                    {
                        source.TrySetException(ex);
                    }
                }, TaskScheduler.Default);
                return source.Task;
            }

            static object StartValueTask<T>(Task<ProceedOutcome> pending)
                => pending.Status == TaskStatus.RanToCompletion
                    ? BoxValueTask<T>(pending.Result)
                    : new ValueTask<T>((Task<T>)StartTask<T>(pending));

            static Task CanceledTask(CancellationToken token)
            {
                if (token.IsCancellationRequested)
                    return Task.FromCanceled(token);

                var source = new TaskCompletionSource<bool>();
                source.TrySetCanceled();
                return source.Task;
            }

            static Task<T> CanceledTask<T>(CancellationToken token)
            {
                if (token.IsCancellationRequested)
                    return Task.FromCanceled<T>(token);

                var source = new TaskCompletionSource<T>();
                source.TrySetCanceled();
                return source.Task;
            }

            static object Box(ProceedOutcome outcome)
            {
                if (outcome.IsCanceled)
                    return CanceledTask(outcome.CancellationToken);
                if (outcome.Exception != null)
                    return Task.FromException(outcome.Exception);
                return Task.CompletedTask;
            }

            static object BoxValueTask(ProceedOutcome outcome)
                => !outcome.IsCanceled && outcome.Exception == null ? default(ValueTask) : new ValueTask((Task)Box(outcome));

            static object Box<T>(ProceedOutcome outcome)
            {
                if (outcome.IsCanceled)
                    return CanceledTask<T>(outcome.CancellationToken);
                if (outcome.Exception != null)
                    return Task.FromException<T>(outcome.Exception);
                return Task.FromResult((T)outcome.Value!);
            }

            static object BoxValueTask<T>(ProceedOutcome outcome)
                => !outcome.IsCanceled && outcome.Exception == null
                    ? new ValueTask<T>((T)outcome.Value!)
                    : new ValueTask<T>((Task<T>)Box<T>(outcome));

            static void Complete(TaskCompletionSource<bool> source, ProceedOutcome outcome, bool value)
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
                    source.TrySetResult(value);
            }

            static void Complete<T>(TaskCompletionSource<T> source, ProceedOutcome outcome)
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
    }
}
