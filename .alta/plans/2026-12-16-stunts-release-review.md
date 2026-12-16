---
title: Stunts 1.0 release review
status: in-progress
created: 2026-12-16
summary: Hold 1.0 until generated calls preserve writes and target selection, observers preserve outcomes and redaction, and supported signatures compile. Simplify the behavior contract before it becomes permanent.
---

# Stunts 1.0 release review

**Hold 1.0.** A proxy with no behaviors can silently lose a write. Adding a pass-through behavior can change a fault into cancellation, and a redacted argument can reach the logger through a Stunts exception. These failures undermine the core promise that a behavior changes only what it chooses to change.

I would keep `Stunt.Of`, `For`, `Get`, `Builder`, the explicit `ToObject()` pattern and the runtime `Type` factory. The highest-value signature change is in the code every behavior author writes.

| Priority | Release decision |
| --- | --- |
| Block stable | Lost writes, wrong targets, changed async outcomes, redaction leaks and compiler errors. Reproduced in memory. |
| Before API freeze | Adopt `NextHandler`, protect parameter identity and make argument capture opt-in. |
| Fix before stable if possible | Construction scope, third-party stunts, context, recording, defaults and mixed outputs. These can ship compatibly. |

## Approved breaking changes

### Give the continuation one argument

The pipeline discards the second argument in [BehaviorPipeline.cs](src/Stunts/BehaviorPipeline.cs#L144). [IStuntBehavior.cs](src/Stunts/IStuntBehavior.cs#L22) still requires authors to pass the continuation to itself. Supplying a different handler compiles and has no effect.

```csharp
public delegate IMethodReturn NextHandler(IMethodInvocation invocation);
public delegate IMethodReturn ExecuteHandler(IMethodInvocation invocation, NextHandler next);

// IStuntBehavior
IMethodReturn Execute(IMethodInvocation invocation, NextHandler next);

// Before
stunt.AddBehavior((call, next) => next(call, next));
// After
stunt.AddBehavior((call, next) => next(call));
```

Keep the invocation argument so a behavior can substitute a call. Keep the snapshot and ability to call the remainder repeatedly. Change `Proceed`, anonymous and built-in behaviors, Extensions, samples and tests together. This breaks compiled behaviors and source using the old continuation. Parallel overloads would make common lambdas ambiguous.

### Protect parameter identity while allowing value edits

[ArgumentCollection.cs](src/Stunts/ArgumentCollection.cs#L80) exposes the array shared through [MethodMetadata.cs](src/Stunts/MethodMetadata.cs#L18) and [MethodInvocation.Create.cs](src/Stunts/MethodInvocation.Create.cs#L23). In a direct `MethodInvocation.Create` probe, changing one element on a call to `Substring(int)` made a later call reject its integer as a string. Independently, `args["a"] = args["b"]` on two `ref int` parameters caused output lookup for `a` to throw.

Expose a genuinely read-only view over privately owned metadata. Copy external arrays at public boundaries, keep trusted cached arrays internal, and remove the string indexer setter from `IArgumentCollection` and `ArgumentCollection`. Route typed edits through `SetValue` by position or name. Migrate direct assignments to `args.SetValue("a", args.GetValue("b"))`. This changes the array property type and removes a setter. It also prevents a behavior from accidentally redirecting output to another parameter.

### Make argument capture opt-in

[ObservabilityArguments.cs](src/Stunts.Extensions/ObservabilityArguments.cs#L22) copies every raw argument by default, including constructor arguments. The guide presents the default logger and meter constructor as production usage. Keep member, duration and outcome by default. Require an explicit choice to capture argument values, with redaction applied before both logging and tagging. This changes the documented telemetry default. Preserve existing event and metric names. For migration, add an explicit `WithArguments()` opt-in and let `WithRedaction(...)` opt in to projected values. Exception leakage below needs fixing regardless of this choice.

## Release blockers

### 1. Generated calls lose writes

```csharp
var cell = Stunt.Of<Cell>();
cell.Value() = 42;
// cell.Data was still 1

public class Cell
{
    public int Data = 1;
    public virtual ref int Value() => ref Data;
}
```

[DirectStuntEmitter.cs](src/Stunts.CompiledProxy/DirectStuntEmitter.cs#L2289) passes the value to `CreateValueReturn`. [AsRef<T>](src/Stunts/MethodReturnExtensions.cs#L43) allocates a new cell for that value. The returned reference points at the copy. [DelegateTests.cs](src/Stunts.UnitTests/Castle/DelegateTests.cs#L181) checks the initial value, then tests writes only for a behavior-supplied `Ref<T>`.

[Ref/out emission](src/Stunts.CompiledProxy/DirectStuntEmitter.cs#L2467) also gives each parameter its own local and copies back only on success. Passing the same variable twice to a body doing `x = 2; y++;` yielded 1 instead of 3. A body doing `x = 2; throw ...;` left the caller's original 0.

Preserve native references on direct calls with no behaviors. For intercepted calls keep explicit `Ref<T>` storage and preserve target storage where possible. Where the object pipeline cannot represent a live alias, fail explicitly before executing an unsupported operation. Never return a detached writable copy as a forwarded reference. Do not retain a managed address in a heap object to achieve this. Test writes, reads after later mutations, aliased inputs and exception exits.

### 2. Forwarding can skip the requested target

| Call through `TargetBehavior` | Observed | Expected |
| --- | --- | --- |
| Interface `int Read(in int x)` | `NotImplementedException` | Target returns 7 |
| Interface `int Read(ReadOnlySpan<char> x)` | `NotImplementedException` | Target returns length 5 |
| `Func<int>` with implementation returning 1, supplied target returning 42 | 1 | 42 |
| Same delegate without implementation, including builder forwarding | `NotImplementedException` | 42 |

[DirectStuntEmitter.cs](src/Stunts.CompiledProxy/DirectStuntEmitter.cs#L2626) and [HolderEmitter.cs](src/Stunts.CompiledProxy/Processors/HolderEmitter.cs#L151) require a base call to generate forwarding. [Delegate emission](src/Stunts.CompiledProxy/DirectStuntEmitter.cs#L3397) hardwires `this.implementation`, and omits the invoker when that field is null. [DelegateScaffold.cs](src/Stunts.CompiledProxy/Processors/DelegateScaffold.cs#L265) does the same.

Synthesize the external call independently of the stunt body. Branch on target identity, keep `HasImplementation` about the stunt alone, and preserve argument edits and holder invalidation. Test inside the active call for spans.

### 3. An observer changes async failures and retry outputs

```csharp
var error = new OperationCanceledException("stop");
var task = Task.FromException<int>(error);
// A pass-through ExceptionMappingBehavior wrapping this result threw
// ArgumentOutOfRangeException("cancellationToken") before returning a task.
```

[AsyncRegistry.cs](src/Stunts/AsyncRegistry.cs#L277) treats every `OperationCanceledException` as cancellation. The completed path calls `Task.FromCanceled` with a token that may never have been canceled. The delayed path produced `Canceled` for the same fault. This conflicts with [GuardBehaviorTests.cs](src/Stunts.UnitTests/GuardBehaviorTests.cs#L76).

Carry actual completion state through unwrap, `ProceedOutcome`, observation and rewrapping. Expose `IsCanceled` and a distinct canceled factory. Keep `FromException` faulted. Preserve the original exception and real cancellation token, including cancellation without a signaled token. Consume each `ValueTask` only once.

[ProceedExtensions.cs](src/Stunts/ProceedExtensions.cs#L211) also merges each attempt into the same mutable arguments. After `again()`, choosing the first outcome returned attempt one's value with attempt two's `ref` output (`1/2`). Keep per-attempt outputs and apply the selected set. For awaitables, caller-visible by-ref outputs are fixed when the method returns.

### 4. Redaction misses the error path

With `Drop("password")` on an already constructed stunt, the formatted message omitted the argument. The exception passed to `ILogger` still said `Member void Save(string password: "do-not-log") does not have an implementation.` [BehaviorPipeline.cs](src/Stunts/BehaviorPipeline.cs#L150) formats the invocation, [MethodInvocation.cs](src/Stunts/MethodInvocation.cs#L48) does likewise, and [ObservabilityBehavior.cs](src/Stunts.Extensions/ObservabilityBehavior.cs#L179) logs the exception.

Use signature-only text for library errors, without formatting user values. Keep explicit debugger displays separate. Document that target exceptions can contain arbitrary text. Guard the guide's redactor with `call.Arguments.Contains(...)` since it also runs on constructors. The unconditional example threw before materialization. Isolate [activity startup](src/Stunts.Extensions/ObservabilityBehavior.cs#L90) too. A throwing `ActivityStarted` listener prevented the target from running despite the guide's listener guarantee. Restore the caller's activity and proceed once. Keep user redaction failures fail-closed.

### 5. Legal consumer types produce uncompilable generated C#

| Minimal trigger | Both emitters | Remedy |
| --- | --- | --- |
| `interface IEntry { string Name { get; init; } }` | `CS8852` in the forwarding lambda | Avoid assignment to another instance's init-only property. Preserve legal initialization and explicitly reject unsupported forwarding. |
| `struct Dto { public required int Id { get; init; } }` returned from `IQuery.Get()` | Two `CS9035` errors, even without default behaviors | Use `default(Dto)` for this implicit constructor in both generated factories. Preserve valid user-defined constructors. |

See [setter emission](src/Stunts.CompiledProxy/DirectStuntEmitter.cs#L3019), [default registration](src/Stunts.CompiledProxy/DirectStuntEmitter.cs#L3548) and [CSharpAot.cs](src/Stunts.CompiledProxy/Processors/CSharpAot.cs#L109). Include required-member and constructor facts in `StuntFingerprint` when they affect generated defaults. Test a warm cache after changing only the returned struct.

## Other reproducible fixes before stable

| Impact | Cause and recommended fix |
| --- | --- |
| An unrelated `Stunt.Of<IInner>()` created in an outer constructor inherited the outer target and failed with `InvalidCastException`. | [Stunt.cs](src/Stunts.Package/Stunt.cs#L93) and [builder creation](src/Stunts.Package/Stunt.cs#L266) override the ambient factory throughout construction. Scope implicit seeding to the requested pipeline, consuming the seed before materializing factories. Delegate subsequent creations to the previous factory. Mirror in VB and verify Castle's lazy initialization. |
| A live hand-written `IStunt` backed by `List<IStuntBehavior>` received a marker that threw `NotSupportedException` on execution. | [StuntExtensions.cs](src/Stunts/StuntExtensions.cs#L143) recognizes only an internal collection as live. Mark pending registrations explicitly in the builder and lazy reference. Treat ordinary third-party lists as live. Existing tests use the internal collection. |
| `CreateInvokeReturn(call.Arguments)` lost the caller's context even when given the same arguments. | [MethodInvocation.cs](src/Stunts/MethodInvocation.cs#L129) constructs a bodyless invocation. Share the call's context, skip set, implementation and capability when substituting arguments. Keep the original values intact. |
| `RecordingBehavior` recorded zero calls for a throwing forwarded target. | [RecordingBehavior.cs](src/Stunts/RecordingBehavior.cs#L34) appends only after a normal return. Record a thrown failure once, then rethrow unchanged. Update [DynamicStuntFactoryTests.cs](src/Stunts.UnitTests/DynamicStuntFactoryTests.cs#L46), which currently expects missing calls, to match the guide's “every call” promise. |
| `Register<int[]>(() => new[] { 42 })` returned an empty array. | [DefaultValueProvider.cs](src/Stunts/DefaultValueProvider.cs#L97) looks up `Array` first. Resolve the exact type before the family and verify unregister restores the family default on JIT and AOT. |
| For `TryGet(string key, out int value)`, following the guide's output-only description with `call.CreateValueReturn(true, 42)` produced `TargetParameterCountException`. | [MethodInvocationExtensions.cs](src/Stunts/MethodInvocationExtensions.cs#L130) expects **all** arguments. Keep existing full-list calls working. Accept output-only arity for mixed signatures by filling input slots from the invocation. Document both forms and test `in` separately. |

## Steps

Phase 1 started from `5860dd2`. Both emitters passed the held-argument tests after #409.
Both still lost writes (observed `(1, 42, 1, 0)`, expected `(42, 7, 3, 2)`), ignored the
delegate target with a body and threw without one, and produced CS8852 and CS9035.
The regression PR marks confirmed failures with the phase that enables them so each
intermediate revision can pass CI.

The runtime tests reproduced 13 failures. The observer tests reproduced 27, including
all 16 combinations of awaitable type, timing and completion state. On current main a
signaled token turns an OperationCanceledException fault into cancellation, while a
canceled task with no signaled token becomes faulted.

- [x] 1. Add the failing examples to `src/Stunts.UnitTests` before changing behavior. Use `Phase3ArchitectureTests` to run both generator paths against the expected C# behavior. Parity alone passed the same bugs twice.
- [x] 2. Migrate the behavior and argument contracts across packages and samples, and record API deltas in `PublicAPI.Unshipped.txt` including removals. Keep generated consumers and the C# and VB content in sync.
- Phase 2 landed in #411 after the 530 passing repository tests and the 13 C# sample and 3 VB tests against local packages. The original test PR was #410.
- [x] 3. Fix aliasing, target selection, init accessors and default emission in both generators. Report unsupported signatures at the request site using the existing diagnostic conventions. Track any new rule in `AnalyzerReleases.Unshipped.md`.
  - [x] Preserve direct references and reject forwarding that would detach them. A packaged probe on .NET 8 and 10 verified a single target's property, aliased arguments, exception writes and rejection before invoking the target. The limitation depends on the active behavior list and actual argument storage, so it is checked at call time.
  - [x] Honor the selected delegate target.
  - [x] Handle init-only accessors.
  - [x] Emit valid defaults for structs with required members and test cache invalidation.
- [x] 4. Fix completion state, attempt outputs, redaction and observer isolation. Cover `Task`, `Task<T>`, `ValueTask` and `ValueTask<T>` with completed and delayed success, faults and cancellation.
- [ ] 5. Fix construction scope, hand-written stunts, invocation context, recording, array defaults and mixed outputs. Extend the corresponding scenario and dynamic proxy tests.
- [ ] 6. Update `AGENTS.md`, `readme.md`, `docs/guide/` and the RC migration notes. Prepare a new candidate for downstream validation before freezing the shipped baselines.

## How it is verified

- [ ] Run `dotnet build` then `dnx --yes retest -- --no-build`. Verify the new regressions actually execute. Run both repository format verification commands.
- [ ] Pack the candidate, run `src/Acceptance/Acceptance.slnx` and `samples/Samples.slnx` against it, and verify nonzero discovery. Include C#, VB, dynamic, transitive and Framework compiler checks.
- [ ] Publish and execute `src/Acceptance/CompiledAot` for .NET 8 and 10 with warnings as errors. Exercise registered defaults and async outcomes. Build a standalone generator consumer and a downstream behavior against the new API.
- [ ] Require release workflow checks before stable. If the contract changes need revision, keep the RC line open and revise before 1.0.

## Approved decisions

| Decision | Approved choice |
| --- | --- |
| Continuation | Adopt `NextHandler` and call `next(call)`. Recompile downstream behaviors against the next candidate. |
| Argument API | Expose read-only parameter metadata and allow value-only edits through `SetValue`. |
| Observability | Make argument values opt-in. Always remove argument values from Stunts-generated failures. |
| By-reference semantics | Prioritize correct forwarding. Reject unsupported operations explicitly where preserving aliases is infeasible, with diagnostics for statically detectable limitations. |

<details><summary>Evidence and limits</summary>

Reviewed worktree `89c51dd` against the local `1.0.0-rc` package at `fc1ea39`. The runtime, Extensions, generator and factory sources are unchanged between those revisions. In-memory Roslyn probes used the RC runtime and generator, checkout factory files and .NET 10 references. The observer probes included the checkout's observability sources. The five numbered sections report observed failures. I repeated the by-reference, target forwarding and compilation cases with the default generator and an unmarked no-op fixup forcing the syntax driver.

Parallel reviews sampled generator discovery, fingerprinting, emission gates, package targets and async behavior. They supplied useful test and contract context. The review did not run the full solution, packaged matrix, native binaries or a downstream Moq build. Those remain verification steps. No product changes were made.

</details>
