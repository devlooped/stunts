---
title: Stunts.Extensions
---

# Stunts.Extensions

```bash
dotnet add package Stunts.Extensions
```

The package adds behaviors for production code: observability, synchronization, caching and
memoization, validation, and guards. It targets .NET 10 (matching [NativeValidation](https://www.nuget.org/packages/NativeValidation))
and is Native AOT compatible.

## Observability

`ObservabilityBehavior` logs each call with an `ILogger`, records its duration in a histogram, and
writes an `Activity` named for the member:

```csharp
using var meter = new Meter("MyApp");

var orders = Stunt.For<IOrders>()
    .AddBehavior(new ObservabilityBehavior(logger, meter))
    .AddBehavior(new TargetBehavior(new Orders()))
    .ToObject();
```

The duration of a `Task` or `ValueTask` member runs until it completes. Each signal names it as
follows:

| Signal | Name | Unit | Tags |
| --- | --- | --- | --- |
| Histogram | `stunts.invocation.duration` | seconds (`s`) | `stunts.type`, `stunts.member`, and `error.type` when the call fails or is canceled |
| Activity | the member name, from the `Stunts` `ActivitySource` (`ObservabilityBehavior.Source`) | | `stunts.type`, `stunts.member`, `stunts.argument.<name>` for each captured argument, and `error.type` when the call fails |
| Log event | `ObservabilityBehavior.StuntInvocation` | milliseconds, in the message | the outcome (`ok`, `error` or `canceled`) and the captured arguments |

`stunts.type` is the full name of the stunt type, `stunts.member` the name of the member and
`error.type` the full name of the exception type. A failed call sets the activity status to
`Error`, a successful one to `Ok`, and a canceled one leaves it unset. A `Task` or `ValueTask` that
ends canceled is a cancellation; a faulted one is a failure, even when its exception is an
`OperationCanceledException`. Successful calls log at `Information`, cancellations at `Warning` and
failures at `Error`, with the exception.

For `IAsyncEnumerable<T>`, each enumeration produces a set of signals. The measurement runs from
`GetAsyncEnumerator` through exhaustion or disposal, including time between items. An early break
is successful if disposal succeeds. An `OperationCanceledException` during enumeration records a
cancellation. The activity is current during producer steps and the consumer retains its own
activity between items. A synchronous failure while obtaining the stream records a call failure immediately.

Argument values, constructor arguments included, are not captured by default: the behavior logs
and tags the member, the duration and the outcome. `WithArguments()` logs and tags every argument
as passed:

```csharp
var behavior = new ObservabilityBehavior(logger, meter).WithArguments();
```

A redactor, passed to the constructor or to `WithRedaction(...)`, captures the arguments and drops
or replaces them before they are logged or tagged; the target still receives the originals. It runs
on every call, the constructor included, so check that an argument exists before dropping or
replacing it:

```csharp
var behavior = new ObservabilityBehavior(logger, meter, (call, arguments) =>
{
    if (call.Arguments.Contains("password"))
        arguments.Drop("password");
    if (call.Arguments.Contains("card"))
        arguments.Replace("card", "****");
});
```

Dropping or replacing a name the call doesn't have throws `ArgumentOutOfRangeException`. An
exception from the redactor reaches the caller before the target runs.

The errors Stunts raises, such as the `NotImplementedException` of a member without an
implementation, name the member and its signature, never argument values. Exceptions thrown by
target implementations and other behaviors are logged as thrown, and their messages may contain any
text, argument values included.

Add this behavior first: one activity and one duration then cover every behavior after it. A failing
logger or listener never changes the outcome of the call: when a listener throws as the activity
starts, the call runs without an activity and is still logged and measured.

## Synchronization

`SynchronizedBehavior` serializes overlapping calls on a stunt:

```csharp
var cache = Stunt.For<ICache>()
    .AddBehavior(new SynchronizedBehavior())
    .AddBehavior(new TargetBehavior(new Cache()))
    .ToObject();
```

Add it first, so the lock covers every behavior after it.

- A `Task` or `ValueTask` member waits for the lock without blocking a thread: it returns its
  awaitable at once and keeps the lock until that awaitable completes, so
  `Task.WhenAll(cache.LoadAsync(a), cache.LoadAsync(b))` runs the loads one after the other. A
  `CancellationToken` argument cancels the wait, and the call then does not run. A call that has to
  wait resumes on a thread-pool thread.
- A synchronous member blocks its thread until the lock is free. So does an awaitable member with
  `ref` or `out`, `ref struct` or pointer parameters, which must run before it returns.
- A member that returns an `IAsyncEnumerable<T>` takes the lock for each step of the enumeration and
  holds nothing while the loop body runs, so
  `await foreach (var x in stunt.ReadAsync()) { await stunt.AckAsync(x); }` neither deadlocks nor
  runs two calls at once.

The lock belongs to the call that holds it, across its awaits, not to a thread. A call back into the
stunt from that call (from the target, before or after an `await`) throws
`InvalidOperationException` instead of deadlocking; for an awaitable member, the awaitable it returns
fails with it. Once the call has completed, a task or continuation it started is a caller like any
other and waits for the lock.

The parameterless constructor gives each stunt its own lock (the builder clones it per stunt), and
`new SynchronizedBehavior(syncRoot)` shares one lock across every behavior constructed with the
same object.

## Caching and memoization

`CacheBehavior` caches invocation results either per stunt instance (memoization) or in an
`IMemoryCache`.

With no cache argument, entries live on the stunt instance and are dropped when the stunt is
collected. `StuntBuilder` clones private memoization per stunt, and even a shared instance isolates
each stunt by target identity:

```csharp
var catalog = Stunt.For<ICatalog>()
    .AddBehavior<CacheBehavior>()
    .AddBehavior(new TargetBehavior(new Catalog()))
    .ToObject();
```

Pass an `IMemoryCache` to share entries across stunts and configure expiration, eviction, or size
limits with `configureEntry`:

```csharp
var catalog = Stunt.For<ICatalog>()
    .AddBehavior(new CacheBehavior(
        memoryCache,
        keySelector: call => $"catalog:{call.Arguments.GetValue(0)}",
        configureEntry: (_, entry) => entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5)))
    .AddBehavior(new TargetBehavior(new Catalog()))
    .ToObject();
```

By default, the key is the invoked member and its argument values, ignoring `CancellationToken`
parameters so per-request tokens do not defeat caching. A custom `keySelector` may return `null`
to skip caching a call.

- `void` methods, non-generic `Task` and `ValueTask` methods, property and event accessors,
  constructors, `ref`/`out` parameters, by-reference returns, and `ref struct` or pointer
  signatures are skipped. Read-only `in` parameters are supported.
- Concurrent callers for the same key share a single execution of the rest of the pipeline
  (stampede protection). Synchronous re-entry for the same key on the computing thread throws
  `InvalidOperationException` instead of deadlocking.
- `Task<T>` and `ValueTask<T>` methods store the unwrapped result. Concurrent callers await the
  in-flight execution without blocking, and cache hits return a completed awaitable of the declared
  kind via `AsyncRegistry` (keeping the behavior valid for Native AOT).
- Async streams and cursors (`IAsyncEnumerable<T>`, `IAsyncEnumerator<T>` and the synchronous
  enumerator interfaces) skip caching, including through `Task<T>` or `ValueTask<T>`.
  A materialized `IEnumerable<T>` remains cacheable.
- Failures stay uncached unless `cacheException` returns `true` for the exception. A canceled call
  is cached only when it returns `true` for its `OperationCanceledException`, and replays as
  canceled. Place
  `CacheBehavior` inside retry attempts so a failed attempt is not cached and a later retry
  success is stored.

## Data annotations

`DataAnnotationsBehavior` rejects a call when a built-in `System.ComponentModel.DataAnnotations`
attribute fails:

```csharp
public interface IAccount
{
    [Required]
    [EmailAddress]
    [Display(Name = "Email address")]
    string Email { get; set; }

    void Rename([Required, StringLength(8, MinimumLength = 2)] string name, [Range(1, 10)] int attempt);
}

var stunt = Stunt.For<IAccount>();
stunt.AddBehavior(new DataAnnotationsBehavior());
IAccount account = stunt.ToObject();

account.Email = "ada@example.com";
```

Property attributes run on the setter. Method and constructor attributes run on the annotated
parameters. Getters are not checked. On a synchronous member, the first failure throws
`ValidationException` on the caller thread; on a `Task` or `ValueTask` member, it returns a faulted
awaitable of the same type containing that `ValidationException` (matching `GuardBehavior`), and
the rest of the pipeline does not run.

The checks come from [NativeValidation](https://www.nuget.org/packages/NativeValidation): a source
generator turns each attribute into a direct call, so the behavior doesn't reflect and stays valid
for Native AOT. A `[StuntGenerator]` factory registers the closed types named at its call sites. A
factory that is not a stunt generator uses `[Validated]` from `Devlooped.DataAnnotations`, and a
closed type no factory call names uses `[assembly: Validate<T>]`.

`CompareAttribute` reads the other property from the instance, which re-enters the pipeline, so a
`SynchronizedBehavior` wrapped outside this one throws on that re-entry.
`CustomValidationAttribute` calls the named static method. Any other `ValidationAttribute`
subclass warns as `NVA001` and is not enforced.

## Guards

`GuardBehavior` runs a predicate over the call: an exception rejects it, null lets it continue.
Use it for validation, null checks and authorization:

```csharp
var stunt = Stunt.For<IOrders>();
stunt.AddBehavior(new GuardBehavior(call =>
    call.MethodBase.Name == nameof(IOrders.Track) && call.Arguments.GetValue(0) is null
        ? new ArgumentNullException("sku")
        : null));
IOrders orders = stunt.ToObject();
```

A synchronous member throws the exception on the caller thread. A `Task` or `ValueTask` member
returns a faulted awaitable of the same type, and the rest of the pipeline does not run. The
constructor is a call too, so a guard added before the stunt is constructed sees it.

## Order

Outer to inner: observability and synchronization go first, so they cover the whole call, followed
by resilience/retries and transactions, then caching, and finally data annotations and guards right
before the target (or place validation ahead of caching to reject invalid arguments before a cache
lookup). Putting `CacheBehavior` inside retries ensures failed attempts are not cached while a
later retry success is.
