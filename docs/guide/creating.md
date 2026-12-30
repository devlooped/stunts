---
title: Creating stunts
---

# Creating stunts

The `Stunt` class has four entry points:

{.table}
| API | Returns | Use it to |
| --- | --- | --- |
| `Stunt.Of<T>(...)` | `T` | Get a stunt, with no behavior to configure yet. |
| `Stunt.For<T>(...)` | `StuntReference<T>` | Create a stunt and configure its behaviors. |
| `Stunt.Get<T>(T stunt)` | `StuntReference<T>` | Configure a stunt created earlier. |
| `Stunt.Builder()` | `StuntBuilder` | Configure behaviors once, and build many stunts with them. |

## Of, For and Get

`StuntReference<T>` implements `IStunt`, so `AddBehavior` and `InsertBehavior` apply to it and
return it for chaining. `ToObject()` returns the stunt:

```csharp
var stunt = Stunt.For<ICalculator>();
ICalculator calc = stunt.ToObject();

stunt.AddBehavior((call, next) => ...);
```

`Stunt.Of<T>` returns the stunt directly, and `Stunt.Get` gets a reference to it later:

```csharp
ICalculator calc = Stunt.Of<ICalculator>();

Stunt.Get(calc).AddBehavior((call, next) => ...);
```

Behaviors added after the stunt exists change its live pipeline: the next call already sees them.

> [!NOTE]
> `StuntReference<T>` also converts implicitly to `T`, but C# doesn't allow user-defined
> conversions to interfaces, so the conversion only applies to class and delegate stunts.
> `ToObject()` always works. Members called on the reference itself (`ToString`, `Equals`,
> `GetHashCode`) are the reference's, not the stunt's.

## When the stunt is constructed

`Stunt.For<T>` doesn't construct the stunt right away: the first `ToObject()` call does, with
the behaviors added so far already in place. Those behaviors see the constructor call, and virtual
members a base class constructor invokes:

```csharp
public class Greeter
{
    public Greeter() => Seen = Name();
    public string Seen { get; }
    public virtual string Name() => "base";
}

Greeter greeter = Stunt.For<Greeter>()
    .AddBehavior((call, next) => call.MethodBase.Name == nameof(Greeter.Name)
        ? call.CreateValueReturn("stunt")
        : next(call))
    .ToObject();

// greeter.Seen == "stunt"
```

Only the requested stunt gets these behaviors at construction. A stunt created while it is being
constructed, such as a `Stunt.Of<...>()` in a base class constructor or in a behavior factory, uses
the factory that was current before, as it would anywhere else.

## Classes and constructor arguments

A class stunt overrides the virtual and abstract members of its base class. Arguments passed to
`Of`, `For` or `Build` go to the base class constructor with matching parameters:

```csharp
Repository repository = Stunt.Of<Repository>("Server=.;Database=test");
```

The base class can't be sealed (`ST003`) and needs an accessible constructor (`ST006`).
Non-virtual members can't be intercepted: they run as declared.

## Additional interfaces

The `T1` to `T8` type parameters add interfaces to the stunt. A base class, when there is one,
goes first, as in a C# type declaration (`ST001`):

```csharp
var stunt = Stunt.For<Repository, IDisposable>("Server=.;Database=test");
IDisposable disposable = (IDisposable)stunt.ToObject();
```

## Delegates

A delegate stunt is a delegate whose invocations go through the pipeline. The delegate must be the
only type argument (`ST010`). Pass an implementation, and `next` reaches it:

```csharp
var add = Stunt.For<Func<int, int, int>>((x, y) => x + y)
    .AddBehavior((call, next) =>
    {
        call.Arguments.Set(0, 10);
        return next(call);
    })
    .ToObject();

add(1, 2); // 12
```

## The builder

When several stunts need the same behaviors, `Stunt.Builder()` collects them once. Its `Build<T>`
overloads mirror `Stunt.Of<T>` (constructor arguments, delegates, additional interfaces):

```csharp
var builder = Stunt.Builder()
    .AddBehavior(new RecordingBehavior())
    .AddBehavior(new DefaultValueBehavior());

ICalculator calculator = builder.Build<ICalculator>();
IServiceProvider services = builder.Build<IServiceProvider>();
```

`Build` is an extension method, so it needs `using Stunts`. It creates the stunts of the project that
calls it, also with a builder that another project configured.

