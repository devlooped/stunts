# Stunts Benchmarks

Compares **Stunts** (compile-time generated proxies), **Stunts.DynamicProxy** (run-time Stunts over Castle), and raw **Castle.DynamicProxy** (`Castle.Core`) across build time, cold first-use runtime, steady-state runtime, and managed allocations.

Run from the repository root with PowerShell 7, the .NET 10 runtime, and a .NET SDK that supports C# 14.

```powershell
# Default: 100-type and 1,000-type interception scenarios + full 6k+ real-world corpus (3 samples)
pwsh -File benchmarks/run.ps1
```

## Examples

```powershell
# Quick smoke check reusing already-packed packages in bin/
pwsh -File benchmarks/run.ps1 -Mode Scenarios -TypeCounts 14 -InstancesPerType 2 -InvocationsPerMethod 2 -Samples 1 -StuntsFeed bin

# Synthetic large-scale interception scenarios at 100, 1,000, and 6,000 distinct types
pwsh -File benchmarks/run.ps1 -Mode Scenarios -TypeCounts 100,1000,6000 -Samples 3

# Full real-world corpus (6,417 closed types + 876 generic wrappers from Acceptance/Compiled)
pwsh -File benchmarks/run.ps1 -Mode Corpus -Samples 3

# Direct two-way comparison: Stunts (compiled) vs raw Castle.DynamicProxy on selected scenarios
pwsh -File benchmarks/run.ps1 -Mode Scenarios -Libraries Stunts,Castle.DynamicProxy -Scenarios Stub,Pipeline,Async,Mixin -TypeCounts 1000
```

## Interception Scenarios

Each synthetic scale distributes `-TypeCounts` distinct proxy types across the selected `-Scenarios` (all compiled and registered together in one assembly):

| Scenario | What it tests |
| --- | --- |
| `Stub` | Targetless interface interception reading an argument and returning a computed value. |
| `Forwarding` | Transparent target forwarding (`TargetBehavior` vs `CreateInterfaceProxyWithTarget` + pass-through `IInterceptor`). |
| `Pipeline` | Chained multi-interceptor AOP decoration: guard + call counter, return-value transform, and target forwarding. |
| `Async` | Async `Task<int>` and `ValueTask<int>` interception (`Proceed` vs raw `IInterceptor` awaitable wrapping). |
| `ClassProxy` | Concrete base class virtual method override calling `base` (`next` vs `invocation.Proceed()`). |
| `RefOut` | Interception of methods with `ref` and `out` parameters mutating outputs on the return path. |
| `Mixin` | Multi-interface proxy routing a secondary `IMixinStamp` contract to a mixin instance alongside the main target. |

## Real-World 6k+ Corpus (`-Mode Corpus`)

The current runner input is the package snapshot in `src/Acceptance/Compiled/Stunts.cs` and `src/Acceptance/Compiled/Stunts.props`. It covers about 50 NuGet packages plus `Microsoft.AspNetCore.App` and contains 6,417 closed types and 876 generic wrappers. The [published benchmark results](../docs/guide/benchmarks.md#real-world-6k-corpus-corpusinterfaces) use an earlier snapshot.

- **Build**: Compiles all 7,293 corpus proxy call sites with `Stunts` (cold and warm `StuntCache` rebuilds), `Stunts.DynamicProxy`, and an equivalent raw `Castle.DynamicProxy` catalog referencing the same types.
- **Runtime**: `CorpusInterfaces` selects proxyable interfaces from the catalog of 6,417 closed types, creates configured proxies, and intercepts `ToString()`. The same assembly runs all 7 interception scenarios (`-CorpusScenarioTypes`, default 70).

## Measurements

- **Build**: Separate Release projects per library with restore and workload generation outside timing. Both `Cold rebuild` (empty `StuntsCacheDir`) and `Warm rebuild` (reused cache) run with `--disable-build-servers -m:1 -p:UseSharedCompilation=false` (and `STUNTS_PROFILE` for Stunts) and report wall time, MSBuild `Csc` duration, `Stunts.StuntGenerator` duration, and output assembly size.
- **Runtime**: Each sample runs in a fresh process using a virtual `Workload` base class (keeping the harness off the runtime interface dispatch cache) and reports:
  - `Startup`: wall time and managed bytes allocated up to `Main` entry (captures `[ModuleInitializer]` registration cost).
  - `Process wall`: total process wall time end-to-end.
  - `FirstUse`: cold pass before warmup (captures Castle `Reflection.Emit` proxy generation, first lookups, and JIT) per scenario (`Create`, `Invoke`) and `Total`.
  - `Steady`: warmed pass after GC (`GC.Collect()`), reporting elapsed milliseconds and exact managed allocations (`GC.GetTotalAllocatedBytes(precise: true)`) per scenario (`Create`, `Invoke`) and `Total`.

Artifacts are written under `artifacts/benchmarks/<timestamp>-<id>/` (`config.json`, `samples.csv`, `summary.csv`, `comparison.csv`, logs, and generated projects).
