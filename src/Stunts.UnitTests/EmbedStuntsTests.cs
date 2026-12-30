using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Stunts.UnitTests
{
    public class EmbedStuntsTests
    {
        const string AttributeName = "Microsoft.CodeAnalysis.EmbeddedAttribute";

        const string Contracts = """
            public interface IGreeter
            {
                string Name { get; }
                string Greet() => "Hello " + Name;
            }

            public class Counter { public virtual int Next() => 1; }

            """;

        // Requests stunts without the Stunt class, for the conflicts of the generated types alone.
        static string Factory(string name) => $$"""
            public static class {{name}}
            {
                [Stunts.StuntGenerator]
                static T Of<T>(params object[] args) => (T)new Stunts.CompiledStuntFactory().CreateStunt(
                    typeof({{name}}).Assembly, typeof(T), System.Type.EmptyTypes, args);

                public static object[] Create() => new object[] { Of<IGreeter>(), Of<Counter>(), Of<System.Func<int>>() };
            }
            """;

        [Theory]
        [InlineData(false, true)]
        [InlineData(false, false)]
        [InlineData(true, true)]
        [InlineData(true, false)]
        public void MarksTopLevelGeneratedTypes(bool syntaxPipeline, bool embedded)
        {
            var compilation = Generate("Marked", """
                [assembly: Stunts.Stunt<IGreeter>]
                [assembly: Stunts.Stunt<Counter>]
                [assembly: Stunts.Stunt<Person>]
                [assembly: Stunts.Stunt<Operation>]

                public delegate int Operation(int value);
                public record Person(string Name);

                public partial class Outer
                {
                    class Hidden { public virtual int Value() => 1; }

                    [Stunts.StuntGenerator]
                    static T Of<T>() => default;
                    public static object Create() => Of<Hidden>();
                }

                """ + Contracts, syntaxPipeline: syntaxPipeline, embedded: embedded);

            AssertNoErrors(compilation);
            foreach (var name in new[] { "Stunts.IGreeterStunt", "Stunts.CounterStunt", "Stunts.PersonStunt", "Stunts.OperationStunt", "Stunts.DefaultIGreeter" })
                Assert.Equal(embedded, IsEmbedded(compilation, name));

            // The container belongs to the project already.
            Assert.False(IsEmbedded(compilation, "Outer+HiddenStunt"));
            Assert.Equal(embedded, compilation.Assembly.GetTypeByMetadataName(AttributeName) != null);
        }

        public static IEnumerable<object[]> LibraryAndTests()
            => from version in new[] { LanguageVersion.CSharp9, LanguageVersion.CSharp10, LanguageVersion.Latest }
               from friend in new[] { false, true }
               from syntaxPipeline in new[] { false, true }
               select new object[] { version, friend, syntaxPipeline };

        [Theory]
        [MemberData(nameof(LibraryAndTests))]
        public void LibraryAndTestsStuntTheSameTypes(LanguageVersion version, bool friend, bool syntaxPipeline)
        {
            var friends = friend ? "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"LibraryTests\")]\n" : "";
            (Compilation Compilation, byte[] Library) Compile(bool embedded)
            {
                var library = Generate("Library", friends + Contracts + Factory("LibraryStunts"), version, syntaxPipeline, embedded);
                AssertNoErrors(library);
                using var stream = new MemoryStream();
                library.Emit(stream).AssertSuccess();
                var image = stream.ToArray();
                return (Generate("LibraryTests", Factory("TestStunts"), version, syntaxPipeline, embedded, MetadataReference.CreateFromImage(image)), image);
            }

            // DefaultIGreeter is as public as IGreeter, so it conflicts without access to the internals too.
            var conflicts = Compile(embedded: false).Compilation.GetDiagnostics().Where(d => d.Id == "CS0436").Select(d => d.GetMessage()).ToList();
            Assert.Contains(conflicts, message => message.Contains("DefaultIGreeter"));
            Assert.Equal(friend, conflicts.Any(message => message.Contains("CounterStunt")));

            var (compilation, image) = Compile(embedded: true);
            AssertNoErrors(compilation);

            // Each assembly registers and creates its own stunts.
            var library = Assembly.Load(image);
            var tests = compilation.Emit(false);
            foreach (var (assembly, name) in new[] { (library, "LibraryStunts"), (tests, "TestStunts") })
            {
                var stunts = (object[])Invoke(assembly, library, name);
                Assert.Equal(3, stunts.Length);
                foreach (var stunt in stunts)
                    Assert.Same(assembly, (stunt is Delegate function ? function.Target! : stunt).GetType().Assembly);
            }
        }

        [Theory]
        [InlineData(LanguageVersion.CSharp9)]
        [InlineData(LanguageVersion.Latest)]
        public void LibraryAndTestsUseTheStuntClass(LanguageVersion version)
        {
            // Build is an extension method of each project, on the StuntBuilder of Stunts.dll.
            static string User(string name) => $$"""
                public static class {{name}}
                {
                    [Stunts.StuntGenerator]
                    public static System.Collections.Generic.IList<T> List<T>() => Stunts.Stunt.Of<System.Collections.Generic.IList<T>>();

                    public static object[] Create()
                    {
                        Stunts.StuntReference<IGreeter> reference = Stunts.Stunt.For<IGreeter>();
                        Stunts.StuntBuilder builder = Stunts.Stunt.Builder();
                        return new object[] { Stunts.Stunt.Of<IGreeter>(), reference.ToObject(), builder.Build<Counter>(), List<int>() };
                    }
                }
                """;

            // Registrations for another assembly go by its name, which each version needs for itself.
            var libraryName = "Library" + version;
            var testsName = "LibraryTests" + version;
            (Compilation Compilation, byte[] Image) Compile(bool embedded)
            {
                var api = new List<string> { "Stunt.cs", "Stunt.CompiledFactory.cs" };
                if (embedded)
                    api.Add("Stunt.Embedded.cs");

                var library = Generate(libraryName, $"using Stunts;\n[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"{testsName}\")]\n" + Contracts + User("LibraryStunts"),
                    version, embedded: embedded, api: api);
                AssertNoErrors(library);
                using var stream = new MemoryStream();
                library.Emit(stream).AssertSuccess();
                var image = stream.ToArray();

                // Closes the public generic method of the library too.
                var tests = "using Stunts;\n" + User("TestStunts").Replace("List<int>()", "LibraryStunts.List<int>(), List<int>(), LibraryStunts.List<string>()");
                return (Generate(testsName, tests, version, embedded: embedded, reference: MetadataReference.CreateFromImage(image), api: api), image);
            }

            var conflicts = Compile(embedded: false).Compilation.GetDiagnostics().Where(d => d.Id == "CS0436").Select(d => d.GetMessage()).ToList();
            foreach (var name in new[] { "'Stunt'" })
                Assert.Contains(conflicts, message => message.Contains(name));

            var (compilation, image) = Compile(embedded: true);
            AssertNoErrors(compilation);
            foreach (var name in new[] { "Stunts.Stunt", "Stunts.StuntBuilderExtensions" })
                Assert.True(IsEmbedded(compilation, name));

            var library = Assembly.Load(image);
            var tests = compilation.Emit(false);
            Assert.All((object[])Invoke(library, library, "LibraryStunts"), stunt => Assert.Same(library, stunt.GetType().Assembly));

            var stunts = (object[])Invoke(tests, library, "TestStunts");
            Assert.Equal(6, stunts.Length);
            // The library created and registered its own IList<int> before.
            Assert.Same(library, stunts[3].GetType().Assembly);
            Assert.All(stunts.Where((_, index) => index != 3), stunt => Assert.Same(tests, stunt.GetType().Assembly));
        }

        [Fact]
        public void KeepsTheAttributeOfTheProject()
        {
            // Not partial, so another declaration would not compile (CS0260).
            var compilation = Generate("OwnAttribute", """
                namespace Microsoft.CodeAnalysis { sealed class EmbeddedAttribute : System.Attribute { } }

                """ + Contracts + Factory("OwnStunts"));

            AssertNoErrors(compilation);
            Assert.True(IsEmbedded(compilation, "Stunts.IGreeterStunt"));
            Assert.Single(compilation.Assembly.GetTypeByMetadataName(AttributeName)!.DeclaringSyntaxReferences);
        }

        [Fact]
        public void DeclarationsOfSeveralGeneratorsMerge()
        {
            var options = new CSharpParseOptions(LanguageVersion.CSharp9);
            var compilation = CSharpCompilation.Create(nameof(DeclarationsOfSeveralGeneratorsMerge),
                new[]
                {
                    CSharpSyntaxTree.ParseText(EmbeddedAttribute.Declaration, options, "First.cs"),
                    CSharpSyntaxTree.ParseText(EmbeddedAttribute.Declaration, options, "Second.cs"),
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.Embedded.cs"), options, "Stunt.Embedded.cs"),
                    // As the Moq package declares it.
                    CSharpSyntaxTree.ParseText("""
                        namespace Microsoft.CodeAnalysis
                        {
                            [global::System.AttributeUsage(global::System.AttributeTargets.All, AllowMultiple = true, Inherited = false)]
                            [global::Microsoft.CodeAnalysis.Embedded]
                            sealed partial class EmbeddedAttribute : global::System.Attribute { }
                        }
                        """, options, "Moq.cs"),
                    CSharpSyntaxTree.ParseText(EmbeddedAttribute.Text + " class Generated { }", options, "Generated.cs"),
                },
                new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity >= DiagnosticSeverity.Warning));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DoesNotCopyTheAttributeOfTheContract(bool syntaxPipeline)
        {
            const string source = """
                [assembly: Stunts.Stunt<IMarked>]
                [Microsoft.CodeAnalysis.Embedded]
                public interface IMarked { void Do(); }
                namespace Microsoft.CodeAnalysis { sealed class EmbeddedAttribute : System.Attribute { } }
                """;

            var compilation = Generate("MarkedContract", source, syntaxPipeline: syntaxPipeline);
            AssertNoErrors(compilation);
            Assert.True(IsEmbedded(compilation, "Stunts.IMarkedStunt"));

            compilation = Generate("MarkedContract", source, syntaxPipeline: syntaxPipeline, embedded: false);
            AssertNoErrors(compilation);
            Assert.False(IsEmbedded(compilation, "Stunts.IMarkedStunt"));
        }

        static void AssertNoErrors(Compilation compilation)
            => Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error || d.Id == "CS0436"));

        static bool IsEmbedded(Compilation compilation, string name)
        {
            var type = compilation.Assembly.GetTypeByMetadataName(name);
            Assert.True(type != null, name + " was not generated.");
            return type.GetAttributes().Count(attribute => attribute.AttributeClass?.ToDisplayString() == AttributeName) switch
            {
                0 => false,
                1 => true,
                var count => throw new InvalidOperationException($"{name} has the attribute {count} times."),
            };
        }

        static object Invoke(Assembly assembly, Assembly library, string type)
        {
            // The library was loaded from its image, so the tests assembly cannot find it by itself.
            Assembly? Resolve(object? sender, ResolveEventArgs args) => args.Name == library.FullName ? library : null;
            AppDomain.CurrentDomain.AssemblyResolve += Resolve;
            try
            {
                return assembly.GetType(type)!.GetMethod("Create")!.Invoke(null, null)!;
            }
            finally
            {
                AppDomain.CurrentDomain.AssemblyResolve -= Resolve;
            }
        }

        static Compilation Generate(string assemblyName, string source, LanguageVersion version = LanguageVersion.Latest,
            bool syntaxPipeline = false, bool embedded = true, MetadataReference? reference = null,
            IEnumerable<string>? api = null)
        {
            var parseOptions = StuntCacheTests.ParseOptions().WithLanguageVersion(version);
            var compilation = CSharpCompilation.Create(assemblyName,
                (api ?? Array.Empty<string>())
                    .Select(file => CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/" + file), parseOptions, path: file, encoding: Encoding.UTF8))
                    .Append(CSharpSyntaxTree.ParseText(source, parseOptions, path: assemblyName + ".cs", encoding: Encoding.UTF8)),
                reference == null ? StuntCacheTests.References() : StuntCacheTests.References().Append(reference),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

            var generator = new StuntGenerator();
            if (syntaxPipeline)
                generator = generator.WithProcessor(new NoopProcessor());

            var properties = new Dictionary<string, string>();
            if (!embedded)
                properties[BuildProperties.Name.EmbedStunts] = "false";

            CSharpGeneratorDriver.Create(
                    new ISourceGenerator[] { generator.AsSourceGenerator() },
                    parseOptions: parseOptions,
                    optionsProvider: new PropertiesProvider(EditorConfigOptionsProvider.Create(), properties))
                .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

            Assert.Empty(diagnostics);
            return output;
        }

        // Binds, so it forces the syntax pipeline.
        sealed class NoopProcessor : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Fixup;
            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }
    }
}
