using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Stunts.UnitTests
{
    // These tests clear the process-wide cache and change its budget, so run them alone.
    [CollectionDefinition(nameof(GlobalStuntCache), DisableParallelization = true)]
    public class GlobalStuntCache { }

    [Collection(nameof(GlobalStuntCache))]
    public sealed class StuntCacheTests : IDisposable
    {
        const string Marker = "// from the stunts cache";

        readonly string cacheDir = Path.Combine(Path.GetTempPath(), "stunts-cache-tests", Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(cacheDir))
                Directory.Delete(cacheDir, true);
        }

        [Fact]
        public void ReusesStuntsWhenOnlyBodiesChange()
        {
            Generate(Calculator("int") + Other("1"));
            Assert.NotEqual(0, MarkEntries());

            var (diagnostics, compilation) = Generate(Calculator("int") + Other("2"));

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Contains(Marker, Stunt(compilation, "ICalculatorStunt"));
            Assert.Equal(3, Invoke(compilation));
        }

        [Fact]
        public void RegeneratesStuntsWhenSignaturesChange()
        {
            Generate(Calculator("int"));
            MarkEntries();

            var (diagnostics, compilation) = Generate(Calculator("long"));

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            var stunt = Stunt(compilation, "ICalculatorStunt");
            Assert.DoesNotContain(Marker, stunt);
            Assert.Contains("long Add(", stunt);

            // The previous shape is still cached.
            Assert.Contains(Marker, Stunt(Generate(Calculator("int")).Compilation, "ICalculatorStunt"));
        }

        [Fact]
        public void RegeneratesStuntsWhenInheritedAccessorsChange()
        {
            static string Source(string setter) => $$"""
                using Stunts;

                public class Parent { public virtual int Value { get; {{setter}}; } }
                public class Child : Parent { public override int Value { get => 1; } }

                public static class Test
                {
                    public static object Run() => Stunt.Of<Child>();
                }
                """;

            Generate(Source("set"));
            MarkEntries();

            var (diagnostics, compilation) = Generate(Source("protected set"));

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            var stunt = Stunt(compilation, "ChildStunt");
            Assert.DoesNotContain(Marker, stunt);
            Assert.Contains("protected set", stunt);
        }

        [Fact]
        public void InvalidatesCacheWhenReturnedStructRequiredMembersOrConstructorsChange()
        {
            static string Source(string dtoDeclaration) => $$"""
                using Stunts;

                {{dtoDeclaration}}

                public interface IQuery
                {
                    Dto Get();
                }

                public static class Test
                {
                    public static int Run()
                    {
                        IQuery query = Stunt.For<IQuery>().AddBehavior<DefaultValueBehavior>().ToObject();
                        return query.Get().Id;
                    }
                }
                """;

            const string customCtor = "public struct Dto { public int Id { get; init; } public Dto() { Id = 77; } }";
            const string requiredMember = "public struct Dto { public required int Id { get; init; } }";
            const string setsRequiredMembers = "public struct Dto { public required int Id { get; init; } [System.Diagnostics.CodeAnalysis.SetsRequiredMembers] public Dto() { Id = 99; } }";

            // Compilation 1: user-defined parameterless constructor without required members -> miss, Id == 77
            var (diagnostics1, compilation1) = Generate(Source(customCtor), "DtoCache1");
            Assert.Empty(diagnostics1);
            Assert.Empty(compilation1.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.DoesNotContain(Marker, Stunt(compilation1, "IQueryStunt"));
            Assert.Equal(77, Invoke(compilation1));

            // Repeat Compilation 1 -> cache hit
            Assert.NotEqual(0, MarkEntries());
            var (diagnostics1Repeat, compilation1Repeat) = Generate(Source(customCtor), "DtoCache1Repeat");
            Assert.Empty(diagnostics1Repeat);
            Assert.Empty(compilation1Repeat.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Contains(Marker, Stunt(compilation1Repeat, "IQueryStunt"));
            Assert.Equal(77, Invoke(compilation1Repeat));

            // Compilation 2: required member without SetsRequiredMembers -> invalidated miss, no CS9035, Id == 0
            var (diagnostics2, compilation2) = Generate(Source(requiredMember), "DtoCache2");
            Assert.Empty(diagnostics2);
            Assert.Empty(compilation2.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.DoesNotContain(Marker, Stunt(compilation2, "IQueryStunt"));
            Assert.Equal(0, Invoke(compilation2));

            // Compilation 3: required member with [SetsRequiredMembers] parameterless ctor -> invalidated miss, Id == 99
            MarkEntries();
            var (diagnostics3, compilation3) = Generate(Source(setsRequiredMembers), "DtoCache3");
            Assert.Empty(diagnostics3);
            Assert.Empty(compilation3.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.DoesNotContain(Marker, Stunt(compilation3, "IQueryStunt"));
            Assert.Equal(99, Invoke(compilation3));
        }

        [Fact]
        public void SharesStuntsAcrossProjects()
        {
            var core = Library("Core", "public interface ICalculator { int Add(int x, int y); }");
            var consumer = "using Stunts; public static class Test { public static ICalculator Create() => Stunt.Of<ICalculator>(); }";

            Generate(consumer, "FirstTests", core);
            MarkEntries();

            var (diagnostics, compilation) = Generate(consumer, "SecondTests", core);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Contains(Marker, Stunt(compilation, "ICalculatorStunt"));
            Assert.True(compilation.Emit(new MemoryStream()).Success);
        }

        [Fact]
        public void DistinguishesFriendAssemblies()
        {
            var core = Library("Core", """
                [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("FriendTests")]
                public interface ICalculator { int Add(int x, int y); }
                """);
            var consumer = "using Stunts; public static class Test { public static ICalculator Create() => Stunt.Of<ICalculator>(); }";

            Generate(consumer, "OtherTests", core);
            MarkEntries();

            Assert.DoesNotContain(Marker, Stunt(Generate(consumer, "FriendTests", core).Compilation, "ICalculatorStunt"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void BothEmittersPreserveDataParameterSetterNullability(bool syntaxPipeline)
        {
            var generator = new StuntGenerator();
            if (syntaxPipeline)
                generator = generator.WithProcessor(new NoopProcessor());

            var (diagnostics, compilation) = Generate("""
                using Stunts;
                using System.Data;
                public static class Test
                {
                    public static IDbDataParameter Create() => Stunt.Of<IDbDataParameter>();

                    static void Check(Stunts.System.Data.IDbDataParameterStunt parameter)
                    {
                        string name = parameter.ParameterName;
                        string column = parameter.SourceColumn;
                        parameter.ParameterName = null;
                        parameter.SourceColumn = null;
                    }
                }
                """, generator: generator, nullable: NullableContextOptions.Enable);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error ||
                d.Id is "CS8767" or "CS8600" or "CS8625"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void BothEmittersImplementFriendMembers(bool syntaxPipeline)
        {
            var core = Library("Core", """
                [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("FriendTests")]
                internal abstract class Counter
                {
                    private protected Counter() { }
                    private protected abstract int Read();
                    internal abstract int Value { get; set; }
                    public abstract int Count { get; internal set; }
                }
                """);
            var generator = new StuntGenerator();
            if (syntaxPipeline)
                generator = generator.WithProcessor(new NoopProcessor());

            var (diagnostics, compilation) = Generate(
                "using Stunts; public static class Test { public static object Create() => Stunt.Of<Counter>(); }",
                "FriendTests", core, generator: generator);

            Assert.Empty(diagnostics);
            var result = compilation.Emit(new MemoryStream());
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        }

        [Fact]
        public void RegistersCachedNestedAndDelegateStunts()
        {
            const string source = """
                using System;
                using Stunts;
                public partial class Outer
                {
                    class Hidden
                    {
                        [Obsolete]
                        public Hidden() { }
                        public virtual int Value() => 1;
                    }
                    public static object Create() => Stunt.Of<Hidden>();
                    public static Func<int, int> Delegate() => Stunt.Builder().Build<Func<int, int>>(value => value);
                }
                """;

            Generate(source, "NestedFirst");
            MarkEntries();

            var (diagnostics, compilation) = Generate(source, "NestedSecond");

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error || d.Id == "CS0612"));
            var nested = Stunt(compilation, "HiddenStunt");
            Assert.Contains(Marker, nested);
            Assert.Contains("__RegisterStunt", nested);
            Assert.Contains(Marker, Stunt(compilation, "FuncOfInt32Int32Stunt"));

            var outer = compilation.Emit(false).GetType("Outer")!;
            Assert.IsAssignableFrom<IStunt>(outer.GetMethod("Create")!.Invoke(null, null));
            var function = Assert.IsType<Func<int, int>>(outer.GetMethod("Delegate")!.Invoke(null, null));
            Assert.IsAssignableFrom<IStunt>(function.Target);
        }

        [Fact]
        public void ReusesDefaultImplementations()
        {
            const string source = """
                using Stunts;
                public interface IGreeter
                {
                    string Name { get; }
                    string Greet() => "Hi " + Name;
                }
                public static class Test { public static IGreeter Create() => Stunt.Of<IGreeter>(); }
                """;

            Generate(source);
            MarkEntries();

            var (diagnostics, compilation) = Generate(source);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Contains(Marker, Stunt(compilation, "IGreeterStunt"));
            Assert.Contains(Marker, Stunt(compilation, "DefaultIGreeter"));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void RegistrationsKeepObsoleteConstructorsAndDefaultsWithoutWarnings(bool syntaxPipeline)
        {
            const string source = """
                using System;
                using Stunts;

                [Obsolete("Old status", DiagnosticId = "OLD001")]
                public enum Status { None }

                public class Simple
                {
                    [Obsolete("Old default constructor")]
                    public Simple() { }
                    public virtual int Value => 1;
                }

                public class Service
                {
                    [Obsolete("Old constructor", DiagnosticId = "OLD002")]
                    protected Service(int value) => Value = value;
                    public int Value { get; }

                    [Obsolete("Old property")]
                    public virtual Status State => default;
                }

                public static class Test
                {
                    public static int Run() => Stunt.Of<Service>(41).Value + Stunt.Of<Simple>().Value;
                }
                """;

            var generator = new StuntGenerator();
            if (syntaxPipeline)
                generator = generator.WithProcessor(new PrepareProcessor());

            // Only the diagnostic ID of a referenced type changes between builds.
            Assert.Empty(Generate(source, generator: generator).Diagnostics);
            MarkEntries();
            var (diagnostics, compilation) = Generate(source.Replace("OLD001", "OLD003"), generator: generator);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error || d.Id is "CS0618" or "OLD002" or "OLD003"));
            Assert.Contains(Marker, Stunt(compilation, "SimpleStunt"));
            Assert.Contains("DefaultValueProvider.RegisterGenerated<global::Status>", Stunt(compilation, "ServiceStunt"));
            Assert.Equal(42, Invoke(compilation));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ForwardingRespectsObsoleteInterfaceMembersAndVirtualSlots(bool syntaxPipeline)
        {
            const string source = """
                using System;
                using Stunts;

                public interface IService
                {
                    [Obsolete("Old property", DiagnosticId = "OLD001")]
                    int State { get; set; }
                    [Obsolete("Old method", DiagnosticId = "OLD002")]
                    void Reset();
                }

                public class Base
                {
                    [Obsolete("Old method", DiagnosticId = "OLD003")]
                    public virtual int Read() => 1;
                }

                public class Derived : Base
                {
                #pragma warning disable CS0672
                    public override int Read() => 2;
                #pragma warning restore CS0672
                }

                public static class Test
                {
                    public static IService Create() => Stunt.Of<IService>();
                    [Obsolete]
                    public static int Run() => Stunt.Of<Derived>().Read();
                }
                """;

            var generator = new StuntGenerator();
            if (syntaxPipeline)
                generator = generator.WithProcessor(new PrepareProcessor());
            var (diagnostics, compilation) = Generate(source, generator: generator);

            Assert.Empty(diagnostics);
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error ||
                d.Id is "CS0672" or "OLD001" or "OLD002" or "OLD003"));
            Assert.Equal(2, Invoke(compilation));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ClosedGenericMethodsSurviveCacheHits(bool syntaxPipeline)
        {
            const string source = """
                using Stunts;
                public abstract class Catalog
                {
                    public T Read<T>(T value) where T : class => Convert<T>(value);
                    protected abstract T Convert<T>(T value) where T : class;
                    public virtual int Convert<T, U>(T value, U other) => 42;
                }
                public static class Test
                {
                    public static int Run()
                    {
                        Catalog catalog = Stunt.For<Catalog>().AddBehavior((call, next) =>
                        {
                            if (call.ContractType != typeof(Catalog) || call.MethodBase.DeclaringType != call.Target.GetType())
                                throw new System.InvalidOperationException($"{call.MethodBase} declared by {call.MethodBase.DeclaringType} on {call.Target.GetType()} for {call.ContractType}");
                            return call.MethodBase.GetGenericArguments().Length == 1
                                ? call.CreateValueReturn(call.Arguments.Get<string>(0)) : next(call);
                        }, AppliesTo.Methods).ToObject();
                        return catalog.Read("a") == "a" ? catalog.Convert(1, "b") : 0;
                    }
                }
                """;

            var generator = new StuntGenerator();
            if (syntaxPipeline)
                generator = generator.WithProcessor(new PrepareProcessor());
            var (first, uncached) = Generate(source, aot: true, generator: generator);
            Assert.Empty(first);
            Assert.DoesNotContain("MakeGenericMethod", Stunt(uncached, "CatalogStunt"));
            Assert.Equal(42, Invoke(uncached));
            Assert.NotEqual(0, MarkEntries());

            var (diagnostics, compilation) = Generate(source, aot: true, generator: generator);

            Assert.Empty(diagnostics);
            Assert.Contains(Marker, Stunt(compilation, "CatalogStunt"));
            Assert.Equal(42, Invoke(compilation));
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void ReplaysGenericDispatchDiagnosticAfterFixups(bool syntaxPipeline, bool unresolved)
        {
            var source = $$"""
                using Stunts;
                public interface IGeneric
                {
                    T Read<T>(ref T value);
                    {{(unresolved ? "void Update<T>(ref T value);" : "")}}
                }
                public static class Test { public static IGeneric Create() => Stunt.Of<IGeneric>(); }
                """;
            var generator = new StuntGenerator();
            if (syntaxPipeline)
                generator = generator.WithProcessor(new PrepareProcessor());
            generator = generator.WithProcessor(new ReplaceReadProcessor());

            var (first, uncached) = Generate(source, aot: true, cache: false, generator: generator);
            Check(first, uncached);
            Assert.Empty(Generate(source, generator: generator).Diagnostics);
            Assert.NotEqual(0, MarkEntries());

            var (diagnostics, compilation) = Generate(source, aot: true, generator: generator);
            Check(diagnostics, compilation);
            Assert.Contains(Marker, Stunt(compilation, "IGenericStunt"));

            void Check(ImmutableArray<Diagnostic> warnings, Compilation output)
            {
                if (unresolved)
                    Assert.Equal("ST015", Assert.Single(warnings).Id);
                else
                    Assert.Empty(warnings);
                Assert.Contains("return value;", Stunt(output, "IGenericStunt"));
                output.Emit(false);
            }
        }

        [Fact]
        public void RegeneratesStuntsWhoseNamesCollide()
        {
            const string types = """
                using Stunts;
                namespace A { public class Bar { } }
                namespace B { public class Bar { } }
                public interface IBox<T>
                {
                    T Get();
                    string Name() => "box";
                }

                """;
            var single = types + "public static class Test { public static object Create() => Stunt.Of<IBox<A.Bar>>(); }";
            var both = types + "public static class Test { public static object[] Create() => new object[] { Stunt.Of<IBox<A.Bar>>(), Stunt.Of<IBox<B.Bar>>() }; }";

            Generate(single);
            MarkEntries();

            var (diagnostics, compilation) = Generate(both);

            Assert.Empty(diagnostics);
            Assert.True(compilation.Emit(new MemoryStream()).Success);
            Assert.DoesNotContain(compilation.SyntaxTrees, tree => tree.ToString().Contains(Marker));

            // The unique names did not replace the plain ones.
            Assert.Contains(Marker, Stunt(Generate(single).Compilation, "IBoxOfBarStunt"));
        }

        [Fact]
        public void ReusesStuntsForAnotherCulture()
        {
            var culture = CultureInfo.CurrentCulture;
            try
            {
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("lt-LT");
                Generate(Calculator("int"));
                MarkEntries();

                CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
                Assert.Contains(Marker, Stunt(Generate(Calculator("int")).Compilation, "ICalculatorStunt"));
            }
            finally
            {
                CultureInfo.CurrentCulture = culture;
            }
        }

        [Fact]
        public void DoesNotCacheWithCustomProcessors()
        {
            Generate(Calculator("int"), generator: new StuntGenerator().WithProcessor(new NoopProcessor()));

            Assert.False(Directory.Exists(cacheDir));
        }

        [Fact]
        public void CachesSyntaxOnlyProcessorsFromOtherAssemblies()
        {
            var generator = new StuntGenerator().WithProcessor(new CommentProcessor());
            Generate(Calculator("int"), generator: generator);
            Assert.NotEqual(0, MarkEntries());

            var (diagnostics, compilation) = Generate(Calculator("int"), generator: generator);

            Assert.Empty(diagnostics);
            var stunt = Stunt(compilation, "ICalculatorStunt");
            Assert.Contains(Marker, stunt);
            Assert.Contains(CommentProcessor.Comment, stunt);
        }

        [Fact]
        public void DistinguishesProcessorConfigurations()
        {
            var first = new StuntGenerator().WithProcessor(new ConfiguredProcessor("FirstConfiguration"));
            Generate(Calculator("int"), generator: first);
            Assert.NotEqual(0, MarkEntries());

            var stunt = Stunt(Generate(Calculator("int"), generator: new StuntGenerator().WithProcessor(new ConfiguredProcessor("SecondConfiguration"))).Compilation, "ICalculatorStunt");
            Assert.DoesNotContain(Marker, stunt);
            Assert.Contains("SecondConfiguration", stunt);
            Assert.DoesNotContain("FirstConfiguration", stunt);

            // The first configuration is still cached.
            stunt = Stunt(Generate(Calculator("int"), generator: first).Compilation, "ICalculatorStunt");
            Assert.Contains(Marker, stunt);
            Assert.Contains("FirstConfiguration", stunt);
        }

        [Fact]
        public void CachesDirectEmittedPostFixupsAndDistinguishesDefaultImportsAndConfig()
        {
            const string source = """
                using System;
                using Stunts;
                namespace CustomSdk
                {
                    public interface IMocked { string Tag { get; } }
                }
                namespace CustomSdk.One { }
                namespace CustomSdk.Two { }
                public interface IService { int Get(); }
                public record Person(string Name);
                public delegate int Op(int x);
                public partial class Outer
                {
                    class Hidden { public virtual int Value() => 1; }
                    public static object CreateHidden() => Stunt.Of<Hidden>();
                }
                public static class Test
                {
                    public static object[] Create() => new object[]
                    {
                        Stunt.Of<IService>(),
                        Stunt.Of<Person>("Ada"),
                        Stunt.Of<Op>(x => x),
                        Outer.CreateHidden(),
                    };
                }
                """;

            var first = new StuntGenerator()
                .WithProcessor(new Stunts.Processors.DefaultImports("CustomSdk.One"))
                .WithProcessor(new ConfiguredMockedProcessor("TagOne"));

            Generate(source, "PostFixupFirst", generator: first, emitCompilerGeneratedFiles: true);
            Assert.NotEqual(0, MarkEntries());

            // Same generator hits cache even when EmitCompilerGeneratedFiles differs (direct-emitter path).
            var (diagnostics, hitCompilation) = Generate(source, "PostFixupHit", generator: first, emitCompilerGeneratedFiles: false);
            Assert.Empty(diagnostics);
            Assert.Empty(hitCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            var serviceStunt = Stunt(hitCompilation, "IServiceStunt");
            Assert.Contains(Marker, serviceStunt);
            Assert.Contains("global::CustomSdk.IMocked", serviceStunt);
            Assert.Contains("using CustomSdk.One;", serviceStunt);
            Assert.Contains("\"TagOne\"", serviceStunt);
            Assert.Contains(Marker, Stunt(hitCompilation, "PersonStunt"));
            Assert.Contains(Marker, Stunt(hitCompilation, "OpStunt"));
            Assert.Contains(Marker, Stunt(hitCompilation, "HiddenStunt"));
            Assert.Contains("__RegisterStunt", Stunt(hitCompilation, "HiddenStunt"));

            var asm = hitCompilation.Emit(false);
            var items = (object[])asm.GetType("Test")!.GetMethod("Create")!.Invoke(null, null)!;
            Assert.Equal("TagOne", items[0].GetType().GetProperty("Tag")!.GetValue(items[0]));
            Assert.Equal("TagOne", items[1].GetType().GetProperty("Tag")!.GetValue(items[1]));
            var delTarget = ((Delegate)items[2]).Target!;
            Assert.Equal("TagOne", delTarget.GetType().GetProperty("Tag")!.GetValue(delTarget));
            Assert.Equal("TagOne", items[3].GetType().GetProperty("Tag")!.GetValue(items[3]));

            // Different fixup configuration misses cache.
            var differentConfig = new StuntGenerator()
                .WithProcessor(new Stunts.Processors.DefaultImports("CustomSdk.One"))
                .WithProcessor(new ConfiguredMockedProcessor("TagTwo"));
            var diffConfigStunt = Stunt(Generate(source, "PostFixupDiffConfig", generator: differentConfig).Compilation, "IServiceStunt");
            Assert.DoesNotContain(Marker, diffConfigStunt);
            Assert.Contains("\"TagTwo\"", diffConfigStunt);

            // Different DefaultImports misses cache.
            var differentImports = new StuntGenerator()
                .WithProcessor(new Stunts.Processors.DefaultImports("CustomSdk.Two"))
                .WithProcessor(new ConfiguredMockedProcessor("TagOne"));
            var diffImportsStunt = Stunt(Generate(source, "PostFixupDiffImports", generator: differentImports).Compilation, "IServiceStunt");
            Assert.DoesNotContain(Marker, diffImportsStunt);
            Assert.Contains("using CustomSdk.Two;", diffImportsStunt);
            Assert.DoesNotContain("using CustomSdk.One;", diffImportsStunt);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void DistinguishesEmbedStunts(bool syntaxPipeline)
        {
            const string source = """
                using Stunts;
                public interface IGreeter { string Name { get; } string Greet() => "Hello " + Name; }
                public static class Test { public static IGreeter Create() => Stunt.Of<IGreeter>(); }
                """;
            var generator = syntaxPipeline ? new StuntGenerator().WithProcessor(new PrepareProcessor()) : new StuntGenerator();

            void Check(bool embedded, bool cached)
            {
                var (diagnostics, compilation) = Generate(source, generator: generator, embedded: embedded);

                Assert.Empty(diagnostics);
                Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
                foreach (var name in new[] { "IGreeterStunt", "DefaultIGreeter" })
                {
                    var code = Stunt(compilation, name);
                    Assert.Equal(cached, code.Contains(Marker));
                    Assert.Equal(embedded, code.Contains(EmbeddedAttribute.Text));
                }
            }

            Check(embedded: true, cached: false);
            MarkEntries();
            Check(embedded: false, cached: false);
            MarkEntries();
            Check(embedded: true, cached: true);
            Check(embedded: false, cached: true);
        }

        [Fact]
        public void DoesNotCacheWithoutDirectory()
        {
            Generate(Calculator("int"), cache: false);

            Assert.False(Directory.Exists(cacheDir));
        }

        [Fact]
        public void RejectsDamagedEntries()
        {
            var entry = new StuntCacheEntry(StuntCacheFlags.RuntimeGenericMethod, new[] { "global::IFoo" }, "class Foo { }");
            var text = entry.Write();

            var read = StuntCacheEntry.Read(text)!;
            Assert.Equal(entry.Flags, read.Flags);
            Assert.Equal(entry.Defaults, read.Defaults);
            Assert.Equal(entry.Code, read.Code);
            Assert.Null(StuntCacheEntry.Read(text.Substring(0, text.Length - 1)));
            Assert.Null(StuntCacheEntry.Read("garbage"));
        }

        [Fact]
        public void InvalidatesOnCompilationOptionChanges()
        {
            Generate(Calculator("int"), languageVersion: LanguageVersion.CSharp13, nullable: NullableContextOptions.Enable, allowUnsafe: true);
            Assert.NotEqual(0, MarkEntries());

            // Same compilation options hit the cache.
            Assert.Contains(Marker, Stunt(
                Generate(Calculator("int"), languageVersion: LanguageVersion.CSharp13, nullable: NullableContextOptions.Enable, allowUnsafe: true).Compilation,
                "ICalculatorStunt"));

            // Changing LanguageVersion misses the cache.
            Assert.DoesNotContain(Marker, Stunt(
                Generate(Calculator("int"), languageVersion: LanguageVersion.CSharp12, nullable: NullableContextOptions.Enable, allowUnsafe: true).Compilation,
                "ICalculatorStunt"));

            // Changing NullableContextOptions misses the cache.
            Assert.DoesNotContain(Marker, Stunt(
                Generate(Calculator("int"), languageVersion: LanguageVersion.CSharp13, nullable: NullableContextOptions.Disable, allowUnsafe: true).Compilation,
                "ICalculatorStunt"));

            // Changing AllowUnsafeBlocks misses the cache.
            Assert.DoesNotContain(Marker, Stunt(
                Generate(Calculator("int"), languageVersion: LanguageVersion.CSharp13, nullable: NullableContextOptions.Enable, allowUnsafe: false).Compilation,
                "ICalculatorStunt"));
        }

        [Fact]
        public void SeparatesCacheEntriesByRefStructHolderAvailability()
        {
            const string source = """
                using System.IO;
                using Stunts;

                public static class Test
                {
                    public static Stream Create() => Stunt.Of<Stream>();
                }
                """;

            var (diag13, comp13) = Generate(source, "Stream13", languageVersion: LanguageVersion.CSharp13);
            Assert.Empty(diag13);
            Assert.Empty(comp13.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Contains("SpanRef<byte>", Stunt(comp13, "StreamStunt"));
            Assert.NotEqual(0, MarkEntries());

            // C# 12 (holders unavailable) misses the C# 13 cache entry and omits virtual ref-struct overrides.
            var (diag12, comp12) = Generate(source, "Stream12", languageVersion: LanguageVersion.CSharp12);
            Assert.Empty(diag12);
            Assert.Empty(comp12.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            var stunt12 = Stunt(comp12, "StreamStunt");
            Assert.DoesNotContain(Marker, stunt12);
            Assert.DoesNotContain("SpanRef<byte>", stunt12);

            Assert.NotEqual(0, MarkEntries());

            // Subsequent C# 13 and C# 12 runs each hit their own distinct cache entries.
            var hit13 = Stunt(Generate(source, "Stream13Hit", languageVersion: LanguageVersion.CSharp13).Compilation, "StreamStunt");
            Assert.Contains(Marker, hit13);
            Assert.Contains("SpanRef<byte>", hit13);

            var hit12 = Stunt(Generate(source, "Stream12Hit", languageVersion: LanguageVersion.CSharp12).Compilation, "StreamStunt");
            Assert.Contains(Marker, hit12);
            Assert.DoesNotContain("SpanRef<byte>", hit12);

            // Same C# 13 language version and identical Stunts assembly identity, differing only in
            // whether Stunts.StructRef<T> is defined (net8.0 vs net9.0+ Stunts.dll), must produce
            // distinct fingerprint keys so net8.0 and net9.0+ builds never collide in the cache.
            var parseOptions = ParseOptions().WithLanguageVersion(LanguageVersion.CSharp13);
            var generator = new StuntGenerator();
            var baseRefs = References()
                .Where(r => !string.Equals(Path.GetFileName(r.Display), "Stunts.dll", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            MetadataReference CompileStunts(string code)
            {
                var stub = CSharpCompilation.Create("Stunts",
                    new[] { CSharpSyntaxTree.ParseText(code, parseOptions) },
                    baseRefs,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                using var stream = new MemoryStream();
                var result = stub.Emit(stream);
                Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
                return MetadataReference.CreateFromImage(stream.ToArray());
            }

            var stuntsWithoutHolders = CompileStunts("""
                namespace Stunts
                {
                    public interface IStunt { }
                    public static class StuntDispatch { }
                }
                """);
            var stuntsWithHolders = CompileStunts("""
                namespace Stunts
                {
                    public interface IStunt { }
                    public static class StuntDispatch { }
                    public class StructRef<T> where T : allows ref struct { }
                    public sealed class SpanRef<T> { }
                    public sealed class ReadOnlySpanRef<T> { }
                }
                """);
            var compOptions = CompilerArguments().CompilationOptions
                .WithCryptoKeyFile(null)
                .WithOutputKind(OutputKind.DynamicallyLinkedLibrary);
            var withHolders = CSharpCompilation.Create(
                "Holders",
                new[] { CSharpSyntaxTree.ParseText("using System.IO;", parseOptions) },
                baseRefs.Append(stuntsWithHolders),
                compOptions);
            var withoutHolders = CSharpCompilation.Create(
                "Holders",
                new[] { CSharpSyntaxTree.ParseText("using System.IO;", parseOptions) },
                baseRefs.Append(stuntsWithoutHolders),
                compOptions);

            Assert.True(RefStructHolders.Supported(withHolders, parseOptions));
            Assert.False(RefStructHolders.Supported(withoutHolders, parseOptions));

            var fpWith = new StuntFingerprint(new ProcessorContext(withHolders, parseOptions), generator, generator.Processors, generator.NamingConvention, false);
            var fpWithout = new StuntFingerprint(new ProcessorContext(withoutHolders, parseOptions), generator, generator.Processors, generator.NamingConvention, false);
            var streamWith = withHolders.GetTypeByMetadataName("System.IO.Stream")!;
            var streamWithout = withoutHolders.GetTypeByMetadataName("System.IO.Stream")!;

            Assert.NotEqual(
                fpWith.Stunt(new[] { streamWith }, true, "Stunts.StreamStunt"),
                fpWithout.Stunt(new[] { streamWithout }, true, "Stunts.StreamStunt"));
        }

        [Fact]
        public void PrunesStaleEntriesTemporaryFilesAndOldVersionFolders()
        {
            var currentVersion = "v-current";
            var currentDir = Path.Combine(cacheDir, currentVersion);
            var oldVersionDir = Path.Combine(cacheDir, "v-old");
            var recentVersionDir = Path.Combine(cacheDir, "v-recent");
            Directory.CreateDirectory(currentDir);
            Directory.CreateDirectory(oldVersionDir);
            Directory.CreateDirectory(recentVersionDir);

            var staleEntry = Path.Combine(currentDir, "stale.spack");
            var freshEntry = Path.Combine(currentDir, "fresh.spack");
            var staleTemp = Path.Combine(currentDir, "leftover.tmp");
            var freshTemp = Path.Combine(currentDir, "inflight.tmp");
            var oldVersionFile = Path.Combine(oldVersionDir, "old.spack");
            var recentVersionFile = Path.Combine(recentVersionDir, "recent.spack");

            var validText = new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), "class Cached { }").Write();
            File.WriteAllText(staleEntry, validText);
            File.WriteAllText(freshEntry, validText);
            File.WriteAllText(staleTemp, "tmp");
            File.WriteAllText(freshTemp, "tmp");
            File.WriteAllText(oldVersionFile, validText);
            File.WriteAllText(recentVersionFile, validText);

            var now = DateTime.UtcNow;
            File.SetLastWriteTimeUtc(staleEntry, now.AddDays(-35));
            File.SetLastWriteTimeUtc(staleTemp, now.AddDays(-2));
            File.SetLastWriteTimeUtc(oldVersionFile, now.AddDays(-10));
            Directory.SetLastWriteTimeUtc(oldVersionDir, now.AddDays(-10));

            var options = new PropertiesProvider(
                EditorConfigOptionsProvider.Create(Array.Empty<string>()),
                new Dictionary<string, string> { [BuildProperties.Name.StuntsCacheDir] = cacheDir }).GlobalOptions;

            var cache = StuntCache.Create(options, currentVersion);

            Assert.NotNull(cache);
            Assert.True(File.Exists(Path.Combine(cacheDir, ".pruned")));
            Assert.False(File.Exists(staleEntry));
            Assert.False(File.Exists(staleTemp));
            Assert.False(Directory.Exists(oldVersionDir));
            Assert.True(File.Exists(freshEntry));
            Assert.True(File.Exists(freshTemp));
            Assert.True(Directory.Exists(recentVersionDir));
            Assert.True(File.Exists(recentVersionFile));
        }

        [Fact]
        public void StuntCache_EvictsLeastRecentlyUsedWhenOverBudget()
        {
            const string version = "v-lru";
            var versionDir = Path.Combine(cacheDir, version);
            var previousBudget = StuntCache.MemoryBudget;
            try
            {
                StuntCache.ClearMemory();
                StuntCache.MemoryBudget = 275;

                var options = new PropertiesProvider(
                    EditorConfigOptionsProvider.Create(Array.Empty<string>()),
                    new Dictionary<string, string> { [BuildProperties.Name.StuntsCacheDir] = cacheDir }).GlobalOptions;
                var cache = StuntCache.Create(options, version)!;
                var payload = new string('x', 100);
                cache.Add("k1", new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), payload));
                cache.Add("k2", new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), payload));

                // Touch k1 so k2 becomes least recently used.
                Assert.NotNull(cache.Get("k1"));

                // Three entries exceed the budget, but two fit within the 75% eviction target.
                cache.Add("k3", new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), payload));

                Assert.False(StuntCache.IsInMemory(versionDir, "k2"));
                Assert.True(StuntCache.IsInMemory(versionDir, "k1"));
                Assert.True(StuntCache.IsInMemory(versionDir, "k3"));
                Assert.NotNull(cache.Get("k2")); // Still readable from disk.
            }
            finally
            {
                StuntCache.MemoryBudget = previousBudget;
                StuntCache.ClearMemory();
            }
        }

        [Fact]
        public void HandlesConcurrentReadsAndWritesSafely()
        {
            var options = new PropertiesProvider(
                EditorConfigOptionsProvider.Create(Array.Empty<string>()),
                new Dictionary<string, string> { [BuildProperties.Name.StuntsCacheDir] = cacheDir }).GlobalOptions;
            var cache = StuntCache.Create(options, "v-concurrent")!;
            StuntCache.ClearMemory();

            System.Threading.Tasks.Parallel.For(0, 32, i =>
            {
                var sharedKey = "shared-" + (i % 4);
                var uniqueKey = "unique-" + i;
                var sharedEntry = new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), "// shared " + (i % 4));
                var uniqueEntry = new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), "// unique " + i);

                cache.Add(sharedKey, sharedEntry);
                cache.Add(uniqueKey, uniqueEntry);

                var readShared = cache.Get(sharedKey);
                var readUnique = cache.Get(uniqueKey);

                Assert.NotNull(readShared);
                Assert.Equal(sharedEntry.Code, readShared!.Code);
                Assert.NotNull(readUnique);
                Assert.Equal(uniqueEntry.Code, readUnique!.Code);
            });

            // All entries are persisted cleanly with no orphaned temporary files.
            var versionDir = Path.Combine(cacheDir, "v-concurrent");
            Assert.Empty(Directory.GetFiles(versionDir, "*.tmp"));
            Assert.NotEmpty(Directory.GetFiles(versionDir, "*.spack"));

            // Every written key can be read back from disk after dropping RAM cache.
            StuntCache.ClearMemory();
            var reloaded = StuntCache.Create(options, "v-concurrent")!;
            for (var i = 0; i < 4; i++)
                Assert.Equal("// shared " + i, reloaded.Get("shared-" + i)?.Code);
            for (var i = 0; i < 32; i++)
                Assert.Equal("// unique " + i, reloaded.Get("unique-" + i)?.Code);
        }

        [Fact]
        public void RejectsCorruptBinaryEntriesAndPacks()
        {
            var small = new StuntCacheEntry(StuntCacheFlags.RuntimeGenericMethod, new[] { "global::IFoo" }, "class Small { }");
            var large = new StuntCacheEntry(StuntCacheFlags.AotQueryable, new[] { "global::IBar", "global::IBaz" }, new string('a', 1024) + " class Large { }");
            var empty = new StuntCacheEntry(StuntCacheFlags.NoConstructor, Array.Empty<string>(), null);

            foreach (var entry in new[] { small, large, empty })
            {
                var encoded = entry.EncodeBinary();
                var decoded = StuntCacheEntry.DecodeBinary(encoded, 0, encoded.Length);
                Assert.NotNull(decoded);
                Assert.Equal(entry.Flags, decoded!.Flags);
                Assert.Equal(entry.Defaults, decoded.Defaults);
                Assert.Equal(entry.Code, decoded.Code);
                Assert.Null(StuntCacheEntry.DecodeBinary(encoded, 0, encoded.Length - 1));
            }

            Assert.Null(StuntCacheEntry.DecodeBinary(new byte[] { 0, 1, 2 }, 0, 3));

            var versionDir = Path.Combine(cacheDir, "v-corrupt");
            Directory.CreateDirectory(versionDir);
            var corruptPack = Path.Combine(versionDir, "corrupt.spack");
            File.WriteAllBytes(corruptPack, Encoding.ASCII.GetBytes("NOT_A_VALID_SPACK_FILE_AT_ALL"));
            Assert.False(StuntCache.TryReadPackIndex(corruptPack, out _));
        }

        [Fact]
        public void ReadsBatchFromDiskAndCompactsManyPacks()
        {
            var options = new PropertiesProvider(
                EditorConfigOptionsProvider.Create(Array.Empty<string>()),
                new Dictionary<string, string> { [BuildProperties.Name.StuntsCacheDir] = cacheDir }).GlobalOptions;
            var cache = StuntCache.Create(options, "v-compact")!;

            var keys = new List<string>();
            for (var i = 0; i < 12; i++)
            {
                var key = "batch-key-" + i;
                keys.Add(key);
                cache.Add(key, new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), "// payload " + i + " " + new string('x', 400)));
            }

            var versionDir = Path.Combine(cacheDir, "v-compact");
            Assert.Equal(12, Directory.GetFiles(versionDir, "*.spack").Length);

            cache.CompactIfNeeded(threshold: 4);
            Assert.Single(Directory.GetFiles(versionDir, "*.spack"));

            StuntCache.ClearMemory();
            var reloaded = StuntCache.Create(options, "v-compact")!;
            var batch = reloaded.GetBatch(keys, default);
            Assert.Equal(keys.Count, batch.Length);
            for (var i = 0; i < keys.Count; i++)
            {
                Assert.NotNull(batch[i]);
                Assert.StartsWith("// payload " + i + " ", batch[i]!.Code);
            }
            Assert.Equal(keys.Count, reloaded.Hits);
            Assert.Equal(0, reloaded.Misses);
        }

        [Fact]
        public void FingerprintsMetadataAndSubstitutedArraysDeterministically()
        {
            var library = Library("ArrayShapes", """
                #nullable enable
                using System.Collections.ObjectModel;

                public class Item { }
                public class ItemCollection : Collection<Item> { }
                public class DirectItemConsumer { public virtual void Use(Item[] items) { } }
                public class NullableItemCollection : Collection<Item?> { }
                public class DirectNullableItemConsumer { public virtual void Use(Item?[] items) { } }
                """);

            const string forward = """
                using Stunts;
                public static class Test
                {
                    public static object[] Create() => new object[]
                    {
                        Stunt.Of<ItemCollection>(),
                        Stunt.Of<DirectItemConsumer>(),
                        Stunt.Of<NullableItemCollection>(),
                        Stunt.Of<DirectNullableItemConsumer>(),
                    };
                }
                """;

            const string reverse = """
                using Stunts;
                public static class Test
                {
                    public static object[] Create() => new object[]
                    {
                        Stunt.Of<DirectNullableItemConsumer>(),
                        Stunt.Of<NullableItemCollection>(),
                        Stunt.Of<DirectItemConsumer>(),
                        Stunt.Of<ItemCollection>(),
                    };
                }
                """;

            var (_, firstCompilation) = Generate(forward, "ArrayOrderFirst", library, nullable: NullableContextOptions.Enable);
            var generator = new StuntGenerator();
            var context = new ProcessorContext(firstCompilation, ParseOptions());
            var targets = new[]
            {
                firstCompilation.GetTypeByMetadataName("ItemCollection")!,
                firstCompilation.GetTypeByMetadataName("DirectItemConsumer")!,
                firstCompilation.GetTypeByMetadataName("NullableItemCollection")!,
                firstCompilation.GetTypeByMetadataName("DirectNullableItemConsumer")!,
            };

            StuntFingerprint CreateFingerprint() => new(context, generator, generator.Processors, generator.NamingConvention, false);
            string Key(StuntFingerprint fp, INamedTypeSymbol type) => fp.Stunt(new[] { type }, true, "Stunts." + type.Name + "Stunt");

            var fpForward = CreateFingerprint();
            var forwardKeys = targets.Select(t => Key(fpForward, t)).ToArray();

            var fpReverse = CreateFingerprint();
            var reverseKeys = targets.AsEnumerable().Reverse().Select(t => Key(fpReverse, t)).Reverse().ToArray();

            for (var i = 0; i < targets.Length; i++)
            {
                var aloneKey = Key(CreateFingerprint(), targets[i]);
                Assert.Equal(aloneKey, forwardKeys[i]);
                Assert.Equal(aloneKey, reverseKeys[i]);
            }

            Assert.Equal(4, MarkEntries());
            Assert.Single(Directory.GetFiles(cacheDir, "*" + StuntCache.PackExtension, SearchOption.AllDirectories));

            var (diagnostics, secondCompilation) = Generate(reverse, "ArrayOrderSecond", library, nullable: NullableContextOptions.Enable);

            Assert.Empty(diagnostics);
            Assert.Empty(secondCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Contains(Marker, Stunt(secondCompilation, "ItemCollectionStunt"));
            Assert.Contains(Marker, Stunt(secondCompilation, "DirectItemConsumerStunt"));
            Assert.Contains(Marker, Stunt(secondCompilation, "NullableItemCollectionStunt"));
            Assert.Contains(Marker, Stunt(secondCompilation, "DirectNullableItemConsumerStunt"));
            Assert.Single(Directory.GetFiles(cacheDir, "*" + StuntCache.PackExtension, SearchOption.AllDirectories));
        }

        static string Calculator(string type) => $$"""
            using Stunts;
            public interface ICalculator { {{type}} Add(int x, int y); }
            public static class Test
            {
                public static int Run()
                {
                    var stunt = Stunt.For<ICalculator>();
                    ICalculator calculator = stunt.ToObject();
                    stunt.AddBehavior((invocation, next) => invocation.CreateValueReturn(({{type}})3));
                    return (int)calculator.Add(1, 2);
                }
            }
            """;

        static string Other(string value) => $$"""

            public static class Other { public static int Value() => {{value}}; }
            """;

        // Appends a marker to every cached source, which only a cache hit can emit.
        int MarkEntries()
        {
            StuntCache.ClearMemory();
            var count = 0;
            foreach (var file in Directory.EnumerateFiles(cacheDir, "*.spack", SearchOption.AllDirectories))
            {
                var entries = StuntCache.ReadAllEntries(file);
                if (entries.Count == 0)
                    continue;

                var updated = new List<KeyValuePair<string, StuntCacheEntry>>(entries.Count);
                foreach (var pair in entries)
                {
                    if (pair.Value.Code is string code)
                    {
                        updated.Add(new KeyValuePair<string, StuntCacheEntry>(
                            pair.Key,
                            new StuntCacheEntry(pair.Value.Flags, pair.Value.Defaults, code + Marker + Environment.NewLine)));
                        count++;
                    }
                    else
                    {
                        updated.Add(pair);
                    }
                }

                StuntCache.RewritePack(file, updated);
            }

            return count;
        }

        static string Stunt(Compilation compilation, string name)
            => compilation.SyntaxTrees
                .Single(tree => tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>().Any(type => type.Identifier.ValueText == name))
                .ToString();

        static int Invoke(Compilation compilation)
            => (int)compilation.Emit(false).GetType("Test")!.GetMethod("Run")!.Invoke(null, null)!;

        static MetadataReference Library(string name, string source)
        {
            var compilation = CSharpCompilation.Create(name,
                new[] { CSharpSyntaxTree.ParseText(source, ParseOptions()) },
                References(),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var stream = new MemoryStream();
            var result = compilation.Emit(stream);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            return MetadataReference.CreateFromImage(stream.ToArray());
        }

        (ImmutableArray<Diagnostic> Diagnostics, Compilation Compilation) Generate(string source, string? assemblyName = null,
            MetadataReference? reference = null, bool aot = false, bool cache = true, StuntGenerator? generator = null,
            LanguageVersion? languageVersion = null, NullableContextOptions? nullable = null, bool? allowUnsafe = null,
            bool? emitCompilerGeneratedFiles = null, bool embedded = true,
            [CallerMemberName] string? test = null)
        {
            var parseOptions = ParseOptions();
            if (languageVersion.HasValue)
                parseOptions = parseOptions.WithLanguageVersion(languageVersion.Value);

            var compilationOptions = CompilerArguments().CompilationOptions
                .WithCryptoKeyFile(null)
                .WithOutputKind(OutputKind.DynamicallyLinkedLibrary);
            if (nullable.HasValue)
                compilationOptions = compilationOptions.WithNullableContextOptions(nullable.Value);
            if (allowUnsafe.HasValue)
                compilationOptions = compilationOptions.WithAllowUnsafe(allowUnsafe.Value);

            var compilation = CSharpCompilation.Create(
                assemblyName ?? test,
                new[]
                {
                    CSharpSyntaxTree.ParseText(source, parseOptions, path: test + ".cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, path: "Stunt.CompiledFactory.cs", encoding: Encoding.UTF8),
                },
                reference == null ? References() : References().Append(reference),
                compilationOptions);

            var properties = new Dictionary<string, string>();
            if (cache)
                properties[BuildProperties.Name.StuntsCacheDir] = cacheDir;
            if (aot)
                properties[BuildProperties.Name.PublishAot] = "true";
            if (emitCompilerGeneratedFiles.HasValue)
                properties[BuildProperties.Name.EmitCompilerGeneratedFiles] = emitCompilerGeneratedFiles.Value ? "true" : "false";
            if (!embedded)
                properties[BuildProperties.Name.EmbedStunts] = "false";

            var optionsProvider = new PropertiesProvider(EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                "*.editorconfig", SearchOption.TopDirectoryOnly)), properties);

            CSharpGeneratorDriver.Create(
                    new ISourceGenerator[] { (generator ?? new StuntGenerator()).AsSourceGenerator() },
                    parseOptions: parseOptions,
                    optionsProvider: optionsProvider)
                .RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

            return (diagnostics.RemoveAll(d => d.Severity is DiagnosticSeverity.Hidden or DiagnosticSeverity.Info), output);
        }

        static CSharpCommandLineArguments CompilerArguments()
            => CSharpCommandLineParser.Default.Parse(File.ReadAllLines("csc.txt"), ThisAssembly.Project.MSBuildProjectDirectory, sdkDirectory: null);

        internal static CSharpParseOptions ParseOptions()
            => ((CSharpParseOptions)CompilerArguments().ParseOptions)
                .WithLanguageVersion(LanguageVersion.Latest)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());

        internal static IEnumerable<MetadataReference> References()
        {
            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));

            return CompilerArguments().MetadataReferences
                .Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib) ?
                    MetadataReference.CreateFromFile(lib) :
                    MetadataReference.CreateFromFile(x.Reference))
                .ToArray();
        }

        sealed class NoopProcessor : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Fixup;
            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }

        // Forces the syntax pipeline without disabling the cache.
        [SyntaxOnlyProcessor]
        sealed class PrepareProcessor : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Prepare;
            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }

        [SyntaxOnlyProcessor]
        sealed class ReplaceReadProcessor : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Fixup;
            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
            {
                var method = syntax.DescendantNodes().OfType<MethodDeclarationSyntax>().Single(m => m.Identifier.ValueText == "Read");
                return syntax.ReplaceNode(method, method.WithBody((BlockSyntax)SyntaxFactory.ParseStatement(
                    "{ /* No MakeGenericMethod() needed. */ return value; }")));
            }
        }

        [SyntaxOnlyProcessor]
        sealed class CommentProcessor : ISyntaxProcessor
        {
            public const string Comment = "SyntaxOnlyProcessorSentinel";

            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
                => ((CompilationUnitSyntax)syntax).AddMembers(
                    SyntaxFactory.ParseMemberDeclaration($"static class {Comment} {{ }}")!);
        }

        [SyntaxOnlyProcessor]
        sealed class ConfiguredProcessor(string name) : IConfiguredSyntaxProcessor
        {
            public string Configuration => name;
            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
                => ((CompilationUnitSyntax)syntax).AddMembers(
                    SyntaxFactory.ParseMemberDeclaration($"static class {name} {{ }}")!);
        }

        [SyntaxOnlyProcessor]
        sealed class ConfiguredMockedProcessor(string tag) : IConfiguredSyntaxProcessor
        {
            public string Configuration => tag;
            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
                => new Visitor(tag).Visit(syntax)!;

            sealed class Visitor(string tag) : CSharpSyntaxRewriter
            {
                public override SyntaxNode? VisitClassDeclaration(ClassDeclarationSyntax node)
                {
                    node = (ClassDeclarationSyntax)base.VisitClassDeclaration(node)!;
                    return node.BaseList == null ? node : Apply(node);
                }

                public override SyntaxNode? VisitRecordDeclaration(RecordDeclarationSyntax node)
                {
                    node = (RecordDeclarationSyntax)base.VisitRecordDeclaration(node)!;
                    return node.BaseList == null ? node : Apply(node);
                }

                TDeclaration Apply<TDeclaration>(TDeclaration node)
                    where TDeclaration : TypeDeclarationSyntax
                {
                    node = (TDeclaration)node.AddBaseListTypes(SyntaxFactory.SimpleBaseType(SyntaxFactory.ParseTypeName("global::CustomSdk.IMocked")));
                    return (TDeclaration)node.AddMembers(SyntaxFactory.PropertyDeclaration(
                            SyntaxFactory.PredefinedType(SyntaxFactory.Token(SyntaxKind.StringKeyword)),
                            SyntaxFactory.Identifier("Tag"))
                        .WithModifiers(SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.PublicKeyword)))
                        .WithExpressionBody(SyntaxFactory.ArrowExpressionClause(
                            SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(tag))))
                        .WithSemicolonToken(SyntaxFactory.Token(SyntaxKind.SemicolonToken)));
                }
            }
        }
    }
}
