---
title: Benchmarks
---

# Benchmarks

This page compares compile-time **Stunts** against raw **Castle.DynamicProxy** (`Castle.Core`
`5.2.1`) across build time, process startup, cold first-use runtime, steady-state runtime, and
exact managed allocations (`GC.GetTotalAllocatedBytes(precise: true)`).

<div class="stunts-kpi-grid">
  <div class="stunts-kpi-card">
    <div class="stunts-kpi-value">5.8x faster</div>
    <div class="stunts-kpi-label">End-to-end process wall (6k+ corpus)</div>
    <div class="stunts-kpi-detail">878 ms vs 5.13 s raw Castle across 6,363 compiled types &amp; 1,356 real-world interfaces.</div>
  </div>
  <div class="stunts-kpi-card">
    <div class="stunts-kpi-value">4.4x–5.3x faster</div>
    <div class="stunts-kpi-label">Steady-state runtime (100 &amp; 1,000 types)</div>
    <div class="stunts-kpi-detail">16.80 ms / 12.65 MB vs 74.59 ms / 36.75 MB (2.9x less memory) at 1,000 types.</div>
  </div>
  <div class="stunts-kpi-card">
    <div class="stunts-kpi-value">59.7x less</div>
    <div class="stunts-kpi-label">Cold creation allocations (6k+ corpus)</div>
    <div class="stunts-kpi-detail">1.84 MB vs 109.53 MB creating 1,356 real-world interfaces on first use (15.6x faster).</div>
  </div>
  <div class="stunts-kpi-card">
    <div class="stunts-kpi-value">12x–19x faster</div>
    <div class="stunts-kpi-label">Steady-state proxy creation</div>
    <div class="stunts-kpi-detail">2.5x–6.0x fewer bytes across all 7 interception scenarios at 1,000 types.</div>
  </div>
</div>

## Runtime and startup scaling

Compile-time `Stunts` avoids runtime `Reflection.Emit` proxy generation. As the number of distinct
proxy types grows from `100` to `1,000` to `6,363`, end-to-end process wall time stays near a
second while Castle.DynamicProxy spends multiple seconds and over 100 MB emitting dynamic IL.
Lazy hash-based registration keeps `Stunts` startup flat even with 6,363 generated types in one
assembly.

<div id="chart-scale-runtime"></div>

<details class="stunts-details">
  <summary>Exact numbers across scales (3-sample medians)</summary>
  <div class="stunts-details-body">

{.table}
| Scale | Metric | Stunts (Compiled) | Castle.DynamicProxy | Stunts / Castle |
| --- | --- | ---: | ---: | ---: |
| `100-types` | Startup (Wall / Alloc) | 50.4 ms / 665 KB | 47.4 ms / 659 KB | 1.06x / 1.01x |
| `100-types` | Process wall | **198.8 ms** | 309.0 ms | **0.64x** (1.6x faster) |
| `100-types` | FirstUse:Total (Wall / Alloc) | **100.1 ms / 1.79 MB** | 203.4 ms / 10.07 MB | **0.49x / 0.18x** |
| `100-types` | Steady:Total (Wall / Alloc) | **1.39 ms / 1.26 MB** | 7.32 ms / 3.66 MB | **0.19x / 0.35x** |
| `1000-types` | Startup (Wall / Alloc) | 56.5 ms / 665 KB | 46.5 ms / 659 KB | 1.21x / 1.01x |
| `1000-types` | Process wall | **922.3 ms** | 5.24 s | **0.18x** (5.7x faster) |
| `1000-types` | FirstUse:Total (Wall / Alloc) | **736.3 ms / 17.90 MB** | 4.99 s / 100.77 MB | **0.15x / 0.18x** |
| `1000-types` | Steady:Total (Wall / Alloc) | **16.80 ms / 12.65 MB** | 74.59 ms / 36.75 MB | **0.23x / 0.34x** |
| `corpus-6k` | Startup (Wall / Alloc) | 74.7 ms / 725 KB | 53.0 ms / 721 KB | 1.41x / 1.01x |
| `corpus-6k` | Process wall | **877.9 ms** | 5.13 s | **0.17x** (5.8x faster) |
| `corpus-6k` | FirstUse:Total (Wall / Alloc) | **367.2 ms / 3.14 MB** | 4.60 s / 116.70 MB | **0.08x / 0.03x** |
| `corpus-6k` | Steady:Total (Wall / Alloc) | **6.42 ms / 1.57 MB** | 13.27 ms / 5.89 MB | **0.48x / 0.27x** |

  </div>
</details>

## Real-world 6k+ corpus (`CorpusInterfaces`)

