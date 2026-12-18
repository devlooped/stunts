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

Forwards every call to the same member of another object, or of an object a factory creates on the
first call:

```csharp
var stunt = Stunt.For<ICalculator>()
    .AddBehavior(new RecordingBehavior())
    .AddBehavior(new TargetBehavior(new Calculator()));
```

Constructors, `Equals`, `GetHashCode` and `ToString` go to the rest of the pipeline, and so does
everything when the factory returns null. The target's exceptions propagate unchanged.

## More behaviors

[Stunts.Extensions](extensions.md) adds logging, metrics and tracing, caching, synchronization,
data annotation validation and guards.
