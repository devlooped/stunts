---
title: Behavior pipeline
---

# Behavior pipeline

Every call to a stunt becomes an `IMethodInvocation` that goes through the stunt's behaviors, in
order. Each behavior that applies to the call can:

- end it with a value, `out` and `ref` values, or an exception;
- change the arguments and call the next behavior;
- call the next behavior and look at, or replace, what it returns.

The first behavior runs outermost. When the last one calls `next`, the call reaches the target with
the arguments the invocation then carries: the member's body for a class member that has one (or the
default implementation of an interface member), the implementation passed to a delegate stunt, and a
`NotImplementedException` otherwise. A constructor is the exception: the base class constructor has
already run with the original arguments.

## Adding behaviors

`AddBehavior` appends a behavior and `InsertBehavior` puts it at an index. Both are extension
methods on `IStunt`, which `StuntReference<T>`, `StuntBuilder` and every stunt implement, and both
return what they were called on. The `AddBehavior<TBehavior>()` and `InsertBehavior<TBehavior>(index)`
forms, which create the behavior with its parameterless constructor, return `IStunt` as extension
methods; `StuntReference<T>` and `StuntBuilder` declare their own, which return them:

```csharp
var stunt = Stunt.For<ICalculator>()
    .AddBehavior(new RecordingBehavior())
    .AddBehavior(new DefaultValueBehavior());

stunt.InsertBehavior(0, (call, next) => next(call), name: "first");
```

The constructor is an invocation too. A behavior added before the stunt is constructed (before the
first `ToObject()` of `Stunt.For`, or on a `StuntBuilder`) sees the constructor call first: its
`MethodBase` is a `ConstructorInfo`, and its arguments are the constructor's, none for an interface
stunt. A behavior that reads arguments or returns a value then needs an `appliesTo`, as in the
examples below, and a `RecordingBehavior` records the constructor as well. Behaviors added after the
stunt exists see only the calls that follow.

![AddBehavior and InsertBehavior overloads](/images/AddInsertBehavior.png)

## Anonymous behaviors

A lambda is a behavior. The optional `appliesTo` limits the calls it sees, and `name` shows up in
the debugger:

```csharp
stunt.AddBehavior(
    (call, next) => call.CreateValueReturn(42),
    appliesTo: call => call.ContractType == typeof(ICalculator) && call.MethodBase.Name == nameof(ICalculator.Add) && call.Arguments.Count == 2,
    name: "Add returns 42");
```

A behavior that doesn't apply is skipped: the call goes to the next one.

## Reusable behaviors

Implement `IStuntBehavior` for a behavior you reuse or that keeps state:

```csharp
public interface IStuntBehavior
{
    bool AppliesTo(IMethodInvocation invocation);
    IMethodReturn Execute(IMethodInvocation invocation, NextHandler next);
}
```

```csharp
public class TraceBehavior : IStuntBehavior
{
    public bool AppliesTo(IMethodInvocation invocation) => true;

    public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
    {
        Console.WriteLine($"-> {invocation}");
        var result = next(invocation);
        Console.WriteLine($"<- {result}");
        return result;
    }
}
```

The `next` parameter is a `NextHandler`. Call `next(invocation)` to run the rest of the pipeline.
You can pass a different invocation or call it more than once. Each call starts with the same
remaining behaviors, even if another behavior edits the pipeline.

## Scoping behaviors

Any behavior—including sealed built-in and extension behaviors—can be scoped to a subset of calls
with `.When(...)` or the `AddBehavior` / `InsertBehavior` overloads that take an `AppliesToHandler`.
The scope predicate runs before the behavior's own `AppliesTo`:

```csharp
var reads = AppliesTo.Methods.And(AppliesTo.Contract<ICatalog>());

var catalog = Stunt.For<ICatalog, IDisposable>()
    .AddBehavior(new CacheBehavior().When(reads))
    .AddBehavior(new RecordingBehavior(), AppliesTo.ExcludingConstructors)
    .ToObject();
```

`AddBehavior` and `InsertBehavior` also accept a behavior factory with an `AppliesToHandler`. On
`StuntBuilder` and before `ToObject()`, the factory stays deferred until the pipeline is seeded,
and `StuntBuilder` still clones `ICloneable` behaviors inside a `.When(...)` wrapper per stunt.
`invocation.SkipBehavior<T>()` continues to match the inner behavior type (for example
`SkipBehavior<CacheBehavior>()`).

`AppliesTo` provides cached predicates over member metadata and `ContractType` (never runtime
argument values), plus `.And`, `.Or`, and `.Not` combinators on `AppliesToHandler`:

