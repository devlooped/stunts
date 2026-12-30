using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.VisualBasic;
using Stunts.CodeAnalysis;
using Xunit;

namespace Stunts.UnitTests
{
    public class Phase4CoverageTests
    {
        [Fact]
        public void StuntGenerator_ReportsST007_WhenGeneratorAttributeMissingFromCompilation()
        {
            const string source = """
                public interface ITarget { int Value { get; } }
                """;

            var parseOptions = ParseOptions();
            var compilation = CreateCompilation(
                "ST007Test",
                parseOptions,
                includeStuntsSources: false,
                CSharpSyntaxTree.ParseText(source, parseOptions, path: "Test.cs", encoding: Encoding.UTF8));

            var generator = new StuntGenerator().WithGeneratorAttribute(typeof(MissingFromCompilationGeneratorAttribute));
            var driver = CSharpGeneratorDriver.Create(
                generators: new[] { generator.AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: DefaultOptionsProvider());

            driver.RunGeneratorsAndUpdateCompilation(compilation, out _, out var diagnostics);

            var st007 = Assert.Single(diagnostics, d => d.Id == StuntDiagnostics.GeneratorAttributeNotFound.Id);
            Assert.Equal(DiagnosticSeverity.Error, st007.Severity);
        }

        [Fact]
        public async Task ValidateTypesAnalyzer_ReportsST013_ForUnsupportedClrSignatures()
        {
            const string source = """
                using System;
                using Stunts;

                public interface ITypedRefParam
                {
                    void Use(TypedReference value);
                }

                public interface IRefSpanReturn
                {
                    ref Span<int> Get();
                }

                public class ArgIteratorCtor
                {
                    public ArgIteratorCtor(ArgIterator args) { }
                    public virtual int Value() => 1;
                }

                public static class Caller
                {
                    public static object Use() => (
                        Stunt.Of<ITypedRefParam>(),
                        Stunt.Of<IRefSpanReturn>(),
                        Stunt.Of<ArgIteratorCtor>());
                }
                """;

            var compileTimeDiagnostics = await RunAnalyzerAsync(source, new ValidateTypesAnalyzer());
            var st013CompileTime = compileTimeDiagnostics.Where(d => d.Id == StuntDiagnostics.UnsupportedRuntimeSignature.Id).ToList();

            Assert.Equal(3, st013CompileTime.Count);
            Assert.Contains(st013CompileTime, d => d.GetMessage().Contains("ITypedRefParam"));
            Assert.Contains(st013CompileTime, d => d.GetMessage().Contains("IRefSpanReturn"));
            Assert.Contains(st013CompileTime, d => d.GetMessage().Contains("ArgIteratorCtor"));

            // Run-time stunts do not intercept constructors, so ArgIteratorCtor should not report ST013 when disabled.
            var runtimeDiagnostics = await RunAnalyzerAsync(
                source,
                new ValidateTypesAnalyzer(),
                new Dictionary<string, string> { [BuildProperties.Name.EnableCompileTimeStunts] = "false" });
            var st013Runtime = runtimeDiagnostics.Where(d => d.Id == StuntDiagnostics.UnsupportedRuntimeSignature.Id).ToList();

            Assert.Equal(2, st013Runtime.Count);
            Assert.DoesNotContain(st013Runtime, d => d.GetMessage().Contains("ArgIteratorCtor"));
        }

        [Fact]
        public void MSBuildTargets_ReportST011_ST014_ST024_And_ST028()
        {
            var packageDir = Path.GetFullPath(Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, "..", "Stunts.Package"));
            var dynamicProxyDir = Path.GetFullPath(Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, "..", "Stunts.DynamicProxy"));
            Assert.True(File.Exists(Path.Combine(packageDir, "Stunts.targets")), $"Expected Stunts.targets in {packageDir}");

