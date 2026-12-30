---
name: stunts
description: Create, configure, and troubleshoot Stunts proxies, behavior pipelines, DI decorators, production behaviors (Stunts.Extensions), and Native AOT compile-time stunts in .NET. Use when working with Stunt.Of/For/Get/Builder, IStuntBehavior, Stunts.DependencyInjection, Stunts.Extensions, Stunts.DynamicProxy, or ST0xx diagnostics.
license: MIT
---

# Stunts

Stunts implements the proxy pattern with a configurable `BehaviorPipeline` (`IStunt` + `IStuntBehavior`), generating proxies at compile time via a Roslyn source generator by default (or at run time via Castle.Core).

## Package Selection

| Package | When to install | Target / Notes |
| --- | --- | --- |
| `Stunts` | Default for C# 9+ and Native AOT | Runtime, `Stunt` API (`Stunt.cs`/`Stunt.vb`), built-in behaviors, source generator, analyzers (`ST001`–`ST028`) |
| `Stunts.Extensions` | Production behaviors (`ObservabilityBehavior`, `SynchronizedBehavior`, `CacheBehavior`, `DataAnnotationsBehavior`, `GuardBehavior`) | Targets `net10.0`, Native AOT compatible, depends on `Stunts` |
| `Stunts.DependencyInjection` | `Decorate<TService>`, `DecorateKeyed<TService>`, `AddStunt<TService>` on `IServiceCollection` | Targets `netstandard2.0` & `net8.0`, Native AOT compatible, depends on `Stunts` |
| `Stunts.DynamicProxy` | Visual Basic, C# 8, or projects disabling compile-time stunts | Sets `EnableCompileTimeStunts=false` and brings `Stunts` |
| `Stunts.CompiledProxy` | Library authors building a *custom* Roslyn generator on `StuntGenerator` | Not for normal consumers; see [references/extenders.md](references/extenders.md) |

## Creating Stunts

`Stunt` (`Stunt.cs` / `Stunt.vb`) is compiled into every project that gets Stunts, directly or through another project or package, and creates the stunts of that project. It has four entry points:

| API | Returns | Purpose |
| --- | --- | --- |
| `Stunt.Of<T>(args)` | `T` | Create a stunt directly without configuring behaviors |
| `Stunt.For<T>(args)` | `StuntReference<T>` | Configure behaviors before construction, then call `.ToObject()` |
| `Stunt.Get<T>(stunt)` | `StuntReference<T>` | Wrap an existing stunt to inspect or modify its live pipeline |
| `Stunt.Builder()` | `StuntBuilder` | Configure behaviors/mixins/targets once, `.Build<T>(args)` many stunts |

Rules and gotchas:
- **Always call `.ToObject()` for interfaces.** C# does not allow user-defined implicit conversions to interfaces (nor VB `Widening` under `Option Strict On`), so implicit conversion only works for classes and delegates. Calling `ToString`/`Equals`/`GetHashCode` on `StuntReference<T>` invokes the reference, not the stunt.
- **Construction timing:** `Stunt.For<T>` constructs lazily on the first `.ToObject()`, and `StuntBuilder.Build<T>()` installs behaviors before construction. Both intercept the constructor (`ConstructorInfo`) and virtual calls made from base constructors. Behaviors added after construction still mutate the live pipeline immediately.
- **`using Stunts`:** Needed for `Build`, an extension method of each project. Implicit in projects that reference `Stunts` or `Stunts.DynamicProxy` themselves with `ImplicitUsings` (or VB implicit imports).
- **Type parameters (`T, T1..T8`):** A base class, if any, must be first (`ST001`), at most one class (`ST002`), non-sealed (`ST003`), with an accessible constructor (`ST006`). Non-virtual class members cannot be intercepted.
- **Delegates:** Pass a single delegate type (`ST010`), optionally with an implementation delegate as the constructor argument (`Stunt.For<Func<int, int, int>>((x, y) => x + y)`). In VB, pass `New Object() {Nothing}` instead of bare `Nothing` to avoid overload ambiguity.

## Behavior Pipeline

Behaviors run outermost-to-innermost in registration order (`AddBehavior` / `InsertBehavior`):

```csharp
var stunt = Stunt.For<ICalculator>()
    .AddBehavior(new RecordingBehavior())
    .AddBehavior((call, next) =>
        call.MethodBase.Name == nameof(ICalculator.Add)
            ? call.CreateValueReturn(call.Arguments.Get<int>("x") + call.Arguments.Get<int>("y"))
            : next(call),
        name: "Add");

ICalculator calc = stunt.ToObject();
```