{.table}
| Predicate | Matches |
| --- | --- |
| `AppliesTo.Methods` | Regular methods (including generic methods and delegate `Invoke`), excluding constructors and property or event accessors. |
| `AppliesTo.Properties` | Property and indexer getters and setters, including `init` accessors. |
| `AppliesTo.PropertyGetters` | Property and indexer getters. |
| `AppliesTo.PropertySetters` | Property and indexer setters, including `init` accessors. |
| `AppliesTo.Events` | Event `add` and `remove` accessors. |
| `AppliesTo.ExcludingConstructors` | Everything except constructors. |
| `AppliesTo.Awaitables` | Members returning `Task`, `Task<T>`, `ValueTask`, or `ValueTask<T>`. |
| `AppliesTo.AsyncStreams` | Members returning `IAsyncEnumerable<T>`. |
| `AppliesTo.Contract<T>()` | Members whose `ContractType` is `T` or a base interface or class inherited by `T` (excluding `object` unless `T` is `object`). |
| `AppliesTo.Attribute<T>()` | Calls where `T` is defined on the member (including its owning property or event for accessors) or on `ContractType`, with inheritance. |

> [!NOTE]
> Inside a class that implements `IStuntBehavior`, the unqualified name `AppliesTo` refers to
> the interface method `AppliesTo(IMethodInvocation)`. Qualify the static class as
> `Stunts.AppliesTo.Methods` there.

## Failures

