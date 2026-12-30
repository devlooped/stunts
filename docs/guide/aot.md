---
title: Native AOT
---

# Native AOT

Compile-time stunts support Native AOT on .NET 8 and later. Interfaces, classes, delegates,
additional interfaces, constructor interception, default interface members and closed generic
types are supported. This includes [internal types and members](generation.md#internal-types-and-members)
of direct project references. Native AOT uses the original referenced assemblies without
requiring an `InternalsVisibleTo` declaration.

```xml
<PropertyGroup>
  <PublishAot>true</PublishAot>
</PropertyGroup>
```

## How it works

Stunts are created without reflection: the generator emits a module initializer that registers a
typed constructor for every stunt it generates. Those registrations also preserve the metadata the
pipeline reads (`MethodBase`, parameters) from trimming. `DefaultValueBehavior` gets typed
factories for the defaults the generated stunts need: arrays, enumerables, tasks, value tasks,
tuples and `out` values. Defaults for other types that only exist at run time need explicit
`DefaultValueProvider.Register<T>` factories.

`TargetBehavior` and `MixinBehavior<TContract>` forward through typed calls, with no reflection, and
on .NET 8 and later the generated code registers the `IAsyncEnumerable<T>` adapters that
`ProceedStream` and the empty stream default of `DefaultValueBehavior` need.

Use `Ref.Create<T>` rather than the reflection-based `Ref.Create(Type, object)` overload, which
carries the standard .NET AOT and trimming warnings.

## Warnings

`PublishAot`, `IsAotCompatible` or `EnableAotAnalyzer` turn on the Stunts compatibility warnings
in ordinary builds, so you see them before publishing:

{.table}
| Warning | Limitation | Alternative |
| --- | --- | --- |
| `ST014` | Run-time proxies require dynamic code | Enable compile-time stunts |
| `ST015` | Generated dispatch still calls `MakeGenericMethod` | Use a by-value signature or a non-generic member |
| `ST015` | `IQueryable` defaults require dynamic code | Register an AOT-compatible typed `DefaultValueProvider` factory, or avoid `DefaultValueBehavior` for that member |

Ordinary generic calls such as `T Echo<T>(T value)` use compiler-provided method metadata.
The pipeline sees the closed proxy method for each set of type arguments. The generator checks
for `MakeGenericMethod` after custom processors run. The built-in fallback uses it for generic
methods with by-reference, pointer or ref-struct signatures, type parameters that allow ref
structs, and signatures that exceed the 16 inputs of a required `Action` or `Func` delegate.

Ref-struct signatures need .NET 9 and C# 13 or later (`ST023`); on earlier frameworks or language
versions, non-abstract virtual ref-struct overrides (such as `Stream.Read(Span<byte>)`) are skipped so
the stunt inherits the base implementation. Ref-struct and pointer signatures also need unsafe blocks,
which the `Stunts` package enables: `ST009` reports them in a project that sets `AllowUnsafeBlocks`
to `false`.

## Stunts the generator can't see

A stunt type built from a run-time `Type` is registered with `[assembly: Stunt<...>]`, as in
[Custom factories](factories.md#stunts-only-known-at-run-time). Asking for a stunt that was not
generated throws a `NotSupportedException` whose message has the exact attribute to add.

Stunts.Extensions is AOT compatible too: [data annotations](extensions.md#data-annotations) are
checked by generated code rather than reflection. So is
[Stunts.DependencyInjection](dependency-injection.md): each `Decorate`, `DecorateKeyed` or
`AddStunt` call generates the stunt of its service type.