The `corpus-6k` benchmark compiles the full `src/Acceptance/Static` package snapshot (~50 NuGet
packages plus `Microsoft.AspNetCore.App`: 6,293 closed types and 864 generic wrappers) alongside
70 scenario types (**6,363** proxy types total). At runtime, `CorpusInterfaces` creates a
configured proxy and intercepts `ToString()` across all **1,356** real-world interfaces supported
by both Stunts and Castle.DynamicProxy.

<div id="chart-corpus-6k"></div>

<details class="stunts-details">
  <summary>Exact numbers for CorpusInterfaces (1,356 real-world interfaces)</summary>
  <div class="stunts-details-body">

{.table}
| Phase | Stunts (Compiled) | Castle.DynamicProxy | Stunts / Castle |
| --- | ---: | ---: | ---: |
| `FirstUse:Create` (Wall) | **272.8 ms** | 4,251.6 ms | **0.06x** (15.6x faster) |
| `FirstUse:Create` (Alloc) | **1.84 MB** | 109.53 MB | **0.02x** (59.7x less) |
| `FirstUse:Invoke` (Wall) | **20.49 ms** | 55.35 ms | **0.37x** (2.7x faster) |
| `FirstUse:Invoke` (Alloc) | **67 KB** | 141 KB | **0.48x** (2.1x less) |
| `Steady:Create` (Wall) | **5.43 ms** | 6.55 ms | **0.83x** (1.2x faster) |
| `Steady:Create` (Alloc) | **632 KB** | 3.18 MB | **0.20x** (5.0x less) |
| `Steady:Invoke` (Wall) | **0.13 ms** | 0.36 ms | **0.35x** (2.9x faster) |
| `Steady:Invoke` (Alloc) | **65 KB** | 141 KB | **0.46x** (2.2x less) |

  </div>
</details>

## Build time and assembly size tradeoff

Moving proxy generation to compile time shifts work from every process launch to the build.
`StuntGenerator` itself stays fast — **0.27 s** at 100 types, **0.39 s** at 1,000 types, and
**1.23 s** cold (**0.76 s** warm from `StuntCache`) for all 6,363 real-world types — while Roslyn
`Csc` compiling the generated C# accounts for the build time and output DLL size delta.

<div id="chart-build-tradeoff"></div>

<details class="stunts-details">
  <summary>Exact build and DLL size numbers (3-sample medians)</summary>
  <div class="stunts-details-body">

{.table}
| Scale | Metric | Stunts (Compiled) | Castle.DynamicProxy | Stunts / Castle |
| --- | --- | ---: | ---: | ---: |
| `100-types` | Cold rebuild (Wall / Csc / Gen) | 2.62 s / 1.68 s / 0.27 s | 2.11 s / 1.17 s / — | 1.24x |
| `100-types` | Warm rebuild (Wall / Csc / Gen) | 2.56 s / 1.67 s / 0.25 s | 2.10 s / 1.18 s / — | 1.22x |
| `100-types` | Output DLL size | 291 KB | 124 KB | 2.34x |
| `1000-types` | Cold rebuild (Wall / Csc / Gen) | 6.93 s / 6.00 s / 0.39 s | 3.28 s / 2.35 s / — | 2.11x |
| `1000-types` | Warm rebuild (Wall / Csc / Gen) | 6.74 s / 5.79 s / 0.36 s | 3.31 s / 2.39 s / — | 2.04x |
| `1000-types` | Output DLL size | 2.91 MB | 1.17 MB | 2.48x |
| `corpus-6k` | Cold rebuild (Wall / Csc / Gen) | 54.24 s / 53.10 s / 1.23 s | 8.24 s / 7.16 s / — | 6.58x |
| `corpus-6k` | Warm rebuild (Wall / Csc / Gen) | 55.86 s / 54.67 s / 0.76 s | 8.14 s / 7.04 s / — | 6.86x |
| `corpus-6k` | Output DLL size | 26.30 MB | 1.55 MB | 17.00x |

  </div>
</details>

## Interception scenarios at 1,000 types

The `1000-types` benchmark distributes 1,000 distinct proxy types evenly across seven scenarios
(142–143 types and 568–572 proxy instances per scenario, 22,720–22,880 intercepted calls per
scenario):

{.table}
| Scenario | Description |
| --- | --- |
| `Stub` | Targetless interface proxy reading an `int` argument and returning a computed value. |
| `Forwarding` | Transparent target forwarding (`TargetBehavior` vs `CreateInterfaceProxyWithTarget` + pass-through `IInterceptor`). |
| `Pipeline` | Chained AOP decorator: guard + call counter, return-value transform (`+10`), and target forwarding. |
| `Async` | Async `Task<int>` and `ValueTask<int>` interception (`Proceed` vs raw `IInterceptor` awaitable wrapping). |
| `ClassProxy` | Concrete base class virtual method override calling `base` (`next` vs `invocation.Proceed()`). |
| `RefOut` | Methods with `ref` and `out` parameters mutating outputs on the return path. |
| `Mixin` | Multi-interface proxy routing `IMixinStamp` calls to a mixin instance alongside the main target. |