The behaviors are in the pipeline before each stunt is constructed, so they also intercept virtual
members called from base class constructors. As with `Stunt.For`, only the stunt that `Build` asks
for gets them: stunts created during its construction use the factory that was current before.

Each `Build` call takes a snapshot of the behaviors configured at that point: behaviors added to the
builder afterwards don't reach the stunts already built. The behavior *instances* are shared, so a
single `RecordingBehavior` records the calls of every stunt from that builder. A behavior with state
of its own per stunt is registered as a factory instead, and each stunt gets a new instance:

```csharp
var builder = Stunt.Builder()
    .AddBehavior(() => new RecordingBehavior())        // one recorder per stunt
    .AddBehavior<NotifyPropertyChangeBehavior>()       // the same, for a parameterless constructor
    .InsertBehavior<SynchronizedBehavior>(0);          // insert a per-stunt behavior at index 0
```

Behaviors that implement `ICloneable`, such as `NotifyPropertyChangeBehavior` and
`SynchronizedBehavior`, are cloned for each built stunt even when added as instances.

The builder, and `Stunt.For` before `ToObject()`, keep the factory and run it for each stunt they
create. On a stunt that already exists, and on a hand-written `IStunt` whose `Behaviors` is a plain
`List<IStuntBehavior>`, `AddBehavior` and `InsertBehavior` run the factory right away and add the
behavior it returns.

### Forwarding to an implementation

`Forward` registers an object that built stunts forward their calls to, with a `TargetBehavior`
added after the builder's behaviors. A build forwards to the registration whose type is assignable
to every type it asks for (`T` and `T1` to `T8`), and builds that match none get no target:

```csharp
var builder = Stunt.Builder()
    .AddBehavior(new RecordingBehavior())
    .Forward(new Cache());                  // matched by the runtime type, Cache

ICache cache = builder.Build<ICache>();     // forwards to that Cache instance
IOrders orders = builder.Build<IOrders>();  // Cache isn't an IOrders: no target
```

- `Forward(instance)` is keyed by the runtime type of the instance, so one object serves every
  build it is assignable to, and all those stunts share it.
- `Forward(() => new Cache())` is keyed by the type argument, here `Cache`: the factory doesn't run
  while matching, so type it as the class (or an interface that covers every build it should serve).
  It runs once per built stunt, on the first forwarded call. An existing `Func<T>` variable is
  ambiguous between the two overloads: give the type argument to choose.

The target comes last, so a behavior that answers every call, such as `DefaultValueBehavior`,
keeps calls from reaching it. A null instance or factory throws `ArgumentNullException`, and
registering a type twice throws `InvalidOperationException`. A build that two registrations
match throws `AmbiguousMatchException`.

### Composing mixins

`Mixin<TContract>` registers an interface implementation (or lazy factory) that handles calls
declared on `TContract` and its inherited interfaces, using `MixinBehavior<TContract>`:

```csharp
var account = Stunt.Builder()
    .AddBehavior(new ObservabilityBehavior(logger, meter))
    .Mixin<IAccount>(accountService)
    .Mixin<IAuditable>(() => new AuditService())
    .Build<IAccount, IAuditable>();
```

- `TContract` must be an interface (`ArgumentException` otherwise), and registering the same
  contract twice throws `InvalidOperationException`.
- A lazy factory is not invoked while matching and runs at most once per built stunt, on the first
  matching call.
- **Pipeline order:** builder `Behaviors` run outermost, followed by matched mixins in registration
  order, followed by any matched `Forward` target innermost.
- **Combining `Forward` and `Mixin`:** when a build matches mixins, `Forward` only requires
  assignability to the requested types not already covered by those mixins. If mixins cover every
  requested type, no `Forward` target is attached.

## Visual Basic

`Stunt.vb` has the same API. Two differences come from the language:

- The `Widening` conversion to `T` has the same interface limitation as in C#, so use `ToObject()`.
- VB can't constrain a type parameter to `System.Delegate`, so the delegate overloads of `Of` and
  `For` take any `T`. A call passing a lone `Nothing` is ambiguous: write
  `Stunt.Of(Of IFoo)(New Object() {Nothing})` instead.

```vbnet
Dim stunt = Stunt.For(Of ICalculator)()
Dim calc As ICalculator = stunt.ToObject()

stunt.AddBehavior(New DefaultValueBehavior())
```

Visual Basic projects create stunts at run time, with the Stunts.DynamicProxy package: see
[Compile time and run time](generation.md).