Key guarantees and primitives:
- **`next` never throws.** Any exception thrown by a downstream behavior, `AppliesTo`, or the target comes back in `result.Exception`. Return `result` unchanged to let it throw to the caller, or inspect/replace it. (Direct calls `call.CreateInvokeReturn()` and `call.Invoke(target)` *do* throw what the member throws.)
- **Constructors are invocations.** `call.MethodBase` is a `ConstructorInfo` and `call.ContractType` is `null`. Guard `AppliesTo` predicates when a behavior reads method return types or specific parameters.
- **Ending a call:** `call.CreateValueReturn(value, ...outputs)`, `call.CreateReturn(...outputs)`, `call.CreateExceptionReturn(ex)`, `call.CreateInvokeReturn()`, or `next(call)`. Pass typed nulls (e.g., `default(string?)`) so overload resolution binds the right parameter type.
- **Mutating calls & results:**
  - Read arguments with `call.Arguments.Get<T>(...)` (throws on `null`) or `GetNullable<T>(...)`; edit in place with `Set` / `SetValue`, or clone via `call.WithArguments(args => ...)` (preserves target, body, `ContractType`, `Context`, `SkipBehaviors`).
  - Replace a successful return value while keeping `ref`/`out` outputs via `result.WithReturnValue(value)` (throws `InvalidOperationException` if `result.Exception != null`).
- **Distinguishing interfaces:** Use `call.ContractType` (the declaring interface/class, delegate type, or `null` for constructors) rather than `call.MethodBase.DeclaringType`.
- **Scoping with `.When(...)` / `AppliesTo`:**
  - `AppliesTo.Methods`, `Properties`, `PropertyGetters`, `PropertySetters`, `Events`, `ExcludingConstructors`, `Awaitables`, `AsyncStreams`, `Contract<T>()`, `Attribute<T>()`, combined with `.And`, `.Or`, `.Not`.
  - Example: `new CacheBehavior().When(AppliesTo.Methods.And(AppliesTo.Contract<ICatalog>()))`.
  - Inside an `IStuntBehavior` class, qualify `Stunts.AppliesTo.*` so it does not collide with the `AppliesTo(IMethodInvocation)` method.
- **Async (`Task`/`ValueTask`) & Streams (`IAsyncEnumerable<T>`):**
  - `call.Proceed(next, async (outcome, again) => ...)` awaits `Task`/`ValueTask` and settles into `ProceedOutcome` (`Value`, `Exception`, `IsCanceled`, `CancellationToken`, `Elapsed`). Calling `again()` restores input arguments and retries.
  - `call.ProceedAround(next, async attempt => ...)` runs setup (locks, rate limiters, Polly `ResiliencePipeline`) before calling `attempt(token?)`. `call.CanDefer()` is `false` for `ref`/`out`/`ref struct`/pointer signatures (cannot suspend across awaits).
  - `call.ProceedStream(next, interceptor)` (`.NET 8+`) wraps `IAsyncEnumerable<T>` enumeration steps (`OnMoveNextAsync`, `OnDisposeAsync`, `OnCompletedAsync`).

## Built-in Behaviors (`Stunts`)

- `DefaultValueBehavior`: Answers unconfigured calls with `DefaultValueProvider` defaults (`default(T)`, completed `Task`/`ValueTask`, empty arrays/`IEnumerable<T>`/`IAsyncEnumerable<T>`/`IQueryable<T>`, value tuples). Register custom factories with `provider.Register<T>(...)`. Add last.
- `DefaultEqualityBehavior`: Implements `Object.Equals` and `Object.GetHashCode` by reference identity.
- `RecordingBehavior`: Records calls and outcomes in `Invocations`. Add first. Not `ICloneable`: on `StuntBuilder`, pass `AddBehavior<RecordingBehavior>()` or `() => new RecordingBehavior()` for per-stunt recorders.
- `ExceptionMappingBehavior`: Translates exceptions via `Func<Exception, Exception?>` (returning `null` preserves original unless `swallow: true`, which returns defaults or ends async streams cleanly).
- `NotifyPropertyChangeBehavior`: Raises `INotifyPropertyChanging` / `INotifyPropertyChanged` on setters (optional `shortCircuitUnchanged: true`). Implements `ICloneable` (cloned per stunt by `StuntBuilder`).
- `TargetBehavior`: Forwards calls to a fixed instance, lazy `Func<object?>`, or per-call `TargetBehavior.Route(...)` selector (`null` falls through to `next`). Use `TargetBehavior.Borrowed(...)` / `forwardDispose: false` when an external owner disposes the target. Inspect without forcing creation via `IsTargetCreated` and `TryGetTarget(out object?)`.
- `MixinBehavior<TContract>`: Routes calls for interface `TContract` (and its base interfaces) to a dedicated instance or lazy factory using `ContractType`, with zero reflection on compiled stunts.
- **`StuntBuilder.Forward(...)` & `StuntBuilder.Mixin<TContract>(...)`:** Match registrations per `Build` call. Order is always: builder `Behaviors` (outermost) -> matched `Mixin`s in registration order -> matched `Forward` target for any remaining requested types (innermost).

## Production Behaviors (`Stunts.Extensions`)

