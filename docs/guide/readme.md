---
title: Getting started
---

# Getting started

Stunts creates *stunts*: objects that implement an interface, derive from a class or stand in for a
delegate, and send every call through a pipeline of *behaviors* you configure in code. It's the
[proxy pattern](https://en.wikipedia.org/wiki/Proxy_pattern) plus a
[chain of responsibility](https://en.wikipedia.org/wiki/Chain-of-responsibility_pattern), with the
proxies written by a Roslyn source generator at compile time.

Stunts is a low-level library: it provides the building blocks that higher-level APIs, such as
mocking libraries, are made of.

## Install

<div class="stunts-tabs">
  <ul class="nav nav-tabs" role="tablist">
    <li class="nav-item" role="presentation">
      <button class="nav-link active" id="install-tab-cli" data-bs-toggle="tab" data-bs-target="#install-cli" type="button" role="tab" aria-controls="install-cli" aria-selected="true">.NET CLI</button>
    </li>
    <li class="nav-item" role="presentation">
      <button class="nav-link" id="install-tab-project" data-bs-toggle="tab" data-bs-target="#install-project" type="button" role="tab" aria-controls="install-project" aria-selected="false">Project file</button>
    </li>
    <li class="nav-item" role="presentation">
      <button class="nav-link" id="install-tab-cpm" data-bs-toggle="tab" data-bs-target="#install-cpm" type="button" role="tab" aria-controls="install-cpm" aria-selected="false">Central package management</button>
    </li>
  </ul>
  <div class="tab-content">
    <div class="tab-pane show active" id="install-cli" role="tabpanel" aria-labelledby="install-tab-cli" tabindex="0">

```bash
dotnet add package Stunts
```

</div>
    <div class="tab-pane" id="install-project" role="tabpanel" aria-labelledby="install-tab-project" tabindex="0">

```xml
<ItemGroup>
  <PackageReference Include="Stunts" Version="*" />
</ItemGroup>
```

</div>
    <div class="tab-pane" id="install-cpm" role="tabpanel" aria-labelledby="install-tab-cpm" tabindex="0">

```xml
<!-- Directory.Packages.props -->
<ItemGroup>
  <PackageVersion Include="Stunts" Version="..." />
</ItemGroup>

<!-- the project -->
<ItemGroup>
  <PackageReference Include="Stunts" />
</ItemGroup>
```

</div>
  </div>
</div>

The package adds the runtime, the source generator, the analyzers, and the `Stunt` class you call to
create stunts. `Stunt` is compiled into your project (from the `Stunt.cs` or `Stunt.vb` the
package ships), since each project creates its own stunts. The projects that reference yours
[have it too](generation.md#projects-that-get-stunts-from-another-one).

The types are in the `Stunts` namespace, which projects with `ImplicitUsings` don't need to import.

Compile-time stunts need C# 9 or later, and the `Stunt` class C# 8. Visual Basic projects use
run-time proxies instead: see
[Compile time and run time](generation.md).

## Your first stunt

Take an interface:

```csharp
public interface ICalculator
{
    int Add(int x, int y);
}
```

`Stunt.For<T>` creates a stunt and returns a reference to configure it. `ToObject()` gives you the
stunt itself:

```csharp
var stunt = Stunt.For<ICalculator>();
ICalculator calc = stunt.ToObject();

stunt.AddBehavior((call, next) =>
    call.CreateValueReturn(call.Arguments.Get<int>("x") + call.Arguments.Get<int>("y")));

Console.WriteLine(calc.Add(2, 3)); // 5
```

The behavior receives the call (`IMethodInvocation`: the member, its arguments, the target) and the
next behavior. It ends the call with `CreateValueReturn`, so nothing after it runs.

A call that no behavior answers reaches the end of the pipeline. For a class member with a body, that
runs the body. For an interface or abstract member, it throws `NotImplementedException`. Add a
`DefaultValueBehavior` last to answer every call with a default value instead:

```csharp
ICalculator calc = Stunt.For<ICalculator>()
    .AddBehavior(new DefaultValueBehavior())
    .ToObject();

calc.Add(2, 3); // 0
```

## The packages

{.table}
| Package | What it adds |
| --- | --- |
| [Stunts](https://www.nuget.org/packages/Stunts) | The runtime, the `Stunt` factory API, the source generator and the analyzers. |
| [Stunts.Extensions](https://www.nuget.org/packages/Stunts.Extensions) | Observability, caching, synchronization, data annotation and guard behaviors. See [Stunts.Extensions](extensions.md). |
| [Stunts.DependencyInjection](https://www.nuget.org/packages/Stunts.DependencyInjection) | [Decorate services and register targetless proxies](dependency-injection.md) in Microsoft DI. |
| [Stunts.DynamicProxy](https://www.nuget.org/packages/Stunts.DynamicProxy) | Run-time proxies on Castle.Core, for Visual Basic and projects that can't use compile-time stunts. |

## Agent skill

The `Stunts` package bundles an [Agent Skill](https://agentskills.io/) (`skills/stunts/SKILL.md`)
covering stunt creation, the behavior pipeline, built-in and extension behaviors, Microsoft DI,
Native AOT, and diagnostics. You can also install it directly from the repository:

```bash
npx skills add devlooped/stunts
```

## Next

- [Creating stunts](creating.md): `Stunt.Of`, `Stunt.For`, `Stunt.Get` and `Stunt.Builder`, for interfaces, classes and delegates.
- [Behavior pipeline](behaviors.md): how behaviors run, and how to write one.
- [Built-in behaviors](built-in.md): the behaviors in the box.

> [!NOTE]
> Stunts is open source under the [MIT license](https://github.com/devlooped/stunts/blob/main/license.txt).
> Its use is subject to the [Open Source Maintenance Fee EULA](https://github.com/devlooped/stunts/blob/main/osmfeula.txt):
> if you use it to generate revenue, [sponsoring](https://github.com/sponsors/devlooped) at the proper OSMF
> tier is required. A single fee covers all [Devlooped packages](https://www.nuget.org/profiles/Devlooped).
