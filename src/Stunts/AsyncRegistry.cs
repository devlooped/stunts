using System;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace Stunts
{
    /// <summary>
    /// Typed adapters that await and rebuild <see cref="Task{TResult}"/> and <see cref="ValueTask{TResult}"/>.
    /// The source generator calls <see cref="Register{T}"/> for every closed awaitable a stunt returns.
    /// </summary>
    public static class AsyncRegistry
    {
        static readonly ConcurrentDictionary<Type, Adapter> adapters = new();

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

        internal static ValueTask<(object? Value, Exception? Error)> Unwrap(Type awaitable, object instance)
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
            readonly Func<object, ValueTask<(object? Value, Exception? Error)>> unwrap;
            readonly Func<Task<ProceedOutcome>, object> start;
            readonly Func<ProceedOutcome, object> complete;
            readonly Func<Exception, object> fault;

            Adapter(
                Func<object, ValueTask<(object? Value, Exception? Error)>> unwrap,
                Func<Task<ProceedOutcome>, object> start,
                Func<ProceedOutcome, object> complete,
                Func<Exception, object> fault)
            {
                this.unwrap = unwrap;
                this.start = start;
                this.complete = complete;
                this.fault = fault;
            }

            public ValueTask<(object? Value, Exception? Error)> Unwrap(object instance) => unwrap(instance);

            public object Start(Task<ProceedOutcome> pending) => start(pending);

            public object Complete(ProceedOutcome outcome) => complete(outcome);

            public object Fault(Exception exception) => fault(exception);

            public static Adapter PlainTask() => new(
                UnwrapTask,
                StartPlainTask,
                static outcome => Box(outcome.Exception),
                static exception => Task.FromException(exception));

            public static Adapter PlainValueTask() => new(
                UnwrapValueTask,
                StartPlainValueTask,
                static outcome => BoxValueTask(outcome.Exception),
                static exception => new ValueTask(Task.FromException(exception)));

            public static Adapter TaskOf<T>() => new(
                UnwrapTaskOf<T>,
                StartTask<T>,
                static outcome => Box<T>(outcome.Value, outcome.Exception),
                static exception => Task.FromException<T>(exception));

            public static Adapter ValueTaskOf<T>() => new(
                UnwrapValueTaskOf<T>,
                StartValueTask<T>,
                static outcome => BoxValueTask<T>(outcome.Value, outcome.Exception),
                static exception => new ValueTask<T>(Task.FromException<T>(exception)));

            static async ValueTask<(object? Value, Exception? Error)> UnwrapTask(object instance)
            {
                try
                {
                    await ((Task)instance).ConfigureAwait(false);
                    return (null, null);
                }
                catch (Exception exception)
                {
                    return (null, exception);
                }
            }

            static async ValueTask<(object? Value, Exception? Error)> UnwrapValueTask(object instance)
            {
                try
                {
                    await ((ValueTask)instance).ConfigureAwait(false);
                    return (null, null);
                }
                catch (Exception exception)
                {
                    return (null, exception);
                }
            }

            static async ValueTask<(object? Value, Exception? Error)> UnwrapTaskOf<T>(object instance)
            {
                try
                {
                    return (await ((Task<T>)instance).ConfigureAwait(false), null);
                }
                catch (Exception exception)
                {
                    return (null, exception);
                }
            }

            static async ValueTask<(object? Value, Exception? Error)> UnwrapValueTaskOf<T>(object instance)
            {
                try
                {
                    return (await ((ValueTask<T>)instance).ConfigureAwait(false), null);
                }
                catch (Exception exception)
                {
                    return (null, exception);
                }
            }

            static object StartPlainTask(Task<ProceedOutcome> pending)
            {
                if (pending.Status == TaskStatus.RanToCompletion)
                    return Box(pending.Result.Exception);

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
                            Complete(source, task.Result.Exception, false);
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
                    ? BoxValueTask(pending.Result.Exception)
                    : new ValueTask((Task)StartPlainTask(pending));

            static object StartTask<T>(Task<ProceedOutcome> pending)
            {
                if (pending.Status == TaskStatus.RanToCompletion)
                    return Box<T>(pending.Result.Value, pending.Result.Exception);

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
                            Complete(source, task.Result.Value, task.Result.Exception);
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
                    ? BoxValueTask<T>(pending.Result.Value, pending.Result.Exception)
                    : new ValueTask<T>((Task<T>)StartTask<T>(pending));

            static object Box(Exception? error)
            {
                if (error is OperationCanceledException canceled && canceled.CancellationToken.IsCancellationRequested)
                    return Task.FromCanceled(canceled.CancellationToken);
                if (error != null)
                    return Task.FromException(error);
                return Task.CompletedTask;
            }

            static object BoxValueTask(Exception? error)
                => error == null ? default(ValueTask) : new ValueTask((Task)Box(error));

            static object Box<T>(object? value, Exception? error)
            {
                if (error is OperationCanceledException canceled && canceled.CancellationToken.IsCancellationRequested)
                    return Task.FromCanceled<T>(canceled.CancellationToken);
                if (error != null)
                    return Task.FromException<T>(error);
                return Task.FromResult((T)value!);
            }

            static object BoxValueTask<T>(object? value, Exception? error)
                => error == null ? new ValueTask<T>((T)value!) : new ValueTask<T>((Task<T>)Box<T>(value, error));

            static void Complete(TaskCompletionSource<bool> source, Exception? error, bool value)
            {
                if (error is OperationCanceledException canceled && canceled.CancellationToken.IsCancellationRequested)
                {
#if NET8_0_OR_GREATER
                    source.TrySetCanceled(canceled.CancellationToken);
#else
                    source.TrySetCanceled();
#endif
                    return;
                }

                if (error != null)
                    source.TrySetException(error);
                else
                    source.TrySetResult(value);
            }

            static void Complete<T>(TaskCompletionSource<T> source, object? value, Exception? error)
            {
                if (error is OperationCanceledException canceled && canceled.CancellationToken.IsCancellationRequested)
                {
#if NET8_0_OR_GREATER
                    source.TrySetCanceled(canceled.CancellationToken);
#else
                    source.TrySetCanceled();
#endif
                    return;
                }

                if (error != null)
                    source.TrySetException(error);
                else
                    source.TrySetResult((T)value!);
            }
        }
    }
}
