using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Stunts.CodeAnalysis;
using Xunit;

namespace Stunts.UnitTests
{
    public class Phase1CodeAnalysisTests
    {
        [Fact]
        public void NamingConvention_GetNamespace_IsOrderIndependent()
        {
            var compilation = CreateCompilation("""
                namespace Alpha { public interface IFirst { } }
                namespace Beta { public interface ISecond { } }
                namespace Gamma { public class BaseClass { } }
                """);

            var first = compilation.GetTypeByMetadataName("Alpha.IFirst")!;
            var second = compilation.GetTypeByMetadataName("Beta.ISecond")!;
            var baseClass = compilation.GetTypeByMetadataName("Gamma.BaseClass")!;
            var naming = new NamingConvention();

            Assert.Equal(
                naming.GetNamespace(new[] { first, second }),
                naming.GetNamespace(new[] { second, first }));
            Assert.Equal(
                naming.GetNamespace(new[] { baseClass, first }),
                naming.GetNamespace(new[] { first, baseClass }));
            Assert.Equal("Stunts.Gamma", naming.GetNamespace(new[] { first, baseClass }));
        }

        [Fact]
        public void SymbolExtensions_CanBeIntercepted_ReturnsFalseForTaskTypes()
        {
            var compilation = CreateCompilation("""
                using System.Threading.Tasks;
                public class PlainClass { }
                public class Holder
                {
                    public Task Plain => null!;
                    public Task<int> Generic => null!;
                }
                """);

            var holder = compilation.GetTypeByMetadataName("Holder")!;
            var taskType = ((IPropertySymbol)holder.GetMembers("Plain").Single()).Type;
            var genericTaskType = ((IPropertySymbol)holder.GetMembers("Generic").Single()).Type;
            var plainClass = compilation.GetTypeByMetadataName("PlainClass")!;

            Assert.False(taskType.CanBeIntercepted());
            Assert.False(genericTaskType.CanBeIntercepted());
            Assert.True(plainClass.CanBeIntercepted());
        }

        [Fact]
        public async Task GenericWrapperAnalyzer_ReportsST019OnRecursiveLocalFunction()
        {
            var source = """
                using System.Collections.Generic;
                using Stunts;

                public static class Host
                {
                    public static void Run()
                    {
                        [StuntGenerator]
                        static IList<T> Create<T>()
                        {
                            _ = Create<IList<T>>();
                            return Stunt.Of<IList<T>>();
                        }

                        _ = Create<int>();
                    }
                }
                """;

            var diagnostics = await RunAnalyzerAsync(source, new GenericWrapperAnalyzer());

            Assert.Contains(diagnostics, d => d.Id == StuntDiagnostics.UnboundedGenericWrapper.Id);
        }

        [Fact]
        public async Task ValidateTypesAnalyzer_ReportsST025AndST026_AndRespectsCompileTimeDisabled()
        {
            var source = """
                using Stunts;

                public interface IWithStaticAbstract
                {
                    static abstract int Create();
                }

                public abstract class MissingStaticAbstractImpl : IWithStaticAbstract { }

                file interface IHidden
                {
                    void Run();
                }

                public class Outer
                {
                    private class Nested { }
                    public static object MakeNested() => Stunt.Of<Nested>();
                }

                public sealed class CannotStunt { }

                public static class Caller
                {
                    public static void Test()
                    {
                        _ = Stunt.Of<MissingStaticAbstractImpl>();
                        _ = Stunt.Of<IHidden>();
                        _ = Stunt.Of<CannotStunt>();
                    }
                }
                """;

            var enabledDiagnostics = await RunAnalyzerAsync(source, new ValidateTypesAnalyzer());
            Assert.Contains(enabledDiagnostics, d => d.Id == StuntDiagnostics.StaticAbstractInterfaceMember.Id);
            Assert.Contains(enabledDiagnostics, d => d.Id == StuntDiagnostics.FileLocalType.Id);
            Assert.Contains(enabledDiagnostics, d => d.Id == StuntDiagnostics.ContainingTypeNotPartial.Id);
            Assert.Contains(enabledDiagnostics, d => d.Id == StuntDiagnostics.SealedBaseType.Id);

            var disabledDiagnostics = await RunAnalyzerAsync(
                source,
                new ValidateTypesAnalyzer(),
                new Dictionary<string, string> { [BuildProperties.Name.EnableCompileTimeStunts] = "false" });

            Assert.DoesNotContain(disabledDiagnostics, d => d.Id == StuntDiagnostics.StaticAbstractInterfaceMember.Id);
            Assert.DoesNotContain(disabledDiagnostics, d => d.Id == StuntDiagnostics.FileLocalType.Id);
            Assert.DoesNotContain(disabledDiagnostics, d => d.Id == StuntDiagnostics.ContainingTypeNotPartial.Id);
            Assert.Contains(disabledDiagnostics, d => d.Id == StuntDiagnostics.SealedBaseType.Id);
        }