            var tempDir = Path.Combine(Path.GetTempPath(), "stunts-msbuild-tests", Guid.NewGuid().ToString("N"));
            try
            {
                // The layout of buildTransitive in the two packages, under their version folder.
                var stuntsDir = Path.Combine(tempDir, "stunts", "42.42.42", "buildTransitive", "netstandard2.0");
                var dynamicDir = Path.Combine(tempDir, "stunts.dynamicproxy", "1.2.3-beta", "buildTransitive", "netstandard2.0");
                Directory.CreateDirectory(stuntsDir);
                Directory.CreateDirectory(dynamicDir);
                foreach (var file in new[] { "Stunts.props", "Stunts.Version.props", "Stunts.targets", "Stunt.cs", "Stunt.vb", "Stunt.CompiledFactory.cs", "Stunt.Embedded.cs" })
                    File.Copy(Path.Combine(packageDir, file), Path.Combine(stuntsDir, file));
                foreach (var file in new[] { "Stunts.DynamicProxy.targets", "Stunt.DynamicFactory.cs", "Stunt.DynamicFactory.vb" })
                    File.Copy(Path.Combine(dynamicProxyDir, file), Path.Combine(dynamicDir, file));

                // A package id per property: a list in one -p value stays a single item.
                var projectPath = Path.Combine(tempDir, "Test.proj");
                File.WriteAllText(projectPath, $"""
                    <Project>
                      <PropertyGroup>
                        <DefaultLanguageSourceExtension Condition="'$(Language)' == 'VB'">.vb</DefaultLanguageSourceExtension>
                        <DefaultLanguageSourceExtension Condition="'$(Language)' != 'VB'">.cs</DefaultLanguageSourceExtension>
                      </PropertyGroup>
                      <Import Project="{Path.Combine(stuntsDir, "Stunts.props")}" />
                      <ItemGroup>
                        <Using Include="$(OwnUsing)" Condition="'$(OwnUsing)' != ''" />
                        <Using Remove="$(RemovedUsing)" />
                        <PackageReference Include="$(Reference)" Condition="'$(Reference)' != ''" />
                        <PackageReference Include="$(OtherReference)" Condition="'$(OtherReference)' != ''" />
                      </ItemGroup>
                      <Import Project="{Path.Combine(stuntsDir, "Stunts.targets")}" />
                      <Import Project="{Path.Combine(dynamicDir, "Stunts.DynamicProxy.targets")}" />
                      <Target Name="CoreCompile">
                        <Message Importance="high" Text="Compiled: @(Compile->'%(Filename)%(Extension)', ',')." />
                        <Message Importance="high" Text="Package: @(Compile->'%(Link)|%(NuGetPackageId)|%(NuGetPackageVersion)|%(NuGetItemType)|%(Pack)|%(Private)|%(Visible)', ',')." />
                        <Message Importance="high" Text="Usings: @(Using, ',')." />
                        <Message Importance="high" Text="Imports: @(Import, ',')." />
                        <Message Importance="high" Text="Visible: @(CompilerVisibleProperty, ',')." />
                      </Target>
                    </Project>
                    """);

                (int ExitCode, string Output) Build(string target, string references, params (string Name, string Value)[] properties)
                {
                    var values = properties.ToDictionary(x => x.Name, x => x.Value);
                    var ids = references.Split('+');
                    values["Reference"] = ids[0];
                    values["OtherReference"] = ids.Length > 1 ? ids[1] : "";
                    if (!values.ContainsKey("Language"))
                        values["Language"] = "C#";
                    return RunMSBuild(projectPath, target, values);
                }

                // ST011 for VB that references Stunts and not Stunts.DynamicProxy.
                var vbResult = Build("CheckRunTimeStunts", "Stunts", ("Language", "VB"));
                Assert.Equal(0, vbResult.ExitCode);
                Assert.Contains("ST011", vbResult.Output);
                Assert.Contains("Visual Basic only supports run-time stunts", vbResult.Output);

                // ST011 for C# with EnableCompileTimeStunts=false and no Stunts.DynamicProxy.
                var disabledCsResult = Build("CheckRunTimeStunts", "Stunts", ("EnableCompileTimeStunts", "false"));
                Assert.Equal(0, disabledCsResult.ExitCode);
                Assert.Contains("ST011", disabledCsResult.Output);
                Assert.Contains("Compile-time stunts are disabled", disabledCsResult.Output);

                // ST011 suppressed when StuntsDynamicProxy=true.
                var dynamicProxyResult = Build("CheckRunTimeStunts", "Stunts", ("Language", "VB"), ("StuntsDynamicProxy", "true"));
                Assert.Equal(0, dynamicProxyResult.ExitCode);
                Assert.DoesNotContain("ST011", dynamicProxyResult.Output);

                // No ST011 for a project that gets Stunts from another package. Package ids ignore case.
                var transitiveResult = Build("CheckRunTimeStunts", "Moq", ("Language", "VB"));
                Assert.Equal(0, transitiveResult.ExitCode);
                Assert.DoesNotContain("ST011", transitiveResult.Output);
                Assert.Contains("ST011", Build("CheckRunTimeStunts", "stunts", ("Language", "VB")).Output);

                // Nor for one that leaves the Stunt class out.
                Assert.DoesNotContain("ST011", Build("CheckRunTimeStunts", "Stunts", ("Language", "VB"), ("IncludeStuntApi", "false")).Output);

                // Every project compiles its Stunt class, with a reference of its own or through another package.
                // SkipCompilerExecution skips ResolveCompileTimeStunts, which reports ST024 in this layout.
                foreach (var references in new[] { "Stunts", "Moq" })
                {
                    Assert.Contains("Compiled: Stunt.cs,Stunt.CompiledFactory.cs,Stunt.Embedded.cs.", Build("CoreCompile", references, ("EnableCompileTimeStunts", "true"), ("SkipCompilerExecution", "true")).Output);
                    Assert.Contains("Compiled: Stunt.cs,Stunt.CompiledFactory.cs.", Build("CoreCompile", references, ("EnableCompileTimeStunts", "true"), ("SkipCompilerExecution", "true"), ("EmbedStunts", "false")).Output);
                    Assert.Contains("Compiled: .", Build("CoreCompile", references, ("EnableCompileTimeStunts", "true"), ("SkipCompilerExecution", "true"), ("IncludeStuntApi", "false")).Output);
                }

                foreach (var references in new[] { "Stunts+Stunts.DynamicProxy", "Stunts.DynamicProxy", "Moq" })
                {
                    Assert.Contains("Compiled: Stunt.cs,Stunt.Embedded.cs,Stunt.DynamicFactory.cs.", Build("CoreCompile", references, ("EnableCompileTimeStunts", "false"), ("StuntsDynamicProxy", "true")).Output);
                    Assert.Contains("Compiled: Stunt.vb,Stunt.DynamicFactory.vb.", Build("CoreCompile", references, ("Language", "VB"), ("StuntsDynamicProxy", "true")).Output);
                }

                // The files have the metadata NuGet gives to the contentFiles of a package.
                static string Package(string file, string id, string version) => $"{file}|{id}|{version}|Compile|false|False|false";
                var stuntFile = Package("Stunt.cs", "Stunts", "42.42.42");
                var embeddedFile = Package("Stunt.Embedded.cs", "Stunts", "42.42.42");
                Assert.Contains($"Package: {stuntFile},{Package("Stunt.CompiledFactory.cs", "Stunts", "42.42.42")},{embeddedFile}.",
                    Build("CoreCompile", "Stunts", ("EnableCompileTimeStunts", "true"), ("SkipCompilerExecution", "true")).Output);
                Assert.Contains($"Package: {stuntFile},{embeddedFile},{Package("Stunt.DynamicFactory.cs", "Stunts.DynamicProxy", "1.2.3-beta")}.",
                    Build("CoreCompile", "Stunts.DynamicProxy", ("EnableCompileTimeStunts", "false"), ("StuntsDynamicProxy", "true")).Output);
                Assert.Contains($"Package: {Package("Stunt.vb", "Stunts", "42.42.42")},{Package("Stunt.DynamicFactory.vb", "Stunts.DynamicProxy", "1.2.3-beta")}.",
                    Build("CoreCompile", "Stunts.DynamicProxy", ("Language", "VB"), ("StuntsDynamicProxy", "true")).Output);

                // Through another package, only a project that can use the class gets it.
                Assert.Contains("Compiled: .", Build("CoreCompile", "Moq", ("EnableCompileTimeStunts", "false")).Output);
                Assert.Contains("Compiled: .", Build("CoreCompile", "Moq", ("Language", "VB")).Output);
                Assert.Contains("Compiled: .", Build("CoreCompile", "Moq", ("EnableCompileTimeStunts", "true"), ("SkipCompilerExecution", "true"), ("LangVersion", "7.3")).Output);

                // The implicit using is for the projects that reference Stunts or Stunts.DynamicProxy themselves.
                string Usings(string references, params (string Name, string Value)[] properties)
                    => Build("CoreCompile", references, [.. properties, ("EnableCompileTimeStunts", "true"), ("SkipCompilerExecution", "true")]).Output;
                Assert.Contains("Usings: Stunts.", Usings("Stunts", ("ImplicitUsings", "enable")));
                Assert.Contains("Usings: Stunts.", Usings("Stunts.DynamicProxy", ("ImplicitUsings", "true")));
                Assert.Contains("Usings: .", Usings("Stunts"));
                Assert.Contains("Usings: .", Usings("Stunts", ("ImplicitUsings", "enable"), ("RemovedUsing", "Stunts")));
                Assert.Contains("Usings: .", Usings("Moq", ("ImplicitUsings", "enable")));
                Assert.Contains("Usings: Stunts.", Usings("Moq", ("ImplicitUsings", "enable"), ("OwnUsing", "Stunts")));
                Assert.Contains("Imports: Stunts.", Build("CoreCompile", "Stunts.DynamicProxy", ("Language", "VB")).Output);
                Assert.Contains("Imports: .", Build("CoreCompile", "Stunts.DynamicProxy", ("Language", "VB"), ("DisableImplicitNamespaceImports", "true")).Output);
                Assert.Contains("Imports: .", Build("CoreCompile", "Moq", ("Language", "VB")).Output);

                // The generator of a library built on Stunts reads the same properties.
                Assert.Matches(@"Visible: [^\r\n]*\bEmbedStunts\b", Build("CoreCompile", "Moq", ("EnableCompileTimeStunts", "true"), ("SkipCompilerExecution", "true")).Output);

                // ST014 when PublishAot=true and EnableCompileTimeStunts=false, also through another package.
                var aotResult = Build("CheckNativeAotStunts", "Moq", ("PublishAot", "true"), ("EnableCompileTimeStunts", "false"));
                Assert.Equal(0, aotResult.ExitCode);
                Assert.Contains("ST014", aotResult.Output);

                // ST024 when Stunts.CompiledProxy.dll is missing under tools\5.0, also through another package.
                var missingGeneratorResult = Build("ResolveCompileTimeStunts", "Moq", ("EnableCompileTimeStunts", "true"));
                Assert.NotEqual(0, missingGeneratorResult.ExitCode);
                Assert.Contains("ST024", missingGeneratorResult.Output);

                // ST028 when a C# project that uses the Stunt API asks for a version below C# 8.
                foreach (var version in new[] { "7.3", "7", "ISO-2" })
                {
                    var oldResult = Build("CheckStuntsLangVersion", "Stunts", ("LangVersion", version));
                    Assert.NotEqual(0, oldResult.ExitCode);
                    Assert.Contains("ST028", oldResult.Output);
                }

                foreach (var version in new[] { "8", "8.0", "13.0", "latest", "Preview", "default", "latestMajor", "" })
                {
                    var result = Build("CheckStuntsLangVersion", "Stunts.DynamicProxy", ("LangVersion", version));
                    Assert.Equal(0, result.ExitCode);
                    Assert.DoesNotContain("ST028", result.Output);
                }

                Assert.DoesNotContain("ST028", Build("CheckStuntsLangVersion", "Moq", ("LangVersion", "7.3")).Output);
                Assert.DoesNotContain("ST028", Build("CheckStuntsLangVersion", "Stunts", ("LangVersion", "7.3"), ("IncludeStuntApi", "false")).Output);
                Assert.DoesNotContain("ST028", Build("CheckStuntsLangVersion", "Stunts", ("Language", "VB"), ("LangVersion", "15")).Output);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, true);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void VisualBasicContentFiles_CompileCleanlyWithOptionStrictOn(bool net5OrGreater)
        {
            var stuntVbPath = Path.GetFullPath(Path.Combine(
                ThisAssembly.Project.MSBuildProjectDirectory,
                "..", "Stunts.Package", "Stunt.vb"));
            var dynamicFactoryVbPath = Path.GetFullPath(Path.Combine(
                ThisAssembly.Project.MSBuildProjectDirectory,
                "..", "Stunts.DynamicProxy", "Stunt.DynamicFactory.vb"));

            Assert.True(File.Exists(stuntVbPath), $"Expected Stunt.vb at {stuntVbPath}");
            Assert.True(File.Exists(dynamicFactoryVbPath), $"Expected Stunt.DynamicFactory.vb at {dynamicFactoryVbPath}");

            const string consumerVb = """
                Imports System
                Imports Stunts

                Public Interface ICalculator
                    Function Add(x As Integer, y As Integer) As Integer
                End Interface

                Public Interface IAuditable
                    Sub Record(entry As String)
                End Interface

                Public Class CalculatorImpl
                    Implements ICalculator

                    Public Function Add(x As Integer, y As Integer) As Integer Implements ICalculator.Add
                        Return x + y
                    End Function
                End Class

                Public Class AuditImpl
                    Implements IAuditable

                    Public Sub Record(entry As String) Implements IAuditable.Record
                    End Sub
                End Class

                Public Delegate Function Adder(x As Integer, y As Integer) As Integer

                Public Class Consumer
                    Public Sub Exercise()
                        Dim direct As ICalculator = Stunt.Of(Of ICalculator)()
                        Dim withExtra As ICalculator = Stunt.Of(Of ICalculator, IDisposable)()
                        Dim reference As StuntReference(Of ICalculator) = Stunt.For(Of ICalculator)() _
                            .AddBehavior(Of DefaultValueBehavior)() _
                            .InsertBehavior(Of DefaultValueBehavior)(0)
                        Dim fromRef As ICalculator = reference.ToObject()
                        Dim existing As StuntReference(Of ICalculator) = Stunt.Get(direct)
                        Dim builder As StuntBuilder = Stunt.Builder() _
                            .AddBehavior(Of DefaultValueBehavior)() _
                            .InsertBehavior(Of DefaultValueBehavior)(0) _
                            .Forward(New CalculatorImpl()) _
                            .Mixin(Of IAuditable)(New AuditImpl()) _
                            .Mixin(Of IDisposable)(Function() DirectCast(Nothing, IDisposable))
                        Dim built As ICalculator = builder.Build(Of ICalculator)()
                        Dim builtMixed As ICalculator = builder.Build(Of ICalculator, IAuditable)()
                        Dim routed As ICalculator = Stunt.For(Of ICalculator)() _
                            .AddBehavior(TargetBehavior.Route(Function(callInfo) New CalculatorImpl())) _
                            .ToObject()
                        Dim borrowed As ICalculator = Stunt.For(Of ICalculator)() _
                            .AddBehavior(TargetBehavior.Borrowed(New CalculatorImpl())) _
                            .ToObject()
                        Dim adderDelegate As Adder = Stunt.Of(Of Adder)(Function(x, y) x + y)
                        Dim builtDelegate As Adder = builder.Build(Of Adder)(Function(x, y) x + y)
                        GC.KeepAlive(withExtra)
                        GC.KeepAlive(fromRef)
                        GC.KeepAlive(existing)
                        GC.KeepAlive(built)
                        GC.KeepAlive(builtMixed)
                        GC.KeepAlive(routed)
                        GC.KeepAlive(borrowed)
                        GC.KeepAlive(adderDelegate)
                        GC.KeepAlive(builtDelegate)
                    End Sub
                End Class
                """;

            var symbols = net5OrGreater
                ? new[] { new KeyValuePair<string, object>("NET5_0_OR_GREATER", true) }
                : Array.Empty<KeyValuePair<string, object>>();
            var parseOptions = VisualBasicParseOptions.Default
                .WithLanguageVersion(Microsoft.CodeAnalysis.VisualBasic.LanguageVersion.Latest)
                .WithPreprocessorSymbols(symbols);

            var trees = new[]
            {
                VisualBasicSyntaxTree.ParseText(File.ReadAllText(stuntVbPath), parseOptions, path: "Stunt.vb"),
                VisualBasicSyntaxTree.ParseText(File.ReadAllText(dynamicFactoryVbPath), parseOptions, path: "Stunt.DynamicFactory.vb"),
                VisualBasicSyntaxTree.ParseText(consumerVb, parseOptions, path: "Consumer.vb"),
            };

            var tpa = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
            var references = tpa.Select(p => MetadataReference.CreateFromFile(p)).ToArray();

            var compilation = VisualBasicCompilation.Create(
                "StuntsVbCheck_" + (net5OrGreater ? "Net" : "Legacy"),
                trees,
                references,
                new VisualBasicCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    optionExplicit: true,
                    optionInfer: true,
                    optionStrict: OptionStrict.On));

            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            var errorsAndWarnings = compilation.GetDiagnostics()
                .Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
                .ToList();

            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            Assert.Empty(errorsAndWarnings);
        }

