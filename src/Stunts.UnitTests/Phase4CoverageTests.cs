using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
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
        public void MSBuildTargets_ReportST011_ST014_And_ST024()
        {
            var targetsPath = Path.GetFullPath(Path.Combine(
                ThisAssembly.Project.MSBuildProjectDirectory,
                "..", "Stunts.Package", "Stunts.targets"));
            Assert.True(File.Exists(targetsPath), $"Expected Stunts.targets at {targetsPath}");

            var tempDir = Path.Combine(Path.GetTempPath(), "stunts-msbuild-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var copiedTargets = Path.Combine(tempDir, "build", "netstandard2.0", "Stunts.targets");
                Directory.CreateDirectory(Path.GetDirectoryName(copiedTargets)!);
                File.Copy(targetsPath, copiedTargets);

                var projectPath = Path.Combine(tempDir, "Test.proj");
                File.WriteAllText(projectPath, $"""
                    <Project>
                      <Import Project="{copiedTargets}" />
                      <Target Name="CoreCompile" />
                    </Project>
                    """);

                // ST011 for VB without Stunts.DynamicProxy.
                var vbResult = RunMSBuild(projectPath, "CheckRunTimeStunts", new Dictionary<string, string>
                {
                    ["Language"] = "VB",
                });
                Assert.Equal(0, vbResult.ExitCode);
                Assert.Contains("ST011", vbResult.Output);
                Assert.Contains("Visual Basic only supports run-time stunts", vbResult.Output);

                // ST011 for C# with EnableCompileTimeStunts=false and no Stunts.DynamicProxy.
                var disabledCsResult = RunMSBuild(projectPath, "CheckRunTimeStunts", new Dictionary<string, string>
                {
                    ["Language"] = "C#",
                    ["EnableCompileTimeStunts"] = "false",
                });
                Assert.Equal(0, disabledCsResult.ExitCode);
                Assert.Contains("ST011", disabledCsResult.Output);
                Assert.Contains("Compile-time stunts are disabled", disabledCsResult.Output);

                // ST011 suppressed when StuntsDynamicProxy=true.
                var dynamicProxyResult = RunMSBuild(projectPath, "CheckRunTimeStunts", new Dictionary<string, string>
                {
                    ["Language"] = "VB",
                    ["StuntsDynamicProxy"] = "true",
                });
                Assert.Equal(0, dynamicProxyResult.ExitCode);
                Assert.DoesNotContain("ST011", dynamicProxyResult.Output);

                // ST014 when PublishAot=true and EnableCompileTimeStunts=false.
                var aotResult = RunMSBuild(projectPath, "CheckNativeAotStunts", new Dictionary<string, string>
                {
                    ["Language"] = "C#",
                    ["PublishAot"] = "true",
                    ["EnableCompileTimeStunts"] = "false",
                });
                Assert.Equal(0, aotResult.ExitCode);
                Assert.Contains("ST014", aotResult.Output);

                // ST024 when Stunts.CompiledProxy.dll is missing under tools\5.0.
                var missingGeneratorResult = RunMSBuild(projectPath, "ResolveCompileTimeStunts", new Dictionary<string, string>
                {
                    ["Language"] = "C#",
                    ["EnableCompileTimeStunts"] = "true",
                });
                Assert.NotEqual(0, missingGeneratorResult.ExitCode);
                Assert.Contains("ST024", missingGeneratorResult.Output);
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
                            .InsertBehavior(Of DefaultValueBehavior)(0)
                        Dim built As ICalculator = builder.Build(Of ICalculator)()
                        Dim adderDelegate As Adder = Stunt.Of(Of Adder)(Function(x, y) x + y)
                        Dim builtDelegate As Adder = builder.Build(Of Adder)(Function(x, y) x + y)
                        GC.KeepAlive(withExtra)
                        GC.KeepAlive(fromRef)
                        GC.KeepAlive(existing)
                        GC.KeepAlive(built)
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
                sources.Add(CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.StaticFactory.cs"), parseOptions, path: "Stunt.StaticFactory.cs", encoding: Encoding.UTF8));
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
        }

        [AttributeUsage(AttributeTargets.Method)]
        sealed class MissingFromCompilationGeneratorAttribute : Attribute { }
    }
}
