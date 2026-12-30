---
title: Compatibility
---

# Compatibility

Stunts follows [semantic versioning](https://semver.org) from 1.0: a minor or patch release doesn't
break what this page promises, and a breaking change waits for the next major version.

## What the promise covers

- The public API of `Stunts`, `Stunts.DependencyInjection`, `Stunts.Extensions` and `Stunts.DynamicProxy`. `Stunts.DynamicProxy`
  stays on Castle.Core 5.x through 1.x.
- The `Stunt` class and the `Build` extension methods the `Stunts` package compiles into your project
  (`Stunt.cs` and `Stunt.vb`).
- The generator API of `Stunts.CompiledProxy` and the analyzers a library derives for its own
  generator (`ValidateTypesAnalyzer`, `UnsafeSignatureAnalyzer` and `GenericWrapperAnalyzer`), with
  `ProxyAssembly`, which finds the members and accessors of a class that a proxy can override.
- The names the generator emits, as described in [Generated names](#generated-names).
- The MSBuild properties this guide documents.
- The `ST` diagnostic ids. An id is never reused: one that is no longer reported stays reserved, as
  [`ST005`](diagnostics.md#st005) is.

## Interfaces

`IStuntBehavior`, `IStunt`, `IStuntFactory` and `IBehaviorPipelineFactory` are for you to implement:
they gain no members in 1.x.

`IMethodInvocation`, `IMethodReturn` and `IArgumentCollection` are implemented by Stunts, and a minor
version may add members to them. Use them, but don't implement them.

## Extension methods

The extension methods this guide documents are a source contract: `CreateValueReturn`,
`CreateReturn`, `SkipBehavior<T>`, `Get<T>`, `GetNullable<T>`, `Set<T>`, `AddBehavior`,
`InsertBehavior`, `When`, `And`, `Or`, `Not`, `Proceed`, `ProceedAround`, `CanDefer`, `ProceedStream`,
`WithReturnValue`, `WithArguments`, `Decorate`, `DecorateKeyed` and `AddStunt`. The static classes of
some of them are hidden from IntelliSense, which doesn't change that.

## Infrastructure for generated code

The members that generated code calls are hidden from the editor
(`[EditorBrowsable(EditorBrowsableState.Never)]`): `AsyncRegistry`, `BehaviorPipeline.CreatePending`,
`BehaviorPipeline.Materialize(behaviors, clone)`, `BehaviorPipeline.TryGetDirectTarget`,
`CompiledStuntFactory.RegisterResolver`, `CompiledStuntFactory.TryCreateStunt`,
`MethodInvocation.WithContract`, `StuntBuilder.Create`, `Ref.SkipInit`,
`Ref.ThrowIfAliased`, and the constructors, `Invalidate` and `Value` of the ref-struct holders `StructRef<T>`, `SpanRef<T>` and
`ReadOnlySpanRef<T>`, among others.

They are binary compatible through 1.x: a library compiled against 1.0 runs on the runtime of any
later 1.x. They are not a source contract: code that calls them directly, such as code that
constructs a holder or reads its `Value`, may need changes to compile against a later 1.x, which
may add a safer accessor. A holder is valid only while the invocation that carries it runs: a
behavior uses it before it returns and doesn't keep it.

`PointerRef` is not one of them: a behavior constructs it to supply a pointer return or `out` value,
and it stays part of the source contract. Nothing promises that it throws when used after the call.

## Generated names

The stunt types and `Stunts.Generated.StuntDefinitions` follow a stable naming convention.
When two stunt types would get the same name, both get a hash suffix. The compatibility
promise and the names predicted by `StuntNaming` cover only names that don't collide.

Each assembly has its own `Stunts.Generated.StuntRegistrations` helper so friend assemblies
can use the same generator. The helper is file-local on C# 11 and later. On C# 9 and 10 its
name includes a stable hash of the assembly name.

The generated stunts and the `Stunt` class are marked
`[Microsoft.CodeAnalysis.Embedded]`, so C# code in another project cannot name them, not even with
access to internals. Set [`EmbedStunts`](generation.md#the-generation-cache) to `false` in the
project that generates them to use them from another one, such as a stunt you made public with
`public partial class ICalculatorStunt { }`. `StuntDefinitions` is not marked, since other projects read it.

## The base of StuntGeneratorAttribute

`StuntGeneratorAttribute` derives from `System.ComponentModel.DataAnnotations.ValidationAttribute`
through 1.x. That base class is how [NativeValidation](https://www.nuget.org/packages/NativeValidation)
recognizes a `[StuntGenerator]` method as a validated factory, which
[`DataAnnotationsBehavior`](extensions.md#data-annotations) relies on. It is also why `Stunts.dll`
depends on `System.ComponentModel.Annotations` on `netstandard2.0`, and why `Stunts.targets` adds
that assembly as an analyzer reference for the compiler that runs on .NET Framework.

## What it doesn't cover

- MSBuild properties and targets whose name starts with an underscore.
- NativeValidation, a dependency of `Stunts.Extensions` with its own versioning.
- The text of the generated code, beyond the names above.

## Target frameworks and languages

{.table}
| What | Needs |
| --- | --- |
| `Stunts` | `netstandard2.0`, `net8.0` or `net9.0` (and later) |
| `Stunts.DependencyInjection` | `netstandard2.0` or `net8.0` and Microsoft DI abstractions 8.0.0 or later |
| `Stunts.Extensions` | `net10.0` |
| Async streams (`ProceedStream`, `AsyncStreamInterceptor`, `StreamOutcome`) | `net8.0` or later |
| The `Stunt` class | C# 8 or later ([`ST028`](diagnostics.md#st028)) |
| Compile-time stunts | C# 9 or later ([`ST020`](diagnostics.md#st020)) |
| Ref structs in signatures | C# 13 or later and .NET 9 or later ([`ST023`](diagnostics.md#st023)) |

Visual Basic projects create stunts at run time with `Stunts.DynamicProxy`, and projects in other
languages use Stunts through a library built on it: see
[Compile time and run time](generation.md#run-time-stunts).

## Strong names and assembly versions

The assemblies are strong-named with the signing key of the devlooped OSS projects
(`src/kzu.snk`), so a project that needs strong-named references can use them as they are. The key
is public and gives no identity guarantee: it only satisfies the requirement of a strong name.

The run-time assemblies `Stunts`, `Stunts.DependencyInjection`, `Stunts.Extensions` and `Stunts.DynamicProxy` keep the assembly
version `1.0.0.0` in every 1.x release, so a .NET Framework application needs no binding redirect
to update within 1.x. Their file and informational versions carry the full release version. The
assemblies only the compiler loads (the generator and the analyzers) get a new assembly version in
every release, so the compiler tells the releases apart.

## A library and its tests

A library that references Stunts and its tests each compile their own internal `Stunt` class
and stunts. They don't conflict when the test project can see the internals of the library, through
[project internals](generation.md#internal-types-and-members) or `InternalsVisibleTo`: the compiler
ignores the [embedded types](#generated-names) of another assembly.

- A test project gets the `Stunt` class through its reference to the library, and needs none to Stunts
  of its own. See [Projects that get Stunts from another one](generation.md#projects-that-get-stunts-from-another-one).
- `StuntReference<T>` and `StuntBuilder` are types of `Stunts.dll`, so a library can return them or take
  them as parameters. `Build` creates the stunts of the project that calls it.
- The projects that have a `Stunt` class also get a declaration of `Microsoft.CodeAnalysis.EmbeddedAttribute`.
  If yours has one already, make it `partial` (`CS0260`).
- `CS0436` still appears if the library sets `EmbedStunts` to `false`, or if it is built with a compiler
  that doesn't let a project declare the attribute, before .NET SDK 9.0.200 or Visual Studio 17.13. The
  compiler then uses the types of the test project, and the warning can be silenced.

## Migrating from 1.0.0-rc

`1.0.0-rc` came before the promise above. These are the contracts that changed since, and the edits
they need. Recompile the projects that generated stunts with `1.0.0-rc`, since generated code calls
the new contracts.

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

### next never throws

A failure of the rest of the pipeline comes back as the `Exception` of the result, whatever proxy
and behaviors are involved. A `catch` around `next` no longer sees it: test `result.Exception`, or
use `Proceed`:

```csharp
// 1.0.0-rc
try
{
    return next(call);
}
catch (TimeoutException)
{
    return call.CreateValueReturn(-1);
}

// now
var result = next(call);
return result.Exception is TimeoutException ? call.CreateValueReturn(-1) : result;
```

The direct calls `call.CreateInvokeReturn()` and `call.Invoke(target)` still throw what the member
throws, on compiled and dynamic stunts alike.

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

### A null argument collection throws

`call.CreateValueReturn(value, arguments)` throws `ArgumentNullException` when `arguments` is
null, instead of keeping the arguments of the call. Since that instance method wins over the
extension methods, `call.CreateValueReturn(false, null)` binds to it. Pass `call.Arguments` to keep
the arguments, or a typed null to set a null output:

```csharp
// bool TryGet(string key, out string? value)

// 1.0.0-rc: value kept its old content
call.CreateValueReturn(false, null);

// now
call.CreateValueReturn(false, default(string?));  // value is null
call.CreateValueReturn(false, call.Arguments);    // the arguments as they are
```

### Get reads non-null values

`Get<T>` throws `ArgumentNullException` when the value is null, on compiled and dynamic stunts
alike (a compiled stunt returned the null before). Read with `GetNullable<T>` where null is allowed:

```csharp
// void Greet(string? name), called with null
call.Arguments.Get<string>("name");          // ArgumentNullException
call.Arguments.GetNullable<string>("name");  // null
```

### Outputs are the writable ref and out values

`IMethodReturn.Outputs` has the writable `ref` and `out` parameters only. Read-only `in` parameters
are no longer part of it: read them from `call.Arguments`.

### Stunt.For keeps the behavior instances you add

`Stunt.For<T>()` runs the behavior instances added to it, including those that implement
`ICloneable`, which it cloned before. A behavior added as an instance is now in the stunt's
`Behaviors` and sees its calls. `StuntBuilder` still clones them for each stunt it builds.

### Ref.Create returns Ref

`Ref.Create(Type, object?)` returns `Ref` instead of `object`. Code that cast the result to `Ref`
no longer needs the cast.

### Argument is closed

Only Stunts derives from `Argument`: its constructor is no longer accessible to other assemblies.
Create arguments with `Argument.Create<T>`, `new Argument<T>(...)` or `new ObjectArgument(...)`.

### Ref-struct holders are infrastructure

The constructors, `Invalidate` and `Value` of `StructRef<T>`, `SpanRef<T>` and `ReadOnlySpanRef<T>`
are hidden from the editor and outside the source promise: see
[Infrastructure for generated code](#infrastructure-for-generated-code).

### Generated stunts are hidden from other projects

The generated stunts and the `Stunt` class are [embedded](#generated-names). C# code that uses the
generated stunts of a referenced project no longer compiles: create them with the `Stunt` class of the
project that uses them, or set `EmbedStunts` to `false` in the project that has them.

### Build is an extension method

`StuntReference<T>` and `StuntBuilder` moved from the source compiled into each project to `Stunts.dll`,
and `StuntBuilder.Build` is now an extension method. Code that only uses fully qualified names needs
`using Stunts` to call it (`CS1061`). Projects with `ImplicitUsings` that reference Stunts have it already.
The two classes can no longer be extended as `partial`.

### Every project gets the Stunt class

A project that gets Stunts through another project or package now has its own `Stunt` class, when it can
use it. Set `IncludeStuntApi` to `false` to leave it out: see
[Projects that get Stunts from another one](generation.md#projects-that-get-stunts-from-another-one).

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
