---
title: Benchmarks
---

# Benchmarks

This page compares compile-time **Stunts** against raw **Castle.DynamicProxy** (`Castle.Core`
`5.2.1`) across build time, process startup, cold first-use runtime, steady-state runtime, and
exact managed allocations (`GC.GetTotalAllocatedBytes(precise: true)`).

<div class="stunts-kpi-grid">
  <div class="stunts-kpi-card">
    <div class="stunts-kpi-value">5.3x faster</div>
    <div class="stunts-kpi-label">End-to-end process wall (6k+ corpus)</div>
    <div class="stunts-kpi-detail">1.00 s vs 5.25 s raw Castle across 6,363 compiled types &amp; 1,356 real-world interfaces.</div>
  </div>
  <div class="stunts-kpi-card">
    <div class="stunts-kpi-value">50.8x less</div>
    <div class="stunts-kpi-label">Cold creation allocations (6k+ corpus)</div>
    <div class="stunts-kpi-detail">2.16 MB vs 109.53 MB creating 1,356 real-world interfaces on first use (14.6x faster).</div>
  </div>
  <div class="stunts-kpi-card">
    <div class="stunts-kpi-value">89.8 ms</div>
    <div class="stunts-kpi-label">Startup at 6,363 generated stunts</div>
    <div class="stunts-kpi-detail">725 KB allocated via lazy hash-based registration (vs 53.9 ms / 721 KB for raw Castle).</div>
  </div>
  <div class="stunts-kpi-card">
    <div class="stunts-kpi-value">11x–31x faster</div>
    <div class="stunts-kpi-label">Steady-state proxy creation</div>
    <div class="stunts-kpi-detail">2.2x–4.4x fewer bytes across all 7 interception scenarios at 1,000 types.</div>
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
| `100-types` | Startup (Wall / Alloc) | 72.4 ms / 665 KB | 65.5 ms / 659 KB | 1.11x / 1.01x |
| `100-types` | Process wall | **341.1 ms** | 432.8 ms | **0.79x** |
| `100-types` | FirstUse:Total (Wall / Alloc) | **195.1 ms** / 12.34 MB | 297.5 ms / 10.06 MB | **0.66x** / 1.23x |
| `100-types` | Steady:Total (Wall / Alloc) | 13.25 ms / 11.73 MB | **7.73 ms / 3.66 MB** | 1.71x / 3.21x |
| `1000-types` | Startup (Wall / Alloc) | 73.7 ms / 665 KB | 67.7 ms / 659 KB | 1.09x / 1.01x |
| `1000-types` | Process wall | **1.77 s** | 7.72 s | **0.23x** (4.4x faster) |
| `1000-types` | FirstUse:Total (Wall / Alloc) | **1.40 s** / 124.0 MB | 7.38 s / 100.9 MB | **0.19x** / 1.23x |
| `1000-types` | Steady:Total (Wall / Alloc) | 153.4 ms / 118.6 MB | **122.1 ms / 36.7 MB** | 1.26x / 3.23x |
| `corpus-6k` | Startup (Wall / Alloc) | 89.8 ms / 725 KB | 53.9 ms / 721 KB | 1.67x / 1.01x |
| `corpus-6k` | Process wall | **1.00 s** | 5.25 s | **0.19x** (5.3x faster) |
| `corpus-6k` | FirstUse:Total (Wall / Alloc) | **400.5 ms / 11.18 MB** | 4.69 s / 116.70 MB | **0.09x / 0.10x** |
| `corpus-6k` | Steady:Total (Wall / Alloc) | 15.18 ms / 9.40 MB | **13.07 ms / 5.89 MB** | 1.16x / 1.60x |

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
| `FirstUse:Create` (Wall) | **295.8 ms** | 4,327.6 ms | **0.07x** (14.6x faster) |
| `FirstUse:Create` (Alloc) | **2.16 MB** | 109.53 MB | **0.02x** (50.8x less) |
| `FirstUse:Invoke` (Wall) | **19.79 ms** | 55.46 ms | **0.36x** (2.8x faster) |
| `FirstUse:Invoke` (Alloc) | 360 KB | **141 KB** | 2.55x |
| `Steady:Create` (Wall) | **4.98 ms** | 6.59 ms | **0.76x** (1.3x faster) |
| `Steady:Create` (Alloc) | **751 KB** | 3.18 MB | **0.24x** (4.2x less) |
| `Steady:Invoke` (Wall) | **0.32 ms** | 0.43 ms | **0.74x** (1.3x faster) |
| `Steady:Invoke` (Alloc) | 358 KB | **141 KB** | 2.54x |

  </div>