### Proxy creation (`1000-types`)

<div id="chart-scenarios-create"></div>

<details class="stunts-details">
  <summary>Exact proxy creation numbers (1,000 types, 3-sample medians)</summary>
  <div class="stunts-details-body">

{.table}
| Scenario | Phase | Stunts (Compiled) | Castle.DynamicProxy | Stunts / Castle |
| --- | --- | ---: | ---: | ---: |
| `Stub` | FirstUse:Create | **36.1 ms / 283 KB** | 117.7 ms / 5.76 MB | **0.31x / 0.05x** |
| `Stub` | Steady:Create | **0.45 ms / 142 KB** | 8.25 ms / 847 KB | **0.05x / 0.17x** |
| `Forwarding` | FirstUse:Create | **26.9 ms / 340 KB** | 291.1 ms / 10.05 MB | **0.09x / 0.03x** |
| `Forwarding` | Steady:Create | **0.45 ms / 277 KB** | 7.89 ms / 801 KB | **0.06x / 0.35x** |
| `Pipeline` | FirstUse:Create | **30.4 ms / 439 KB** | 474.9 ms / 10.07 MB | **0.06x / 0.04x** |
| `Pipeline` | Steady:Create | **0.53 ms / 325 KB** | 7.92 ms / 820 KB | **0.07x / 0.40x** |
| `Async` | FirstUse:Create | **42.9 ms / 514 KB** | 677.8 ms / 10.98 MB | **0.06x / 0.05x** |
| `Async` | Steady:Create | **0.58 ms / 243 KB** | 8.36 ms / 798 KB | **0.07x / 0.30x** |
| `ClassProxy` | FirstUse:Create | **27.9 ms / 294 KB** | 837.8 ms / 11.35 MB | **0.03x / 0.03x** |
| `ClassProxy` | Steady:Create | **0.48 ms / 156 KB** | 6.01 ms / 847 KB | **0.08x / 0.18x** |
| `RefOut` | FirstUse:Create | **29.6 ms / 331 KB** | 1,072.0 ms / 13.83 MB | **0.03x / 0.02x** |
| `RefOut` | Steady:Create | **0.43 ms / 243 KB** | 8.11 ms / 800 KB | **0.05x / 0.30x** |
| `Mixin` | FirstUse:Create | **37.0 ms / 500 KB** | 844.4 ms / 8.36 MB | **0.04x / 0.06x** |
| `Mixin` | Steady:Create | **0.66 ms / 386 KB** | 10.14 ms / 1.45 MB | **0.07x / 0.27x** |

  </div>
</details>

### Method interception (`1000-types`)

<div id="chart-scenarios-invoke"></div>

<details class="stunts-details">
  <summary>Exact method interception numbers (1,000 types, 3-sample medians)</summary>
  <div class="stunts-details-body">

{.table}
| Scenario | Phase | Stunts (Compiled) | Castle.DynamicProxy | Stunts / Castle |
| --- | --- | ---: | ---: | ---: |
| `Stub` | FirstUse:Invoke | **45.8 ms / 1.87 MB** | 46.9 ms / 3.48 MB | **0.98x / 0.54x** |
| `Stub` | Steady:Invoke | **0.71 ms / 1.10 MB** | 1.04 ms / 3.48 MB | **0.68x / 0.32x** |
| `Forwarding` | FirstUse:Invoke | **41.2 ms / 0 B** | 76.9 ms / 3.66 MB | **0.54x / 0x** |
| `Forwarding` | Steady:Invoke | **0.44 ms / 0 B** | 3.87 ms / 3.67 MB | **0.11x / 0x** |
| `Pipeline` | FirstUse:Invoke | **70.6 ms / 3.25 MB** | 82.9 ms / 4.21 MB | **0.85x / 0.77x** |
| `Pipeline` | Steady:Invoke | **1.50 ms / 2.48 MB** | 1.96 ms / 4.21 MB | **0.77x / 0.59x** |
| `Async` | FirstUse:Invoke | **151.6 ms / 2.69 MB** | 157.1 ms / 3.85 MB | **0.97x / 0.70x** |
| `Async` | Steady:Invoke | 3.62 ms / **1.96 MB** | **3.28 ms** / 3.85 MB | 1.10x / **0.51x** |
| `ClassProxy` | FirstUse:Invoke | **59.0 ms / 3.42 MB** | 92.1 ms / 4.21 MB | **0.64x / 0.81x** |
| `ClassProxy` | Steady:Invoke | 4.12 ms* / **2.38 MB** | **1.55 ms** / 4.21 MB | 2.66x* / **0.57x** |
| `RefOut` | FirstUse:Invoke | **97.3 ms / 3.97 MB** | 139.7 ms / 7.32 MB | **0.70x / 0.54x** |
| `RefOut` | Steady:Invoke | **1.86 ms / 2.97 MB** | 3.75 ms / 7.33 MB | **0.50x / 0.40x** |
| `Mixin` | FirstUse:Invoke | **39.7 ms / 0 B** | 64.8 ms / 3.64 MB | **0.61x / 0x** |
| `Mixin` | Steady:Invoke | **0.56 ms / 0 B** | 2.00 ms / 3.64 MB | **0.28x / 0x** |

