---
title: Compile time and run time
---

# Compile time and run time

By default, a Roslyn source generator writes the stunts at compile time. Nothing is generated while
your program runs, which is what makes Stunts work where `Reflection.Emit` is forbidden or limited:
physical iOS devices, game consoles and [Native AOT](aot.md). See [Benchmarks](benchmarks.md) for
build-time, startup, runtime and allocation comparisons against raw Castle.DynamicProxy.

## Seeing the generated code

The generated stunts are regular C#. To keep them on disk, set:

```xml
<PropertyGroup>
  <EmitCompilerGeneratedFiles>true</EmitCompilerGeneratedFiles>
</PropertyGroup>
```

They are written under `obj/`, in the folder of the Stunts generator.

## What compile-time stunts support

Optional parameters, inherited generic constraints, long signatures, `ref` and `out` arguments,
spans and other ref structs, default interface members, `init`-only accessors (forwarding an `init`
accessor to another instance throws `NotSupportedException`, since C# forbids assigning `init`
members on external targets), structs with `required` members, events, indexers, and nested types.
Ref-struct and pointer signatures need unsafe blocks, which the `Stunts` package enables
(`AllowUnsafeBlocks` is `true` in every project that gets it): a project that sets it to `false`
gets `ST009` for them.
Ref-struct signatures also need .NET 9 and C# 13 or later (`ST023`): the holders that carry them
through the pipeline (`StructRef<T>`, `SpanRef<T>`, `ReadOnlySpanRef<T>`) are in the .NET 9 build of
`Stunts.dll`. When targeting an earlier framework or language version, non-abstract virtual ref-struct
members on base classes (such as `Stream.Read(Span<byte>)` and `Stream.Write(ReadOnlySpan<byte>)`) are
not overridden so the stunt inherits the base implementation cleanly, while required ref-struct members
(abstract members, interface members, delegates, and constructors) report `ST023`.

What can't be proxied is reported at the call or the `[assembly: Stunt<T>]` attribute that asks
for it: see [Diagnostics](diagnostics.md).

### Internal types and members

A C# test project using compile-time stunts can access internal types and members in its
direct project references by default. The referenced projects need no changes.

Suppose `MyLibrary` defines an internal class with an internal virtual method.

```csharp
namespace MyLibrary;

internal class Counter
{
    internal virtual int Read() => -1;
    public int Total() => Read() + 2;
}
```

With a `ProjectReference` to `MyLibrary`, the test can create a stunt of `Counter`.
The call to `Read()` inside the original `Total()` reaches the generated override.

```csharp
using MyLibrary;
using Stunts;
using Xunit;

var stunt = Stunt.For<Counter>();
stunt.AddBehavior((call, next) => call.MethodBase.Name == nameof(Counter.Read)
    ? call.CreateValueReturn(40)
    : next(call));

Counter counter = stunt.ToObject();
Assert.Equal(42, counter.Total());
```

Access applies to **all code in the consuming assembly**, including handwritten code.
It also applies when the project receives Stunts through another package. Automatic access
excludes transitive project references and NuGet packages. Run-time proxies keep their
usual visibility rules.

Set `StuntsProjectInternals` to `false` in the consuming project to disable automatic access.
Existing `InternalsVisibleTo` declarations still apply. Each `StuntsAccessInternals` item
selects a referenced assembly by name without the file extension, regardless of the switch.
The following configuration requests access only to `MyLibrary`.

```xml
<PropertyGroup>
  <StuntsProjectInternals>false</StuntsProjectInternals>
</PropertyGroup>
<ItemGroup>
  <StuntsAccessInternals Include="MyLibrary" />
</ItemGroup>
```

