# Stunts design notes

## GitHub issues and pull requests

When submitting an issue or pull request, apply the existing repository labels that
describe it. Use `bug` for defects and fixes, `enhancement` for new features and
improvements, `docs` for documentation, `dependencies` for dependency updates, and
`tech debt` for internal cleanup. Add `external` when an external project causes the issue
or the work depends on one. Check the [current labels](https://github.com/devlooped/stunts/labels)
or run `gh label list --repo devlooped/stunts --limit 100` before submitting.

## Releasing

When creating a release (whether stable or beta/alpha/rc/etc), always create as a draft with auto-generated release notes (from .github/release.yml). Backend automation will inject proper Sponsors section and turn it into a published release automatically.

## Behavior configuration API

`ExecuteHandler` takes an invocation and a `NextHandler`. Each `next(call)` runs the remaining
behaviors in the original snapshot for the supplied invocation. A behavior may substitute the
invocation or call the continuation repeatedly.

`next` never throws. `BehaviorPipeline.ExecuteFrom` catches what `AppliesTo`, `Execute` and the
member throw, and returns the missing-implementation `NotImplementedException` too, as
`invocation.CreateExceptionReturn(exception)` with the same instance. The stunt member rethrows
`result.Exception` to its caller (`pipeline.Execute(invocation)` is `Invoke(invocation,
throwOnException: true)`, which keeps the stack with `ExceptionDispatchInfo`). A behavior reacts
to failures by testing `result.Exception` (or with `Proceed`), so `RecordingBehavior` records from
`result.Exception` and catches nothing. The guarantee belongs to `next`: the direct calls
`CreateInvokeReturn()` and `Invoke(target)` throw what the member throws, on compiled and dynamic
stunts alike (the invoker lambda of `DynamicStuntInterceptor` does not catch). `NextNeverThrowsTests`
covers both proxies.

`AddBehavior`/`InsertBehavior` (in `src/Stunts/StuntExtensions.cs`) are generic extension
methods constrained to `IStunt`:

```csharp
public static TStunt AddBehavior<TStunt>(this TStunt stunt, ...) where TStunt : IStunt
```

The constraint makes the API discoverable only on actual stunts (instead of any object), and
the generic type parameter preserves the concrete receiver type so calls can be chained.
The overloads that create the behavior with its parameterless constructor
(`AddBehavior<TBehavior>()` and `InsertBehavior<TBehavior>(index)`) cannot infer `TStunt`, since
`TBehavior` must be given, so as extension methods they take and return `IStunt`.
`StuntReference<T>` and `StuntBuilder` declare instance methods of the same shape that call them
and return the reference or the builder, which keeps chaining on them.

`When` (the `StuntExtensions.When(this IStuntBehavior, AppliesToHandler)` extension) and the `AddBehavior`/`InsertBehavior` overloads
taking `IStuntBehavior` or `Func<IStuntBehavior>` with a required `AppliesToHandler` (omitting `= null`
keeps the existing lambda overloads unambiguous) wrap the behavior in an internal `ScopedBehavior`
(`ICloneable`). Chained `.When` calls flatten onto the underlying behavior and evaluate predicates in
order before calling `inner.AppliesTo`. For factory overloads, the wrapper runs *inside*
`BehaviorFactory`, so deferred factories still defer until pipeline seeding. `ScopedBehavior.Clone()`
recursively clones `ICloneable` inner behaviors (preserving per-stunt state in `StuntBuilder`) and
shares non-cloneable ones. `BehaviorPipeline.ExecuteFrom` checks `SkipBehaviors` against
`ScopedBehavior.Unwrap(candidate).GetType()` only when `MethodInvocation.HasSkipBehaviors` is true,
leaving `SkipBehaviors` unallocated when empty. `BehaviorPipeline.TryGetDirectTarget` intentionally
does not unwrap `ScopedBehavior`, because it has no `IMethodInvocation` to evaluate the scope
predicate: a sole scoped `TargetBehavior` runs through the pipeline.

`AppliesTo` (`src/Stunts/AppliesTo.cs`) provides cached member-metadata predicates and `.And`/`.Or`/`.Not`
extension combinators on `AppliesToHandler`:
- `Methods` matches `MethodInfo` with `!IsSpecialName` (excludes constructors and property/indexer/event accessors).
- `Properties`, `PropertyGetters`, `PropertySetters`, and `Events` match `IsSpecialName` accessors
  by local name after the last `.` (`get_`, `set_` including `init`, `add_`, `remove_`), covering
  indexers and explicit interface implementations on both backends.
- `ExcludingConstructors` matches `!MethodBase.IsConstructor`.
- `Awaitables` delegates to `AsyncRegistry.GetAwaitableType` (`Task`, `Task<T>`, `ValueTask`, `ValueTask<T>`).
- `AsyncStreams` matches `IAsyncEnumerable<T>` returns by metadata (`typeof(IAsyncEnumerable<>)` on
  `NET8_0_OR_GREATER`, namespace and `IAsyncEnumerable`1` name on `netstandard2.0` with no extra dependency).
- `Contract<T>()` matches `ContractType == typeof(T)` or a base interface/class inherited by `T`
  (excluding `typeof(object)` unless `T` is `object`), cached per `T`.
- `Attribute<T>()` checks `MethodBase`, the owning `PropertyInfo`/`EventInfo` (lazily resolved via
  `MethodMetadata.AssociatedMember` from `MethodBase.DeclaringType`, preserved on compiled stunts by
  `CompiledStuntFactory.Register`'s `DynamicallyAccessedMemberTypes.All`), and `ContractType` with
  `inherit: true`, cached per attribute type in `ConditionalWeakTable`.

Known wart: inside a class implementing `IStuntBehavior`, the unqualified name `AppliesTo` binds
to the `IStuntBehavior.AppliesTo(IMethodInvocation)` method, so callers there must qualify static
helpers as `Stunts.AppliesTo.Methods` (while `.And`/`.Or`/`.Not` still resolve as extension methods).
`BehaviorScopingTests` and `Scenarios/BehaviorScoping.cs` cover pipeline semantics and both backends.

## `Stunt.Of` vs `Stunt.For` vs `Stunt.Get`

`src/Stunts.Package/Stunt.cs` is compiled into the consuming projects and is the
`[StuntGenerator]`-annotated factory API. It holds what depends on the project: `Stunt.Create` finds the
factory and the stunts by `typeof(Stunt).Assembly`. `StuntReference<T>` and `StuntBuilder` don't, so they
are types of `Stunts.dll` that projects can share, and `Build` is an extension method in
`StuntBuilderExtensions`, next to `Stunt`:

| API | Returns | Use |
|-----|---------|-----|
| `Stunt.Of<T>(...)` | `T` | Just the stunt, no behavior configuration needed |
| `Stunt.For<T>(...)` | `StuntReference<T>` | Create and configure behaviors |
| `Stunt.Get<T>(T stunt)` | `StuntReference<T>` | Configure an already created stunt |
| `Stunt.Builder()` | `StuntBuilder` | Configure behaviors once, build many stunts |

`StuntReference<T>` implements `IStunt`, so the behavior extension methods apply to it
directly, and exposes the stunt via `ToObject()`.

`Stunt.For<T>` passes a `Lazy<T>`. The stunt is constructed on the first `ToObject()` call
(the implicit conversion calls `ToObject()` too). That call installs the behaviors configured
so far (stored in a pending registration list from `BehaviorPipeline.CreatePending()`, so factory
overloads defer until seeding while live or hand-written `IStunt` lists invoke factories immediately)
with a one-shot `BehaviorPipelineFactory.UseAmbient` scoped to the requested stunt: virtual members
invoked on `this` from a base constructor are intercepted, while any nested stunts created during
construction or factory materialization delegate to the previous ambient/default factory. A reference
builds one stunt, so it calls `BehaviorPipeline.Materialize(behaviors, clone: false)`, which runs
factories but keeps `ICloneable` instances as added (`StuntBuilder` clones them). If no
behaviors were added, the factory already current at that call is used. After construction,
`Behaviors` forwards to the stunt's own pipeline. `Stunt.Get<T>` still wraps an already constructed
instance and forwards `Behaviors` immediately.

An implicit conversion to `T` is also declared, but **C# does not allow user-defined
conversions to interface types**, so it only kicks in for class and delegate stunts. Since most
stunts are interfaces, `ToObject()` is the usage pattern tests and docs should show. This
limitation is why `Stunt.Of<T>` keeps returning `T` instead of the reference type.

Delegate stunts are unwrapped when the instance is materialized: for a delegate `T`, the
generated stunt is the delegate's `Target`.

Every overload creates through the internal `Stunt.Create`, `StuntBuilder` included, so the first
call of either runs the static constructor of `Stunt` that registers the factory of the assembly
(`Stunt.CompiledFactory.cs` or `Stunt.DynamicFactory.cs`). `typeof(Stunt)` alone does not run it.
The constructor arguments are `params object?[]`, as in `IStuntFactory.CreateStunt`.

The VB file (`src/Stunts.Package/Stunt.vb`) mirrors the C# one: `Get`, `Builder` and the
`Of`/`For`/`Build` overloads (including the delegate ones), with two VB-specific notes:

- VB cannot constrain a type parameter to `System.Delegate` (BC32061), so the delegate `Of`/`For`
  overloads are declared as `(Of T)(implementation As T)` without a constraint. Behavior is
  identical (the argument is passed as the single constructor argument), but a call passing a
  lone `Nothing` (e.g. `Stunt.Of(Of IFoo)(Nothing)`) is ambiguous: use
  `Stunt.Of(Of IFoo)(New Object() {Nothing})`. The overload is kept because it's what gives
  lambdas their parameter type inference in `Stunt.Of(Of MyDelegate)(Function(x, y) x + y)`.
- The `Widening` conversion to `T` has the same interface limitation as C# (BC30512 under
  `Option Strict On`), so `ToObject()` is the pattern to show.

There is no VB project in the main solution, so `Phase4CoverageTests.VisualBasicContentFiles_CompileCleanlyWithOptionStrictOn`
validates `Stunt.vb` and `Stunt.DynamicFactory.vb` by compiling them in-process with Roslyn VB under
`Option Strict On` (for both `NET5_0_OR_GREATER` true and false), and `Acceptance.slnx` includes
`Dynamic.Basic`.

Every factory overload (including the `For` and `Build` ones) must carry `[StuntGenerator]`: the source
generator keys off that attribute on the invoked method (instance or static) and uses the call site's
generic type arguments to decide which stunt types to generate.

### Generic wrappers

Every generated stunt is a closed, non-generic type: there are no open generic templates.
A generic method passing its own type parameters to a generator method (e.g.
`static IDictionary<string, T> Make<T>() => Stunt.Of<IDictionary<string, T>>()`) is a *wrapper*
and must itself carry `[StuntGenerator]` (`ST016`, with a code fix adding the attribute).
`StuntClosure` (shared by analyzers and the generator) computes each wrapper's *stunt definitions*: the
stunt types it creates expressed over its own type parameters, flattened through nested wrappers.
Each concrete call site (`Make<int>()`) substitutes its type arguments into the definitions, so only
the combinations actually used are generated. Wrappers cannot use type parameters of a containing
type (`ST017`), be virtual/abstract/interface members (`ST018`), recurse with different type
arguments or chain more than `StuntClosure.MaxDepth` (8) wrappers (`ST019`). Local functions are
supported; their symbols are normalized to the closure's own semantic model, since local function
symbols bound by different models are not equal.

Cross-assembly: each stunt definition records the assembly that calls the leaf `Stunt.Of<T>` at run time
(the internal `Stunt` content class passes `typeof(Stunt).Assembly`). Libraries emit a public
`Stunts.Generated.StuntDefinitions` class whose `[StuntDefinition(docId, assembly)]` methods carry the
stunt definitions of externally visible wrappers as parameter types (trivial forwarding definitions are omitted).
Consumers read them from metadata, generate the closed stunts, and register them under the leaf
assembly's name.

Combinations no call site reveals (e.g. a runtime `Type`) are registered explicitly with
`[assembly: Stunt<T, T1..T8>]` (`StuntAttribute<...>` in `Stunts.dll`). That attribute asks for a
stunt, so only a generator with the default generator attribute reads it. A generator with its
own generator attribute reads the one set with `StuntGenerator.WithRegistrationAttribute`, or none.

`StuntGeneratorTests.CreatesConstructedGenericStuntsFromGenericMethod` and
`ClosesGenericWrappersFromReferencedAssemblies` cover single and cross-assembly closure;
`CodeAnalysis/ST016_UnannotatedGenericWrapper.cs` covers ST016-ST019 and the code fix;
`Scenarios/GenericWrappers.cs` covers nested and repeated arguments, constructors, builders,
delegates, default interface members, records, constraints, arrays, chains, local functions,
and assembly registrations through the real generator.

## `StuntBuilder`

`StuntBuilder` (`src/Stunts/StuntBuilder.cs`) implements `IStunt`, using
`BehaviorPipeline.CreatePending()` so the `AddBehavior`/`InsertBehavior` extension methods
configure deferred registrations on the builder, returning the builder itself for chaining. The
`Build<T>` extension methods of each project mirror `Stunt.Of<T>` one to one (including the delegate one
and the `T1`..`T8` extra interfaces) and pass `Stunt.Create` to the hidden `StuntBuilder.Create`, which
wraps stunt creation in a one-shot `BehaviorPipelineFactory.UseAmbient` that
consumes the seed on the matching stunt before materializing factories and cloning `ICloneable`
instances (`BehaviorPipeline.Materialize(behaviors)`), and delegates any nested stunt
creations to the previous factory.

That's the key difference with `Stunt.Of`: the behaviors are already in the pipeline when the stunt
constructor runs, so they can intercept virtual members invoked from base class constructors
(`ClassProxyTests.VirtualCallDuringConstructionUsesThePipelineFactory` shows the raw ambient-factory
version of the same thing).

A compiled stunt creates its pipeline in its field initializer before the base constructor runs.
`DynamicStuntFactory.CreateStunt` passes the Castle proxy `Type` into `DynamicStuntInterceptor` so
dynamic stunts initialize their pipeline eagerly before the base constructor runs too (with lazy
`Intercept` / `IStunt.Behaviors` initialization retained as a fallback for custom `CreateProxy`
overrides).

`BehaviorPipeline`'s `IEnumerable<IStuntBehavior>` constructor copies the list, so each built
stunt gets a snapshot of the behaviors at build time, while sharing the behavior *instances*
(a single `RecordingBehavior` records all stunts from the builder).

The scenario at `src/Stunts.UnitTests/Scenarios/StuntBuilder.cs` covers all of the above through
the real source generator (it uses the namespace `Stunts.Scenarios.Builders` because a
`StuntBuilder` namespace segment would shadow the type).

### Mixins, dynamic target routing, and target lifecycle

`MixinBehavior<TContract>` (`src/Stunts/MixinBehavior.cs`) requires `TContract` to be an interface
(`ArgumentException` otherwise). `AppliesTo` checks
`invocation.ContractType is { IsInterface: true } contract && contract.IsAssignableFrom(typeof(TContract))`,
so exact and inherited interface slots route to the mixin without instantiating lazy factories, while
derived interface slots, unrelated interfaces, base class members, constructors, and `System.Object`
identity members fall through. Forwarding delegates to `invocation.Invoke(target)` via an internal
`TargetBehavior`, requiring no reflection on compiled stunts (Native AOT safe) and sharing the same
`forwardDispose`, `IsTargetCreated`, `TryGetTarget`, and race-free lazy disposal semantics.
`MixinBehavior<TContract>` is excluded from `BehaviorPipeline.TryGetDirectTarget`, which has no
invocation or `ContractType`.

`StuntBuilder.Mixin<TContract>(instance)` and `Mixin<TContract>(Func<TContract>)` (closed
`Func<IStuntBehavior>` factories, so no reflection is needed) attach mixins whose contract relates to at least one requested type of the
`Build` call (`(requested.IsInterface && requested.IsAssignableFrom(contract)) || contract.IsAssignableFrom(requested)`).
Pipeline order is deterministic: builder `Behaviors` outermost, then matched mixins in registration
order, then a matched `Forward` `TargetBehavior` innermost. When `Forward` is combined with mixins,
`Forward` only requires assignability to requested types not already covered by a matched mixin
(`requested.IsInterface && requested.IsAssignableFrom(mixin.ContractType)`), and skips matching
altogether when mixins cover every requested type.

`TargetBehavior` (`src/Stunts/TargetBehavior.cs`) supports:
- `TargetBehavior.Route(Func<IMethodInvocation, object?>, bool forwardDispose = true)`: selects the
  target per call (hot-swap). A `null` result falls through to `next(invocation)`. Excluded from
  `BehaviorPipeline.TryGetDirectTarget` (fixed and lazy targets keep the fast path).
- `IsTargetCreated` and `TryGetTarget(out object?)`: lock-free inspection of fixed or lazy targets
  without invoking a lazy factory or route selector (`TryGetTarget` returns `true` only when created
  and non-null; `IsTargetCreated` is `true` once a lazy factory has completed even if it returned
  `null`, and `false` for routed or disposed-before-creation behaviors).
- `forwardDispose: false` and `TargetBehavior.Borrowed(target|factory)`: forwards normal calls while
  consuming parameterless `IDisposable.Dispose()` (`CreateReturn()`) and `IAsyncDisposable.DisposeAsync()`
  (`CreateValueReturn(default(ValueTask), invocation.Arguments)`), matching both implicit and explicit
  interface method names and checking `ContractType` assignability (using `FullName` on
  `netstandard2.0` where `System.IAsyncDisposable` is not in the reference assembly) without swallowing
  non-`IDisposable` `Dispose()` methods or parameterized `Dispose(bool)`.
- Synchronized lazy creation and disposal: a lazy `TargetBehavior` serializes creation and disposal
  under a private gate (with re-entrancy detection). Disposing before first use marks the behavior
  disposed and completes without invoking the factory; subsequent calls throw `ObjectDisposedException`
  instead of leaking a new instance, while a race where first use wins guarantees disposal forwards to
  the single created instance.

`TargetBehaviorTests`, `MixinBehaviorTests`, `Scenarios/MixinsAndTargets.cs` (covering both compiled
and `DynamicStuntFactory`), and `Phase4CoverageTests.VisualBasicContentFiles_CompileCleanlyWithOptionStrictOn`
cover the runtime, builder, and VB contracts.

## Synchronization

`SynchronizedBehavior` (`src/Stunts.Extensions`) holds a `Gate`: a `SemaphoreSlim(1, 1)` and an
`AsyncLocal<Lease?>` of its own, so stunts with different gates never see each other's leases. The
parameterless constructor makes a private gate and `Clone()` a fresh one; `new SynchronizedBehavior(syncRoot)`
takes the gate of a `ConditionalWeakTable` keyed by the object, which `Clone()` keeps.

The holder of the gate is the asynchronous flow of the call: the call that acquires it sets a new active
`Lease` in the `AsyncLocal`, and the release deactivates the lease before it releases the semaphore. A call
whose flow sees an active lease of the same gate is re-entrant (a callback from the target or the constructor,
before or after an `await`) and fails with `InvalidOperationException` (`CreateExceptionReturn` for a
synchronous member, `AsyncRegistry.FromException` for an awaitable one) instead of deadlocking. A flow that
outlives the call (a `Task.Run` or a continuation started inside) carries an inactive lease and waits like any
caller. A continuation that runs before the release, such as one the target attached to the task it returns,
is still in the holder's flow. The lease never reaches the caller: the synchronous path restores the outer
`AsyncLocal` value in a `finally` before `Execute` returns, and the asynchronous paths set it inside async
methods, whose context changes the runtime undoes when they return or suspend.

- `Task`/`ValueTask` members whose `CanDefer()` holds go through `ProceedAround`: `WaitAsync` (ended by the
  member's `CancellationToken` arguments, which cancel the call without running it), then one attempt, then
  the release in a `finally`. When the gate is free, the attempt runs on the caller's thread before the member
  returns; a call that waits returns its awaitable at once and resumes on a thread-pool thread, so overlapping
  calls from one thread queue instead of blocking it.
- Synchronous members, and awaitable members that cannot defer (their arguments are only valid until they
  return), block in `Wait()`. The latter run through `Proceed` and keep the gate until the awaitable settles.
- `IAsyncEnumerable<T>` members hold the gate (blocking) while the stream is created, then `ProceedStream` with
  one `StreamSteps` interceptor per enumeration takes it for each `OnMoveNextAsync` (honoring the token of
  `GetAsyncEnumerator`) and `OnDisposeAsync` (not cancelable, so the source is always disposed). Nothing is held
  between steps, so the consumer can call the stunt from its `await foreach` body.

`Scenarios/SynchronizedBehavior.cs` covers it on compiled and dynamic stunts, with signals rather than
delays wherever the outcome is deterministic.

## Microsoft dependency injection

`Stunts.DependencyInjection` (`src/Stunts.DependencyInjection`) targets netstandard2.0 and net8.0
with `Microsoft.Extensions.DependencyInjection.Abstractions` 8.0.0, and does not depend on
`Stunts.Extensions`. It has no generator of its own: `Decorate<TService>`, `DecorateKeyed<TService>`
and `AddStunt<TService>` carry `[StuntGenerator]`, and the package emits no `StuntDefinitions`, so
`StuntClosure.FromMetadata` reads each as a leaf whose definition is `TService` under the assembly
name `Stunts.DependencyInjection`. The consumer's generator emits the stunt of each `TService` it
passes and registers it under that name, which is where `StuntDecoration` looks it up (the
implementation is never proxied, so it can be sealed or internal).

`StuntDecoration` finds the stunt with `CompiledStuntFactory.TryCreateStunt`, which returns false
only when no registration exists (after a miss it runs the module constructor of the requesting
assembly and looks again, as `CreateStunt` does) and lets construction failures propagate. It tries the
`Stunts.DependencyInjection` name, then the assembly of `TService` and the entry assembly (for
`[assembly: Stunt<T>]`), then an `IStuntFactory` registered in the container, then
`StuntFactory.Dynamic` (see "Native AOT"). It never reads `StuntFactory.Default`, whose registration
depends on the `Stunt` class having run.

`Decorate` and `DecorateKeyed` take interface and delegate services only, since a class stunt runs
its non-virtual members on itself. They replace every closed descriptor of the exact service type and
key in place (open generic descriptors never match; no match throws), so repeating a decoration wraps
the previous stunts. Each replaced descriptor is registered again as `object` under a private sentinel
key, with its lifetime, so the container still creates and disposes the decorated service, and an
instance given at registration stays external. A keyed factory receives the original key. A type
with a `[ServiceKey]` constructor parameter is activated by `Activate`, which selects the constructor
as the container does and binds the key by position, since the container would inject the sentinel
and `ActivatorUtilities` gives an explicit argument to the first compatible parameter.

`StuntDecoration.Create` materializes `Behaviors` per service (`BehaviorPipeline.Materialize`
clones `ICloneable` instances and runs factories), resolves the provider-based registrations, and
appends `TargetBehavior.Borrowed(inner)`, which forwards and consumes parameterless
`Dispose`/`DisposeAsync`, so the container disposes the inner service once. `AddStunt` appends
`TargetBehavior.Route(_ => null, forwardDispose: false)` instead, which completes disposal that no
behavior handled and passes every other call on. `src/Acceptance/DependencyInjection`, `Dynamic`,
`Dynamic.Basic` and `CompiledAot` cover it from the packed packages.

## Caching and memoization

`CacheBehavior` (`src/Stunts.Extensions`) unifies per-stunt memoization and `IMemoryCache`-backed
caching, following `SynchronizedBehavior`'s private-vs-shared pattern. Without an `IMemoryCache`,
entries and in-flight trackers live in a `ConditionalWeakTable<object, MemoStore>` keyed by
`invocation.Target` (so dropping a stunt drops its entries and even a shared instance isolates
stunts), and `Clone()` creates a fresh store for `StuntBuilder`. With an `IMemoryCache`, entries
write directly to that cache (with optional `configureEntry`), `Clone()` keeps the shared cache,
and concurrent stampede trackers are shared per `IMemoryCache` via `ConditionalWeakTable`.

`AppliesTo` skips constructors, `IsSpecialName` members, `void`, non-generic `Task`/`ValueTask`,
`ref`/`out` parameters (allowing read-only `in` parameters), by-ref returns, and `ref struct` or
pointer signatures. The default key is `(MethodBase, argument values)` excluding
`CancellationToken` parameters; a custom `keySelector` returning `null` bypasses caching.
Concurrent callers coalesce on a per-key `TaskCompletionSource<ProceedOutcome>` (sync callers block
with same-thread re-entrancy detection; async callers join non-blockingly via
`AsyncRegistry.Start`). `Task<T>` and `ValueTask<T>` cache the unwrapped value and materialize
completed awaitables via `AsyncRegistry.FromOutcome`. Failures and cancellations stay uncached unless
`cacheException` returns `true`, storing a private `CachedException` wrapper (a cached cancellation
replays as canceled) so normal values (including `null` and `Exception` return values) stay raw in
`IMemoryCache`.
`CacheBehaviorTests` covers the pipeline and concurrency matrix; `Scenarios/CacheBehavior.cs`
covers generated stunts end to end.

## Async streams

`ProceedStream` calls `next` once, preserves its outputs, and passes through synchronous
failures and null streams. Each enumerator gets a typed async iterator and forwards its
cancellation token. The terminal interceptor runs once after exhaustion, failure or disposal,
even if the consumer never advances the enumerator. If both iteration and disposal fail, the
first exception is reported. `StreamOutcome.WithException` replaces or clears the failure.
The factory overload creates an interceptor at each `GetAsyncEnumerator` for per-enumeration
state. `OnMoveNextAsync` and `OnDisposeAsync` wrap the actual source step through a continuation
cached on the enumerator. Each hook calls its continuation once and awaits or returns the
pending result. Hook failures, including omission of the continuation, settle as stream failures.
The async iterator keeps ambient changes from leaking into the consumer's loop body.

Both emitters check for `RegisterStream<T>()` in the consumer compilation, so a legacy consumer
with an async-interface polyfill can compile against the `netstandard2.0` runtime.
`StuntFingerprint` records this capability. The emitters register typed adapters and a cached
empty stream default for Native AOT. JIT and dynamic stunts can create adapters on demand.
`CacheBehavior` skips stream and cursor returns, including wrapped awaitable results.
`ExceptionMappingBehavior` translates enumeration failures and ends a swallowed stream after
the items already delivered. `Scenarios/AsyncStreams.cs` covers both backends.

## Data annotations

`DataAnnotationsBehavior` (`src/Stunts.Extensions`) rejects a call when a built-in
`System.ComponentModel.DataAnnotations` validation attribute fails. The checks, the registry,
and the source generator come from `NativeValidation` (which targets `net10.0`, so
`Stunts.Extensions` targets `net10.0` as well). Property attributes run on the setter. Method and
constructor attributes run on the annotated parameters. Getters are not checked. On a synchronous
member, the first failure throws `ValidationException` on the caller thread; on a `Task` or
`ValueTask` member, it returns a faulted awaitable of the same type via `AsyncRegistry` (matching
`GuardBehavior`), and the rest of the pipeline does not run.

`StuntGeneratorAttribute` derives from `ValidationAttribute`, so the generator treats a generic
`[StuntGenerator]` method as a validated factory and registers the closed types that call names.
A factory that is not a stunt generator uses
`Devlooped.DataAnnotations.ValidatedAttribute`. `[assembly: Validate<T>]` registers a closed
type no factory call names. `Stunts.Extensions.targets` adds `$(NativeValidatorAnalyzer)` for consumers,
because the annotated types live in the consuming compilation.

`CompareAttribute` reads the other property from the instance, which re-enters the pipeline.
`Scenarios/DataAnnotationsBehavior.cs` covers the behavior through the package generator.

## Guards

`GuardBehavior` (`src/Stunts.Extensions`) takes `Func<IMethodInvocation, Exception?>`. The predicate
does not receive `next`. Null calls `next`. Any other result fails the invocation, and `next`
is not called.

A synchronous member returns that exception through `CreateExceptionReturn`, so the stunt throws
it on the caller thread. A `Task` or `ValueTask` member returns a faulted awaitable of the same
type before the target runs, including when the predicate returns `OperationCanceledException`.
The fault is built by `AsyncRegistry.GetAwaitableType` and `FromException` from the adapters the
source generator registers, which keeps the behavior valid for Native AOT. The constructor is an
invocation too, and a behavior added before `ToObject()` sees it. `GuardBehaviorTests` covers the
pipeline return shape.
`Scenarios/GuardBehavior.cs` covers the caller through the real generator.

## Observability

`ObservabilityBehavior` (`src/Stunts.Extensions`) calls `next` once through `Proceed`. Its telemetry
names are part of the 1.0 API. The histogram `stunts.invocation.duration` records seconds (unit `s`)
with the tags `stunts.type`, `stunts.member` and, when the call fails or is canceled, `error.type`
(the full name of the exception type). The activity, named for the member, has `stunts.type`,
`stunts.member`, `stunts.argument.<name>` for each captured argument the redaction keeps and, on failure,
`error.type`; a canceled call (`ProceedOutcome.IsCanceled`) leaves its status unset and has no `error.type`
(whereas a faulted `OperationCanceledException` task records `error`). The log event
(`StuntInvocation`) keeps its message, with the outcome (`ok`, `error`, `canceled`) and the duration in
milliseconds. Argument capture is opt-in: default constructors omit argument values; `.WithArguments()`
captures all arguments, and passing a redactor or `.WithRedaction(...)` captures projected arguments.
Library `NotImplementedException` messages format member signatures without argument values. `docs/guide/extensions.md` lists the same names.

Each stream enumeration emits the same signals from `GetAsyncEnumerator` through completion
or disposal. The stream observation sets its activity in the step hooks and the consumer retains its
activity between items. Early disposal records success unless disposal fails. A synchronous
stream-creation failure records a call failure immediately.

## Runtime API shape

The runtime types not meant as bases are sealed: `MethodInvocation`, `ArgumentCollection`,
`BehaviorPipeline`, the built-in behaviors, `RecordedInvocation`, `Ref<T>`, `PointerRef`,
`SpanRef<T>`, `ReadOnlySpanRef<T>`, and the records `MethodReturn`, `Argument<T>` and `ObjectArgument`,
which keep their `init` setters so a behavior can change them. `Ref` is abstract with a
`private protected` constructor. `CompiledStuntFactory` (Moq derives from it), `DefaultValueProvider`,
`StructRef`, `StructRef<T>` and `StuntGeneratorAttribute` stay unsealed. The record `Argument` is
unsealed but closed to other assemblies: its constructor, `CheckValue` and `AcceptsSignatureRef` are
`private protected`, and so is the abstract `Closed()` that `Argument<T>` and `ObjectArgument` implement
(its copy constructor stays `protected`, as records require).

The constructors, `Invalidate` and `ref T Value` of the ref-struct holders (`StructRef<T>`,
`SpanRef<T>`, `ReadOnlySpanRef<T>`) are `[EditorBrowsable(Never)]`: generated code constructs them, so
they are binary compatible through 1.x but outside the source promise (`docs/guide/compatibility.md`).
Their XML documentation states the contract: a holder is valid only while its invocation runs, and a
use after `Invalidate` throws `InvalidOperationException`. `PointerRef` stays a source contract for
behaviors that supply pointer returns or `out` values. `Ref.Create(Type, object?)` returns `Ref`.

`IMethodInvocation.ContractType` identifies the declaring interface or class, the delegate type for
a delegate, and is null for constructors. Generated methods register `member.ContainingType` with
`MethodInvocation.WithContract` when caching their `MethodBase`. The syntax path carries it in
`Annotations.ContractKind` separately from the forwarding cast, which can use a derived class.
`MethodMetadata` inherits the registration from a generic method definition and otherwise defaults
to `DeclaringType`, which Castle supplies directly except for delegate mixins.
`Scenarios/ContractType.cs` checks both generation paths and Castle.

`HasImplementation` is `false` when the stunt has no body for the member: an abstract member, an
interface member without a default implementation, a delegate stunt without an implementation.
Its invoker may still run the member on another instance (`Invoke(target)`, which `TargetBehavior`
uses). The generator then creates the invocation with the constructor that takes `hasImplementation`
(the `Create` overloads have no such parameter), with `ArgumentCollection.Create(method.GetParameters(), ...)`.
`DynamicStuntInterceptor` reads `MethodInfo.IsAbstract` and forwards to another instance by reflection.

`ArgumentCollection.Parameters` exposes a read-only list. Public entry points copy caller-owned
arrays. Internal factories share the list cached by `MethodMetadata`. Both indexers are read-only.
`Set<T>` delegates to `SetValue` so edits preserve parameter identity. Setting an unknown name throws
`KeyNotFoundException`, and an index outside them `ArgumentOutOfRangeException`. An argument count
that does not match the method throws `TargetParameterCountException` (`MethodInvocation`,
`MethodReturn`, `ArgumentCollection.Create`); `MethodInvocationExtensions.CreateValueReturn` and
`CreateReturn` accept either the full parameter count or the writable `ref`/`out` output count
(filling input and `in` slots from `invocation.Arguments`). `MethodInvocation.CreateInvokeReturn`
with substituted arguments shares `Context`, `SkipBehaviors`, `implementation`, and
`HasImplementation` without mutating the original arguments. `MethodInvocation.CreateValueReturn(object?,
IArgumentCollection)` throws `ArgumentNullException` on a null collection (an instance method hides the
extensions, so `call.CreateValueReturn(false, null)` binds to it); its message names `call.Arguments`
and a typed null such as `default(string?)`. The generic `CreateValueReturn`/`CreateReturn` overloads
bind each value with the internal `Argument.Bind<T>`: a typed `Argument<T>` when `T` fits the
parameter, otherwise an `ObjectArgument` that checks the run-time value. `MethodReturn.Outputs` uses
`MethodMetadata.OutputIndices` (writable `ref`/`out`, without `in`), and the write-back of
`DynamicStuntInterceptor` iterates it by `Parameter.Position`. `Get<T>` throws
`ArgumentNullException` on a null value on both proxies (its typed
`Argument<T>` fast path included), and generated code reads every argument with `GetNullable<T>`.
`ValueNotCompatible` takes the parameter name and type names, never the value. `DefaultValueProvider`
resolves exact array type registrations before the `Array` family fallback.

`Proceed` hands its callback one `ProceedOutcome` per attempt: a value, a failure, or a cancellation
(`IsCanceled`, with its `CancellationToken`), so a canceled awaitable is not confused with a faulted
`OperationCanceledException`. It settles every call, so the callback runs exactly once: a return
that is not the declared awaitable (null or another type) and a `ValueTask` adapter that throws
become failure outcomes (`InvalidOperationException` for a null awaitable), with the casts and
unwrapping of `AsyncRegistry` and `ProceedExtensions.FinishAsync` inside the `try`. `again` restores
the input arguments before calling `next` once more and settles into its own outcome. The return is
built from the outcome the callback selects: on an awaitable member, `CreateExceptionReturn` only
for an unrecovered synchronous failure of the first attempt, and a materialized awaitable after a
retry or a replaced outcome. The caller gets the outputs of the selected attempt, merged by
`Parameter.Position`. `AsyncRegistry.FromOutcome` recreates the declared awaitable as completed,
faulted or canceled, and `ProceedOutcome.FromCanceled` builds a cancellation. The catch in
`ProceedExtensions.InvokeNext` stays, since `Proceed` takes any `NextHandler`.

`IMethodReturn.WithReturnValue` (`MethodReturnExtensions`) replaces the value through the `with`
of the `MethodReturn` record, which keeps `Outputs` and the invocation behind `Context`; it throws
`InvalidOperationException` when `Exception` is set and `NotSupportedException` for another
`IMethodReturn` implementation. `IMethodInvocation.WithArguments` (`MethodInvocationExtensions`)
copies the argument slots (`ArgumentCollection.CopyOf`), runs `configure` on the copy and returns
`MethodInvocation.WithArguments(copy)`, the same private copy constructor `CreateInvokeReturn` uses
with substituted arguments: it shares the target, the member invoker, `ContractType`, `HasImplementation`,
`Context` and `SkipBehaviors` through the invocation itself, so state added there is carried without a change
in the helper. It throws `NotSupportedException` for another `IMethodInvocation` implementation.
`Scenarios/InvocationErgonomics.cs` and `Castle/InvocationErgonomicsTests.cs` cover both backends.

`ProceedAround` (`AroundCall` in `ProceedExtensions.cs`) runs no attempt itself: it hands its callback a
`ProceedAttempt`, so a behavior can await before the first attempt. It shares the settlement of
`Proceed` (`InvokeNext`, `ArgumentsOf`, `ToOutcome`, `AsyncRegistry.Start`/`FromOutcome`), with the
same guarantees: one `ProceedOutcome` per attempt, cancellation apart from a faulted
`OperationCanceledException`, the outputs of the selected attempt (or of the last attempt that ran)
for the caller, and the unrecovered synchronous failure of a single attempt thrown as is when the
callback completes synchronously. Attempts
run one at a time (an overlapping one fails), each after the first restores the inputs of the call,
and a non-null token replaces the only `CancellationToken` parameter (`MethodMetadata.CancellationTokenIndex`;
none is a no-op, several fail). `attempt` never throws: what cannot run settles as a failed outcome
with an `InvalidOperationException`. It closes when the callback completes. An attempt is eager
while it runs on the thread that `Execute` has the callback on the stack of (`eagerThread`); a later
one runs only for a `Task`/`ValueTask` member whose `CanDefer()` holds, so a synchronous member whose
callback suspends fails at once (and its suspended callback cannot run the member), and a member
with a `MethodMetadata.DeferBlocker` (writable `ref`/`out`, `ref struct`, pointer or function
pointer parameters, by-ref, pointer or `ref struct` returns) fails before any argument or holder is
touched. An exception the callback throws faults the awaitable (an `OperationCanceledException`
cancels it, as in an `async` method). `CanDefer` is an extension method on `IMethodInvocation`
derived from `MethodBase`, so implementers of the interface write nothing. `ProceedAroundTests`
covers the matrix on compiled and dynamic stunts (holders on compiled ones only, since Castle
cannot intercept `ref struct` parameters), and `samples/Samples/Resilience` builds a Polly
`ResiliencePipeline` behavior on it; no `src` package depends on Polly.

## Test usage pattern

Tests create the reference, configure behaviors on it, and assign the stunt to an explicitly
typed local so the invoked type is obvious. Behaviors added before `ToObject()` are in place
during construction; behaviors added after still modify the live pipeline:

```csharp
var stunt = Stunt.For<ICalculator>();
ICalculator calculator = stunt.ToObject();

stunt.AddBehavior(new DefaultValueBehavior());

Assert.Equal(0, calculator.Add(1, 2));
```

Note that calling members on the reference itself would target `StuntReference<T>` (for
`ToString`, `GetHashCode` and `Equals`), not the stunt.

## Building, formatting, and testing

- **Build**: `dotnet build`. The build runs in parallel, since the .NET 11 SDK passes `-maxcpucount`,
  which wins over the `-m:1` of `Directory.Build.rsp`. That is safe while each project builds in one
  configuration: a global property on a project reference (`AdditionalProperties`) builds the project
  and all it references again, into the same `obj`, and fails with file locks (`CS2012`). NuGetizer
  passes a reference's `PackFolder` to `GetPackageContents` alone, which is how `Stunts.Package` packs
  the generator as a tool. The `Stunts` and `Stunts.CodeAnalysis` assemblies are also
  consumed as analyzers by other projects in the solution, so a full build may fail the same way
  when an IDE has the solution open. Close the IDE, and if needed run
  `dotnet build-server shutdown` and build with `/p:UseSharedCompilation=false`.
- **Test**: `dnx --yes retest` (or `dnx --yes retest -- --no-build` after building). Tests use
  xUnit in `src/Stunts.UnitTests`.
- **Format**: CI enforces `.editorconfig` rules via `dotnet format whitespace` and
  `dotnet format style`. Always verify before committing:
  - `dotnet format whitespace --verify-no-changes --exclude ~/.nuget` (or `$env:USERPROFILE\.nuget` on Windows)
  - `dotnet format style --verify-no-changes --exclude ~/.nuget`
- **Code style** (`.editorconfig`): 4 spaces for C#, 2 spaces for XML/YAML/JSON, LF line endings,
  `System.*` `using` directives first, language keywords over framework type names (`int` over
  `Int32`), `var` when the type is apparent, and omit default visibility modifiers (no explicit
  `internal` on top-level classes or `private` on fields).
- **Documenting work**: keep `AGENTS.md` updated for design and architecture changes, and update
  `readme.md` and `docs/guide/` for user-facing features, diagnostics, and properties.

### API baselines

The public API of `Stunts`, `Stunts.DependencyInjection`, `Stunts.Extensions`, `Stunts.DynamicProxy`, `Stunts.CompiledProxy`
and `Stunts.CodeAnalysis` is recorded by `Microsoft.CodeAnalysis.PublicApiAnalyzers`
(`PrivateAssets="all"`, so no package depends on it; `Stunts.CompiledProxy.targets` takes its
version from `PublicApiAnalyzersVersion`, since that project does not manage versions centrally).
`PublicAPI.Shipped.txt` is the 1.0 surface, with `#nullable enable`. A public change goes into
`PublicAPI.Unshipped.txt` (the code fix of `RS0016` writes it, or
`dotnet format analyzers <project> --diagnostics RS0016 --severity info`), and its lines move to
the shipped file when the release ships. `src/.globalconfig` makes `RS0016`, `RS0017`, `RS0036`
and `RS0037` errors: global, because `RS0017` is reported on the baseline, which `.editorconfig`
sections do not match.

`Stunts` keeps what its target frameworks share at the project root and what differs in
`PublicAPI/$(TargetFramework)`: the ref-struct holders of `net9.0`, and the clone methods of the
`Argument` records, which `netstandard2.0` declares without covariant returns. The analyzer
writes `ref T` returns without `ref`, so it does not see that change.

`Stunts.CodeAnalysis` tracks its descriptors in `AnalyzerReleases.Shipped.md` (`## Release 1.0.0`)
and `AnalyzerReleases.Unshipped.md` (`RS2000`-`RS2008`). The release tracking only sees a
`DiagnosticDescriptor` created in a field initializer, so each `StuntDiagnostics` property returns
a private field. A new or changed descriptor goes into the unshipped file. The MSBuild diagnostics of
`Stunts.targets` (`ST011`, `ST014`, `ST024`, `ST028`) and the reserved `ST005` are not descriptors.

## Packages and assembly identity

The packages are `Stunts` (`src/Stunts.Package`), `Stunts.CompiledProxy`, `Stunts.DynamicProxy`,
`Stunts.DependencyInjection` and `Stunts.Extensions`. `Stunts.CodeAnalysis` and `Stunts.CodeFixes` are not
packable: the `Stunts` package ships both in `analyzers/dotnet`, and `Stunts.CompiledProxy` ships
`Stunts.CodeAnalysis.dll` in `lib/netstandard2.0` (see "Standalone package").

The `Stunts` package has `lib` (`netstandard2.0`, `net8.0` and `net9.0`), `analyzers/dotnet`, `tools/5.0`,
`build/netstandard2.0` (`Stunts.props`, `Stunts.targets`, `Stunts.Version.props`,
`Stunt.CompiledFactory.cs`, `Stunt.Embedded.cs`), `buildTransitive/netstandard2.0` (the same plus `Stunt.cs` and
`Stunt.vb`, see "The Stunt API and transitive consumers"), and `skills/stunts` (`skills/stunts/SKILL.md` and `references/` at the repo root,
packed via NuGetizer's `<PackageSkill>` and directly installable from the repo via `npx skills`). NuGet imports `buildTransitive` for direct references too when the package has it. NuGetizer packs every `None` item of
a packaging project, at the package root unless it has a `PackFolder`, and the NoTargets SDK makes
every file of the folder a `None` item: `Stunts.Package.msbuildproj` updates them instead of
including them again. The `netstandard2.0` polyfill packages of `Stunts.csproj` are dependencies
of that framework only.

`Stunts.DependencyInjection`, `Stunts.Extensions` and `Stunts.DynamicProxy` compile against `Stunts.csproj` (`Pack="false"`) and
reference `Stunts.Package.msbuildproj` with `ReferenceOutputAssembly="false"`, which makes the
`Stunts` package their dependency. `Stunts.Extensions` uses no internals of `Stunts`: its async
behaviors call `AsyncRegistry.GetAwaitableType`, `FromException`, `FromOutcome`, and `Start`,
public and hidden from the editor. Its `Microsoft.Extensions.Caching.Abstractions` and
`Microsoft.Extensions.Logging.Abstractions` references use `VersionOverride="10.0.0"`, so a
`net10.0` consumer on the 10.0.x packages restores without `NU1605`; `src/Acceptance/Extensions`
covers that from the packed package.

The run-time assemblies `Stunts`, `Stunts.DependencyInjection`, `Stunts.Extensions` and `Stunts.DynamicProxy` have the
`AssemblyVersion` `1.0.0.0` in every 1.x release (`src/Directory.props`), so .NET Framework
consumers need no binding redirects across 1.x; `_SetPinnedAssemblyFileVersion` keeps their
`FileVersion` (and the `InformationalVersion`) at the full build version. The assemblies the compiler
loads (`Stunts.CompiledProxy`, `Stunts.CodeAnalysis`, `Stunts.CodeFixes`) are not pinned: the compiler
tells releases apart by assembly identity.

The assemblies are strong-named with `src/kzu.snk`, the single OSS key synced by `.netconfig`.
`src/Directory.Build.props` signs when the file exists and gives `InternalsVisibleTo` items the
public key. `Stunts.props` exposes it to consumers as `StuntsPublicKey` and `StuntsPublicKeyToken`.

## The Stunt API and transitive consumers

Every project that gets Stunts compiles its own `Stunt` class, as if the class came in `Stunts.dll`:
`Stunts.targets` adds the files next to it in `buildTransitive`, and nothing ships as `contentFiles`,
which don't flow to other projects. A project with a `PackageReference` to `Stunts` or to
`Stunts.DynamicProxy` always gets the class, and `ST011` or `ST028` when it can't use it. A project that gets
Stunts from another package or project (a library built on Stunts, such as Moq, or its consumers) gets
the class only when it can use it (compile-time stunts or `Stunts.DynamicProxy`, and C# 8), and neither
diagnostic. `IncludeStuntApi=false` leaves the class out of any project, with the diagnostics. The
rest of `Stunts.props` and `Stunts.targets` applies to all of them, which Moq relies on:
`AllowUnsafeBlocks`, the `EnableCompileTimeStunts` default, the `CompilerVisibleProperty` items, the
`ResolveCompileTimeStunts` target under that name (Moq runs after it and looks for
`Stunts.CompiledProxy` in `@(Analyzer)`), `ResolveStuntsCacheDir`, the
`System.ComponentModel.Annotations` analyzer for the .NET Framework compiler, `ST024` and `ST014`.

The rule is evaluated in targets that run before `CoreCompile` (`_StuntsImplicitUsing` and
`_StuntsCompileStuntApi` in `Stunts.targets`, `_StuntsCompileDynamicFactory` in
`Stunts.DynamicProxy.targets`), so it sees the `PackageReference` items of `Directory.Build.targets` too,
which is imported after the package targets. MSBuild compares the ids case-insensitively. The
DynamicProxy target depends on the Stunts one and reads its `_StuntsUsesStuntApi`.

- `Stunt.CompiledFactory` compiles with compile-time stunts, `Stunt.DynamicFactory` without.
- The `Compile` items carry the metadata NuGet gives to `contentFiles` (`NuGetPackageId`,
  `NuGetPackageVersion`, `NuGetItemType`, `Pack`, `Private` and `Link`), so tools can tell them from the
  files of the project. `Stunts.DynamicProxy.targets` takes its version from its package folder, since
  `StuntsVersion` is the one of `Stunts`, which a project can reference at a later version.
- The `using Stunts` that `Build` needs, an extension method, is implicit for the projects that reference
  either package themselves: `Stunts.props` adds a `Using` item with `ImplicitUsings` (an `Import` item in
  Visual Basic), so a project can remove it as it does the ones of the SDK, and `_StuntsImplicitUsing`
  removes it from the other projects before `GenerateGlobalUsings`. It cannot be a matter of `build`
  against `buildTransitive`, since NuGet imports the latter for direct references too.
- `Stunt.Embedded.cs` marks the two partial classes `[Embedded]` and declares the attribute, unless
  `EmbedStunts` is `false` or MSBuild is older than 17.13, whose compiler rejects the declaration
  (`CS8336`). It is a file of its own so `Stunt.cs` also compiles where the attribute cannot.
- `ST028`: `Stunt.cs` needs C# 8. The C# targets of the SDK set `LangVersion` from the target
  framework when the project does not (7.3 for .NET Framework and `netstandard2.0`) and pass it to
  the compiler, so `CheckStuntsLangVersion` reports a version below 8 before `CS8370` would. The
  keywords (`latest`, `default`, `preview`, `latestMajor`) are 8 or later on every compiler that
  runs these targets, and an empty value is the compiler's own default: neither is reported.

`Phase4CoverageTests.MSBuildTargets_ReportST011_ST014_ST024_And_ST028` runs the targets on a project
without the SDK. `src/Acceptance` covers them from the packed packages: `Transitive` (C#),
`Transitive.Basic` and `Transitive.FSharp` reference `Library` (multi-targeted, with a generic
wrapper the C# project closes) with `ST011` as an error, `Transitive.OptOut` sets `IncludeStuntApi` to
false, and `DynamicOnly` and `Dynamic.Basic` reference `Stunts.DynamicProxy` alone. `Transitive` has its own
`Stunt` class, and Visual Basic and F# have none. `Library.Tests` references both `Library` and Stunts, with
warnings as errors, for the conflicts described in "Embedded types", the implicit using, and the
`StuntBuilder` and `StuntReference<T>` it shares with the library. `Mixed` references both `Library` and
`Stunts.DynamicProxy`, and calls the wrapper with a type the library does not close.

### Embedded types

A library and its tests that stunt the same type would get `CS0436`, through friend access to the
stunts and the `Stunt` class, or without it for the public `DefaultIFoo` helpers. The C# compiler
ignores the types of another assembly marked `[Microsoft.CodeAnalysis.Embedded]`, so the package marks
its classes (`Stunt.Embedded.cs`) and both emitters mark what they generate at the top level: stunts and
`DefaultIFoo`. Stunts nested in a type of the project are not marked, nor `StuntDefinitions`, which
other assemblies read. `EmbedStunts=false` turns all of it off, in every `StuntGenerator`, for
projects that use the generated stunts of another one. `ProcessorContext.EmbedStunts` carries it, and
the generation cache key includes it.

`EmbeddedAttribute.Declare` (`src/Stunts.CompiledProxy`) adds the attribute only when the compilation has
none, for projects without the `Stunt` API. Generators cannot see each other's output, so every
declaration is partial and has no attributes: Moq's has the `AttributeUsage`, and a second one is `CS0579`.
`EmbedStuntsTests` covers it, and `Transitive` and `DependencyInjection` from the packages.

### Project internals

For C# with compile-time stunts, `StuntsProjectInternals` defaults to true even when Stunts
arrives transitively. `PrepareStuntsInternals` selects direct project references, excluding
`_TransitiveProjectReferences`. `StuntsAccessInternals` items select additional assembly names
independently of the switch. This affects the entire consumer compilation.

`Stunts.Build` and Mono.Cecil ship under `tools/msbuild`. Before the compile dependency cache
is computed, the task substitutes compiler-only copies in `ReferencePathWithRefAssemblies`.
It reads each implementation via `OriginalPath` because reference assemblies can omit internals,
adds `InternalsVisibleTo` for the consumer and reuses the copy under `obj` by consumer and MVID.
When writing an optional enum constant, Cecil resolves its type from the consumer's full
`ReferencePathWithRefAssemblies` list. The `DependencyInjection` acceptance project references
`Library` with a default from Castle.Core, which is absent from the library output.
The generated `IgnoresAccessChecksTo` attributes let the consumer run against the original
assemblies, including Native AOT. `InterceptedMembers.Accessible` keeps the analyzers, both
emitters and constructor registration in agreement about friend access. `CompiledAot` and
`Transitive` exercise default and explicit access to the signed `Internals` project.

## Generator execution

`StuntGenerator` (`src/Stunts.CompiledProxy`) implements `IIncrementalGenerator` (decomposed into
`StuntDiscovery`, `StuntPipeline`, `DirectStuntEmitter`, `StuntRegistrations`, `CSharpFormatter`,
`SyntaxText`, instance-scoped `GenProfile`, and `CSharpRewrite` + `HolderEmitter`/`ForwardingEmitter`).
Custom candidate discovery plugs in via `IStuntCandidatesProvider` and
`StuntGenerator.WithCandidateProvider`. `ProcessorContext` is decoupled from
`GeneratorExecutionContext` so processors work uniformly across incremental generation and unit
tests. Generated line endings are normalized to `\n`.

For the standard built-in processor pipeline (`DirectStuntEmitter.CanEmit`) — including pipelines
with additional `DefaultImports` processors (whose namespaces merge into `defaultImports`) and
trailing `[SyntaxOnlyProcessor]` processors in `ProcessorPhase.Fixup` — `DirectStuntEmitter`
emits complete C# stunt sources and `DefaultIFoo` helpers directly from Roslyn symbols using pooled
`StringBuilder`s and a per-run `DirectEmitCache` (type display names and attribute metadata),
skipping intermediate syntax tree scaffolding, derived compilations, multi-pass AST rewriting, and
formatting. When trailing `[SyntaxOnlyProcessor]` `Fixup` processors are present, `StuntPipeline`
parses the direct-emitted syntax tree, runs those fixups in order (recording per-processor timings
in `GenProfile`), emits the rewritten text with `SyntaxText.EmitPreservingTrivia` (without
`NormalizeWhitespace`), and caches the post-fixup text. Rare edge cases (such as base-class +
overlapping interface matching, diamond DIM conflicts, half-DIM properties/events, and complex
ref/pointer indexers) transparently fall back to `SyntaxProcessorDriver` with all configured
processors. `StuntDiscovery` summarizes each `CompilationUnitSyntax` once into an equatable
`DiscoveredTree` (avoiding per-invocation `CreateSyntaxProvider` and `Location` allocations),
scans referenced PE assemblies for `[StuntGenerator]` wrapper names directly via
`System.Reflection.Metadata.MetadataReader` (cached per module MVID, filtering
inaccessible/internal types in P2P references), and resolves matched call sites in parallel.
For static generic calls (`Receiver.Method<T1, ...>(...)`) inside braced type members,
`StuntDiscovery` checks syntax-level local/parameter/primary-constructor shadowing and uses
memoized type-scope speculative binding (`GetSpeculativeSymbolInfo` / `GetSpeculativeTypeInfo`
at the enclosing type brace or generic method parameter list) to skip cross-generator calls and
close uniform generator overloads without constructing method-body semantic models, falling back
to `SemanticModel.GetSymbolInfo` for inferred, unqualified, instance, shadowed, generic local
function, top-level, or mixed-overload calls. `StuntPipeline` short-circuits before cache or
fingerprint setup when discovery finds no candidates, validates each distinct candidate type
once in parallel, and `StuntRegistrations` generates top-level registrations in parallel.
`StuntGenerator.Initialize` splits outputs into equatable `StuntGeneration` → `StuntSources`
and `StuntDiagnostics` steps so Roslyn caches unchanged generated trees across incremental edits.

### Generator API

The public surface of `Stunts.CompiledProxy` is what an extender (Moq's `MockGenerator`) configures
and implements, see `src/Stunts.CompiledProxy/readme.md`:

- `StuntGenerator` and `ProcessorContext` are sealed records: extenders chain
  `new StuntGenerator(...).With...()` and receive the context. `ProcessorContext.Compilation` has an
  `internal init`: `SyntaxProcessorDriver` replaces it with the compilation that contains the syntax
  a binding processor receives.
- `IStuntCandidatesProvider.GetCandidates` returns `(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)`.
- `ISyntaxProcessor` has no `Language`: compile-time stunts are C# only. `ProcessorContext.Language`
  stays, since `StuntPipeline` and `StuntFingerprint` read it and `ST022` allows it.
- `INamedTypeSymbolExtensions` (overridable, unimplemented and default-implemented members) is in
  the namespace `Stunts.CodeAnalysis`, in the `Stunts.CompiledProxy` assembly. It starts from an
  existing derived type.
- `ProxyAssembly` (`Stunts.CodeAnalysis`) starts from the contract, before a proxy exists:
  `GetOverridableMembers(contract)` for the members of a class, `GetOverridableGetter(property)` and
  `GetOverridableSetter(property)` for the accessors of a property, and `CanOverride(member)` for one
  member or accessor. `Compiled(compilation)` and `DynamicProxy` decide the friend access to internals; the latter
  looks for the name `DynamicProxyGenAssembly2` in `InternalsVisibleTo`, as Castle does. `Compiled` also reads
  `RefStructHolders.Supported(compilation)`, to leave out the virtual ref-struct members a stunt inherits
  without the holders. Castle overrides them.
- `InterceptedMembers.Overridable` is the only walk over the overridable members of a class: both
  emitters, `INamedTypeSymbolExtensions`, the analyzers and `ProxyAssembly` use it, so the query and the
  generated code cannot disagree. `ProxyAssemblyTests` compares the query with the overrides of both
  emitters and of a Castle proxy.
- An override can declare one accessor and inherit the other, which leaves the `GetMethod` or `SetMethod`
  of its symbol null, so nothing reads them to decide what a stunt overrides: `InterceptedMembers.Accessors`
  resolves both through `OverriddenProperty`, for both emitters. The base call, `HasImplementation`, the
  contract and the replicated attributes come from each accessor, not from the property
  (`Annotations.ContractKind` is on the accessors too). `InterceptedMembers.AccessorAccessibility` gives
  the modifier of an accessor, comparing what the override declares: `protected internal` becomes
  `protected` without friend access. `Scenarios/PartialPropertyOverrides.cs` covers both backends.
- `DependencyResolver` and `SyntaxProcessorDriver` are internal, as are `StuntClosure` and its result
  types, `NestedTypeStunt` and the `SymbolExtensions` members other than `CanBeIntercepted` (which
  Moq's generator calls) in `Stunts.CodeAnalysis`. `Stunts.CodeAnalysis` gives `InternalsVisibleTo`
  to `Stunts.CompiledProxy`, `Stunts.CodeFixes` and `Stunts.UnitTests`.
- The analyzers (`ValidateTypesAnalyzer`, `UnsafeSignatureAnalyzer`, `GenericWrapperAnalyzer`) are in
  `Stunts.CodeAnalysis` and take the generator attribute in a protected constructor, so an extender
  derives them for its users. Only they report `ST001`, `ST002`, `ST004`, `ST008`-`ST010`, `ST016`-`ST019`
  and `ST023`; the readme lists them.
- A generator without a registration attribute of its own reads `StuntAttribute<>` for the default
  generator attribute and none otherwise (`StuntClosure.DefaultRegistrationAttribute`), and so does
  `UnsafeSignatureAnalyzer` with only a generator attribute; its other constructor takes
  `Type? registrationAttribute`, null for none.

Per-stunt generation runs in `Parallel.For` with isolated exception handling reporting `ST027` so
one unexpected failure does not block unrelated stunts. `InterfaceImplementation` additionally
diagnoses unresolved `static abstract` (and reabstracted or ambiguous `static virtual`) interface
members (`ST025`) — honoring unambiguous derived-interface implementations across single and
multi-type stunt targets, while `DefaultImplementation.ConcreteProvider` routes `Default*` helpers
through a concrete derived interface when a base interface with instance defaults has unresolved
`static abstract` members — and `file`-local types (`ST026`);
`Stunts.targets` reports `ST024` if `tools/5.0/Stunts.CompiledProxy.dll` is missing. Every
`DiagnosticDescriptor` in `StuntDiagnostics` links to its anchor on
`https://www.devlooped.com/stunts/guide/diagnostics/#st...`. An id no longer reported keeps its row
in `docs/guide/diagnostics.md` as `Reserved` and is never reused (`ST005`, once pointer members);
`Phase4CoverageTests` checks that the rows are the descriptors, the codes of `Stunts.targets` and the
reserved ids.

### Native AOT

Instantiation never goes through reflection: the generator emits a
`[ModuleInitializer]` `Stunts.Generated.StuntRegistrations.Initialize()` (requires C# 9, `ST020`;
a `ModuleInitializerAttribute` polyfill is emitted when missing) that registers one lazy
`Action<ulong>` resolver per requesting assembly via `CompiledStuntFactory.RegisterResolver`,
avoiding eager loading and JIT compilation of generated stunt types during `<Module>..cctor`.
Each resolver dispatches on an allocation-free 64-bit FNV-1a hash over runtime-independent type
metadata names (XORed across the deduplicated `TypeSet` so interface order matches), switching
directly for up to 32 stunts or through power-of-two nested bucket classes (`B0`..`Bn`) for larger
assemblies into `[MethodImpl(MethodImplOptions.NoInlining)]` per-stunt helpers (`R0`..`Rk`) with
direct static constructor methods (`C0`..`Cm`, avoiding `<>c` display classes and static delegate
cache fields). Accessible single-contract stunts with one public parameterless constructor call
`CompiledStuntFactory.Register<TContract, TStunt>(requester, new Func<TStunt>(C0))`; other shapes
call `CompiledStuntFactory.Register(requester, typeof(TStunt), types, new StuntConstructor(...))`
on first use, so unused stunt types and their referenced assemblies are never loaded while Native
AOT and trimming still trace every stunt statically from `Initialize()` through `Register`'s
`[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.All)]` `stuntType`. Any hypothetical
hash collision registers all stunts sharing that hash, and `CompiledStuntFactory` disambiguates by
exact `TypeSet` identity. Delegate stunts register `new TDelegate(new TStunt(...).Invoke)`. A params
array constructor also registers the form without the array, unless another constructor has that
signature. Inaccessible nested stunts get `[MethodImpl(MethodImplOptions.NoInlining)]`
`__RegisterStunt{n}` forwarders injected into their containers; they cannot be nested in generic
types (`ST021`). `Register`'s `stuntType` preserves all members, which roots invocation metadata
for trimming.

`StuntFactory.Register(Assembly, IStuntFactory)` / `Unregister` / `GetFactory` scope factory
registration per requesting assembly so assemblies using compile-time stunts and assemblies using
`Stunts.DynamicProxy` coexist in the same process (with `StuntFactory.Default` and
`StuntFactory.UseAmbient` still available as fallbacks/overrides). `StuntFactory` is a static
class with the shape of `BehaviorPipelineFactory`: `UseAmbient` sets an async-local factory and
restores the previous one on dispose, and the `Default` setters and both `UseAmbient` reject null.
The first `Register` also sets `Default` while it is still `NotImplemented`.

`CompiledStuntFactory` keeps an order-insensitive base+interfaces registry and lazy resolver list
per requesting assembly (and lock-free by assembly name for cross-assembly registrations, with
assembly names cached per `Assembly`), partitioned by generator (see "Several generators"), and
allocates `Registration`'s overload cache lazily so parameterless stunts avoid a per-stunt
`ConcurrentDictionary`. On a miss it invokes any registered resolvers for the generator, and if
still missing runs the requester's module constructor once and retries. `TryCreateStunt` then returns
false, while `CreateStunt` falls back to `StuntFactory.Dynamic`, or throws `NotSupportedException` with the
exact `[assembly: Stunt<...>]` line to add (formatted by `CSharpTypeName`). The fallback serves the
wrappers of a library with compile-time stunts called from a project with run-time ones, where no
generator closes them (`src/Acceptance/Mixed`). Only the default generator has it: a run-time stunt lacks
what another generator adds, such as the members of a mock. `StuntFactory.Dynamic` is
`Stunts.DynamicStuntFactory, Stunts.DynamicProxy`, probed once and cached behind
`RuntimeFeature.IsDynamicCodeSupported` (a constant false in Native AOT, which removes the probe; the
netstandard2.0 build always probes). Since the unit tests reference `Stunts.DynamicProxy`, they check that a
stunt is not registered with `TryCreateStunt`. No matching or multiple matching constructors throw
`MissingMethodException`/`AmbiguousMatchException`. `IStuntFactory.CreateStunt` intentionally stays
`Type`-based: downstream libraries (e.g. Moq-like recursive mocks) create stunts from runtime `Type`s.

For ordinary interface members, concrete class virtual/abstract overrides (using a single
`__stunt_base` helper alongside `__stunt_fwd`), and 1–4 parameter `ref`/`out` members with unique
names, the direct emitter uses `StuntDispatch` and a lazily initialized `StuntMethod[]` with a
shared forwarding switch (`StuntDispatch.IsSelf`, `Arg0..3`, `Return`, `ReturnVoid`,
`ReturnVoidOutputs`/`ReturnValueOutputs`, `ExtractVoid`/`ExtractValue`). Each `StuntMethod` retains
the proxy method, declaring contract, `HasImplementation`, `DirectTargetFast`, cached
`ArgSlotLayout`, and pre-populated `AsyncRegistry.Adapter`. Compact invocations (`StuntInvocationBase`
and `TypedOutputsReturnBase<TResult>`) share a `CompactReturn` -> `CompactArguments` base storing
`primary` and merging rare `ExtraState` into `methodOrExtra` (48 B for `int`/`RefOut`, 56 B for
`Task<int>`, 64 B for `ValueTask<int>`) with zero-GDV `Unsafe.AddByteOffset` slot access via
`ArgSlotLayout`. Compact interface methods and property accessors (excluding parameterless
`Dispose`/`DisposeAsync`) short-circuit fixed `TargetBehavior` and `MixinBehavior<TContract>`
pipelines through `BehaviorPipeline.DirectTarget` / `GetDirectTarget(Type)` (with a trim-safe
`DirectMixinRoute` fallback cache), while `BehaviorPipeline` snapshots publish directly onto the
pipeline and dispatch via `InvokeFastRaw` + `ExtractReturnOrThrow<TResult>`. `Proceed` uses
`AsyncRegistry.Adapter.TryProceedSyncFast` with a sticky thread-local `ProceedCall` (detached on
async or `again()`) and `in ProceedOutcome` passing, overwriting the invocation in place only when
`ReferenceEquals(result, fastInv)` and `next` is `TerminalNext` or a fixed `TargetBehavior`. The
generated member passes its pipeline explicitly so downstream processors can defer initialization.
The runtime supplies built-in scalar and nullable defaults under Native AOT, letting the direct
emitter omit the corresponding static registrations. `Scenarios/CompactDispatchOptimization.cs`
covers all compact fast paths, `ArgSlotLayout` under compacting GC, `ExtraState` transitions,
`DirectTarget`/`GetDirectTarget`, compact `ClassProxy` and `RefOut` arities, and `Proceed`
isolation/re-entrancy/retry.

`CSharpAot` (and `DirectStuntEmitter` on the fast path) runs after pipeline rewriting. It roots
closed invocation metadata, annotates the exact `GetCurrentMethod` callers (skipping
`IStunt.Behaviors`), and emits typed default factories in a static constructor only for types whose
AOT default differs from `null` (value types, arrays, `Array`, `Task<T>`, `ValueTask<T>`,
`IEnumerable<T>`, `ValueTuple<...>`, and `IQueryable`/`IQueryable<T>`, plus `AsyncRegistry`
adapters). Value types emit `new T()` only when an accessible parameterless constructor exists
without unsatisfied `required` members (`[SetsRequiredMembers]` satisfies them); otherwise they
emit `default(T)`, and `StuntFingerprint` hashes that constructor state on referenced value types.
Factory selection must preserve user registrations, `DefaultValueProvider.Unregister`,
and virtual provider fallbacks. Static constructors do not count as available instance constructors
during generation.

`RegistrationWarnings` scopes obsolete warning IDs to each stunt's constructor registrations
and to the static constructor that registers defaults. Both emitters use the warning ID from
`ObsoleteAttribute` or the C# default (`CS0612` or `CS0618`). `StuntFingerprint` includes that ID
for referenced types. Constructors marked obsolete as errors remain unregistered.
Both emitters copy the original virtual member's `ObsoleteAttribute` if an override omitted it
(`CS0672`). The direct emitter keeps forwarding calls to obsolete methods and properties inside
the attributed member, since a shared dispatch helper would warn again.

`PublishAot`, `IsAotCompatible`, and `EnableAotAnalyzer` are compiler-visible properties.
`ST014` (from `Stunts.targets`) warns when those are set without compile-time stunts. `ST015`
warns about queryable defaults and dispatch that calls `MakeGenericMethod` after fixups.
`StuntCacheFlags.RuntimeGenericMethod` records this even in non-AOT builds for later cache hits.

Both emitters use `ClosedMethod` to cache the closed proxy method and its contract per generic
instantiation. For overrides whose return type uses a method type parameter, a delegate can fail
Native AOT compilation. An uncompiled expression tree supplies the closed method token instead.
For fixed return types the expression tree can name the base declaration, so those overrides use
`Delegate.Method`. Interface methods use a delegate too, or an expression tree for implicit
implementations with more than 16 inputs. Neither path keeps the receiver. Signatures that cannot
use either path keep `GetCurrentMethod` and `MakeGenericMethod`. `StuntCacheTests` covers both
emitters and fixups. `CompiledAot` checks protected overrides and generic interface calls.

The ref-struct holders `StructRef<T>`, `SpanRef<T>` and `ReadOnlySpanRef<T>` need `allows ref struct`,
which does not compile for `netstandard2.0` or `net8.0` (`CS9240`), so `Stunts.csproj` targets
`net9.0` too and compiles them under `NET9_0_OR_GREATER`, next to the non-generic `StructRef`. A stunt
with a ref struct in a signature therefore needs a project on .NET 9 or later (which gets that build)
and C# 13 or later (to pass a ref struct as their type argument). `RefStructHolders` is that
condition: the compilation supports `RuntimeCapability.ByRefLikeGenerics`, sees `Stunts.StructRef`1`,
`Stunts.SpanRef`1` and `Stunts.ReadOnlySpanRef`1`, and uses C# 13 or later. When it does not hold,
`InterceptedMembers.Overridable` (and therefore `DirectStuntEmitter`, `MemberScaffold`, `RuntimeSignature`,
and `UnsafeSignatureAnalyzer`) skips non-abstract virtual/override class members whose signature uses a
ref struct (such as `Stream.Read(Span<byte>)` and `Stream.Write(ReadOnlySpan<byte>)`), so the stunt
inherits the base implementation instead of failing to compile. Required ref-struct members (abstract
class members including partial property overrides with an inherited abstract accessor, interface members,
delegate `Invoke`, and accessible constructors on compile-time stunts) are still reported as `ST023` by
`UnsafeSignatureAnalyzer` and skipped by `StuntPipeline` so broken holder code does not flood the build
with `CS0246`. `StuntFingerprint` tracks `WellKnownTypes.StructRef`/`SpanRef`/`ReadOnlySpanRef`,
`RuntimeCapability.ByRefLikeGenerics`, and `RefStructHolders.SupportedByLanguage` so cache entries never
collide across holder-supported and holder-unsupported compilations. `RefStructHolders` reads the version
from the `ParseOptions` by reflection, since `Stunts.CodeAnalysis` cannot reference the C# compiler
assembly (`RS1038`). No generator adds the holders to the consuming assembly any more.
Native AOT coverage includes .NET 8 and .NET 10.
Keep the netstandard2.0 runtime for analyzer hosts and legacy consumers, ship the net8.0
runtime for Native AOT consumers, and the net9.0 one for the ref-struct holders. `net9.0` is out of
support, so `CheckEolTargetFramework` is off for that project.

`UnsafeSignatureAnalyzer` reports `ST009` and `ST023` where a stunt is asked for: a call to a
generator method, an object creation (`new` or target-typed `new()`) whose constructor or generic type
definition carries the generator attribute, or a registration attribute of the assembly
(`SymbolExtensions.IsRegistrationAttribute`, shared with the generator). It walks what the generator
intercepts: overridable and interface members, the `Invoke` method of a delegate, and for compile-time
stunts the accessible constructors of the base class (run-time stunts do not intercept constructors).

Visual Basic only supports run-time stunts: `Stunts.targets` forces `EnableCompileTimeStunts`
to false for VB and warns (`ST011`) unless Stunts.DynamicProxy is installed, when the project
uses the `Stunt` API. `GenericWrapperAnalyzer`
is C#-only and is skipped when `EnableCompileTimeStunts` is explicitly false.

`src/Acceptance/CompiledAot` is published and executed as a native binary in CI, for `net8.0`
and `net10.0`. It references the packed `Stunts` and `Stunts.DependencyInjection` packages, same as
the other projects in `Acceptance.slnx`, and covers generic wrappers, assembly registrations, the
unregistered-stunt message, `ProceedStream`, `ProceedAround`, `MixinBehavior<TContract>`,
`StuntBuilder.Mixin<TContract>`, `TargetBehavior.Route` and `Borrowed`, `When` with `AppliesTo`
(`Methods`, `Properties`, `Contract<T>()`, and `Attribute<T>()` on methods and properties),
`WithArguments`/`WithReturnValue`, and `Stunts.DependencyInjection`. It stays out of the
package-building solution. On Windows, initialize the Visual C++ environment (with `vswhere.exe` on
`PATH`; it is in `C:\Program Files (x86)\Microsoft Visual Studio\Installer`) before publishing.

`DependencyResolver` accepts simple-name assembly probes (their `Version` is null),
and keeps registered paths in an immutable snapshot for concurrent compiler runs.
Assembly-load errors propagate to Roslyn instead of invoking `Debug.Fail`, which
can terminate the compiler process during diagnostic-resource probing.

Generator caches belong to a single execution: reuse semantic models per syntax
tree and inspect each factory's original definition once. Event rewriting binds
only declarations containing events. Interface scaffolding considers methods,
properties, and events, not nested type declarations.

Deduplicate stunts and default-interface helpers by run-time identity
(`NamingConvention.GetIdentity`, which ignores order, nullable annotations and tuple
element names). Names drop the namespaces and nesting of type arguments, so different
types can share a namespace-qualified name (`IFoo<A.Bar>`/`IFoo<B.Bar>`,
`IFoo<Wrap<int>, string>`/`IFoo<Wrap<int, string>>`): all of them then use
`GetUniqueName`/`GetUniqueDefaultImplementationName`, which append a stable hash, while
non-colliding names stay unchanged. Default helpers are named during parallel processing,
so their collisions are computed upfront (`ProcessorContext.AmbiguousDefaultImplementations`).
Array arguments are named `ArrayOfInt32`/`Array2DOfInt32`, in `StuntNaming` too.
Roslyn compares source hint names case-insensitively; qualify them and disambiguate
case-only collisions without changing generated type names. Sealed targets report
`ST003` while other candidates continue generating.

### .NET Framework compiler

The compilers that run on .NET Framework (`csc.exe` and `vbc.exe` of Visual Studio or of the
compiler toolset package: `RoslynCompilerType` is `Framework` or `FrameworkPackage`) load what an
analyzer needs from the analyzer references alone. `Stunts.dll` needs
`System.ComponentModel.Annotations`, since `StuntGeneratorAttribute` derives from
`ValidationAttribute`. That host does not have it and `analyzers/dotnet` does not carry it, so
every analyzer and the generator fail with `CS8032` (`BC42376` in Visual Basic), a warning that
leaves the project without stunts. `Stunts.targets` therefore adds the copy in `tools/5.0` as an
`Analyzer` item for that host, outside `ResolveCompileTimeStunts`: the analyzers fail the same way
with compile-time stunts off. `DependencyResolver` cannot do it, since `StuntGenerator.Execute`
registers `tools/5.0` after the types have loaded.

`Stunts.dll` also references `Microsoft.Bcl.HashCode`, which that host lacks too. It is not added:
the analyzers and the generator only take the `typeof` of `StuntGeneratorAttribute`,
`StuntAttribute<>` and `IStunt`, and `HashCode` is a local of two `GetHashCode` methods they never
run. Add it the same way if compile-time code starts calling into `Stunts.dll`.

`src/Acceptance/framework-compiler.ps1` builds `CompiledAot`, `Dynamic` and `Dynamic.Basic` from
the packed packages with `RoslynCompilerType=Framework` and those warnings as errors, checks that
the compiler was the one of Visual Studio, and runs them. It needs Visual Studio's MSBuild, so in
CI it is the `framework-compiler` job, on the Windows image.

### Several generators

A library builds its own generator by configuring a `StuntGenerator` (Moq's `MockGenerator`), and
its consumers load the Stunts generator too, so both run on one compilation. The generator
attribute tells them apart: `StuntClosure.GeneratorName` is its full name.

- A generator with its own attribute appends `StuntClosure.GeneratedSuffix`
  (`_Moq_MockGeneratorAttribute`) to the names it emits besides its stunts: `StuntRegistrations`,
  `StuntDefinitions` and the forwarders (`__RegisterStunt_Moq_MockGeneratorAttribute_{n}`). The
  default generator omits the generator suffix. `StuntClosure.DefinitionsTypeName` is therefore an
  instance member, so analyzers read the definitions of their own generator attribute.
- The registration class is file-local on C# 11 and later. On C# 9 and 10 its name ends in a
  stable hash of the assembly name. Both keep the initializer's `typeof` unambiguous when the
  same generator runs in a friend assembly. The hint name and public definitions stay unchanged.
- A custom generator passes its name as the first argument of `CompiledStuntFactory.Register`. The registry key is
  the generator name and the set of types, so a stunt and a mock of the same types coexist in one
  assembly. Its runtime creates them with `new CompiledStuntFactory(typeof(MockGeneratorAttribute))`.
- `StuntRegistrations` binds the module initializer attribute with Roslyn. A metadata name
  can be ambiguous even when C# sees one usable parameterless constructor. Friend access
  counts and imported embedded types stay hidden. When binding fails, the polyfill is a
  partial class without attributes so the declarations of several generators merge.

Stunt names still come from each generator's `NamingConvention`: two generators that share the root
namespace and the suffix collide on the types both generate. `StuntGeneratorTests`
(`RunsTwoGeneratorsOverOneCompilation`, `ClosesWrappersOfAnotherGeneratorFromReferencedAssemblies`,
`ModuleInitializerPolyfillsOfTwoGeneratorsMerge`) covers it.

### Generation cache

`StuntCache` reuses the emitted text of a stunt while the types it implements keep their shape,
across builds and across projects. `Stunts.targets` (`ResolveStuntsCacheDir`, before
`GenerateMSBuildEditorConfigFileShouldRun`) sets the compiler-visible `StuntsCacheDir` to
`.vs/stunts-cache/` at the repository root, then the solution directory, then `obj/stunts-cache/`.
The root is the git `SourceRoot` without `NestedRoot` from `InitializeSourceControlInformation`
(as in ThisAssembly.Git): the repository containing the project, so worktrees and submodules get
their own.
`EnableStuntsCache=false` clears it. Without the property (unit tests, other hosts) nothing is
cached. Entries live in a folder per generator version (`StuntFingerprint.Version`: format version plus the
MVIDs of the generator, Roslyn, and processor assemblies), stored in lock-free Deflate-compressed
binary pack files (`.spack`, magic `SPK1`, with a trailing key/offset/length index). `AddBatch`
writes all misses of a compilation into a single temporary `.spack.tmp` file and atomically renames
it, avoiding thousands of small NTFS files; `GetBatch` resolves hits from a process-wide in-memory
LRU cache (`DefaultMemoryBudget = 256M` chars) first, then opens each referenced pack file once in
ascending offset order with coalesced sequential reads and parallel decompression. Inside
`VBCSCompiler`, newly generated stunts are placed into the shared in-memory cache immediately so
concurrent projects pick them up via `TryGetMemory`. Pruning runs at most daily: entries not read
for 30 days, temporary files older than 1 day, other versions' folders not written for 7 days, and
compaction when more than 64 `.spack` files accumulate in a version directory.

`StuntFingerprint` keys hash the compilation-wide inputs processors read (generator
configuration, `EmbedStunts`, each processor's `IConfiguredSyntaxProcessor.Configuration` (such as the
`DefaultImports` namespaces), language version, nullable,
unsafe and metadata import options, pretty-printing, the corlib
identity, and the accessibility of the optional attributes the generated code uses, looked up
in the compilation the stunt binds against: the treeless one for metadata-only stunts), plus
each candidate type's declaration: attributes, containers, base types, interfaces, and the member
signatures that affect stunt generation (skipping private fields, static interface fields,
private non-explicit members, static interface members, and attribute/type-reference hashing on
plain non-virtual class members; non-private nested types and static fields of classes count, since
their names collide with stunt members), using direct type-id formatting and thread-static
`SHA256` buffers. Types used by those
signatures contribute their identity, kind, flags, accessibility, bases, interfaces, and
delegate signature, but not their members; attribute classes (normalized without nullable
annotations) also contribute the `AttributeUsage` of their base chain and the accessibility of
named arguments' members.
Stunt keys also include the stunt's full name and the colliding default implementation names its
interfaces use, since collisions with the other stunts of a generation change them; default
implementation keys include their class name. On the direct-emitter path, `EmitCompilerGeneratedFiles`
does not change output formatting, so projects with different settings share cache entries.
Processors from other assemblies disable the cache, since their inputs are unknown, unless they are
marked `[SyntaxOnlyProcessor]` (they rewrite syntax and do not bind it). `SyntaxOnlyProcessorAnalyzer`
(`ST022`, an error) enforces that: inside such a type (nested types included) it reports
`ProcessorContext` members other than `Language`, `CancellationToken` and `NamingConvention`, where a
`Compilation`, `SemanticModel`, `ISymbol` or `IOperation` value enters the processor (not each member
read on it), and the context passed to code outside a syntax-only processor, which it cannot follow.
Processors are keyed by type, so a cacheable processor whose instance configuration changes its
output must implement `IConfiguredSyntaxProcessor`; the analyzer does not check instance state.
`ST022_SyntaxOnlyProcessorUsesSemantics` also runs it over the built-in processors. Assemblies contribute only their
relation to the compilation (`self`, `friend` through `InternalsVisibleTo`, or `other`), so a
rebuilt or re-versioned library keeps its entries and test heads share them. Anything a
processor starts reading from the compilation must be added to the fingerprint, or hits
will emit stale code.

An entry stores the text added for the stunt (pretty-printed when `EmitCompilerGeneratedFiles`
is on), the flags that replay ST006/ST015 and the unchanged-scaffold skip, and the names of the
interfaces whose default implementation classes it calls; those classes are cached under their
own keys. Registration still runs every time: delegate and nested stunts are parsed back from
the cached text so their forwarders bind. `StuntCacheTests` covers hits, signature changes,
cross-project sharing, friend assemblies, nested and delegate stunts, default implementations,
diagnostics replay, name collisions, culture independence and custom processors; `STUNTS_PROFILE` reports hits, misses and the cache time.

### Signature compatibility

Generated members with a by-reference return or writable by-reference parameters first check
`BehaviorPipeline.TryGetDirectTarget`. An empty snapshot or a sole `TargetBehavior` allows a native
call before initializing outputs or allocating holders. Otherwise, compare ordinary by-reference
slots before copying, using `Ref.SkipInit` for unassigned outputs. The netstandard2.0 runtime
depends on Unsafe for these checks. A behavior may supply a `Ref<T>` for a ref return, but
forwarding the return through an object-valued invoker cannot preserve the reference.

`MemberScaffold` preserves optional defaults, escaped identifiers, indexer metadata names,
and inherited override constraints. Both emitters honor `InternalsVisibleTo` for internal
virtual properties and individual accessors. Without internal access, `protected internal`
overrides become `protected`. Constructor signatures exposing protected nested types remain protected.
Attribute replication must not introduce inaccessible type references or invalid constants.

A property or event that shares its name with another member of another kind (a property `Count`
and a method `Count()`, a property `PropertyChanged` and the event of `INotifyPropertyChanged`) is
implemented explicitly on both emission paths (`Collides` in `DirectStuntEmitter` and
`MemberScaffold`), which track claimed names by kind across the interfaces and the accessible
members of the base chain, so the consumer does not get `CS0102`; method overloads stay implicit.
`Scenarios/CrossKindMemberCollisions.cs` covers both interface orders.

Both emitters use `MemberScaffold.ExplicitInterface` before claiming a public signature.
Non-public abstract interface members (instance methods, property accessors, and events, such as
`internal` or `protected internal` members from a friend assembly) take the explicit path since
implicit interface implementations must be public (`CS0737`), covered on both paths by
`DirectStuntEmitterTests.NonPublicAbstractInterfaceMembers_EmitExplicitlyAndDispatch_OnBothPaths`.
When closing an interface makes a method constraint illegal in C# (such as `class, TEntity`
becoming `class, Entity`), an explicit implementation inherits the constraints just as an
override does. Dropping `class` from an implicit implementation would cause `CS0425`.
`Phase3ArchitectureTests.GeneratedCalls_InheritSubstitutedClassConstraints` checks both paths.

An added interface that the base class does not implement gets explicit implementations for the
members C# would map to a non-overridable base member (non-virtual, sealed, inaccessible, or with
only some accessors overridable), which would otherwise skip the pipeline silently. The internal
`INamedTypeSymbolExtensions.GetInterfaceMembersOverBase` decides it, in `MemberScaffold` (the direct
emitter falls back for base-plus-interface mappings). An interface the base class implements keeps
its mapping, and the public `GetUnimplementedInterfaceMembers` keeps its documented meaning, which
Moq's generator relies on. `Scenarios/AddedInterfaceOverNonVirtualBase.cs` covers the cases.

Generated pipeline access is qualified with `this`, and generated locals/lambda parameters
avoid names from the intercepted signature. Signatures longer than the `MethodInvocation.Create`
overload limit use an `ArgumentCollection` instead. The accessors of a property or indexer with a
ref struct or pointer as its type or index use the same holder path as methods
(`Scenarios/HeldIndexers.cs`); `DirectStuntEmitter` leaves such indexers to `CSharpRewrite`. Ref-struct holders are invalidated in `finally`, including constructor
interception; constructor output arguments already initialized by the base call must be preserved.
Mixed holder and ordinary `ref`/`out` signatures copy pipeline outputs back to the caller.
Init-only accessors cannot be assigned on another instance or inside an anonymous function (`CS8852`),
so forwarding an `init` accessor throws `NotSupportedException`, while virtual base `init` overrides
assign `base` directly in the accessor body on unconfigured calls or after the pipeline proceeds.
`DelegateScaffold` writes the `Invoke` of a delegate stunt itself (`CSharpRewrite` skips it), with
the same holders (`CSharpRewrite.CreateHolder`, `HolderType`), the same `ArgumentCollection` past
the overload limit, and `ExecuteRef`/`AsRef` for a `ref` return. Its invoker lambda is attached
whether or not `implementation` is set (`HasImplementation` reflects `this.implementation != null`),
branches on `ReferenceEquals(target, this)` between `this.implementation` and a forwarded delegate
target, and reads every argument, holders included, from the invocation, so a behavior can replace
them; every read is `GetNullable<T>` (a nullable value type as declared, `GetNullable<int?>`),
since `Get<T>` rejects null. So do the implementation lambdas of
`CSharpRewrite`: `ForwardingEmitter.ReadArguments` rewrites the by-value arguments of the base,
default-implementation and forwarded calls to `PipelineValue` (a `dynamic` one as `object`, which
`CS1971` would reject in a base call), `HolderEmitter.RewriteCall` and the property setters read
by-value holders, by-ref arguments come from the locals the lambda reads, and an event accessor
passes the handler the invocation carries. An `init` accessor assigns `base` after the pipeline, when
a slot of the behavior is gone, so its lambda copies a ref struct out of a replaced holder into the
parameter, through the holder bound to it. Only a constructor cannot: its base initializer has already run. A `dynamic`
parameter is also passed to `MethodInvocation` as `object`, or the pipeline call itself would be
dynamically dispatched (`CS1973`).

`InterfaceImplementation` is shared by the analyzer and generator. `ST012` rejects abstract
interface members inaccessible to the consuming assembly, including internal setters:
omitting the setter produces `CS0535`, while explicitly implementing it produces `CS0122`.
Same-assembly and friend-assembly implementations remain supported, as do classes with an
existing concrete implementation. `ST012_InaccessibleInterfaceMember` tests the actual C#
compiler restriction using separate metadata assemblies.

`RuntimeSignature` similarly reports `ST013` for the signatures no build setting lets the pipeline
carry: those using `TypedReference`, `ArgIterator`, or `RuntimeArgumentHandle`, which fit neither
its boxed arguments nor its generic holders, and those returning a ref struct or pointer by
reference, which `Ref<T>` cannot take as `T`. Invalid candidates do not prevent unrelated
valid stunts from being generated.

`RuntimeSignature` and `UnsafeSignatureAnalyzer` read the members a stunt intercepts from
`InterceptedMembers`, so a member the stunt leaves alone (a sealed override, an interface member
the base class implements) is not reported.

### Standalone package

`Stunts.CompiledProxy` is also packed on its own, as the only reference of a project that builds a
generator on `StuntGenerator`. `Stunts.CompiledProxy.targets` shapes both packages from
`IsPackable`. `Stunts.Package` references it with `PackFolder="tools\5.0"`, which makes it not
packable, and gets the generator with its run-time closure under `tools/5.0`. NuGetizer passes that
`PackFolder` to `GetPackageContents` alone, so the generator builds once (see "Building, formatting,
and testing"). Packed by itself, the project gets `lib/netstandard2.0` with `Stunts.CompiledProxy.dll`
and `Stunts.CodeAnalysis.dll`, whose types its API uses, their XML documentation, and
`build/Stunts.CompiledProxy.targets`. Both projects set `GenerateDocumentationFile` themselves: the
default in `src/Directory.Build.targets` comes after the SDK has already set it to false. Their
`Remove*Documentation` targets keep the documentation out of `tools/5.0` and `analyzers/dotnet`,
that of their own assembly and that of `Stunts.dll`, which their project references pack there.

A consumer of such a generator loads the Stunts assemblies from its own `Stunts` package, which the
extender's runtime depends on: `analyzers/dotnet` reaches transitive consumers, and the targets add
`tools/5.0/Stunts.CompiledProxy.dll`. The extender ships its generator and none of them. The
standalone package therefore only serves to compile the generator and to run it in its tests, and
whatever it adds becomes a reference of every generator built on it. Keep it to:

- `Microsoft.CodeAnalysis.CSharp` at `$(RoslynVersion)`, the floor the generator itself compiles
  against, with all its assets. Its dependencies set the versions of the assemblies the compiler
  hosts, and its analyzers (`RS*`) check the extender's project. The build targets set
  `EnforceExtendedAnalyzerRules` unless the project sets it (`RS1036`). Since `StuntGenerator`
  implements `IIncrementalGenerator`, `RS1042` is not suppressed.
- `Stunts`, for its assembly and its analyzers (`ST022` checks the extender's processors), without
  its build targets and content.

`Stunts.CodeAnalysis.dll` ships in it as an assembly, not as a package: `Stunts.CodeAnalysis` is not
packed on its own, and the `Stunts` package loads it as an analyzer.

The build targets also set `Pack="false"` on the `Stunts.CompiledProxy` reference, so NuGetizer makes
it neither a dependency nor content of the extender's package. The SDK's pack reads
`PrivateAssets="all"` at restore, which only the project can set.

There is no project for this in the solution. Validate changes by packing `Stunts` and
`Stunts.CompiledProxy` with a version of their own, then building a `netstandard2.0` project whose
only change is the package reference, and a consumer of it that references `Stunts`.

## Comparison package acceptance coverage

`src/Acceptance/GenerateReferenceStunts.cs` is a .NET file-based app containing the stable
package snapshot used by the `Compiled` acceptance project (prerelease references and the cloned
`efcore` and `iotedge` repositories are intentionally excluded). Run
`dotnet run --file GenerateReferenceStunts.cs` from `src/Acceptance` to regenerate
`src/Acceptance/Compiled/Stunts.cs`. The generator always resolves that output relative to its own
source file. The file app disables `DeterministicSourcePaths` so CI path mapping does not
rewrite its `CallerFilePath` to `/_`; other projects retain deterministic source paths.
It loads the runtime assemblies from the comparison packages plus
`Microsoft.AspNetCore.App`, and writes a `Stunt.Of<T>()` call for every public interface and
non-sealed class that is compiler-visible and proxyable, is not marked as a preview feature,
and has no public preview members. Inaccessible abstract members, unavailable constructors,
static-abstract interfaces, special CLR signatures, and obsolete-as-error APIs are excluded.
Open generic types are emitted inside helper methods with their generic constraints preserved.

The script preserves its compilation context and reads public metadata names from compile
assets, filtering runtime-only types absent from reference assemblies. Match full metadata
names, not assembly names: runtime core types and their reference definitions live in different
assemblies. If changing file-based app properties leaves stale dependency metadata, rebuild
the script explicitly before running it.

Reflection type names preserve every declaring-type separator independently of generic arity.
Distribute the requested type's concrete generic arguments across its declaring-type chain;
`DeclaringType` itself reopens constructed generics. Map free parameters by identity and
preserve array ranks in C# order, including inside generic arguments and constraints.
`AcceptanceTypeNameTests` compiles the script's actual formatting helpers without executing
its package-loading entry point.

Keep the script directives and `src/Acceptance/Compiled/Stunts.props` synchronized when the
comparison projects change. The props file gives the acceptance compilations matching metadata
references; comparison-only references expose compile, runtime, and native assets, but not
build targets or analyzers. Runtime dependencies are required because xUnit reflects over the
generated types during discovery. A zero-test run is not successful acceptance validation:
verify that tests are actually discovered and executed.

Build and package the root solution before running `src/Acceptance/Acceptance.slnx`. Its projects
reference the packages (`Stunts.Extensions` included), never the projects of `src`: those reference
`Stunts.Package.msbuildproj`, so the acceptance build would repack the packages it consumes.
`src/Acceptance/nuget.config` maps `Stunts*` to that `bin` feed so package
source mapping still restores the local packages.
The root solution lists `Compiled.csproj` as a solution item rather than a project:
acceptance consumes the produced packages, whose NuGet cache entries are cleared by
the package build, so including it in that build creates a bootstrap/cache-order cycle.

## Website

`docs/` is the website, a [Lunet](https://lunet.io) site (`config.scriban`) published to GitHub
Pages (`https://www.devlooped.com/stunts/`) by `.github/workflows/site.yml` (which also runs a
PR dry-run build without deploying). `pwsh docs/build.ps1` builds it into `docs/.lunet/build/www`
and `pwsh docs/build.ps1 -Serve` serves it (`dotnet tool install -g lunet`, 1.2.1 or later).

- `docs/readme.md` is the home page and `docs/guide/` the guide, ordered by `docs/guide/menu.yml`.
  A behavior, diagnostic, MSBuild property or package that users see is described there too.
  Each diagnostic row in `docs/guide/diagnostics.md` carries an `<a id="st###"></a>` anchor
  targeted by `StuntDiagnostics`' `helpLinkUri`.
- The API reference (`/api/`) is generated from the XML documentation of `src/Stunts`,
  `src/Stunts.DependencyInjection` and `src/Stunts.Extensions`. `Stunt` and the `Build` extension methods are
  compiled into consumers, so only the guide documents them.
  For site builds, `src/Directory.targets` runs `docs/filter-api.ps1` on the extracted metadata
  to exclude types and members marked `[EditorBrowsable(EditorBrowsableState.Never)]` (keeping
  hidden types that contain at least one non-hidden public extension method, with only those
  extension methods visible so they attach to the extended types, and excluding static classes
  whose members are all excluded).
  `docs/.lunet/layouts/_default.api-dotnet-member.sbn-md` adds a `Package` line (mapped from
  `api.dotnet.packages` in `docs/config.scriban`, linking to NuGet) to the Definition section of
  every API type and member page. Lunet lists the extension members of a type on its page, and the layout
  adds those of the base types and implemented interfaces of a class, struct or interface. It
  looks for them in the namespaces named like the projects of `api.dotnet` (all the extension classes
  are in `Stunts`). Extensions whose receiver is a type parameter (`AddBehavior<TStunt>`) are not listed.
- `docs/css/stunts.scss` holds the palette, taken from the logo: .NET purple and the violet-to-teal
  gradient of `docs/images/hero.jpg`. It overrides the theme's `--lunet-*` variables for both modes,
  and repaints the Bootstrap colors the theme compiles in (buttons, focus rings, pills).
- `docs/guide/compatibility.md` states the 1.0 compatibility promise (what semantic versioning
  covers and does not: the interfaces users implement, the documented extension methods, the
  editor-hidden infrastructure that is binary but not source compatible, generated names, the base
  of `StuntGeneratorAttribute`, target frameworks and language versions, strong names and the pinned
  assembly versions, `CS0436`) and the migration from `1.0.0-rc`: a change to any of those updates it.
- `docs/agents/` is for agents (see below) and is excluded from the site.
- A page is a Scriban template: two opening or two closing braces in a row must not appear in its
  text or its code.

## Agent skills

### Issue tracker

Issues and specs live as GitHub issues in devlooped/stunts. See `docs/agents/issue-tracker.md`.

### Triage labels

Five canonical roles, each label string equal to its name: `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context. `docs/agents/domain.md` says where a `GLOSSARY.md` and `docs/adr/` go at the
repository root; neither exists yet, and they are created when a term or a decision is first
recorded.