</details>

## Build time and assembly size tradeoff

Moving proxy generation to compile time shifts work from every process launch to the build.
`StuntGenerator` itself stays fast — **0.38 s** at 100 types, **0.48 s** at 1,000 types, and
**1.40 s** cold (**0.90 s** warm from `StuntCache`) for all 6,363 real-world types — while Roslyn
`Csc` compiling the generated C# accounts for the build time and output DLL size delta.

<div id="chart-build-tradeoff"></div>

<details class="stunts-details">
  <summary>Exact build and DLL size numbers (3-sample medians)</summary>
  <div class="stunts-details-body">

{.table}
| Scale | Metric | Stunts (Compiled) | Castle.DynamicProxy | Stunts / Castle |
| --- | --- | ---: | ---: | ---: |
| `100-types` | Cold rebuild (Wall / Csc / Gen) | 3.56 s / 2.30 s / 0.38 s | 2.80 s / 1.54 s / — | 1.27x |
| `100-types` | Warm rebuild (Wall / Csc / Gen) | 3.50 s / 2.22 s / 0.33 s | 2.70 s / 1.49 s / — | 1.29x |
| `100-types` | Output DLL size | 308 KB | 124 KB | 2.47x |
| `1000-types` | Cold rebuild (Wall / Csc / Gen) | 8.84 s / 7.62 s / 0.48 s | 4.18 s / 2.88 s / — | 2.12x |
| `1000-types` | Warm rebuild (Wall / Csc / Gen) | 8.59 s / 7.32 s / 0.45 s | 4.13 s / 2.88 s / — | 2.08x |
| `1000-types` | Output DLL size | 3.12 MB | 1.17 MB | 2.66x |
| `corpus-6k` | Cold rebuild (Wall / Csc / Gen) | 62.79 s / 61.48 s / 1.40 s | 8.50 s / 7.27 s / — | 7.39x |
| `corpus-6k` | Warm rebuild (Wall / Csc / Gen) | 62.85 s / 61.62 s / 0.90 s | 8.36 s / 7.20 s / — | 7.52x |
| `corpus-6k` | Output DLL size | 34.47 MB | 1.55 MB | 22.28x |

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
| `Stub` | FirstUse:Create | **62.6 ms / 334 KB** | 168.0 ms / 5.85 MB | **0.37x / 0.06x** |
| `Stub` | Steady:Create | **0.72 ms / 192 KB** | 8.11 ms / 847 KB | **0.09x / 0.23x** |
| `Forwarding` | FirstUse:Create | **38.2 ms / 386 KB** | 411.6 ms / 10.05 MB | **0.09x / 0.04x** |
| `Forwarding` | Steady:Create | **0.58 ms / 323 KB** | 15.18 ms / 801 KB | **0.04x / 0.40x** |
| `Pipeline` | FirstUse:Create | **38.3 ms / 485 KB** | 701.6 ms / 10.07 MB | **0.05x / 0.05x** |
| `Pipeline` | Steady:Create | **0.86 ms / 371 KB** | 16.06 ms / 820 KB | **0.05x / 0.45x** |
| `Async` | FirstUse:Create | **59.9 ms / 578 KB** | 966.2 ms / 10.98 MB | **0.06x / 0.05x** |
| `Async` | Steady:Create | **0.76 ms / 288 KB** | 11.44 ms / 798 KB | **0.07x / 0.36x** |
| `ClassProxy` | FirstUse:Create | **68.1 ms / 533 KB** | 1,246.4 ms / 11.35 MB | **0.05x / 0.05x** |
| `ClassProxy` | Steady:Create | **0.83 ms / 302 KB** | 12.26 ms / 847 KB | **0.07x / 0.36x** |
| `RefOut` | FirstUse:Create | **54.6 ms / 376 KB** | 1,580.6 ms / 13.83 MB | **0.03x / 0.03x** |
| `RefOut` | Steady:Create | **0.59 ms / 288 KB** | 18.05 ms / 800 KB | **0.03x / 0.36x** |
| `Mixin` | FirstUse:Create | **54.3 ms / 513 KB** | 1,267.2 ms / 8.36 MB | **0.04x / 0.06x** |
| `Mixin` | Steady:Create | **1.26 ms / 373 KB** | 21.31 ms / 1.45 MB | **0.06x / 0.26x** |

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
| `Stub` | FirstUse:Invoke | **63.6 ms** / 9.68 MB | 70.1 ms / **3.48 MB** | **0.91x** / 2.78x |
| `Stub` | Steady:Invoke | 5.92 ms / 8.97 MB | **1.16 ms / 3.48 MB** | 5.09x / 2.58x |
| `Forwarding` | FirstUse:Invoke | **89.0 ms** / 9.68 MB | 106.2 ms / **3.66 MB** | **0.84x** / 2.64x |
| `Forwarding` | Steady:Invoke | **5.32 ms** / 8.97 MB | 6.72 ms / **3.67 MB** | **0.79x** / 2.45x |
| `Pipeline` | FirstUse:Invoke | **104.3 ms** / 16.77 MB | 138.9 ms / **4.21 MB** | **0.75x** / 3.98x |
| `Pipeline` | Steady:Invoke | 14.20 ms / 16.11 MB | **2.29 ms / 4.21 MB** | 6.19x / 3.83x |
| `Async` | FirstUse:Invoke | 243.2 ms / 24.83 MB | **242.9 ms / 3.85 MB** | 1.00x / 6.45x |
| `Async` | Steady:Invoke | 35.03 ms / 24.07 MB | **3.70 ms / 3.85 MB** | 9.46x / 6.25x |
| `ClassProxy` | FirstUse:Invoke | **107.9 ms** / 12.95 MB | 136.5 ms / **4.21 MB** | **0.79x** / 3.07x |
| `ClassProxy` | Steady:Invoke | 11.91 ms / 12.63 MB | **1.71 ms / 4.21 MB** | 6.98x / 3.00x |
| `RefOut` | FirstUse:Invoke | 326.5 ms / 37.39 MB | **226.7 ms / 7.32 MB** | 1.44x / 5.11x |
| `RefOut` | Steady:Invoke | 65.58 ms / 36.79 MB | **6.20 ms / 7.33 MB** | 10.58x / 5.02x |
| `Mixin` | FirstUse:Invoke | 108.1 ms / 9.49 MB | **94.7 ms / 3.64 MB** | 1.14x / 2.61x |
| `Mixin` | Steady:Invoke | 11.41 ms / 8.91 MB | **2.96 ms / 3.64 MB** | 3.85x / 2.45x |

  </div>
</details>

## Environment and methodology

Results are 3-sample medians collected with
[`benchmarks/run.ps1`](https://github.com/devlooped/stunts/blob/main/benchmarks/run.ps1) on
Windows 11 x64 (24 logical processors, .NET SDK `11.0.100`, .NET `10.0.15` runtime, C# 14),
comparing `Stunts` (`1.0.0-rc.3` / `f656903`) and `Castle.Core` `5.2.1`.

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