The build adds `InternalsVisibleTo` to a compiler-only copy under `obj/` and generates
`IgnoresAccessChecksTo` in the consumer. Execution and Native AOT publishing use the original
library. Build the referenced project once if your editor cannot yet resolve its internal
types. For a package, the compile asset must contain the internal metadata you need.
The generated stunts and the `Stunt` class of the referenced project stay hidden, so
[a library and its tests](compatibility.md#a-library-and-its-tests) can both use Stunts.

### Preserving references

With no behaviors or just a `TargetBehavior`, generated members call the implementation directly
for `ref` returns and writable by-reference parameters. Writes through a returned reference reach
the original storage. Passing the same variable twice and writing to a parameter before throwing
have the same effect as a direct C# call.

A behavior can supply storage for a `ref` return by returning a `Ref<T>` from
`call.CreateValueReturn(storage)`. Forwarding a managed reference through the object pipeline
throws `NotSupportedException` before the implementation runs. The same applies when interception
would split aliased ordinary `ref`, `out` or `in` arguments into independent writable values.

## The generation cache

Generated stunts are cached in `.vs/stunts-cache` at the repository root, a folder the standard
.NET `.gitignore` already excludes. A later build reuses a stunt as long as the types it implements
keep the same declarations and member signatures, so changing method bodies, tests or unrelated
types doesn't generate it again. Every project of the repository shares the cache, so an interface
used by several test projects is generated once.

{.table}
| Property | Effect |
| --- | --- |
| `EnableCompileTimeStunts` | `true` by default on C#; `false` on Visual Basic or when `Stunts.DynamicProxy` is installed. |
| `StuntsDynamicProxy` | Set to `true` by `Stunts.DynamicProxy` so run-time proxy projects do not trigger `ST011`. |
| `StuntsProjectInternals` | `true` by default. Gives the whole compilation access to [internals of direct project references](#internal-types-and-members). |
| `EmbedStunts` | `true` by default on C#. `false` lets other projects use the [generated stunts and the `Stunt` class](compatibility.md#generated-names) of this one. |
| `IncludeStuntApi` | `false` compiles no [`Stunt` class](#projects-that-get-stunts-from-another-one) into the project. |
| `StuntsCacheDir` | Another folder for the generation cache. |
| `EnableStuntsCache` | `false` generates every stunt on every build. |
| `EmitCompilerGeneratedFiles` | `true` writes generated `.cs` files to `obj/` (pretty-printed). |
| `SkipCompilerExecution` | `true` skips registering the compile-time generator and cache resolution for the build. |
| `DebugStuntGenerator` | `true` launches the debugger when `StuntGenerator` executes (`DebugSourceGenerators=true` does the same for all source generators). |

Set the `STUNTS_PROFILE` environment variable to a file path to record per-compilation generator
timings and generation cache hit/miss counts.

## Run-time stunts

Projects that can't or don't want to use compile-time stunts install Stunts.DynamicProxy, which
creates the proxies at run time with Castle.Core:

```xml
<ItemGroup>
  <PackageReference Include="Stunts.DynamicProxy" Version="..." />
</ItemGroup>
```

The package sets `EnableCompileTimeStunts` to `false` and `StuntsDynamicProxy` to `true`, and brings
`Stunts` with it, the `Stunt` class included: it is the only package to install. The `Stunt` class
needs C# 8 or later (`ST028`). A project that references `Stunts` without compile-time stunts and
without Stunts.DynamicProxy gets warning `ST011`.

Visual Basic only supports run-time stunts, so VB projects always need Stunts.DynamicProxy.

Assemblies using compile-time stunts and assemblies using `Stunts.DynamicProxy` can coexist in the
same process: each assembly registers its own `IStuntFactory` via `StuntFactory.Register`, and
`StuntFactory.GetFactory` resolves the factory per requesting assembly (with `StuntFactory.Default`
and `StuntFactory.UseAmbient` available as process-wide and async-local overrides).

A library with compile-time stunts can have generic methods that create stunts of their type arguments
(`[StuntGenerator]` wrappers). The source generator of the calling project generates the stunts those
calls need, and a project with run-time stunts has none. The library then creates the missing stunts
with `Stunts.DynamicProxy`, when the application has it and the runtime supports dynamic code.
Otherwise the call throws `NotSupportedException`, which says what to add.

## Projects that get Stunts from another one

A project that references a library built on Stunts, or a package that depends on it, has the `Stunt` class
too, without a reference to Stunts of its own. The class creates and registers the stunts of that
project, as it does in the library.

- A project that can't use the class gets none, and no `ST011` or `ST028`: with a C# version below 8, or
  without compile-time stunts and Stunts.DynamicProxy, as in Visual Basic and F#.
- The implicit `using Stunts` is only for the projects that reference `Stunts` or `Stunts.DynamicProxy`
  themselves and enable `ImplicitUsings` (in Visual Basic, implicit imports). `<Using Remove="Stunts" />`
  removes it, for example when another namespace you use has a type of the same name (`CS0104`).
- `Stunts.DynamicProxy` turns off compile-time stunts in the C# projects that get it from another one too. Set
  `EnableCompileTimeStunts` to `true` in such a project to keep them.
- Set `IncludeStuntApi` to `false` to leave the class out of any project.

## Proxies by hand

The behavior pipeline doesn't require generated proxies: a class can implement `IStunt`
directly with its own `BehaviorPipeline` field (see [ManualStunts](https://github.com/devlooped/stunts/tree/main/src/ManualStunts)
in the repository for examples).
