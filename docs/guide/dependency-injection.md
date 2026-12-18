---
title: Microsoft dependency injection
---

# Microsoft dependency injection

```bash
dotnet add package Stunts.DependencyInjection
```

The package targets .NET Standard 2.0 and .NET 8, and depends on Stunts and
`Microsoft.Extensions.DependencyInjection.Abstractions` 8.0.0 or later. It decorates the
services of an `IServiceCollection` with stunts, and registers stunts whose behaviors implement
a service. It works with Native AOT.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Stunts;

services.AddScoped<IOrders, SealedOrders>();

services.Decorate<IOrders>(stunt => stunt
    .AddBehavior<ObservabilityBehavior>()
    .AddBehavior(new CacheBehavior().When(AppliesTo.Methods)));

services.AddStunt<IInventoryClient>(ServiceLifetime.Singleton, stunt => stunt
    .AddBehavior<RpcChannelBehavior>());
```

`ObservabilityBehavior` and `CacheBehavior` come from [Stunts.Extensions](extensions.md),
which this package does not depend on. `RpcChannelBehavior` stands for a behavior of your own.

## Decorate a service

`Decorate<TService>` replaces every registration of `TService` without a service key with a
stunt of `TService`. The stunt runs the behaviors you add, and its last behavior forwards each
call to the service the registration created before. `DecorateKeyed<TService>` does the same for
the registrations of one service key.

```csharp
services.AddKeyedSingleton<IOrders, RegionalOrders>("west");
services.DecorateKeyed<IOrders>("west", stunt => stunt
    .AddBehavior(provider => provider.GetRequiredService<AuditBehavior>()));
```

The decorated service gets its service key as before: a `[ServiceKey] string region` parameter of
`RegionalOrders` receives `"west"`, and so does a keyed factory.

- The service type must be an interface or a delegate type: a stunt of a class would run the
  members that cannot be overridden on itself, not on the service. Decorating a class throws
  `ArgumentException`. The implementation can be sealed or internal: the stunt implements the
  service type only.
- Every registration of the service is decorated, each in its place: `IEnumerable<TService>`
  returns the stunts in registration order, and `GetService<TService>` the stunt of the last one.
  A registration added after `Decorate` is not decorated.
- Decorating again wraps the stunts of the previous decoration, so the behaviors of the last
  decoration run first.
- A registration of an open generic service type, such as `services.AddScoped(typeof(IRepository<>), typeof(Repository<>))`,
  is not decorated. When no registration matches, `Decorate` and `DecorateKeyed` throw
  `InvalidOperationException` and say which registration to add first.

## Lifetimes and ownership

Each stunt has the lifetime of the registration it replaces. The container still creates the
decorated service, with the same lifetime, and disposes it as it did before, also when only the
implementation is `IDisposable` or `IAsyncDisposable`: Stunts registers it again under a key of
its own. An instance you passed to the registration stays yours, as before, and is not disposed.

The stunt forwards every call but a parameterless `Dispose` or `DisposeAsync`, which it completes
without reaching the service (`TargetBehavior.Borrowed`): disposing the stunt does not dispose the
service, so the container disposes it exactly once, at the end of its scope.

## Behaviors

The `configure` callback runs once, when you call `Decorate`, `DecorateKeyed` or `AddStunt`. Each
service the container creates gets a stunt of its own, with its own behaviors:

- `AddBehavior<TBehavior>()` resolves `TBehavior` from the service provider that creates the
  service, or creates it with `ActivatorUtilities`, giving its constructor the services it needs.
- `AddBehavior(provider => ...)` calls the factory for each service.
- `AddBehavior(behavior)` and the other [behavior methods](behaviors.md) work as on any stunt: a
  behavior that implements `ICloneable` is cloned for each service, like `CacheBehavior`, so each
  service has its own cache, and a factory added with `AddBehavior(() => ...)` runs for each service.
  `When` scopes a behavior to some members, as above.

A singleton service resolves its behaviors from the root provider, so they live as long as the
application. A behavior that the container should dispose must be registered in it.

## Services without a target

`AddStunt<TService>(lifetime, configure)` registers a stunt with no service behind it: its
behaviors implement the service, for example by sending each call to a remote service. A call that
no behavior handles throws `NotImplementedException`, except a parameterless `Dispose` or
`DisposeAsync`, which completes, so the container can dispose a service that is disposable.

## How the stunts are created

Each call to `Decorate`, `DecorateKeyed` or `AddStunt` asks for a stunt of its `TService`, as a
call to `Stunt.Of<TService>()` does: in a C# project with compile-time stunts, the source generator
emits the stunt in that project and registers it, with no reflection, so it works with Native AOT.
A generic method of yours that passes its type parameter on to one of them needs
`[StuntGenerator]` too (see [generic wrappers](generation.md)).

When no stunt was generated for the service type, the stunt comes from the `IStuntFactory`
registered in the container, if any, or else from `Stunts.DynamicProxy`, when it is installed and
the runtime supports dynamic code. That is how Visual Basic, F# and C# projects without
compile-time stunts use the package, with no call to `Stunt.Of` first. Otherwise, creating the
service throws `NotSupportedException`, which says what to add.
