using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Stunts.UnitTests
{
    public class Phase3ArchitectureTests
    {
        [Fact]
        public void StuntGenerator_ImplementsIncrementalGeneratorAndCachesUnchangedSyntaxTrees()
        {
            IIncrementalGenerator generator = new StuntGenerator();
            Assert.IsAssignableFrom<IIncrementalGenerator>(generator);

            const string treeASource = """
                using Stunts;

                public interface IFoo
                {
                    int GetValue();
                }

                public static class Caller
                {
                    public static IFoo Create() => Stunt.Of<IFoo>();
                }
                """;

            const string treeBSourceV1 = """
                public static class Unrelated
                {
                    public static int Compute() => 1;
                }
                """;

            const string treeBSourceV2 = """
                public static class Unrelated
                {
                    public static int Compute() => 2;
                }
                """;

            var parseOptions = ParseOptions();
            var treeA = CSharpSyntaxTree.ParseText(treeASource, parseOptions, path: "TreeA.cs", encoding: Encoding.UTF8);
            var treeBV1 = CSharpSyntaxTree.ParseText(treeBSourceV1, parseOptions, path: "TreeB.cs", encoding: Encoding.UTF8);
            var treeBV2 = CSharpSyntaxTree.ParseText(treeBSourceV2, parseOptions, path: "TreeB.cs", encoding: Encoding.UTF8);

            var compilation1 = CreateCompilation("IncrementalTest", parseOptions, treeA, treeBV1);

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: new[] { generator.AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: DefaultOptionsProvider(),
                driverOptions: new GeneratorDriverOptions(
                    disabledOutputs: IncrementalGeneratorOutputKind.None,
                    trackIncrementalGeneratorSteps: true));

            driver = driver.RunGeneratorsAndUpdateCompilation(compilation1, out var output1, out var diagnostics1);
            Assert.Empty(diagnostics1.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output1.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Contains(output1.SyntaxTrees, t => t.ToString().Contains("class IFooStunt"));

            var compilation2 = compilation1.ReplaceSyntaxTree(treeBV1, treeBV2);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation2, out var output2, out var diagnostics2);
            Assert.Empty(diagnostics2.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output2.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            var runResult = driver.GetRunResult().Results.Single();
            Assert.True(runResult.TrackedSteps.TryGetValue("StuntDiscovery", out var discoverySteps));
            var allOutputs = discoverySteps.SelectMany(step => step.Outputs).ToList();
            Assert.NotEmpty(allOutputs);
            Assert.Contains(allOutputs, output => output.Reason == IncrementalStepRunReason.Cached);
        }

        [Fact]
        public void StuntGenerator_WithCandidateProvider_GeneratesNominatedStunts()
        {
            var baseGenerator = new StuntGenerator();
            Assert.Throws<ArgumentNullException>(() => baseGenerator.WithCandidateProvider(null!));

            const string source = """
                using Stunts;

                public interface INominated
                {
                    string Greet(string name);
                }

                public static class CustomHost
                {
                    public static T Nominate<T>() => default!;

                    public static INominated Use() => Nominate<INominated>();
                }
                """;

            var parseOptions = ParseOptions();
            var compilation = CreateCompilation(
                "CandidateProviderTest",
                parseOptions,
                CSharpSyntaxTree.ParseText(source, parseOptions, path: "Test.cs", encoding: Encoding.UTF8));

            var generator = new StuntGenerator().WithCandidateProvider(new NominateInvocationProvider());

            var driver = CSharpGeneratorDriver.Create(
                generators: new[] { generator.AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: DefaultOptionsProvider());

            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Contains(output.SyntaxTrees, t => t.ToString().Contains("class INominatedStunt"));
        }

        [Fact]
        public void StuntGenerator_NormalizesAllGeneratedLineEndingsToLf()
        {
            var source = string.Join("\r\n", new[]
            {
                "using System;",
                "using System.Collections.Generic;",
                "using Stunts;",
                "",
                "public interface IWithDefault",
                "{",
                "    int Compute(int x) => x + 1;",
                "}",
                "",
                "public delegate int MathOp(int x, int y);",
                "",
                "public static class WrapperHost",
                "{",
                "    [StuntGenerator]",
                "    public static IDictionary<string, T> CreateMap<T>() => Stunt.Of<IDictionary<string, T>>();",
                "",
                "    public static object Use() => (Stunt.Of<IWithDefault>(), Stunt.Of<MathOp>(), CreateMap<int>());",
                "}",
            });

            var parseOptions = ParseOptions();
            var compilation = CreateCompilation(
                "LineEndingTest",
                parseOptions,
                CSharpSyntaxTree.ParseText(source, parseOptions, path: "Test.cs", encoding: Encoding.UTF8));

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: new[] { new StuntGenerator().AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: DefaultOptionsProvider());

            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            var generatedSources = driver.GetRunResult().Results.Single().GeneratedSources;
            Assert.True(generatedSources.Length >= 4, $"Expected at least 4 generated files, got {generatedSources.Length}.");

            foreach (var generated in generatedSources)
            {
                var text = generated.SourceText.ToString();
                Assert.Contains('\n', text);
                Assert.DoesNotContain('\r', text);
            }
        }

        [Fact]
        public async Task GenProfile_IsolatesConcurrentInstances()
        {
            var profileA = GenProfile.Start("profile-a.txt");
            var profileB = GenProfile.Start("profile-b.txt");
            var disabled = GenProfile.Start(null);

            Assert.True(profileA.IsEnabled);
            Assert.True(profileB.IsEnabled);
            Assert.False(disabled.IsEnabled);

            await Task.WhenAll(
                Task.Run(() =>
                {
                    for (var i = 0; i < 100; i++)
                        profileA.Step("StepA", 10);
                    profileA.Hits = 3;
                }),
                Task.Run(() =>
                {
                    for (var i = 0; i < 100; i++)
                        profileB.Step("StepB", 20);
                    profileB.Misses = 7;
                }));

            var reportA = profileA.FormatReport(generated: 3);
            var reportB = profileB.FormatReport(generated: 7);

            Assert.Contains("hits=3", reportA);
            Assert.Contains("misses=0", reportA);
            Assert.Contains("cpu.StepA=", reportA);
            Assert.DoesNotContain("cpu.StepB=", reportA);

            Assert.Contains("hits=0", reportB);
            Assert.Contains("misses=7", reportB);
            Assert.Contains("cpu.StepB=", reportB);
            Assert.DoesNotContain("cpu.StepA=", reportB);
        }

        static CSharpCommandLineArguments CompilerArguments()
            => CSharpCommandLineParser.Default.Parse(
                File.ReadAllLines("csc.txt"),
                ThisAssembly.Project.MSBuildProjectDirectory,
                sdkDirectory: null);

        static CSharpParseOptions ParseOptions()
            => ((CSharpParseOptions)CompilerArguments().ParseOptions)
                .WithLanguageVersion(LanguageVersion.Latest)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());

        static AnalyzerConfigOptionsProvider DefaultOptionsProvider()
            => EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                "*.editorconfig", SearchOption.TopDirectoryOnly));

        static CSharpCompilation CreateCompilation(string assemblyName, CSharpParseOptions parseOptions, params SyntaxTree[] extraTrees)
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

            var sources = new List<SyntaxTree>(extraTrees.Length + 2)
            {
                CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs", encoding: Encoding.UTF8),
                CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.StaticFactory.cs"), parseOptions, path: "Stunt.StaticFactory.cs", encoding: Encoding.UTF8),
            };
            sources.AddRange(extraTrees);

            return CSharpCompilation.Create(
                assemblyName,
                sources,
                metadata,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));
        }

        sealed class NominateInvocationProvider : IStuntCandidatesProvider
        {
            public bool IsCandidate(SyntaxNode node)
                => node is InvocationExpressionSyntax invocation &&
                    invocation.Expression is GenericNameSyntax { Identifier.ValueText: "Nominate" };

            public IEnumerable<(SyntaxNode Source, ImmutableArray<INamedTypeSymbol> Types)> GetCandidates(SyntaxNode node, ProcessorContext context)
            {
                var model = context.Compilation.GetSemanticModel(node.SyntaxTree);
                if (model.GetSymbolInfo(node, context.CancellationToken).Symbol is IMethodSymbol method &&
                    method.TypeArguments.Length > 0 &&
                    method.TypeArguments.All(t => t is INamedTypeSymbol))
                {
                    yield return (node, method.TypeArguments.Cast<INamedTypeSymbol>().ToImmutableArray());
                }
            }
        }
    }
}