        [Fact]
        public void StuntGenerator_CompilesOverloadsScopedAllowsRefStructMultiEventsAndInheritedInterfaceAttributes()
        {
            var source = """
                using System;
                using Stunts;

                [AttributeUsage(AttributeTargets.Interface | AttributeTargets.Method, Inherited = true)]
                public sealed class InheritedTagAttribute : Attribute
                {
                    public InheritedTagAttribute(string name) => Name = name;
                    public string Name { get; }
                }

                [InheritedTag("iface")]
                public interface IComplex
                {
                    [InheritedTag("m1")]
                    void M(int x);
                    void M(ref int x);
                    void M<T>(T x);
                    void M<T, U>(T x, U y);
                    void UseScoped(scoped in int value);
                    void AcceptRefStruct<T>(T value) where T : allows ref struct;
                    int this[int index] { get; set; }
                }

                public class MultiEventBase
                {
                    public virtual event EventHandler? First, Second;
                    public virtual void AcceptRefStruct<T>(T value) where T : allows ref struct { }
                    protected void Raise()
                    {
                        First?.Invoke(this, EventArgs.Empty);
                        Second?.Invoke(this, EventArgs.Empty);
                    }
                }

                public static class Caller
                {
                    public static object Create() => (Stunt.Of<IComplex>(), Stunt.Of<MultiEventBase, IComplex>());
                }
                """;

            var (diagnostics, compilation) = RunGenerator(source);

            Assert.Empty(diagnostics);
            var compileErrors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.Empty(compileErrors);

            var emit = compilation.Emit(new MemoryStream());
            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));

