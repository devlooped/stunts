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
        public async Task StaticAbstractInterfaceMember_HonorsInheritedDerivedInterfaceImplementations()
        {
            var source = """
                using System;
                using Stunts;

                public interface IBase
                {
                    static abstract string CreateConfig();
                    static abstract int Value { get; set; }
                    static abstract event EventHandler? Changed;
                    int InstanceDefault() => 7;
                    string Call(string input);
                }

                public interface IDerived : IBase
                {
                    static string IBase.CreateConfig() => "default";
                    static int IBase.Value { get => 1; set { } }
                    static event EventHandler? IBase.Changed { add { } remove { } }
                }

                public interface IGrandChild : IDerived
                {
                    int Extra();
                }

                public interface IGenericBase<TSelf> where TSelf : IGenericBase<TSelf>
                {
                    static abstract TSelf Create();
                    static abstract TSelf operator +(TSelf left, TSelf right);
                    TSelf Echo(TSelf value);
                }

                public interface IGenericDerived<TSelf> : IGenericBase<TSelf> where TSelf : IGenericDerived<TSelf>
                {
                    static TSelf IGenericBase<TSelf>.Create() => default!;
                    static TSelf IGenericBase<TSelf>.operator +(TSelf left, TSelf right) => left;
                }

                public interface IClosedDerived : IGenericDerived<IClosedDerived>
                {
                }

                public interface IDiamondBase
                {
                    static abstract int Make();
                }

                public interface IDiamondLeft : IDiamondBase
                {
                    static int IDiamondBase.Make() => 1;
                }

                public interface IDiamondRight : IDiamondBase
                {
                    static int IDiamondBase.Make() => 2;
                }

                public interface IDiamondResolved : IDiamondLeft, IDiamondRight
                {
                    static int IDiamondBase.Make() => 3;
                }

                public interface IReabstracted : IDiamondLeft
                {
                    static abstract int IDiamondBase.Make();
                }

                public interface IReimplemented : IReabstracted
                {
                    static int IDiamondBase.Make() => 4;
                }

                public interface IVirtualBase
                {
                    static virtual int Compute() => 0;
                }

                public interface IVirtualDerived : IVirtualBase
                {
                    static int IVirtualBase.Compute() => 1;
                }

                public class PlainBase
                {
                    public virtual int BaseValue() => 10;
                }

                public abstract class AbstractViaDerived : IDerived
                {
                    public abstract string Call(string input);
                }

                public class ConcreteDiamond : IDiamondLeft, IDiamondRight
                {
                    public static int Make() => 99;
                }

                public static class Caller
                {
                    public static object Create() => (
                        Stunt.Of<IDerived>(),
                        Stunt.Of<IGrandChild>(),
                        Stunt.Of<PlainBase, IDerived>(),
                        Stunt.Of<IVirtualBase, IVirtualDerived>(),
                        Stunt.Of<IClosedDerived>(),
                        Stunt.Of<IDiamondResolved>(),
                        Stunt.Of<IReimplemented>(),
                        Stunt.Of<AbstractViaDerived>(),
                        Stunt.Of<ConcreteDiamond>());
                }
                """;

            var analyzerDiagnostics = await RunAnalyzerAsync(source, new ValidateTypesAnalyzer());
            Assert.DoesNotContain(analyzerDiagnostics, d => d.Id == StuntDiagnostics.StaticAbstractInterfaceMember.Id);

            // Direct emitter path
            var (diagnostics, compilation) = RunGenerator(source);
            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            var emit = compilation.Emit(new MemoryStream());
            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            Assert.Contains(compilation.SyntaxTrees, t => t.ToString().Contains("class IDerivedStunt"));
            Assert.Contains(compilation.SyntaxTrees, t => t.ToString().Contains("class DefaultIDerived"));

            // Syntax fallback path (MemberScaffold)
            var fallbackProcessors = StuntGenerator.DefaultProcessors.Append(new NoOpProcessor()).ToArray();
            var fallbackGenerator = new StuntGenerator(StuntGenerator.DefaultNamingConvention, StuntGenerator.DefaultGeneratorAttribute, fallbackProcessors);
            var (fallbackDiagnostics, fallbackCompilation) = RunGenerator(source, fallbackGenerator);
            Assert.Empty(fallbackDiagnostics);
            Assert.Empty(fallbackCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            var fallbackEmit = fallbackCompilation.Emit(new MemoryStream());
            Assert.True(fallbackEmit.Success, string.Join(Environment.NewLine, fallbackEmit.Diagnostics));
        }

        [Fact]
        public async Task StaticAbstractInterfaceMember_HonorsMetadataReferencedDerivedInterfaceImplementations()
        {
            var baseLib = CreateLibraryReference("AwsCoreStub", """
                public class ClientConfig { }
                public interface IAmazonService
                {
                    static abstract ClientConfig CreateDefaultClientConfig();
                    static abstract IAmazonService CreateDefaultServiceClient(ClientConfig config);
                    string ServiceName { get; }
                }
                """);

            var derivedLib = CreateLibraryReference("AwsBedrockStub", """
                public interface IAmazonBedrockRuntime : IAmazonService
                {
                    static ClientConfig IAmazonService.CreateDefaultClientConfig() => new();
                    static IAmazonService IAmazonService.CreateDefaultServiceClient(ClientConfig config) => null!;
                    string InvokeModel(string prompt);
                }
                """, baseLib);

            var consumerSource = """
                using Stunts;

                public static class Caller
                {
                    public static IAmazonBedrockRuntime Create() => Stunt.Of<IAmazonBedrockRuntime>();
                }
                """;

            var analyzerDiagnostics = await RunAnalyzerAsync(consumerSource, new ValidateTypesAnalyzer(), extraReferences: new[] { baseLib, derivedLib });
            Assert.DoesNotContain(analyzerDiagnostics, d => d.Id == StuntDiagnostics.StaticAbstractInterfaceMember.Id);

            var (diagnostics, compilation) = RunGenerator(consumerSource, extraReferences: new[] { baseLib, derivedLib });
            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            var emit = compilation.Emit(new MemoryStream());
            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            Assert.Contains(compilation.SyntaxTrees, t => t.ToString().Contains("class IAmazonBedrockRuntimeStunt"));
        }

        [Fact]
        public async Task StaticAbstractInterfaceMember_ReportsST025ForMissingAmbiguousAndReabstractedMembers()
        {
            var source = """
                using Stunts;

                public interface IBase
                {
                    static abstract int Create();
                }

                public interface IShadowed : IBase
                {
                    new static int Create() => 1;
                }

                public interface ILeft : IBase
                {
                    static int IBase.Create() => 1;
                }

                public interface IRight : IBase
                {
                    static int IBase.Create() => 2;
                }

                public interface IAmbiguous : ILeft, IRight { }

                public interface IReabstracted : ILeft
                {
                    static abstract int IBase.Create();
                }

                public interface IVirtualBase
                {
                    static virtual int Compute() => 0;
                }

                public interface IVirtualLeft : IVirtualBase
                {
                    static int IVirtualBase.Compute() => 1;
                }

                public interface IVirtualRight : IVirtualBase
                {
                    static int IVirtualBase.Compute() => 2;
                }

                public interface IVirtualAmbiguous : IVirtualLeft, IVirtualRight { }

                public interface IVirtualReabstracted : IVirtualBase
                {
                    static abstract int IVirtualBase.Compute();
                }

                public abstract class AbstractMissing : IBase { }
                public abstract class AbstractShadowed : IShadowed { }
                public abstract class AbstractAmbiguous : IAmbiguous { }
                public abstract class AbstractReabstracted : IReabstracted { }
                public abstract class AbstractVirtualAmbiguous : IVirtualAmbiguous { }
                public abstract class AbstractVirtualReabstracted : IVirtualReabstracted { }
                public abstract class AbstractDiamond : ILeft, IRight { }

                public interface IValid { void Run(); }

                public static class Caller
                {
                    public static object Create() => (
                        Stunt.Of<AbstractMissing>(),
                        Stunt.Of<AbstractShadowed>(),
                        Stunt.Of<AbstractAmbiguous>(),
                        Stunt.Of<ILeft, IRight>(),
                        Stunt.Of<AbstractReabstracted>(),
                        Stunt.Of<AbstractVirtualAmbiguous>(),
                        Stunt.Of<IVirtualLeft, IVirtualRight>(),
                        Stunt.Of<AbstractVirtualReabstracted>(),
                        Stunt.Of<AbstractDiamond>(),
                        Stunt.Of<IValid>());
                }
                """;

            // Verify direct InterfaceImplementation helper on the interface symbols themselves
            // (interfaces with unresolved static abstract/virtual members cannot be type arguments in C# due to CS8920).
            var directCompilation = CreateCompilation(source);
            Assert.NotNull(InterfaceImplementation.StaticAbstractMember(directCompilation.GetTypeByMetadataName("IBase")!));
            Assert.NotNull(InterfaceImplementation.StaticAbstractMember(directCompilation.GetTypeByMetadataName("IShadowed")!));
            Assert.NotNull(InterfaceImplementation.StaticAbstractMember(directCompilation.GetTypeByMetadataName("IAmbiguous")!));
            Assert.NotNull(InterfaceImplementation.StaticAbstractMember(directCompilation.GetTypeByMetadataName("IReabstracted")!));
            Assert.NotNull(InterfaceImplementation.StaticAbstractMember(directCompilation.GetTypeByMetadataName("IVirtualAmbiguous")!));
            Assert.NotNull(InterfaceImplementation.StaticAbstractMember(directCompilation.GetTypeByMetadataName("IVirtualReabstracted")!));
            Assert.Null(InterfaceImplementation.StaticAbstractMember(directCompilation.GetTypeByMetadataName("ILeft")!));
            Assert.Null(InterfaceImplementation.StaticAbstractMember(directCompilation.GetTypeByMetadataName("IVirtualBase")!));
            Assert.Null(InterfaceImplementation.StaticAbstractMember(directCompilation.GetTypeByMetadataName("IVirtualLeft")!));

            var analyzerDiagnostics = await RunAnalyzerAsync(source, new ValidateTypesAnalyzer());
            var analyzerSt025 = analyzerDiagnostics.Where(d => d.Id == StuntDiagnostics.StaticAbstractInterfaceMember.Id).ToArray();
            Assert.Equal(9, analyzerSt025.Length);

            var (generatorDiagnostics, compilation) = RunGenerator(source);
            var generatorSt025 = generatorDiagnostics.Where(d => d.Id == StuntDiagnostics.StaticAbstractInterfaceMember.Id).ToArray();
            Assert.Equal(9, generatorSt025.Length);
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
                var cachedFiles = Directory.GetFiles(cacheDir, "*.spack", SearchOption.AllDirectories);
                Assert.NotEmpty(cachedFiles);
            }
            finally
            {
                if (Directory.Exists(cacheDir))
                    Directory.Delete(cacheDir, true);
            }
        }

        static CSharpCompilation CreateCompilation(
            string source,
            LanguageVersion languageVersion = LanguageVersion.Latest,
            IEnumerable<MetadataReference>? extraReferences = null)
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
                .Concat(extraReferences ?? Enumerable.Empty<MetadataReference>())
                .ToArray();

            var sources = new[]
            {
                CSharpSyntaxTree.ParseText(source, parseOptions, "Test.cs", Encoding.UTF8),
                CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, "Stunt.cs", Encoding.UTF8),
                CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, "Stunt.CompiledFactory.cs", Encoding.UTF8),
            };

            return CSharpCompilation.Create(
                "Phase1Test",
                sources,
                metadata,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));
        }

        static MetadataReference CreateLibraryReference(string assemblyName, string source, params MetadataReference[] extraReferences)
        {
            var args = CSharpCommandLineParser.Default.Parse(
                File.ReadAllLines("csc.txt"), ThisAssembly.Project.MSBuildProjectDirectory, sdkDirectory: null);

            var parseOptions = args.ParseOptions
                .WithLanguageVersion(LanguageVersion.Latest)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());

            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));

            var metadata = args.MetadataReferences
                .Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib) ?
                    MetadataReference.CreateFromFile(lib) :
                    MetadataReference.CreateFromFile(x.Reference))
                .Concat(extraReferences)
                .ToArray();

            var compilation = CSharpCompilation.Create(
                assemblyName,
                new[] { CSharpSyntaxTree.ParseText(source, parseOptions, assemblyName + ".cs", Encoding.UTF8) },
                metadata,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

            using var pe = new MemoryStream();
            var emit = compilation.Emit(pe);
            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            return MetadataReference.CreateFromImage(pe.ToArray());
        }

        static (ImmutableArray<Diagnostic> Diagnostics, Compilation Compilation) RunGenerator(
            string source,
            IIncrementalGenerator? generator = null,
            Dictionary<string, string>? properties = null,
            LanguageVersion languageVersion = LanguageVersion.Latest,
            IEnumerable<MetadataReference>? extraReferences = null)
        {
            var compilation = CreateCompilation(source, languageVersion, extraReferences);
            var parseOptions = (CSharpParseOptions)compilation.SyntaxTrees.First().Options;
            AnalyzerConfigOptionsProvider optionsProvider = EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                "*.editorconfig", SearchOption.TopDirectoryOnly));
            if (properties != null)
                optionsProvider = new OverrideOptionsProvider(optionsProvider, properties);

            CSharpGeneratorDriver.Create(
                    new ISourceGenerator[] { (generator ?? new StuntGenerator()).AsSourceGenerator() },
                    parseOptions: parseOptions,
                    optionsProvider: optionsProvider)
                .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

            return (diagnostics.RemoveAll(d => d.Severity is DiagnosticSeverity.Hidden or DiagnosticSeverity.Info), output);
        }

        static async Task<ImmutableArray<Diagnostic>> RunAnalyzerAsync(
            string source,
            DiagnosticAnalyzer analyzer,
            Dictionary<string, string>? properties = null,
            IEnumerable<MetadataReference>? extraReferences = null)
        {
            var compilation = CreateCompilation(source, extraReferences: extraReferences);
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

        sealed class NoOpProcessor : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Fixup;
            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }

        sealed class ThrowingProcessor : ISyntaxProcessor
        {
            readonly string marker;

            public ThrowingProcessor(string marker) => this.marker = marker;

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