        static (int ExitCode, string Output) RunMSBuild(string projectPath, string target, Dictionary<string, string> properties)
        {
            var args = new StringBuilder();
            args.Append("msbuild \"").Append(projectPath).Append("\" -nologo -noAutoResponse -t:").Append(target);
            foreach (var pair in properties)
                args.Append(" -p:").Append(pair.Key).Append('=').Append(pair.Value);

            var psi = new ProcessStartInfo("dotnet", args.ToString())
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            using var process = Process.Start(psi)!;
            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            Assert.True(process.WaitForExit(30_000), "dotnet msbuild timed out");
            return (process.ExitCode, stdout + Environment.NewLine + stderr);
        }

        static CSharpCommandLineArguments CompilerArguments()
            => CSharpCommandLineParser.Default.Parse(
                File.ReadAllLines("csc.txt"),
                ThisAssembly.Project.MSBuildProjectDirectory,
                sdkDirectory: null);

        static CSharpParseOptions ParseOptions()
            => ((CSharpParseOptions)CompilerArguments().ParseOptions)
                .WithLanguageVersion(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Latest)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());

        static AnalyzerConfigOptionsProvider DefaultOptionsProvider()
            => EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                "*.editorconfig", SearchOption.TopDirectoryOnly));

        static CSharpCompilation CreateCompilation(
            string assemblyName,
            CSharpParseOptions parseOptions,
            bool includeStuntsSources,
            params SyntaxTree[] extraTrees)
        {
            var args = CompilerArguments();
            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));

            var metadata = args.MetadataReferences
                .Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib)
                    ? MetadataReference.CreateFromFile(lib)
                    : MetadataReference.CreateFromFile(x.Reference))
                .ToArray();

            var sources = new List<SyntaxTree>();
            if (includeStuntsSources)
            {
                sources.Add(CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs", encoding: Encoding.UTF8));
                sources.Add(CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, path: "Stunt.CompiledFactory.cs", encoding: Encoding.UTF8));
            }
            sources.AddRange(extraTrees);

            return CSharpCompilation.Create(
                assemblyName,
                sources,
                metadata,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));
        }

        static async Task<ImmutableArray<Diagnostic>> RunAnalyzerAsync(
            string source,
            DiagnosticAnalyzer analyzer,
            Dictionary<string, string>? properties = null)
        {
            var parseOptions = ParseOptions();
            var compilation = CreateCompilation(
                "ST013AnalyzerTest",
                parseOptions,
                includeStuntsSources: true,
                CSharpSyntaxTree.ParseText(source, parseOptions, path: "Test.cs", encoding: Encoding.UTF8));

            AnalyzerConfigOptionsProvider optionsProvider = DefaultOptionsProvider();
            if (properties != null)
                optionsProvider = new OverrideOptionsProvider(optionsProvider, properties);

            var withAnalyzers = compilation.WithAnalyzers(
                ImmutableArray.Create(analyzer),
                new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, optionsProvider));
            return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        }

        sealed class OverrideOptionsProvider : AnalyzerConfigOptionsProvider
        {
            readonly AnalyzerConfigOptionsProvider inner;
            readonly AnalyzerConfigOptions globalOptions;

            public OverrideOptionsProvider(AnalyzerConfigOptionsProvider inner, Dictionary<string, string> overrides)
            {
                this.inner = inner;
                globalOptions = new OverrideOptions(inner.GlobalOptions, overrides);
            }

            public override AnalyzerConfigOptions GlobalOptions => globalOptions;
            public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => inner.GetOptions(tree);
            public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => inner.GetOptions(textFile);

            sealed class OverrideOptions : AnalyzerConfigOptions
            {
                readonly AnalyzerConfigOptions inner;
                readonly Dictionary<string, string> overrides;

                public OverrideOptions(AnalyzerConfigOptions inner, Dictionary<string, string> overrides)
                    => (this.inner, this.overrides) = (inner, overrides);

                public override bool TryGetValue(string key, out string value)
                {
                    if (overrides.TryGetValue(key, out value!))
                        return true;
                    return inner.TryGetValue(key, out value!);
                }
            }
        }

        [Fact]
        public void StuntDiagnostics_AllDescriptorsHaveMatchingHelpLinkUriAndDocsAnchor()
        {
            var descriptors = typeof(StuntDiagnostics)
                .GetProperties(BindingFlags.Public | BindingFlags.Static)
                .Where(p => p.PropertyType == typeof(DiagnosticDescriptor))
                .Select(p => (DiagnosticDescriptor)p.GetValue(null)!)
                .ToList();

            Assert.NotEmpty(descriptors);

            var repoRoot = Path.GetFullPath(Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, "..", ".."));
            var diagnosticsDoc = File.ReadAllText(Path.Combine(repoRoot, "docs", "guide", "diagnostics.md"));

            foreach (var descriptor in descriptors)
            {
                var anchor = descriptor.Id.ToLowerInvariant();
                Assert.Equal($"https://www.devlooped.com/stunts/guide/diagnostics/#{anchor}", descriptor.HelpLinkUri);
                Assert.Contains($"<a id=\"{anchor}\"></a>", diagnosticsDoc, StringComparison.Ordinal);
            }

            // Every documented id is reported by an analyzer or the generator (a descriptor), by the
            // build targets, or is reserved: an id that is no longer reported is never reused.
            var targets = File.ReadAllText(Path.Combine(repoRoot, "src", "Stunts.Package", "Stunts.targets"));
            var fromTargets = Regex.Matches(targets, "Code=\"(ST\\d{3})\"").Select(match => match.Groups[1].Value);
            var rows = diagnosticsDoc.Split('\n')
                .Select(line => (Line: line, Anchor: Regex.Match(line, "<a id=\"st(\\d{3})\"></a>")))
                .Where(row => row.Anchor.Success)
                .Select(row => (Id: "ST" + row.Anchor.Groups[1].Value, Reserved: row.Line.Contains("| Reserved |", StringComparison.Ordinal)))
                .ToList();
            var reserved = rows.Where(row => row.Reserved).Select(row => row.Id).ToList();

            Assert.Equal(["ST005"], reserved);
            Assert.DoesNotContain(descriptors, descriptor => reserved.Contains(descriptor.Id));
            Assert.Equal(
                rows.Select(row => row.Id).OrderBy(id => id, StringComparer.Ordinal),
                descriptors.Select(descriptor => descriptor.Id).Concat(fromTargets).Concat(reserved).Distinct().OrderBy(id => id, StringComparer.Ordinal));
        }

        [AttributeUsage(AttributeTargets.Method)]
        sealed class MissingFromCompilationGeneratorAttribute : Attribute { }
    }
}
