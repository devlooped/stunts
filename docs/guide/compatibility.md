---
title: Compatibility
---

# Compatibility

Stunts follows [semantic versioning](https://semver.org) from 1.0: a minor or patch release doesn't
break what this page lists, and a breaking change waits for the next major version.

## What the promise covers

- The public API of `Stunts` and `Stunts.Extensions`.
- The `Stunt`, `StuntReference<T>` and `StuntBuilder` classes the `Stunts` package compiles into
  your project (`Stunt.cs` and `Stunt.vb`).
- The names the generator emits: the stunt types, `Stunts.Generated.StuntRegistrations` and
  `Stunts.Generated.StuntDefinitions`.
- The generator API of `Stunts.CompiledProxy`, for libraries that build their own generator on it.
- The MSBuild properties this guide documents.
- The `ST` diagnostic ids. An id is never reused: one that is no longer reported stays reserved, as
  [`ST005`](diagnostics.md#st005) is.

## What it doesn't cover

- Members hidden from the editor (`[EditorBrowsable(EditorBrowsableState.Never)]`) that generated
  code calls: they change with the generator that calls them.
- MSBuild properties and targets whose name starts with an underscore.
- [NativeValidation](https://www.nuget.org/packages/NativeValidation), a dependency of
  `Stunts.Extensions` with its own versioning.

## Target frameworks and languages

{.table}
| What | Needs |
| --- | --- |
| `Stunts` | `netstandard2.0`, `net8.0` or `net9.0` (and later) |
| `Stunts.Extensions` | `net10.0` |
| The `Stunt` class | C# 8 or later ([`ST028`](diagnostics.md#st028)) |
| Compile-time stunts | C# 9 or later ([`ST020`](diagnostics.md#st020)) |
| Ref structs in signatures | C# 13 or later and .NET 9 or later ([`ST023`](diagnostics.md#st023)) |

Visual Basic projects create stunts at run time with `Stunts.DynamicProxy`, and projects in other
languages use Stunts through a library built on it: see
[Compile time and run time](generation.md#run-time-stunts).

## Strong names

The assemblies are strong-named with the signing key of the devlooped OSS projects
(`src/kzu.snk`), so a project that needs strong-named references can use them as they are. The key
is public and gives no identity guarantee: it only satisfies the requirement of a strong name.

## A library and its tests

A library and its test project that both reference Stunts, with `InternalsVisibleTo` from the
library to the tests, get warning `CS0436`: each compiles its own internal `Stunt` class and its own
stunts, and the test project sees both. The build works, and the test project uses its own types.
Silence the warning in the test project:

```xml
<PropertyGroup>
  <NoWarn>$(NoWarn);CS0436</NoWarn>
</PropertyGroup>
```

## Migrating from 1.0.0-rc

`1.0.0-rc` came before the promise above. The next release candidate changes three of its
contracts, and these are the edits they need.

### Behaviors call next with the invocation alone

`IStuntBehavior.Execute` and `ExecuteHandler` take a `NextHandler`, which runs the rest of the
pipeline for the invocation it receives. Call `next(call)` instead of `next(call, next)`:

```csharp
// 1.0.0-rc
public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next)
    => next(invocation, next);

stunt.AddBehavior((call, next) => next(call, next));

// now
public IMethodReturn Execute(IMethodInvocation invocation, NextHandler next)
    => next(invocation);

stunt.AddBehavior((call, next) => next(call));
```

A behavior can pass another invocation to `next`, or call it more than once.

### Arguments change values, not parameters

`ArgumentCollection.Parameters` is an `IReadOnlyList<ParameterInfo>` instead of an array, and the
`string` indexer of `IArgumentCollection` is read-only, so an edit can no longer swap the parameter
an argument belongs to. Change the value instead:

```csharp
// 1.0.0-rc
call.Arguments["a"] = call.Arguments["b"];

// now
call.Arguments.SetValue("a", call.Arguments.GetValue("b"));
call.Arguments.Set("a", 42);
```

### Observability captures arguments on request

`ObservabilityBehavior` no longer logs or tags argument values, constructor arguments included,
unless asked to. The `NotImplementedException` messages of Stunts name the member signature without
the argument values either. Call `WithArguments()` to capture the arguments as passed, or pass a
redactor (to the constructor or to `WithRedaction(...)`) to capture them after dropping or
replacing sensitive values:

```csharp
// 1.0.0-rc: arguments were logged and tagged
var behavior = new ObservabilityBehavior(logger, meter);

// now: the same, as an opt-in
var behavior = new ObservabilityBehavior(logger, meter).WithArguments();

// now: redacted arguments
var behavior = new ObservabilityBehavior(logger, meter).WithRedaction((call, arguments) =>
{
    if (call.Arguments.Contains("password"))
        arguments.Drop("password");
});
```

A redactor runs for the constructor too, whose parameters differ from the members', so check with
`call.Arguments.Contains(...)` before dropping or replacing an argument by name.