Target framework: `net10.0` (Native AOT compatible). Recommended outer-to-inner pipeline order:
1. `ObservabilityBehavior(logger, meter)` — `ILogger` (`StuntInvocation`), `Meter` (`stunts.invocation.duration` in seconds), `ActivitySource` (`"Stunts"`). Arguments are omitted by default; opt in with `.WithArguments()` or `.WithRedaction(...)`.
2. `SynchronizedBehavior([syncRoot])` — serializes sync, `Task`/`ValueTask` (non-blocking), and per-step `IAsyncEnumerable<T>` calls. Re-entrant callbacks from the held flow throw `InvalidOperationException` instead of deadlocking. Implements `ICloneable` (per-stunt gate unless shared `syncRoot` is passed).
3. Resilience / retry (`ProceedAround`) — retries wrap caching so failed attempts are not cached.
4. `CacheBehavior([memoryCache], ...)` — per-stunt memoization (cloned per stunt) or shared `IMemoryCache`, with stampede coalescing, `Task<T>`/`ValueTask<T>` unwrapping, and `CancellationToken` excluded from default keys. Skips `void`, non-generic `Task`/`ValueTask`, accessors, `ref`/`out`, and streams.
5. `DataAnnotationsBehavior` / `GuardBehavior` — placed immediately before the target (or ahead of caching to reject invalid inputs early). `DataAnnotationsBehavior` uses compile-time `NativeValidation` (`[StuntGenerator]`, `[Validated]`, or `[assembly: Validate<T>]`); both throw synchronously on sync members and return faulted awaitables on `Task`/`ValueTask`.

## Microsoft DI (`Stunts.DependencyInjection`)

- `services.Decorate<TService>(stunt => ...)` and `services.DecorateKeyed<TService>(key, stunt => ...)`: Replace closed registrations in place with stunts wrapping `TargetBehavior.Borrowed(inner)`. Interfaces and delegates only; implementation classes may be `sealed` or `internal`. Preserves lifetimes, container disposal, and `[ServiceKey]`.
- `services.AddStunt<TService>(lifetime, stunt => ...)`: Registers a targetless stunt implemented by its behaviors (completes `Dispose`/`DisposeAsync`; unhandled calls throw `NotImplementedException`).
- Inside `configure`: `stunt.AddBehavior<TBehavior>()` resolves via `IServiceProvider` or `ActivatorUtilities`; `ICloneable` behaviors clone per resolved instance; factories run per resolved instance.
- Each call site acts as `[StuntGenerator]` for `TService`. Generic wrappers calling `Decorate`/`AddStunt` must also carry `[StuntGenerator]`.

## Compile-Time Generation, Generic Wrappers & Native AOT

- **Custom factories & wrappers:** Annotate any factory method calling `Stunt` with `[StuntGenerator]`. Generic methods forwarding their own type parameters to a stunt factory are *wrappers* and must be annotated (`ST016`, code fix available). Wrappers cannot use containing-type parameters (`ST017`), be virtual/interface members (`ST018`), or recurse/exceed depth 8 (`ST019`).
- **Runtime-discovered types:** Register closed combinations explicitly with `[assembly: Stunt<T, T1..T8>]`. Unregistered requests fall back to `Stunts.DynamicProxy` when the application has it and the runtime supports dynamic code; otherwise they throw `NotSupportedException` containing the exact attribute to add.
- **Native AOT (`.NET 8+`):**
  - Compiled stunts register typed constructors via `[ModuleInitializer]` without reflection.
  - Use `Ref.Create<T>()` instead of `Ref.Create(Type, object?)`.
  - Ref-struct signatures require `.NET 9+`, `C# 13+` (`ST023`), and `AllowUnsafeBlocks=true` (`ST009`, enabled by `Stunts`).
  - Set `<PublishAot>true</PublishAot>` or `<IsAotCompatible>true</IsAotCompatible>` to surface `ST014` (runtime proxy fallback) and `ST015` (remaining `MakeGenericMethod` calls or `IQueryable` defaults).
- C# compile-time stunts and handwritten code can access internals of direct project references by default, including under Native AOT. Set `StuntsProjectInternals=false` to opt out. Use `<StuntsAccessInternals Include="AssemblyName" />` to select specific assemblies independently.
- Generated stunts and the `Stunt` class are `[Embedded]`: C# code in other projects cannot name them, so a library and its tests can both stunt the same types without `CS0436`. The tests have their own `Stunt` class without a `Stunts` reference. `StuntReference<T>` and `StuntBuilder` are types of `Stunts.dll` that projects can share. Set `EmbedStunts=false` in the project that generates them to share them.
- **Useful MSBuild properties:** `EnableCompileTimeStunts` (`true` on C# unless `Stunts.DynamicProxy` is installed), `EmbedStunts`, `IncludeStuntApi` (`false` leaves the `Stunt` class out of a project), `StuntsCacheDir`, `EnableStuntsCache`, `EmitCompilerGeneratedFiles`, `SkipCompilerExecution`, `DebugStuntGenerator`. Set `STUNTS_PROFILE=<path>` to log generator timings and cache hits/misses.

## Reference Guides

- **Diagnostics (`ST001`–`ST028`) and fixes:** See [references/diagnostics.md](references/diagnostics.md).
- **Building a custom source generator on `Stunts.CompiledProxy`:** See [references/extenders.md](references/extenders.md).