            var complexStunt = compilation.SyntaxTrees
                .Select(t => t.ToString())
                .Single(t => t.Contains("class IComplexStunt"));
            Assert.Contains("InheritedTag", complexStunt);
            Assert.Contains("scoped in int", complexStunt);
            Assert.Contains("allows ref struct", complexStunt);
        }

        [Fact]
        public void StuntGenerator_ClosesNestedGenericInsideConstructedContainingType()
        {
            var source = """
                using Stunts;

                public class Outer<TOuter>
                {
                    public interface IInner<TInner>
                    {
                        TInner Echo(TOuter outer, TInner inner);
                    }
                }

                public static class Wrapper
                {
                    [StuntGenerator]
                    public static Outer<int>.IInner<T> Create<T>() => Stunt.Of<Outer<int>.IInner<T>>();

                    public static Outer<int>.IInner<string> Use() => Create<string>();
                }
                """;

            var (diagnostics, compilation) = RunGenerator(source);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.True(compilation.Emit(new MemoryStream()).Success);
        }

        [Fact]
        public void StuntGenerator_IsolatesProcessorFailureWithST027()
        {
            var source = """
                using Stunts;

                public interface IBroken { void Boom(); }
                public interface IGood { int Value { get; } }

                public static class Caller
                {
                    public static object Create() => (Stunt.Of<IBroken>(), Stunt.Of<IGood>());
                }
                """;

            var processors = StuntGenerator.DefaultProcessors.Append(new ThrowingProcessor("IBroken")).ToArray();
            var generator = new StuntGenerator(StuntGenerator.DefaultNamingConvention, StuntGenerator.DefaultGeneratorAttribute, processors);
            var (diagnostics, compilation) = RunGenerator(source, generator);

            Assert.Contains(diagnostics, d => d.Id == StuntDiagnostics.GenerationFailed.Id && d.GetMessage().Contains("IBroken"));
            Assert.Contains(compilation.SyntaxTrees, t => t.ToString().Contains("class IGoodStunt"));
            Assert.DoesNotContain(compilation.SyntaxTrees, t => t.ToString().Contains("class IBrokenStunt"));
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        }

        [Fact]
        public void StuntGenerator_ReportsST025AndST026WithoutBreakingValidStunts()
        {
            var source = """
                using Stunts;

                public interface IWithStaticAbstract
                {
                    static abstract int Value { get; }
                }

                public abstract class MissingStaticAbstractImpl : IWithStaticAbstract { }

                file interface IHidden { void Run(); }
                public interface IValid { void Run(); }

                public static class Caller
                {
                    public static object Create() => (Stunt.Of<MissingStaticAbstractImpl>(), Stunt.Of<IHidden>(), Stunt.Of<IValid>());
                }
                """;

            var (diagnostics, compilation) = RunGenerator(source);

            Assert.Contains(diagnostics, d => d.Id == StuntDiagnostics.StaticAbstractInterfaceMember.Id);
            Assert.Contains(diagnostics, d => d.Id == StuntDiagnostics.FileLocalType.Id);
            Assert.Contains(compilation.SyntaxTrees, t => t.ToString().Contains("class IValidStunt"));
            Assert.Empty(compilation.GetDiagnostics().Where(d =>
                d.Severity == DiagnosticSeverity.Error && d.Location.SourceTree?.FilePath != "Test.cs"));
        }

        [Fact]
        public void StuntCache_PruneFailureDoesNotDisableCaching()
        {
            var cacheDir = Path.Combine(Path.GetTempPath(), "stunts-cache-prune-test", Guid.NewGuid().ToString("N"));
            try
            {
                // Creating a directory at the ".pruned" marker file path forces File.WriteAllText/Move to fail inside Prune().
                Directory.CreateDirectory(Path.Combine(cacheDir, ".pruned"));

                const string source = """
                    using Stunts;
                    public interface ICacheable { int Ping(int x); }
                    public static class Caller { public static ICacheable Create() => Stunt.Of<ICacheable>(); }
                    """;

                var props = new Dictionary<string, string> { [BuildProperties.Name.StuntsCacheDir] = cacheDir };
                var (diagnostics, compilation) = RunGenerator(source, properties: props);

                Assert.Empty(diagnostics);
                Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
                var cachedFiles = Directory.GetFiles(cacheDir, "*.stunt", SearchOption.AllDirectories);
                Assert.NotEmpty(cachedFiles);
            }
            finally
            {
                if (Directory.Exists(cacheDir))
                    Directory.Delete(cacheDir, true);
            }
        }

        static CSharpCompilation CreateCompilation(string source, LanguageVersion languageVersion = LanguageVersion.Latest)
        {
            var args = CSharpCommandLineParser.Default.Parse(
                File.ReadAllLines("csc.txt"), ThisAssembly.Project.MSBuildProjectDirectory, sdkDirectory: null);

            var parseOptions = args.ParseOptions
                .WithLanguageVersion(languageVersion)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());

            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));

            var metadata = args.MetadataReferences
                .Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib) ?
                    MetadataReference.CreateFromFile(lib) :
                    MetadataReference.CreateFromFile(x.Reference))
                .ToArray();

            var sources = new[]
            {
                CSharpSyntaxTree.ParseText(source, parseOptions, "Test.cs", Encoding.UTF8),
                CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, "Stunt.cs", Encoding.UTF8),
                CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.StaticFactory.cs"), parseOptions, "Stunt.StaticFactory.cs", Encoding.UTF8),
            };

            return CSharpCompilation.Create(
                "Phase1Test",
                sources,
                metadata,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));
        }

        static (ImmutableArray<Diagnostic> Diagnostics, Compilation Compilation) RunGenerator(
            string source,
            IIncrementalGenerator? generator = null,
            Dictionary<string, string>? properties = null,
            LanguageVersion languageVersion = LanguageVersion.Latest)
        {
            var compilation = CreateCompilation(source, languageVersion);
            var parseOptions = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
            AnalyzerConfigOptionsProvider optionsProvider = EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                "*.editorconfig", SearchOption.TopDirectoryOnly));
            if (properties != null)
                optionsProvider = new OverrideOptionsProvider(optionsProvider, properties);

            CSharpGeneratorDriver.Create(
                    new ISourceGenerator[] { (generator ?? new StuntGenerator()).AsSourceGenerator(), new SignatureRefGenerator().AsSourceGenerator() },
                    parseOptions: parseOptions,
                    optionsProvider: optionsProvider)
                .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

            return (diagnostics.RemoveAll(d => d.Severity is DiagnosticSeverity.Hidden or DiagnosticSeverity.Info), output);
        }

        static async Task<ImmutableArray<Diagnostic>> RunAnalyzerAsync(
            string source,
            DiagnosticAnalyzer analyzer,
            Dictionary<string, string>? properties = null)
        {
            var compilation = CreateCompilation(source);
            AnalyzerConfigOptionsProvider optionsProvider = EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                "*.editorconfig", SearchOption.TopDirectoryOnly));
            if (properties != null)
                optionsProvider = new OverrideOptionsProvider(optionsProvider, properties);

            var withAnalyzers = compilation.WithAnalyzers(
                ImmutableArray.Create(analyzer),
                new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, optionsProvider));
            return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
        }

        sealed class ThrowingProcessor : ISyntaxProcessor
        {
            readonly string marker;

            public ThrowingProcessor(string marker) => this.marker = marker;

            public string Language => LanguageNames.CSharp;
            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
            {
                if (syntax.ToString().Contains(marker))
                    throw new InvalidOperationException("Simulated processor failure.");
                return syntax;
            }
        }

        sealed class OverrideOptionsProvider : AnalyzerConfigOptionsProvider
        {
            readonly AnalyzerConfigOptionsProvider original;
            readonly AnalyzerConfigOptions options;

            public OverrideOptionsProvider(AnalyzerConfigOptionsProvider original, Dictionary<string, string> properties)
                => (this.original, options) = (original, new Options(original.GlobalOptions, properties));

            public override AnalyzerConfigOptions GlobalOptions => options;
            public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => original.GetOptions(tree);
            public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => original.GetOptions(textFile);

            sealed class Options : AnalyzerConfigOptions
            {
                readonly AnalyzerConfigOptions original;
                readonly Dictionary<string, string> properties;

                public Options(AnalyzerConfigOptions original, Dictionary<string, string> properties)
                    => (this.original, this.properties) = (original, properties);

                public override bool TryGetValue(string key, out string value)
                    => properties.TryGetValue(key, out value!) || original.TryGetValue(key, out value!);
            }
        }
    }
}
