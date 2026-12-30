[![EULA](https://img.shields.io/badge/EULA-OSMF-blue?labelColor=black&color=C9FF30)](osmfeula.txt)
[![OSS](https://img.shields.io/github/license/devlooped/oss.svg?color=blue)](license.txt)
[![GitHub](https://img.shields.io/badge/-source-181717.svg?logo=GitHub)](https://github.com/devlooped/stunts)

The compile-time stunt generator of [Stunts](https://www.nuget.org/packages/Stunts), for
*extenders*: authors of libraries, such as [Moq](https://github.com/devlooped/moq), that build a
source generator of their own on the Stunts code generation, to give their proxies their own API,
names, members and behaviors. You configure the generator and add what makes your proxies
different; it keeps doing the hard parts of generating a proxy, so you don't rewrite them.

> [!NOTE]
> You don't need this package to use Stunts. The `Stunts` package already contains this generator
> and runs it in every C# project that references it. Install this package only in the project
> that builds *your* source generator.

## What you can build on it

Each scenario is a runtime that configures behaviors on the proxies, and a generator that adds to
the Stunts one only what the scenario needs (see [A factory or a generator?](#a-factory-or-a-generator)).

- **A mocking library.** Users write `Mock.Of<ICalculator>()` and `mock.Setup(x => x.Repository.Find(1))`.
  Your generator attribute makes `Mock.Of<T>` trigger generation, a naming convention emits
  `ICalculatorMock`, a processor adds `IMocked` to every mock, and a candidate provider generates the
  mock of `IRepository` that the setup implies. Setups and verification are behaviors. The
  [example below](#example-a-moq-flavored-generator) builds it.
- **Fakes and spies.** Users write `var orders = Spy.On<IOrderService>()` and then assert on the calls
  it received. A processor adds an `ISpy` interface that exposes them, a `RecordingBehavior` records
  them, and a `DefaultValueBehavior` answers them.
- **Decorators for dependency injection.** Users write `services.AddDecorated<IOrderService, OrderService>()`.
  A candidate provider nominates `IOrderService` from each such call, and your runtime registers a
  proxy that forwards to `OrderService` with a `TargetBehavior`, behind logging, retries, caching or
  authorization behaviors (`GuardBehavior` and `ObservabilityBehavior` of
  [Stunts.Extensions](https://www.nuget.org/packages/Stunts.Extensions) among them).
- **Typed clients of remote services.** Users write `Rpc.Client<IInventory>(channel)` against an
  interface that has no implementation. A behavior sends the method and the arguments of each
  invocation over the channel and returns the reply, synchronously or as the `Task` the member
  declares.

## What the generator takes care of

Whatever you add, the generator still writes every proxy, in each consuming project:

- An override or implementation of every member it can intercept, routed through the
  `BehaviorPipeline`: methods, properties, indexers and events, abstract, virtual and interface
  members, inherited ones and default interface members, generic methods with their constraints,
  optional parameter values, and the constructors of a base class.
- `ref`, `out` and `in` parameters, `ref` returns, ref structs and pointers, which reach your behaviors
  through holders and come back to the caller with the values a behavior set.
- Proxies of delegates, of nested types and of types with colliding names, with stable unique names,
  next to the stunts of the Stunts generator and of other generators on the same compilation.
- Generic wrappers: generic methods marked with your attribute that pass their type parameters on,
  closed for each call site, across assemblies.
- Native AOT: a module initializer registers a typed factory for each proxy, so none is created by
  reflection, and the metadata the pipeline needs survives trimming.
- Incremental generation, a generation cache shared across builds and projects, and failures kept
  to the proxy that caused them.
- The diagnostics of the generator, and analyzers with code fixes that you derive with your generator
  attribute (see [Diagnostics](#diagnostics)).

Your proxies are still stunts: they implement `IStunt`, so your runtime configures them with
behaviors.

## A factory or a generator?

Most libraries don't need a generator. A generic factory method marked `[StuntGenerator]` in your
library is enough to get its callers' stunts generated, with the behaviors you configure
(see [custom factories](https://github.com/devlooped/stunts/blob/main/docs/guide/factories.md)).

A generator of your own is for when the *generated code* must be different:

| You want | Use |
| --- | --- |
| Your API, not `[StuntGenerator]`, to trigger generation (`Mock.Of<T>()`) | `GeneratorAttribute` |
| Your own assembly attribute for types known only at run time (`[assembly: Mock<IFoo>]`) | `WithRegistrationAttribute` |
| Your own namespace and names (`Moq.Generated.ICalculatorMock`), apart from plain stunts | `NamingConvention` |
| Extra interfaces or members on every proxy (`IMocked`) | an `ISyntaxProcessor` |
| Proxies for types no factory call names, such as recursive mocks | an `IStuntCandidatesProvider` |

## Example: a Moq-flavored generator

Moq is the case this library was extracted for. Its mocks are stunts with an extra `IMocked`
interface, named and namespaced as mocks, created by `Mock.Of<T>()`, plus the recursive mocks
that setups like `x => x.Repository.Find(1)` imply.

### The runtime

The runtime library (`Moq.dll`) declares the attributes the generator looks for, and creates the
mocks with the `CompiledStuntFactory`, which instantiates the generated proxies:

```csharp
using System;
using System.Reflection;
using Stunts;

namespace Moq;

[AttributeUsage(AttributeTargets.Method)]
public class MockGeneratorAttribute : Attribute { }

// [assembly: Mock<IFoo>], [assembly: Mock<IFoo, IDisposable>], ...
[AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
public class MockAttribute<T> : Attribute { }

public interface IMocked
{
    IMock Mock { get; }
}

public static class Mock
{
    // Creates the proxies of the generator that looks for [MockGenerator], not plain stunts.
    static readonly IStuntFactory factory = new CompiledStuntFactory(typeof(MockGeneratorAttribute));

    [MockGenerator]
    public static T Of<T>(params object[] constructorArgs) where T : class
    {
        var stunt = (IStunt)factory.CreateStunt(
            typeof(Mock).Assembly, typeof(T), Type.EmptyTypes, constructorArgs);

        var mock = new MockState(stunt);
        // MethodBase is the proxy's own member, which implements IMocked.Mock.
        stunt.AddBehavior(
            (invocation, next) => invocation.CreateValueReturn(mock),
            invocation => invocation.MethodBase is MethodInfo { Name: "get_Mock" } method &&
                method.ReturnType == typeof(IMock));
        stunt.AddBehavior(new MockBehavior(mock)); // setups, verification, recursive mocks

        return (T)stunt;
    }
}
```

Each call to `Mock.Of<ICalculator>()` in a consuming project makes the generator emit
`ICalculatorMock` there.

### The generator

The generator assembly (`Moq.CodeGen.dll`) configures a `StuntGenerator` and delegates to it:

```csharp
using Microsoft.CodeAnalysis;
using Stunts;
using Stunts.CodeAnalysis;

namespace Moq.CodeGen;

[Generator(LanguageNames.CSharp)]
public class MockGenerator : IIncrementalGenerator
{
    readonly StuntGenerator generator = new StuntGenerator(
            new MockNaming(), typeof(MockGeneratorAttribute), StuntGenerator.DefaultProcessors)
        .WithRegistrationAttribute(typeof(MockAttribute<>))
        .WithProcessor(new CSharpMocked())
        .WithCandidateProvider(new RecursiveMocksProvider());

    public void Initialize(IncrementalGeneratorInitializationContext context) => generator.Initialize(context);
}

class MockNaming : NamingConvention
{
    // Moq.Generated.MyApp.ICalculatorMock instead of Stunts.MyApp.ICalculatorStunt
    public override string RootNamespace => "Moq.Generated";
    public override string NameSuffix => "Mock";
}
```

Generic methods that pass their type parameters to `Mock.Of<T>` must be marked
`[MockGenerator]` too: the generator follows them like
[generic wrappers](https://github.com/devlooped/stunts/blob/main/docs/guide/factories.md#generic-wrappers).

### Diagnostics

The generator reports what stops it from generating a proxy: `ST003`, `ST006`, `ST007`, `ST012`,
`ST013`, `ST015`, `ST020`, `ST021` and `ST025` to `ST027`. The other checks are analyzers, which
look for calls to the methods marked with a generator attribute. The `Stunts` package runs them for
`[StuntGenerator]` only, so derive each one with your attribute, in your generator assembly, for
your users to get the same diagnostics:

| Analyzer | Reports | Of which the generator reports too |
| --- | --- | --- |
| `ValidateTypesAnalyzer` | `ST001` to `ST004`, `ST008`, `ST010`, `ST012`, `ST013`, `ST025`, `ST026` | `ST003`, `ST012`, `ST013`, `ST025`, `ST026` |
| `UnsafeSignatureAnalyzer` | `ST009`, `ST023` | |
| `GenericWrapperAnalyzer` | `ST016` to `ST019` | |

```csharp
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Stunts.CodeAnalysis;

namespace Moq.CodeGen;

[DiagnosticAnalyzer(LanguageNames.CSharp)]
class MockValidateTypesAnalyzer : ValidateTypesAnalyzer
{
    public MockValidateTypesAnalyzer() : base(typeof(MockGeneratorAttribute)) { }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
class MockSignatureAnalyzer : UnsafeSignatureAnalyzer
{
    // The registration attribute, as configured on the generator. With the generator
    // attribute alone, it reads none, like the generator.
    public MockSignatureAnalyzer() : base(typeof(MockGeneratorAttribute), typeof(MockAttribute<>)) { }
}

[DiagnosticAnalyzer(LanguageNames.CSharp)]
class MockWrapperAnalyzer : GenericWrapperAnalyzer
{
    public MockWrapperAnalyzer() : base(typeof(MockGeneratorAttribute)) { }
}
```

The code fixes of the `Stunts` package apply to them too: the one for `ST016` adds your attribute,
the one for `ST008` makes the containing type `partial`.

### Adding `IMocked` to every mock

A processor receives the syntax of each proxy and returns it changed. An interface added in the
`Prepare` phase is implemented by the later phases like any other: its members are scaffolded and
routed through the pipeline, where the behavior of `Mock.Of<T>` above answers `IMocked.Mock`.

```csharp
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Stunts;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

[SyntaxOnlyProcessor]
class CSharpMocked : ISyntaxProcessor
{
    public ProcessorPhase Phase => ProcessorPhase.Prepare;

    public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
        => new AddMocked().Visit(syntax)!;

    class AddMocked : CSharpSyntaxRewriter
    {
        public override SyntaxNode? VisitClassDeclaration(ClassDeclarationSyntax node)
        {
            node = (ClassDeclarationSyntax)base.VisitClassDeclaration(node)!;
            // Only the proxy has a base list. Containing partial classes, emitted for
            // proxies of nested types, don't.
            return node.BaseList == null ? node :
                node.AddBaseListTypes(SimpleBaseType(ParseTypeName("global::Moq.IMocked")));
        }
    }
}
```

The phases run in this order, and processors of the same phase in the order they were added:

| Phase | What happens | Use it to |
| --- | --- | --- |
| `Prepare` | The blank proxy class, its imports, base type and interfaces are laid out. | Add interfaces that later phases implement. |
| `Scaffold` | Constructors and stubs for abstract, virtual and interface members are generated. | Replace the built-in `MemberScaffold`, which runs only when no processor of this phase is added. |
| `Rewrite` | Stubs are rewritten to invoke the `BehaviorPipeline`. | Change how members call the pipeline. |
| `Fixup` | Final cleanups. Members added here are not routed through the pipeline. | Add members that must not be intercepted, headers, pragmas. |

### Recursive mocks

Calls to `Mock.Of<T>` name the mocks a project needs, but `mock.Setup(x => x.Repository.Find(1))`
also needs a mock of `IRepository`, which nothing names. A candidate provider nominates such
candidates: `IsCandidate` filters syntax incrementally per syntax tree, then `GetCandidates`
resolves the types to generate, the first one being the base type or main interface and the rest
extra interfaces.

```csharp
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Stunts;

class RecursiveMocksProvider : IStuntCandidatesProvider
{
    public bool IsCandidate(SyntaxNode node)
        => node is InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Setup" } } invocation &&
            invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is LambdaExpressionSyntax;

    public IEnumerable<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)> GetCandidates(SyntaxNode node, ProcessorContext context)
    {
        if (node is not InvocationExpressionSyntax invocation ||
            invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression is not LambdaExpressionSyntax lambda)
            yield break;

        var model = context.Compilation.GetSemanticModel(lambda.SyntaxTree);
        // In x => x.Repository.Find(1), x.Repository returns a mock of its own.
        foreach (var access in lambda.DescendantNodes().OfType<MemberAccessExpressionSyntax>())
        {
            if (access.Expression is MemberAccessExpressionSyntax inner &&
                model.GetTypeInfo(inner, context.CancellationToken).Type is INamedTypeSymbol { TypeKind: TypeKind.Interface } type)
                yield return (inner, ImmutableArray.Create(type));
        }
    }
}
```

### Querying the members of a contract

A generator that emits code *about* the proxies, such as a typed setup for each member, needs to know
what a proxy of a class can override, in projects that use run-time proxies too, where no proxy
exists at compile time. `ProxyAssembly`, in `Stunts.CodeAnalysis`, answers it with the rules the
generator itself follows. Create it for the compilation that will contain the proxies, since that
decides the internal members and the ref structs they can override:

```csharp
using System.Collections.Generic;
using Microsoft.CodeAnalysis;
using Stunts.CodeAnalysis;

static class SetupMembers
{
    public static IEnumerable<IMethodSymbol> Of(INamedTypeSymbol contract, Compilation compilation, bool dynamicProxy)
    {
        var proxy = dynamicProxy ? ProxyAssembly.DynamicProxy : ProxyAssembly.Compiled(compilation);
        foreach (var member in proxy.GetOverridableMembers(contract))
        {
            if (member is IMethodSymbol method)
                yield return method;
            // public override int Count { set { } }: the proxy also overrides the getter it inherits.
            else if (member is IPropertySymbol property && proxy.GetOverridableGetter(property) is { } getter)
                yield return getter;
        }
    }
}
```

- `ProxyAssembly.Compiled` can access the internals of its own assembly and of those that give it
  friend access. `ProxyAssembly.DynamicProxy` can access those of the assemblies that declare
  `[InternalsVisibleTo("DynamicProxyGenAssembly2")]`, even when the contract is in the project
  being compiled.
- Compile-time proxies override the virtual members with a ref struct in their signature, such as
  `Stream.Read(Span<byte>)`, only on .NET 9 or later with C# 13 or later. They inherit those members
  otherwise, so `ProxyAssembly.Compiled` leaves them out.
- `GetOverridableMembers` starts at the contract and goes toward its furthest base. It leaves out the
  members that a more derived class overrides, seals or hides, those of `object`, and those the
  compiler overrides in every record. It returns none for interfaces and sealed classes.
- `GetOverridableGetter` and `GetOverridableSetter` return the accessors a proxy overrides with a
  property or indexer, or null. An override can declare one accessor and inherit the other, so its own
  `GetMethod` or `SetMethod` can be null when the proxy does override that accessor. An inherited
  accessor has the `ContainingType`, the accessibility and the `IsAbstract` of its own declaration.
- `CanOverride` checks the declaration of one member or accessor.
- None of them tells whether *your* generated code can name the member or the types of its signature:
  a proxy overrides protected members that other code can't call. Check that with
  `Compilation.IsSymbolAccessibleWithin`.
- A property that hides another one (`new`) doesn't inherit its accessors, so an accessor that only the
  hidden property has is not returned. Castle does intercept calls to it through the base class, and
  compile-time proxies can't: C# has no way to override it.

## Creating the proxies at run time

Generated proxies are created without reflection: the generator emits a module initializer that
registers a typed factory for each one with the `CompiledStuntFactory`, under the assembly that
requests it. Your runtime passes that same assembly to `CreateStunt`.

Registrations are kept per generator, which its generator attribute identifies. Your runtime
creates its factory with that attribute, `new CompiledStuntFactory(typeof(MockGeneratorAttribute))`,
and gets the proxies of your generator only. `StuntFactory.Default` and the parameterless
constructor create the stunts of the Stunts generator, so a project can have a stunt and a mock of
the same type.

- A proxy named by a call to a generator method is requested by the assembly that declares the
  method. `Mock.Of<T>` lives in `Moq.dll`, so it passes `typeof(Mock).Assembly`, even though the
  proxy is generated in the consuming project.
- A proxy nominated by a candidate provider, or by the registration attribute, is requested by the project
  that contains that syntax. A generated proxy is part of that project, so a behavior that creates
  a recursive mock passes `invocation.Target.GetType().Assembly`.

A factory compiled into the consuming project requests every kind of proxy with one assembly. That
is why Stunts ships its `Stunt` class as source in each project, and passes
`typeof(Stunt).Assembly`.

A proxy that wasn't generated throws `NotSupportedException`. Its message suggests Stunts' own
`[assembly: Stunt<...>]`, which only the Stunts generator reads: catch it in your runtime and name
your registration attribute (`[assembly: Mock<IRepository>]` with the generator above). A generator
without one reads no assembly attribute.

## Keeping the generation cache

Stunts reuses the generated text of a proxy while the types it implements keep their shape. A
processor from your assembly turns the cache off, since the generator can't know what it reads,
unless it is marked `[SyntaxOnlyProcessor]`: it rewrites the syntax it receives, without binding it.
The `ST022` analyzer enforces that: inside such a processor, only the `Language`,
`CancellationToken` and `NamingConvention` of the `ProcessorContext` are allowed, and no
`Compilation`, `SemanticModel`, symbol or operation.

Processors are keyed by type. When the same processor type emits different code depending on how
its instance is configured, implement `IConfiguredSyntaxProcessor`, whose `Configuration` string
describes the settings that change the output.

The assemblies of your naming convention and processors are part of the cache version, so entries
from an older build of them are not reused.

## Project setup and packaging

The generator project targets `netstandard2.0`, like every Roslyn component. This package is the
only reference it needs:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
    <LangVersion>latest</LangVersion>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Stunts.CompiledProxy" Version="..." PrivateAssets="all" />
    <ProjectReference Include="..\Moq\Moq.csproj" />
  </ItemGroup>
</Project>
```

The package brings the Roslyn 5.0 API this library compiles against, with the analyzers that check
generators, `Stunts.CodeAnalysis.dll` (for `NamingConvention` and the analyzers), and the
`Stunts` assembly and analyzers, which report `ST022` on your processors. In the project that
references it, it turns on `EnforceExtendedAnalyzerRules` unless the project sets it.

`PrivateAssets="all"` keeps the package out of the dependencies of a package that the SDK packs
from the generator project. With NuGetizer, the package already excludes itself.

Your package ships the runtime in `lib/` as usual and depends on the `Stunts` package, which
already loads the Stunts assemblies your generator needs in your consumers' projects:
`Stunts.dll` and `Stunts.CodeAnalysis.dll` from its `analyzers/dotnet` folder, and
`Stunts.CompiledProxy.dll` from `tools/5.0` when compile-time stunts are on. The compiler resolves
the dependencies of an analyzer among the analyzers of the project, not from the files next to it,
so:

- Ship your generator and the runtime assembly it loads (`Moq.dll`, for
  `typeof(MockGeneratorAttribute)`), and none of the Stunts assemblies. A copy of
  `Stunts.CompiledProxy.dll` would run the Stunts generator a second time.
- Put them outside `analyzers/`, such as in `tools/`: NuGet adds every assembly under `analyzers/`
  as an analyzer, always. Add them from your package's `.targets` when the Stunts generator is
  added, which is not the case when compile-time stunts are off (as with Stunts.DynamicProxy):

```xml
<Target Name="AddMockGenerator" AfterTargets="ResolveCompileTimeStunts">
  <ItemGroup Condition="'@(Analyzer->WithMetadataValue('Filename', 'Stunts.CompiledProxy'))' != ''">
    <Analyzer Include="$(MSBuildThisFileDirectory)..\..\tools\Moq.CodeGen.dll" />
    <Analyzer Include="$(MSBuildThisFileDirectory)..\..\tools\Moq.dll" />
  </ItemGroup>
</Target>
```

Depend on at least the `Stunts` version your generator compiles against: consumers load the Stunts
assemblies of the version they resolve. The Stunts generator still runs in their projects, for
calls to its own `[StuntGenerator]` methods, and your generator for calls to yours. Give yours a
`NamingConvention` with its own root namespace or suffix, so the proxies both generate for the same
type have different names.

Your proxies are marked `[Microsoft.CodeAnalysis.Embedded]` too, so a library and its tests can both
generate them for the same type, unless the project sets the `EmbeddedStunts` property to `false`.
The generator declares the attribute in projects that don't. If your package declares it as well,
make it `sealed partial class EmbeddedAttribute : System.Attribute`, which merges with the others.

<!-- include https://github.com/devlooped/.github/raw/main/osmf.md -->

<!-- include https://github.com/devlooped/sponsors/raw/main/footer.md -->

<!-- Exclude from auto-expansion by devlooped/actions-include GH action -->
<!-- exclude -->