\* In the back-to-back `1000-types` `Steady` batch, the single Gen-0 GC pause (~2.5 ms) lands during
`ClassProxy`. At `100-types` (`0.13 ms` vs `0.16 ms`, **1.2x faster**) and `corpus-6k` (`0.08 ms`
vs `0.16 ms`, **2.0x faster**), `ClassProxy` is faster than Castle on both wall time and
allocations. `Async` includes `ProceedOutcome.Elapsed` timing (`Stopwatch.GetTimestamp()` twice
per call), while raw Castle's interceptor does not time calls; at `corpus-6k` Stunts still leads
(`0.21 ms` vs `0.22 ms`, **1.1x faster**, **2.0x less memory**).

  </div>
</details>

## Environment and methodology

Results are 3-sample medians collected with
[`benchmarks/run.ps1`](https://github.com/devlooped/stunts/blob/main/benchmarks/run.ps1) on
Windows 11 x64 (24 logical processors, .NET SDK `11.0.100`, .NET `10.0.15` runtime, C# 14),
comparing `Stunts` (`1.0`) and `Castle.Core` `5.2.1`.

- **Build**: Separate Release projects per library with restore and workload generation outside
  timing (`--disable-build-servers -m:1 -p:UseSharedCompilation=false`). `Cold rebuild` uses an
  empty `StuntsCacheDir`; `Warm rebuild` reuses it. Generator time comes from `STUNTS_PROFILE`.
- **Runtime**: Fresh process per sample with library order rotated across samples. A virtual
  `Workload` base class keeps the harness off the runtime interface dispatch cache. `Startup`
  measures time and bytes up to `Main` entry; `FirstUse` measures the cold first pass (including
  Castle `Reflection.Emit` and JIT); `Steady` runs after warmup and `GC.Collect()`.
- **Fairness**: `Castle.DynamicProxy` reuses a single `static readonly ProxyGenerator` and
  lightweight `IInterceptor` implementations, including synchronous fast paths for
  already-completed `Task<int>` and `ValueTask<int>` results.

## Choosing a backend

- Use **`Stunts`** (default compile-time generation) for Native AOT, iOS/console targets without
  `Reflection.Emit`, fast cold startup, large test suites creating many distinct proxy types per
  run, and full C# signature support (`Span<T>` / `ref struct`, pointers, default interface members,
  `init` accessors).
- Use **`Stunts.DynamicProxy`** for Visual Basic projects, C# 8 projects, or repositories with
  thousands of rarely instantiated proxy types where minimizing C# compilation time and assembly
  size matters more than cold startup time.

## Running the benchmarks yourself

From the repository root with PowerShell 7 and the .NET 10 runtime:

```powershell
# Default: 100-type and 1,000-type scenarios + full 6k+ real-world corpus (3 samples)
pwsh -File benchmarks/run.ps1

# Direct two-way comparison: Stunts (compiled) vs raw Castle.DynamicProxy
pwsh -File benchmarks/run.ps1 -Libraries Stunts,Castle.DynamicProxy

# Synthetic scenarios only at 100, 1,000, and 6,000 distinct types
pwsh -File benchmarks/run.ps1 -Mode Scenarios -Libraries Stunts,Castle.DynamicProxy -TypeCounts 100,1000,6000 -Samples 3

# Full 6k+ real-world corpus only
pwsh -File benchmarks/run.ps1 -Mode Corpus -Libraries Stunts,Castle.DynamicProxy -Samples 3
```

Each run writes `config.json`, `samples.csv`, `summary.csv`, `comparison.csv`, build/runtime logs,
and `STUNTS_PROFILE` breakdowns under `artifacts/benchmarks/`. The runner also supports
`Stunts.DynamicProxy` via `-Libraries` for internal diagnostics against raw Castle.DynamicProxy.
See [`benchmarks/readme.md`](https://github.com/devlooped/stunts/blob/main/benchmarks/readme.md)
for all script parameters.

<noscript>
  <div class="stunts-chart-fallback">Enable JavaScript to view the interactive Observable Plot charts, or expand the exact-number tables above.</div>
</noscript>

<script type="module" src="{{site.basepath}}/js/benchmarks-charts.js"></script>