`next` never throws. A failed call comes back with `result.Exception` set; return it unchanged to
let it reach the caller. To react to a failure, test `result.Exception` or use
[`Proceed`](#asynchronous-members). This holds on compiled and dynamic stunts, whatever behaviors
sit after yours, for what a behavior, its `AppliesTo` or the member throws:

```csharp
// A fallback that works on every stunt, whatever sits downstream.
stunt.AddBehavior((call, next) =>
{
    var result = next(call);
    return result.Exception is TimeoutException ? call.CreateValueReturn(-1) : result;
});
```

The stunt member throws the exception of the result it gets to its caller. The direct calls are
different: `invocation.CreateInvokeReturn()` and `invocation.Invoke(target)` run the member right
away and throw what it throws.

## The invocation

{.table}
| Member | What it is |
| --- | --- |
| `ContractType` | The interface or class that declares the member, the delegate type for a delegate call, or `null` for a constructor. |
| `MethodBase` | The member called: a method, a property or event accessor, or a constructor. |
| `Arguments` | Read values by name or position with `Get<T>` or `GetNullable<T>`. Change them with `Set` or `SetValue`. |
| `Target` | The stunt that received the call. |
| `Context` | A dictionary the behaviors of one call share. |
| `SkipBehaviors` | Behavior types to skip for this call (`invocation.SkipBehavior<T>()`). |
| `HasImplementation` | Whether the member has a body to run at the end of the pipeline: `false` for an abstract member, an interface member without a default implementation and a delegate stunt without an implementation. |
| `Invoke(target)` | Runs the member on another instance, or its body on the stunt (`NotImplementedException` when it has none), and throws what the member throws. |

Use `ContractType` to distinguish identical signatures on different interfaces. A call through
`ILeft.Run()` reports `typeof(ILeft)`, and one through `IRight.Run()` reports `typeof(IRight)`.
If `IDerived` inherits `Run` from `ILeft`, calling it through `IDerived` still reports `typeof(ILeft)`.
On compiled stunts, `MethodBase.DeclaringType` identifies the generated class.

Parameter definitions are read-only. To copy a value while keeping both parameter names and
output positions, use `args.SetValue("a", args.GetValue("b"))`.

## Ending a call

{.table}
| Call | Ends the call with |
| --- | --- |
| `invocation.CreateValueReturn(value)` | A return value. Overloads take the `out` and `ref` values after it. |
| `invocation.CreateReturn(...)` | No return value (`void`), with the `out` and `ref` values. |
| `invocation.CreateExceptionReturn(exception)` | An exception, thrown to the caller. |
| `invocation.CreateInvokeReturn()` | The member's own body, run now. It throws what the body throws. |
| `next(invocation)` | Whatever the rest of the pipeline returns. |

`CreateValueReturn` and `CreateReturn` take either the writable `ref` and `out` values alone, in
parameter order, or a value for every parameter. With the short form, the other parameters, `in`
ones included, keep the values in `invocation.Arguments`:

```csharp
// bool TryAdd(ref int x, ref int y, out int z)
stunt.AddBehavior(
    (call, next) => call.CreateValueReturn(true, 1, 2, 3),
    call => call.MethodBase.Name == nameof(ICalculator.TryAdd));

// bool TryGet(string key, out int value): the out value alone...
stunt.AddBehavior(
    (call, next) => call.CreateValueReturn(true, 42),
    call => call.MethodBase.Name == nameof(ICache.TryGet));

// ...or every parameter.
stunt.AddBehavior(
    (call, next) => call.CreateValueReturn(true, call.Arguments.GetNullable<string>("key"), 42),
    call => call.MethodBase.Name == nameof(ICache.TryGet));

// A null is passed typed, since a bare null gives the overload no type to infer.
stunt.AddBehavior(
    (call, next) => call.CreateValueReturn(false, default(string?), 0),
    call => call.MethodBase.Name == nameof(ICache.TryGet));
```

A value binds with its static type when that fits the parameter, and otherwise with its run-time
value, so an `object` that holds an `int` (such as what `call.Arguments.GetValue` returns) is a
valid `out int` value, and a run-time value that does not fit throws `ArgumentException`.

## Changing the call

To run the rest of the pipeline, and the member, with other argument values, set them on
`call.Arguments` before calling `next`:

```csharp
// int Add(int x, int y)
stunt.AddBehavior(
    (call, next) =>
    {
        call.Arguments.Set("x", Math.Abs(call.Arguments.Get<int>("x")));
        return next(call);
    },
    call => call.MethodBase.Name == nameof(ICalculator.Add));
```

`next` also takes another `IMethodInvocation`: the behaviors after yours see it, and the member runs
through its `CreateInvokeReturn`. A `MethodInvocation` you construct has no body of the stunt
member to run, so to reach the member with other values change `call.Arguments`, or let
`WithArguments` copy the call: the copy has the arguments you set, keeps the target, the member
body, `ContractType`, `Context` and `SkipBehaviors`, and leaves `call.Arguments` as it was:

```csharp
// Task<Page> GetPageAsync(int pageSize): never more than 50 per page.
stunt.AddBehavior((call, next) =>
    next(call.WithArguments(args => args.Set("pageSize", Math.Min(50, args.Get<int>("pageSize"))))));
```

A behavior that ends the call itself can run the member with another argument collection,
`call.CreateInvokeReturn(arguments)`, which leaves `call.Arguments` unchanged and, as a direct call,
throws what the member throws.

## Replacing the result

To keep what the rest of the pipeline did and change only the return value, call `next` and
`WithReturnValue` on a successful result. The new return keeps the `ref` and `out` outputs and the
`Context` of the result:

```csharp
// bool TryGet(string key, out int value): the same value, and a result that ignores misses.
stunt.AddBehavior(
    (call, next) =>
    {
        var result = next(call);
        return result.Exception is null ? result.WithReturnValue(true) : result;
    },
    call => call.MethodBase.Name == nameof(ICache.TryGet));
```

`WithReturnValue` throws `InvalidOperationException` on a result that has an `Exception`, so
recovering from a failure stays explicit: create the return you want with
`call.CreateValueReturn`. To build a return from other outputs, `call.CreateValueReturn(value,
outputs)` takes them by position, and `result.Outputs` has the writable `ref` and `out` values by
name or position. A member without `ref` or `out` parameters needs none of this:
`call.CreateValueReturn(value)` is enough. For a `Task` or `ValueTask` member, whose result is only
known when it completes, use `Proceed`.

## Asynchronous members

A `Task` or `ValueTask` member returns its awaitable as soon as the next behavior returns, before
it completes. To act on the *result*, call `Proceed`: it runs the rest of the pipeline and hands
the settled outcome to a callback, after awaiting it for asynchronous members. The callback returns
the outcome the caller sees, and can try again:

```csharp
public class RetryOnceBehavior : IStuntBehavior
{
    public bool AppliesTo(IMethodInvocation invocation) => true;

    public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
        => invocation.Proceed(next, async (outcome, again) =>
            outcome.Exception is TimeoutException ? await again() : outcome);
}
```

`ProceedOutcome` has the `Value`, the `Exception` and the `Elapsed` time of the attempt, and
`IsCanceled` (with its `CancellationToken`) when a `Task` or `ValueTask` ended canceled.
`ProceedOutcome.FromCanceled` creates a canceled outcome, while `FromException` always creates a
faulted one, even for an `OperationCanceledException`. A synchronous member runs the callback before
`Proceed` returns, so its callback must complete synchronously. A faulted task stays faulted, with
its original exception, and a canceled one stays canceled. The callback runs once per `Proceed`
call, even when the rest of the pipeline fails or returns something other than the declared
awaitable, which comes as a failed outcome. Each `again()` restores the arguments of the call,
settles into an outcome of its own, and the caller gets the `ref` and `out` values of the attempt
the callback returns. The built-in exception mapping and observability behaviors are written this
way.

### Working around each attempt

`Proceed` runs the first attempt before its callback, so a behavior cannot await anything first: a
rate limiter, a lock, a token. `ProceedAround` hands the callback an `attempt` delegate instead, and
the outcome the callback returns is what the caller sees:

```csharp
public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
    => invocation.ProceedAround(next, async attempt =>
    {
        using var lease = await limiter.AcquireAsync();
        return lease.IsAcquired
            ? await attempt()
            : ProceedOutcome.FromException(new InvalidOperationException("Rate limited."));
    });
```

The callback may call `attempt` zero, one or several times, one after the other, and each call
settles into an outcome of its own: `attempt` never throws. An attempt after the first restores the
arguments the call started with. `attempt(token)` replaces the value of the member's
`CancellationToken` parameter for that attempt, which gives each attempt a timeout of its own; it
changes nothing when the member has none, and fails when it has several. `attempt` stops working
once the callback completes, and an attempt started while another one runs fails.

`SynchronizedBehavior` takes its lock this way (see [Synchronization](extensions.md#synchronization)).
A `Task` or `ValueTask` member returns a new awaitable of the same type at once, which completes
with the outcome of the callback; an exception the callback throws faults it, and an
`OperationCanceledException` cancels it, as in an `async` method. A synchronous member cannot wait:
its callback must complete synchronously, or the call fails with an `InvalidOperationException`.

Some arguments are only valid until the member returns to its caller: `ref` and `out` values,
which reach the caller then, and `ref struct` and pointer arguments. `invocation.CanDefer()` is
`false` for those members: an attempt started after the member returned fails at once, without
running the rest of the pipeline. An attempt started before keeps its `ref` and `out` values, and
the caller gets those of the attempt the callback returns.

### Resilience with Polly

`ProceedAround` is all a [Polly](https://www.pollydocs.org/) `ResiliencePipeline` needs to apply
retries, timeouts, circuit breakers or rate limiters to the calls of a stunt. Polly gives each
attempt a token linked to the caller's, so a timeout cancels the attempt it times out, and it
decides on exceptions, so a failed attempt throws for Polly to see it:

```csharp
public sealed class ResilienceBehavior(ResiliencePipeline pipeline) : IStuntBehavior
{
    public bool AppliesTo(IMethodInvocation invocation) => !invocation.MethodBase.IsConstructor;

    public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
    {
        var caller = invocation.Arguments.Select(x => x.RawValue).OfType<CancellationToken>().FirstOrDefault();

        return invocation.ProceedAround(next, attempt => IsAwaitable(invocation.MethodBase)
            ? pipeline.ExecuteAsync(static (attempt, token) => AttemptAsync(attempt, token), attempt, caller)
            // The attempts of a synchronous member complete synchronously, and so must the pipeline.
            : new(pipeline.Execute(static (attempt, token) => AttemptAsync(attempt, token).GetAwaiter().GetResult(), attempt, caller)));
    }

    static async ValueTask<ProceedOutcome> AttemptAsync(ProceedAttempt attempt, CancellationToken token)
    {
        var outcome = await attempt(token);
        if (outcome.Exception is { } exception)
            ExceptionDispatchInfo.Throw(exception);

        return outcome;
    }

    static bool IsAwaitable(MethodBase method)
        => method is MethodInfo { ReturnType: var type } &&
           (typeof(Task).IsAssignableFrom(type) || type == typeof(ValueTask) ||
            (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(ValueTask<>)));
}
```

The [resilience sample](https://github.com/devlooped/stunts/tree/main/samples/Samples/Resilience)
tests it with retries, per-attempt timeouts and caller cancellation.

## Async streams

On .NET 8 and later, use `call.ProceedStream(next, interceptor)` for members returning
`IAsyncEnumerable<T>`. It acquires the stream once and forwards each enumerator's cancellation
token to the source. An `AsyncStreamInterceptor` can run code before the source starts, transform
items as they are yielded, and inspect the terminal `StreamOutcome`. `AppliesTo.AsyncStreams`
scopes a behavior to these members.

```csharp
sealed class SkipTimeout : AsyncStreamInterceptor
{
    public override ValueTask<StreamOutcome> OnCompletedAsync(IMethodInvocation call, StreamOutcome outcome)
        => new(outcome.Exception is TimeoutException ? outcome.WithException(null) : outcome);
}
```

Each enumeration has its own item count and elapsed time. The same interceptor instance can
serve concurrent enumerations. Pass a `Func<AsyncStreamInterceptor>` to `ProceedStream` to create a
separate interceptor for each `GetAsyncEnumerator` call.

Override `OnMoveNextAsync` or `OnDisposeAsync` to wrap the corresponding source operation.
Each hook calls its continuation once and awaits or returns the result. A thrown exception or
omitted continuation becomes a stream failure. Ambient state set during a hook is available to
the source step. Release any gate acquired by the hook before returning so the consumer can call
another member of the stunt from the loop body.

Completion runs once after exhaustion, failure, cancellation, or
disposal. `IsCompleted` indicates that the source reached its end. It is false when the consumer
breaks out of the loop. `WithException` can replace the exception or clear it and end the stream
cleanly. A synchronous failure while acquiring the sequence remains a failure of the original call.

## Debugging

Behaviors, invocations and their results have concise debugger displays: see [Debugging](debugging.md).
