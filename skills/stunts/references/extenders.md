# Building a Custom Generator with `Stunts.CompiledProxy`

Use `Stunts.CompiledProxy` only when authoring a library (e.g., a mocking framework) that needs its own source generator API, naming convention, extra proxy interfaces, or candidate discovery. Ordinary factories only need `[StuntGenerator]` in a library referencing `Stunts`.

## Generator Project Setup

Target `netstandard2.0` and reference `Stunts.CompiledProxy` with `PrivateAssets="all"`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>netstandard2.0</TargetFramework>
    <LangVersion>latest</LangVersion>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Stunts.CompiledProxy" Version="..." PrivateAssets="all" />
    <ProjectReference Include="..\MyLibrary\MyLibrary.csproj" />
  </ItemGroup>
</Project>
```

`Stunts.CompiledProxy` brings Roslyn 5.0 APIs, `Stunts.CodeAnalysis.dll`, `Stunts`, and enables `EnforceExtendedAnalyzerRules` unless set otherwise.

## Configuring `StuntGenerator`

```csharp
[Generator(LanguageNames.CSharp)]
public class MyGenerator : IIncrementalGenerator
{
    readonly StuntGenerator generator = new StuntGenerator(
            new MyNaming(), typeof(MyGeneratorAttribute), StuntGenerator.DefaultProcessors)
        .WithRegistrationAttribute(typeof(MyRegistrationAttribute<>))
        .WithProcessor(new MyPrepareProcessor())
        .WithCandidateProvider(new MyCandidateProvider());

    public void Initialize(IncrementalGeneratorInitializationContext context)
        => generator.Initialize(context);
}
```

- **`NamingConvention`**: Override `RootNamespace` / `NameSuffix` so generated types do not collide with `Stunts` or other generators.
- **`[Embedded]`**: Generated proxies are marked `[Microsoft.CodeAnalysis.Embedded]` unless the project sets `EmbeddedStunts=false`; no processor is needed. If your package also declares the attribute, make it `sealed partial`, so it merges with the one Stunts declares.
- **`WithRegistrationAttribute`**: Registers closed combinations via `[assembly: MyRegistrationAttribute<T, ...>]` (if omitted, custom generators read none; only the default `[StuntGenerator]` reads `[assembly: Stunt<...>]`).
- **`ISyntaxProcessor`**: Phases run in order: `Prepare` -> `Scaffold` -> `Rewrite` -> `Fixup`. Adding a `Scaffold` processor replaces the built-in `MemberScaffold`. Mark syntax-only processors with `[SyntaxOnlyProcessor]` (`ST022` forbids semantic inputs) and implement `IConfiguredSyntaxProcessor` when instance settings affect output so `StuntCache` stays active.
- **`IStuntCandidatesProvider`**: Implement `IsCandidate(SyntaxNode)` and `GetCandidates(SyntaxNode, ProcessorContext)` to nominate proxies implied by syntax other than generator attribute calls.

## Querying Contract Members

To emit code about a class contract's members before a proxy exists, use `ProxyAssembly` (`Stunts.CodeAnalysis`) instead of walking base types: `ProxyAssembly.Compiled(compilation)` for compile-time proxies or `ProxyAssembly.DynamicProxy` for run-time ones, then `GetOverridableMembers(contract)`, with `GetOverridableGetter(property)` and `GetOverridableSetter(property)` for the accessors of each property: an override can inherit one, which leaves its own `GetMethod` or `SetMethod` null. `CanOverride(member)` checks a single member or accessor. `Compiled` leaves out the virtual members with a ref struct in their signature when the project does not target .NET 9 or later with C# 13 or later, since the proxy inherits them. `ProxyAssembly` does not check whether your code can name the member or its signature types.

## Runtime Factory & Analyzers

- **Factory:** Instantiate `new CompiledStuntFactory(typeof(MyGeneratorAttribute))` in your runtime. Pass the requesting assembly (`typeof(MyApi).Assembly` for fixed APIs, or `invocation.Target.GetType().Assembly` for candidate-provider proxies).
- **Analyzers:** Derive and register analyzers in your generator assembly passing `typeof(MyGeneratorAttribute)` to their protected constructors:
  - `ValidateTypesAnalyzer` (`ST001`–`ST004`, `ST008`, `ST010`, `ST012`, `ST013`, `ST025`, `ST026`)
  - `UnsafeSignatureAnalyzer` (`ST009`, `ST023`; pass registration attribute or `null`)
  - `GenericWrapperAnalyzer` (`ST016`–`ST019`)

## Packaging Rules

- Your runtime package depends on `Stunts`.
- Place your generator DLL and runtime DLL (for attribute types) in `tools/` (NOT `analyzers/`, which loads unconditionally even when `EnableCompileTimeStunts=false`), and add them from `.targets` after `ResolveCompileTimeStunts` only when `Stunts.CompiledProxy` is in `@(Analyzer)`.
- Do not redistribute `Stunts.CompiledProxy.dll` or `Stunts.dll` in your package; consumers load them from `Stunts`.
