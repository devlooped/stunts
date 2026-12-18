---
title: Built-in behaviors
---

# Built-in behaviors

The `Stunts` package includes these behaviors. Add them with `AddBehavior`; the order matters,
since the first behavior runs outermost.

## DefaultValueBehavior

Answers every call with default values for the return value and the `out` arguments. Add it last,
to answer what the behaviors before it don't:

```csharp
ICalculator calc = Stunt.For<ICalculator>()
    .AddBehavior(new DefaultValueBehavior())
    .ToObject();
```

The values come from a `DefaultValueProvider`. Besides `default(T)`, it returns completed
`Task` and `ValueTask` instances (with a default result), empty arrays, enumerables and queryables,
and value tuples of defaults. Register a factory for any other type, or replace a built-in one:

```csharp
var defaults = new DefaultValueProvider();
defaults.Register(() => "Hello!");

var greet = Stunt.For<Func<string>>()
    .AddBehavior(new DefaultValueBehavior(defaults))
    .ToObject();

greet(); // "Hello!"
```

A factory for an exact array type, such as `defaults.Register<int[]>(...)`, wins over the default
for the `Array` family, and `Unregister<int[]>()` brings that family default back. `Unregister`
removes a factory, and a subclass can override `GetFallbackDefaultValue` for types with no factory.
On .NET 8 and later, the provider also returns a reusable empty `IAsyncEnumerable<T>`. Register
a closed factory to override it, or unregister `typeof(IAsyncEnumerable<>)` to remove the family default.

## DefaultEqualityBehavior

Implements `Equals` and `GetHashCode` the way `System.Object` does: reference equality and the
object's hash code.

## RecordingBehavior

Keeps every call and its result in `Invocations`. Add it first to record what the caller sees:

```csharp
var recorder = new RecordingBehavior();
var calc = Stunt.For<ICalculator>()
    .AddBehavior(recorder)
    .AddBehavior(new DefaultValueBehavior())
    .ToObject();

calc.Add(2, 3);
Console.WriteLine(recorder); // one line per call, with its result
```

A call that fails synchronously, in the behaviors after it or in the target, is recorded with its
exception as the `Return.Exception`, and the caller gets that exception unchanged.

## ExceptionMappingBehavior

Translates the exceptions thrown by the rest of the pipeline. The map returns a replacement, or null
to leave the exception unchanged:

```csharp
stunt.AddBehavior(new ExceptionMappingBehavior(ex =>
    ex is SqlException sql ? new DataException(sql.Message, sql) : null));
```

Pass `swallow: true` to turn a null result into the `DefaultValueProvider` value instead, and pass
a provider to reuse its custom defaults. A faulted `Task` or `ValueTask` stays a fault of the
returned awaitable, with the mapped exception, even when that exception is an
`OperationCanceledException`. A canceled one stays canceled, unless the map replaces its exception,
which faults it, or `swallow` turns it into a value. Behaviors added before this one are outside the
translated call.

On .NET 8 and later, the behavior also translates exceptions during async enumeration, including
exceptions from disposing the source. With `swallow: true`, a null map result ends the current
enumeration cleanly after any items already yielded. A failure while acquiring the sequence uses
the normal synchronous mapping and defaults.

## NotifyPropertyChangeBehavior

Raises `PropertyChanging` before a property setter runs and `PropertyChanged` after it succeeds.
The stunt implements `INotifyPropertyChanged`, and `INotifyPropertyChanging` for the second event:

```csharp
var stunt = Stunt.For<IPerson, INotifyPropertyChanged, INotifyPropertyChanging>()
    .AddBehavior(new NotifyPropertyChangeBehavior());
```

Assigning the value last written raises nothing; `new NotifyPropertyChangeBehavior(shortCircuitUnchanged: true)`
also skips the setter. The behavior compares values without calling getters, and keeps state per
instance, so the builder clones it for each stunt.

## TargetBehavior

Forwards every call to the same member of another object, of an object a factory creates on the
first call, or of an object chosen per call:

```csharp
var stunt = Stunt.For<ICalculator>()
    .AddBehavior(new RecordingBehavior())
    .AddBehavior(new TargetBehavior(new Calculator()));
```

Constructors, `Equals`, `GetHashCode` and `ToString` declared on `System.Object` go to the rest of
the pipeline, and so does any call when a lazy factory or route selector returns `null`. The
target's exceptions propagate unchanged.

- **Per-call routing (`TargetBehavior.Route`):** picks the target on each invocation, enabling
  atomic hot-swap without replacing the proxy:

  ```csharp
  var routed = Stunt.For<ICatalog>()
      .AddBehavior(TargetBehavior.Route(call => Volatile.Read(ref activeCatalog)))
      .ToObject();
  ```

  Returning `null` from the selector falls through to `next`.
- **Borrowed targets (`TargetBehavior.Borrowed` / `forwardDispose: false`):** forwards normal calls
  while consuming parameterless `IDisposable.Dispose()` and `IAsyncDisposable.DisposeAsync()` as
  completed returns instead of forwarding them to the target (or falling through to `next`), so an
  external owner disposes the target once.
- **Lazy creation and disposal:** disposing a stunt whose lazy `TargetBehavior(Func<object?>)` target
  was never created completes without invoking the factory, and concurrent first use and disposal are
  synchronized so the factory neither leaks nor runs twice.
- **Inspection:** `IsTargetCreated` and `TryGetTarget(out object?)` inspect a fixed or lazy target
  without forcing a lazy factory or invoking a route selector.

A `StuntBuilder` registers a target for every stunt it builds with `Forward`: see
[Forwarding to an implementation](creating.md#forwarding-to-an-implementation).
[Microsoft DI](dependency-injection.md#lifetimes-and-ownership) borrows the decorated service
the same way.

## MixinBehavior&lt;TContract&gt;

Forwards calls declared on an interface `TContract` (and any interface `TContract` inherits) to a
dedicated instance or lazy factory:

```csharp
var stunt = Stunt.For<IAccount, IAuditable>()
    .AddBehavior(new MixinBehavior<IAccount>(accountService))
    .AddBehavior(new MixinBehavior<IAuditable>(() => new AuditService()))
    .ToObject();
```

`TContract` must be an interface. Matching checks `IMethodInvocation.ContractType` without running
lazy factories: inherited interface slots route to the mixin, while derived interface slots,
unrelated interfaces, base class members, constructors, and `System.Object` identity members fall
through to the rest of the pipeline. Compiled stunts dispatch through typed casts with no reflection
(Native AOT safe). `MixinBehavior<TContract>` supports `forwardDispose`, `IsTargetCreated`,
`TryGetTarget(out TContract?)`, and synchronized lazy disposal just like `TargetBehavior`.
`StuntBuilder.Mixin<TContract>` adds it to every stunt a builder builds: see
[Composing mixins](creating.md#composing-mixins).

## More behaviors

[Stunts.Extensions](extensions.md) adds logging, metrics and tracing, caching, synchronization,
data annotation validation and guards.
