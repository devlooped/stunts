using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Stunts.CodeAnalysis;
using Stunts.Processors;
using Xunit;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Stunts.UnitTests
{
    public class DirectStuntEmitterTests
    {
        static ImmutableArray<ISyntaxProcessor> StandardProcessors()
            => StuntGenerator.DefaultProcessors.Append<ISyntaxProcessor>(new MemberScaffold()).ToImmutableArray();

        [Fact]
        public void CanEmit_AcceptsStandardBuiltInPipeline()
        {
            var processors = StandardProcessors();

            var result = DirectStuntEmitter.CanEmit(processors, out var defaultImports, out var postFixups);

            Assert.True(result);
            Assert.Contains("Stunts", defaultImports);
            Assert.Contains("System", defaultImports);
            Assert.True(postFixups.IsEmpty);
        }

        [Fact]
        public void CanEmit_AcceptsTrailingSyntaxOnlyFixupProcessorsInOrder()
        {
            var first = new OrderMarkerFixup("First");
            var second = new OrderMarkerFixup("Second");
            var processors = StuntGenerator.DefaultProcessors
                .Concat(new ISyntaxProcessor[] { first, second, new MemberScaffold() })
                .ToImmutableArray();

            var result = DirectStuntEmitter.CanEmit(processors, out var defaultImports, out var postFixups);

            Assert.True(result);
            Assert.Contains("Stunts", defaultImports);
            Assert.Equal(2, postFixups.Length);
            Assert.Same(first, postFixups[0]);
            Assert.Same(second, postFixups[1]);
        }

        [Fact]
        public void CanEmit_MergesAdditionalDefaultImportsProcessors()
        {
            var fixup = new CSharpMockedFixup();
            var processors = StuntGenerator.DefaultProcessors
                .Concat(new ISyntaxProcessor[]
                {
                    new DefaultImports("MockSdk", "MockSdk.Extra"),
                    fixup,
                    new DefaultImports("Another.Namespace"),
                    new MemberScaffold(),
                })
                .ToImmutableArray();

            var result = DirectStuntEmitter.CanEmit(processors, out var defaultImports, out var postFixups);

            Assert.True(result);
            Assert.Contains("Stunts", defaultImports);
            Assert.Contains("MockSdk", defaultImports);
            Assert.Contains("MockSdk.Extra", defaultImports);
            Assert.Contains("Another.Namespace", defaultImports);
            Assert.Single(postFixups);
            Assert.Same(fixup, postFixups[0]);
        }

        [Fact]
        public void CanEmit_RejectsNonSyntaxOnlyAndNonFixupAndMisorderedProcessors()
        {
            // Non-[SyntaxOnlyProcessor] in Fixup phase
            Assert.False(DirectStuntEmitter.CanEmit(
                StandardProcessors().Add(new NonSyntaxOnlyFixup()), out var imports, out var fixups));
            Assert.Empty(imports);
            Assert.True(fixups.IsEmpty);

            // Derived class without [SyntaxOnlyProcessor] (Inherited = false)
            Assert.False(DirectStuntEmitter.CanEmit(
                StandardProcessors().Add(new DerivedWithoutAttributeFixup()), out _, out _));

            // [SyntaxOnlyProcessor] in Prepare, Scaffold, or Rewrite phases
            Assert.False(DirectStuntEmitter.CanEmit(
                StandardProcessors().Add(new SyntaxOnlyPrepareProcessor()), out _, out _));
            Assert.False(DirectStuntEmitter.CanEmit(
                StandardProcessors().Add(new SyntaxOnlyScaffoldProcessor()), out _, out _));
            Assert.False(DirectStuntEmitter.CanEmit(
                StandardProcessors().Add(new SyntaxOnlyRewriteProcessor()), out _, out _));

            // Subclass of DefaultImports (not exact DefaultImports)
            Assert.False(DirectStuntEmitter.CanEmit(
                StandardProcessors().Add(new CustomDefaultImports()), out _, out _));

            // Custom [SyntaxOnlyProcessor] Fixup placed BEFORE a built-in Fixup processor (CSharpGenerated)
            var beforeBuiltInFixup = ImmutableArray.Create<ISyntaxProcessor>(
                new DefaultImports(),
                new MemberScaffold(),
                new CSharpRewrite(),
                new CSharpStunt(),
                new CSharpAot(),
                new CSharpMockedFixup(),
                new CSharpGenerated(),
                new FixupImports(),
                new CSharpFileHeader(),
                new CSharpPragmas());
            Assert.False(DirectStuntEmitter.CanEmit(beforeBuiltInFixup, out imports, out fixups));
            Assert.Empty(imports);
            Assert.True(fixups.IsEmpty);

            // Missing a required built-in processor (MemberScaffold)
            Assert.False(DirectStuntEmitter.CanEmit(
                StuntGenerator.DefaultProcessors.Append<ISyntaxProcessor>(new CSharpMockedFixup()).ToImmutableArray(), out _, out _));

            // Duplicate built-in non-DefaultImports processor
            Assert.False(DirectStuntEmitter.CanEmit(
                StandardProcessors().Add(new CSharpStunt()), out _, out _));
        }

        [Fact]
        public void PostEmitFixup_MatchesSyntaxProcessorDriverAcrossInterfacesClassesRecordsDelegatesNestedAndFallback()
        {
            const string source = """
                using System;
                using Stunts;

                namespace MockSdk
                {
                    public interface IMock
                    {
                        object Object { get; }
                        string Tag { get; }
                    }

                    public interface IMocked
                    {
                        IMock Mock { get; }
                    }

                    public sealed class MockState : IMock
                    {
                        public MockState(object instance) : this(instance, "default") { }
                        public MockState(object instance, string tag) => (Object, Tag) = (instance, tag);
                        public object Object { get; }
                        public string Tag { get; }
                    }
                }

                namespace MockSdk.Extra
                {
                    public static class ExtraMarker { }
                }

                public interface ICalculator
                {
                    int Add(int x, int y);
                    string? Greet(string? name) => "hi " + name;
                }

                public abstract class BaseWidget
                {
                    protected BaseWidget(int id) => Id = id;
                    public int Id { get; }
                    public virtual int Compute(int x) => x + Id;
                }

                public record PersonRecord(string Name)
                {
                    public virtual string Describe() => Name;
                }

                public delegate int CalcDelegate(int x, int y);

                public interface IOverlap
                {
                    int Ping();
                }

                public class OverlapBase : IOverlap
                {
                    public virtual int Ping() => 42;
                }

                public partial class OuterHost
                {
                    class Secret
                    {
                        public virtual int Value() => 7;
                    }

                    public static object MakeSecret() => Stunt.Of<Secret>();
                }

                public static class Runner
                {
                    public static (bool AllMocked, string Tags, int Computed) Run()
                    {
                        var calcRef = Stunt.For<ICalculator>().AddBehavior(new DefaultValueBehavior());
                        ICalculator calc = calcRef.ToObject();
                        var calcMocked = calc as MockSdk.IMocked;
                        var calcMock = calcMocked?.Mock;

                        var widgetRef = Stunt.For<BaseWidget>(10).AddBehavior(new DefaultValueBehavior());
                        BaseWidget widget = widgetRef.ToObject();
                        var widgetMocked = widget as MockSdk.IMocked;
                        widget.GetType().GetMethod("Initialize")!.Invoke(widget, new object[] { new MockSdk.MockState(widget, "custom") });

                        var person = Stunt.Of<PersonRecord>("Ada");
                        var personMocked = person as MockSdk.IMocked;

                        var del = Stunt.Of<CalcDelegate>((x, y) => x + y);
                        var delMocked = del.Target as MockSdk.IMocked;

                        var secret = OuterHost.MakeSecret();
                        var secretMocked = secret as MockSdk.IMocked;

                        var overlap = Stunt.Of<OverlapBase, IOverlap>();
                        var overlapMocked = overlap as MockSdk.IMocked;

                        var allMocked =
                            calcMock != null && ReferenceEquals(calcMock.Object, calc) &&
                            widgetMocked != null && ReferenceEquals(widgetMocked.Mock.Object, widget) &&
                            personMocked != null && ReferenceEquals(personMocked.Mock.Object, person) &&
                            delMocked != null && ReferenceEquals(delMocked.Mock.Object, del.Target) &&
                            secretMocked != null && ReferenceEquals(secretMocked.Mock.Object, secret) &&
                            overlapMocked != null && ReferenceEquals(overlapMocked.Mock.Object, overlap);

                        var tags = string.Join(",",
                            calcMock!.Tag,
                            widgetMocked!.Mock.Tag,
                            personMocked!.Mock.Tag,
                            delMocked!.Mock.Tag,
                            secretMocked!.Mock.Tag,
                            overlapMocked!.Mock.Tag);

                        var computed = calc.Add(1, 2) + widget.Id + del(3, 4) + overlap.Ping();
                        return (allMocked, tags, computed);
                    }
                }
                """;

            var parseOptions = ParseOptions();
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "Mocked.cs", encoding: Encoding.UTF8);
            var compilation = CreateCompilation("DirectPostFixupParity", parseOptions, tree);

            static ((bool AllMocked, string Tags, int Computed) Result, ImmutableArray<GeneratedSourceResult> Sources) RunWith(
                CSharpCompilation comp,
                CSharpParseOptions opts,
                StuntGenerator generator)
            {
                GeneratorDriver driver = CSharpGeneratorDriver.Create(
                    generators: new[] { generator.AsSourceGenerator() },
                    parseOptions: opts,
                    optionsProvider: DefaultOptionsProvider());
                driver = driver.RunGeneratorsAndUpdateCompilation(comp, out var updated, out var diagnostics);

                Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
                var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
                Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

                var asm = updated.Emit(false);
                var result = ((bool AllMocked, string Tags, int Computed))
                    asm.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!;
                return (result, driver.GetRunResult().Results.Single().GeneratedSources);
            }

            var directGenerator = new StuntGenerator()
                .WithProcessor(new DefaultImports("MockSdk.Extra"))
                .WithProcessor(new CSharpMockedFixup());
            var astGenerator = directGenerator.WithProcessor(new NonSyntaxOnlyFixup());

            var (directResult, directSources) = RunWith(compilation, parseOptions, directGenerator);
            var (astResult, _) = RunWith(compilation, parseOptions, astGenerator);

            Assert.Equal(astResult, directResult);
            Assert.True(directResult.AllMocked);
            Assert.Equal("default,custom,default,default,default,default", directResult.Tags);
            Assert.Equal(59, directResult.Computed);

            // Verify generated code formatting: no space after global::, extra DefaultImports present, LF only.
            var calcSource = directSources.Single(s => s.HintName.Contains("ICalculatorStunt")).SourceText.ToString();
            Assert.Contains("global::MockSdk.IMocked", calcSource);
            Assert.DoesNotContain("global:: MockSdk", calcSource);
            Assert.Contains("using MockSdk.Extra;", calcSource);

            var recordSource = directSources.Single(s => s.HintName.Contains("PersonRecordStunt")).SourceText.ToString();
            Assert.Contains("partial record PersonRecordStunt", recordSource);
            Assert.Contains("global::MockSdk.IMocked", recordSource);

            foreach (var generated in directSources)
            {
                var text = generated.SourceText.ToString();
                Assert.Contains('\n', text);
                Assert.DoesNotContain('\r', text);
            }
        }

        [Fact]
        public void DirectAndAstEmitters_ForwardHeldInterfaceAndAbstractSignaturesIdentically()
        {
            const string source = """
                using System;
                using Stunts;

                public ref struct Token
                {
                    public int Value;
                    public Token(int value) => Value = value;
                }

                public unsafe interface IHeldApi
                {
                    int Scale(in int factor);
                    void Read(in int factor, out int doubled);
                    int Sum(Span<int> data);
                    Span<int> Slice(Span<int> data, int start);
                    bool TryConsume(ref Token token, out int value);
                    Span<int> Values { get; set; }
                    int* Advance(int* value, ref int* cursor);
                    int* Cursor { get; set; }
                    dynamic DynamicScale(in int factor);
                }

                public unsafe class HeldImpl : IHeldApi
                {
                    int[] values = new[] { 1, 2 };
                    int* cursor;

                    public int Scale(in int factor) => factor * 3;
                    public void Read(in int factor, out int doubled) => doubled = factor * 2;
                    public int Sum(Span<int> data)
                    {
                        var total = 0;
                        foreach (var item in data)
                            total += item;
                        return total;
                    }
                    public Span<int> Slice(Span<int> data, int start) => data[start..];
                    public bool TryConsume(ref Token token, out int value)
                    {
                        value = token.Value * 10;
                        token = new Token(token.Value + 1);
                        return true;
                    }
                    public Span<int> Values
                    {
                        get => values;
                        set => values = value.ToArray();
                    }
                    public int* Advance(int* value, ref int* cursor)
                    {
                        cursor = value + 1;
                        return value + 2;
                    }
                    public int* Cursor
                    {
                        get => cursor;
                        set => cursor = value;
                    }
                    public dynamic DynamicScale(in int factor) => factor * 5;
                }

                public abstract class AbstractHeld
                {
                    public abstract int Compute(in int value);
                    protected abstract int Secret(in int value);
                    public int CallSecret(in int value) => Secret(in value);
                }

                public class ConcreteHeld : AbstractHeld
                {
                    public override int Compute(in int value) => value + 7;
                    protected override int Secret(in int value) => value + 99;
                }

                public static class Runner
                {
                    public static unsafe (int Scaled, int Doubled, int Sum, int SliceLen, int Consumed, int TokenAfter, int PropLen, int PtrVal, int CursorVal, int Dyn, int Computed, bool ProtectedUnsupported, bool UnhandledThrows, bool HasImplFalse) Run()
                    {
                        var impl = new HeldImpl();
                        bool? hasImpl = null;
                        IHeldApi stunt = Stunt.For<IHeldApi>()
                            .AddBehavior((invocation, next) =>
                            {
                                hasImpl = invocation.HasImplementation;
                                return next(invocation);
                            }, invocation => invocation.MethodBase.Name == nameof(IHeldApi.Scale))
                            .AddBehavior(new TargetBehavior(impl))
                            .ToObject();

                        var factor = 4;
                        var scaled = stunt.Scale(in factor);
                        stunt.Read(in factor, out var doubled);
                        var sum = stunt.Sum(new[] { 2, 3, 4 });
                        var slice = stunt.Slice(new[] { 4, 5, 6 }, 1);
                        var token = new Token(3);
                        stunt.TryConsume(ref token, out var consumed);
                        stunt.Values = new[] { 7, 8, 9 };
                        var propLen = stunt.Values.Length;

                        int* numbers = stackalloc int[] { 10, 20, 30 };
                        int* cursor = null;
                        var ptr = stunt.Advance(numbers, ref cursor);
                        stunt.Cursor = numbers + 1;
                        var cursorVal = *stunt.Cursor;
                        var dyn = (int)stunt.DynamicScale(in factor);

                        AbstractHeld abs = Stunt.For<AbstractHeld>()
                            .AddBehavior(new TargetBehavior(new ConcreteHeld()))
                            .ToObject();
                        var computed = abs.Compute(in factor);

                        var protectedUnsupported = false;
                        try
                        {
                            abs.CallSecret(in factor);
                        }
                        catch (NotSupportedException)
                        {
                            protectedUnsupported = true;
                        }

                        var unhandledThrows = false;
                        IHeldApi unhandled = Stunt.Of<IHeldApi>();
                        try
                        {
                            unhandled.Scale(in factor);
                        }
                        catch (NotImplementedException)
                        {
                            unhandledThrows = true;
                        }

                        return (scaled, doubled, sum, slice.Length, consumed, token.Value, propLen, *ptr, cursorVal, dyn, computed, protectedUnsupported, unhandledThrows, hasImpl == false);
                    }
                }
                """;

            var parseOptions = ParseOptions();
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "HeldForward.cs", encoding: Encoding.UTF8);
            var compilation = CreateCompilation("HeldForwardParity", parseOptions, tree);

            static object RunWith(CSharpCompilation comp, CSharpParseOptions opts, StuntGenerator generator)
            {
                GeneratorDriver driver = CSharpGeneratorDriver.Create(
                    generators: new[] { generator.AsSourceGenerator() },
                    parseOptions: opts,
                    optionsProvider: DefaultOptionsProvider());
                driver = driver.RunGeneratorsAndUpdateCompilation(comp, out var updated, out var diagnostics);

                Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
                Assert.Empty(updated.GetDiagnostics().Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));

                var asm = updated.Emit(false);
                return asm.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!;
            }

            var directResult = RunWith(compilation, parseOptions, new StuntGenerator());
            var astResult = RunWith(compilation, parseOptions, new StuntGenerator().WithProcessor(new NonSyntaxOnlyFixup()));

            Assert.Equal((12, 8, 9, 2, 30, 4, 3, 30, 20, 20, 11, true, true, true), directResult);
            Assert.Equal(directResult, astResult);
        }

        [Fact]
        public void StuntPipeline_UsesDirectEmitWithPostFixupsInOrderAndRecordsProfileTimings()
        {
            const string source = """
                using Stunts;

                public interface ISample
                {
                    int GetValue();
                }

                public static class Caller
                {
                    public static ISample Create() => Stunt.Of<ISample>();
                }
                """;

            var parseOptions = ParseOptions();
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "Sample.cs", encoding: Encoding.UTF8);
            var compilation = CreateCompilation("DirectProfileTest", parseOptions, tree);

            var profilePath = Path.Combine(Path.GetTempPath(), "stunts-profile-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var generator = new StuntGenerator()
                    .WithProcessor(new OrderMarkerFixup("First"))
                    .WithProcessor(new OrderMarkerFixup("Second"));

                var sources = new List<(string HintName, string Text)>();
                var diagnostics = new List<Diagnostic>();
                var profile = GenProfile.Start(profilePath);
                var context = new ProcessorContext(
                    compilation,
                    parseOptions,
                    DefaultOptionsProvider(),
                    addSource: (hint, text) => sources.Add((hint, text.ToString())),
                    reportDiagnostic: diagnostics.Add)
                {
                    NamingConvention = generator.NamingConvention,
                    Profile = profile,
                };

                var discovered = DiscoverNodes(compilation);
                StuntPipeline.Execute(
                    generator,
                    context,
                    discovered,
                    ImmutableArray<DiscoveredProviderNode>.Empty,
                    ImmutableArray<IStuntCandidatesProvider>.Empty);

                Assert.Empty(diagnostics);
                var stuntText = sources.Single(s => s.HintName.Contains("ISampleStunt")).Text;
                var firstIndex = stuntText.IndexOf("Marker_First", StringComparison.Ordinal);
                var secondIndex = stuntText.IndexOf("Marker_Second", StringComparison.Ordinal);
                Assert.True(firstIndex >= 0 && secondIndex > firstIndex, stuntText);

                var report = File.ReadAllText(profilePath);
                Assert.Contains("cpu.DirectEmit=", report);
                Assert.Contains("cpu.PostFixupParse=", report);
                Assert.Contains("cpu.OrderMarkerFixup=", report);
                Assert.Contains("cpu.PostFixupEmit=", report);
                Assert.DoesNotContain("cpu.CSharpRewrite=", report);
                Assert.DoesNotContain("cpu.MemberScaffold=", report);
            }
            finally
            {
                if (File.Exists(profilePath))
                    File.Delete(profilePath);
            }
        }

        [Fact]
        public void StuntPipeline_SkipsPostFixupEmitWhenFixupLeavesTreeUnchanged()
        {
            const string source = """
                using Stunts;

                public interface IUnchanged
                {
                    void Run();
                }

                public static class Caller
                {
                    public static IUnchanged Create() => Stunt.Of<IUnchanged>();
                }
                """;

            var parseOptions = ParseOptions();
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "Unchanged.cs", encoding: Encoding.UTF8);
            var compilation = CreateCompilation("DirectNoopFixupTest", parseOptions, tree);

            var profilePath = Path.Combine(Path.GetTempPath(), "stunts-profile-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var generator = new StuntGenerator().WithProcessor(new NoopSyntaxOnlyFixup());

                var sources = new List<(string HintName, string Text)>();
                var diagnostics = new List<Diagnostic>();
                var context = new ProcessorContext(
                    compilation,
                    parseOptions,
                    DefaultOptionsProvider(),
                    addSource: (hint, text) => sources.Add((hint, text.ToString())),
                    reportDiagnostic: diagnostics.Add)
                {
                    NamingConvention = generator.NamingConvention,
                    Profile = GenProfile.Start(profilePath),
                };

                StuntPipeline.Execute(
                    generator,
                    context,
                    DiscoverNodes(compilation),
                    ImmutableArray<DiscoveredProviderNode>.Empty,
                    ImmutableArray<IStuntCandidatesProvider>.Empty);

                Assert.Empty(diagnostics);
                Assert.Contains(sources, s => s.HintName.Contains("IUnchangedStunt"));

                var report = File.ReadAllText(profilePath);
                Assert.Contains("cpu.DirectEmit=", report);
                Assert.Contains("cpu.PostFixupParse=", report);
                Assert.Contains("cpu.NoopSyntaxOnlyFixup=", report);
                Assert.DoesNotContain("cpu.PostFixupEmit=", report);
            }
            finally
            {
                if (File.Exists(profilePath))
                    File.Delete(profilePath);
            }
        }

        [Fact]
        public void CustomGeneratorWithNamingAndPostEmitFixup_UsesDirectEmitAndFallsBackCleanly()
        {
            const string source = """
                using System;
                using Stunts;
                using Stunts.UnitTests;

                namespace MockSdk
                {
                    public interface IMock
                    {
                        object Object { get; }
                    }

                    public interface IMocked
                    {
                        IMock Mock { get; }
                    }

                    public sealed class MockState : IMock
                    {
                        public MockState(object instance) => Object = instance;
                        public object Object { get; }
                    }

                    public static class MockFactory
                    {
                        static readonly IStuntFactory factory = new CompiledStuntFactory(typeof(FakeGeneratorAttribute));

                        [FakeGenerator]
                        public static T Of<T>(params object[] args)
                            => (T)factory.CreateStunt(typeof(MockFactory).Assembly, typeof(T), Type.EmptyTypes, args);

                        [FakeGenerator]
                        public static T Of<T, T1>(params object[] args)
                            => (T)factory.CreateStunt(typeof(MockFactory).Assembly, typeof(T), new[] { typeof(T1) }, args);
                    }
                }

                public interface IGreeter { string Hello(); }
                public record GreetingRecord(string Text);
                public interface IOverlap { int Ping(); }
                public class OverlapBase : IOverlap { public virtual int Ping() => 9; }

                public static class Runner
                {
                    public static (string GreeterType, string RecordType, string OverlapType, bool AllMocked) Run()
                    {
                        var greeter = MockSdk.MockFactory.Of<IGreeter>();
                        var record = MockSdk.MockFactory.Of<GreetingRecord>("hi");
                        var overlap = MockSdk.MockFactory.Of<OverlapBase, IOverlap>();
                        var allMocked =
                            greeter is MockSdk.IMocked g && ReferenceEquals(g.Mock.Object, greeter) &&
                            record is MockSdk.IMocked r && ReferenceEquals(r.Mock.Object, record) &&
                            overlap is MockSdk.IMocked o && ReferenceEquals(o.Mock.Object, overlap);
                        return (greeter.GetType().FullName!, record.GetType().FullName!, overlap.GetType().FullName!, allMocked);
                    }
                }
                """;

            var parseOptions = ParseOptions();
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "CustomMockGen.cs", encoding: Encoding.UTF8);
            var compilation = CreateCompilation("CustomMockGenTest", parseOptions, tree)
                .AddReferences(MetadataReference.CreateFromFile(typeof(FakeGeneratorAttribute).Assembly.Location));

            var generator = new StuntGenerator(
                    new FakeNamingConvention(),
                    typeof(FakeGeneratorAttribute),
                    StuntGenerator.DefaultProcessors)
                .WithProcessor(new CSharpMockedFixup());

            // Verify via StuntPipeline + GenProfile that direct-emitted stunts use DirectEmit
            // while OverlapBase+IOverlap falls back to SyntaxProcessorDriver with CSharpMockedFixup.
            var profilePath = Path.Combine(Path.GetTempPath(), "stunts-profile-" + Guid.NewGuid().ToString("N") + ".txt");
            try
            {
                var sources = new List<(string HintName, string Text)>();
                var diagnostics = new List<Diagnostic>();
                var context = new ProcessorContext(
                    compilation,
                    parseOptions,
                    DefaultOptionsProvider(),
                    addSource: (hint, text) => sources.Add((hint, text.ToString())),
                    reportDiagnostic: diagnostics.Add)
                {
                    NamingConvention = generator.NamingConvention,
                    Profile = GenProfile.Start(profilePath),
                };

                StuntPipeline.Execute(
                    generator,
                    context,
                    DiscoverNodes(compilation),
                    ImmutableArray<DiscoveredProviderNode>.Empty,
                    ImmutableArray<IStuntCandidatesProvider>.Empty);

                Assert.Empty(diagnostics);
                var report = File.ReadAllText(profilePath);
                Assert.Contains("cpu.DirectEmit=", report);
                Assert.Contains("cpu.PostFixupParse=", report);
                Assert.Contains("cpu.CSharpMockedFixup=", report);
                Assert.Contains("cpu.PostFixupEmit=", report);
                // OverlapBase + IOverlap triggers fallback to SyntaxProcessorDriver
                Assert.Contains("cpu.CSharpRewrite=", report);

                var updated = compilation.AddSyntaxTrees(sources.Select(s =>
                    CSharpSyntaxTree.ParseText(s.Text, parseOptions, path: s.HintName, encoding: Encoding.UTF8)));
                var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
                Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

                var asm = updated.Emit(false);
                var result = ((string GreeterType, string RecordType, string OverlapType, bool AllMocked))
                    asm.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!;

                Assert.Equal("Fakes.IGreeterFake", result.GreeterType);
                Assert.Equal("Fakes.GreetingRecordFake", result.RecordType);
                Assert.Equal("Fakes.OverlapBaseIOverlapFake", result.OverlapType);
                Assert.True(result.AllMocked);
            }
            finally
            {
                if (File.Exists(profilePath))
                    File.Delete(profilePath);
            }
        }

        [Fact]
        public void EmitPreservingTrivia_ProducesValidCSharpForSynthesizedNodesAndTrickyTokens()
        {
            const string baseCode = """
                // <auto-generated>
                #nullable enable
                using System;
                namespace Sample
                {
                    partial class SampleStunt : object, IFormattable
                    {
                        readonly int existing;
                        public string ToString(string? format, IFormatProvider? formatProvider) => "";
                    }
                }
                """;

            var parseOptions = ParseOptions();
            var unit = (CompilationUnitSyntax)CSharpSyntaxTree.ParseText(baseCode, parseOptions).GetRoot();

            // Add a using directive, a leading single-line comment without trailing newline,
            // a base interface, a field inserted before the first member, and a method with
            // global::, escaped identifiers, nullable types, ?., ??=, ! ==, and as int? ?? 1.
            var nullCheck = BinaryExpression(
                SyntaxKind.EqualsExpression,
                PostfixUnaryExpression(SyntaxKind.SuppressNullableWarningExpression, IdentifierName("@object")),
                LiteralExpression(SyntaxKind.NullLiteralExpression));
            var nullableCoalesce = BinaryExpression(
                SyntaxKind.CoalesceExpression,
                BinaryExpression(
                    SyntaxKind.AsExpression,
                    CastExpression(
                        NullableType(PredefinedType(Token(SyntaxKind.ObjectKeyword))),
                        IdentifierName("@object")),
                    NullableType(PredefinedType(Token(SyntaxKind.IntKeyword)))),
                LiteralExpression(SyntaxKind.NumericLiteralExpression, Literal(1)));
            var coalesceAssign = AssignmentExpression(
                SyntaxKind.CoalesceAssignmentExpression,
                IdentifierName("@object"),
                ConditionalAccessExpression(
                    IdentifierName("@object"),
                    InvocationExpression(MemberBindingExpression(IdentifierName("ToString")))));

            var method = MethodDeclaration(
                    NullableType(PredefinedType(Token(SyntaxKind.StringKeyword))),
                    Identifier("Check"))
                .WithModifiers(TokenList(Token(SyntaxKind.PublicKeyword)))
                .WithParameterList(ParameterList(SeparatedList(new[]
                {
                    Parameter(Identifier("@object")).WithType(NullableType(PredefinedType(Token(SyntaxKind.StringKeyword)))),
                    Parameter(Identifier("@int")).WithType(NullableType(PredefinedType(Token(SyntaxKind.IntKeyword)))),
                })))
                .WithBody(Block(
                    LocalDeclarationStatement(
                        VariableDeclaration(IdentifierName("var"))
                            .WithVariables(SingletonSeparatedList(
                                VariableDeclarator(Identifier("a")).WithInitializer(EqualsValueClause(nullCheck))))),
                    LocalDeclarationStatement(
                        VariableDeclaration(IdentifierName("var"))
                            .WithVariables(SingletonSeparatedList(
                                VariableDeclarator(Identifier("b")).WithInitializer(EqualsValueClause(nullableCoalesce))))),
                    ExpressionStatement(coalesceAssign),
                    ReturnStatement(IdentifierName("@object"))))
                .WithLeadingTrivia(Comment("// synthesized method without trailing newline"));

            var cls = unit.DescendantNodes().OfType<ClassDeclarationSyntax>().Single();
            var updatedCls = cls.InsertNodesBefore(cls.Members.First(), new MemberDeclarationSyntax[]
            {
                FieldDeclaration(
                    VariableDeclaration(
                        PredefinedType(Token(SyntaxKind.IntKeyword)),
                        SingletonSeparatedList(VariableDeclarator(Identifier("@class")))))
                    .WithModifiers(TokenList(Token(SyntaxKind.PrivateKeyword))),
            });
            updatedCls = (ClassDeclarationSyntax)updatedCls.AddBaseListTypes(SimpleBaseType(
                QualifiedName(
                    AliasQualifiedName(
                        IdentifierName(Token(SyntaxKind.GlobalKeyword)),
                        IdentifierName("System")),
                    IdentifierName("IDisposable"))));
            updatedCls = updatedCls.AddMembers(
                MethodDeclaration(PredefinedType(Token(SyntaxKind.VoidKeyword)), Identifier("Dispose"))
                    .WithModifiers(TokenList(Token(SyntaxKind.PublicKeyword)))
                    .WithBody(Block()),
                method);

            var rewritten = unit
                .ReplaceNode(cls, updatedCls)
                .AddUsings(UsingDirective(ParseName("System.Text")));

            var emitted = SyntaxText.EmitPreservingTrivia(rewritten);

            Assert.DoesNotContain('\r', emitted);
            Assert.Contains("global::System.IDisposable", emitted);
            Assert.DoesNotContain("global:: System", emitted);
            Assert.Contains("private int @class;", emitted);
            Assert.Contains("// synthesized method without trailing newline\n", emitted);

            var syntaxTree = CSharpSyntaxTree.ParseText(emitted, parseOptions);
            var compilation = CreateCompilation("EmitPreservingTriviaTest", parseOptions, syntaxTree);
            var errors = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())) + "\n\n" + emitted);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AotAsyncAndTupleDefaultRegistrations_AvoidCS8619WithNullableEnabled(bool astFallback)
        {
            const string source = """
                using System.Threading.Tasks;
                using Stunts;

                public interface IAsyncDefaults
                {
                    Task<string> GetStringAsync();
                    Task<string?> GetNullableStringAsync();
                    Task<int> GetIntAsync();
                    Task<int?> GetNullableIntAsync();
                    ValueTask<string> GetValueStringAsync();
                    ValueTask<int> GetValueIntAsync();
                    (string Name, int Count) GetTuple();
                    Task<(string Name, int Count)> GetTupleAsync();
                    System.Collections.Generic.IAsyncEnumerable<string?> OpenStream();
                }

                public static class Consumer
                {
                    public static IAsyncDefaults Create() => Stunt.Of<IAsyncDefaults>();
                }
                """;

            var parseOptions = ParseOptions();
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "AsyncDefaults.cs", encoding: Encoding.UTF8);
            var baseCompilation = CreateCompilation("AotNullable_" + (astFallback ? "Ast" : "Direct"), parseOptions, tree);
            var options = baseCompilation.Options
                .WithNullableContextOptions(NullableContextOptions.Enable)
                .WithSpecificDiagnosticOptions(baseCompilation.Options.SpecificDiagnosticOptions.SetItem("CS8619", ReportDiagnostic.Error));
            var compilation = baseCompilation.WithOptions(options);

            var generator = new StuntGenerator();
            if (astFallback)
                generator = generator.WithProcessor(new NonSyntaxOnlyFixup());

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: new[] { generator.AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: DefaultOptionsProvider());
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var generatorDiagnostics);

            Assert.Empty(generatorDiagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));

            var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

            // Verify CS8619 is not even reported as a suppressed diagnostic on the generated AOT registrations.
            var withSuppressed = updated.WithOptions(((CSharpCompilationOptions)updated.Options).WithReportSuppressedDiagnostics(true));
            var cs8619 = withSuppressed.GetDiagnostics().Where(d => d.Id == "CS8619").ToArray();
            Assert.True(cs8619.Length == 0, string.Join(Environment.NewLine, cs8619.Select(e => e.ToString())));

            var stuntSource = driver.GetRunResult().Results.Single().GeneratedSources
                .Single(s => s.HintName.Contains("IAsyncDefaultsStunt"))
                .SourceText.ToString();
            Assert.Contains("CS8619", stuntSource);
            Assert.Contains("global::System.Threading.Tasks.Task.FromResult<string>(provider.GetDefault<string>()!)", stuntSource);
            Assert.Contains("global::System.Threading.Tasks.Task.FromResult<int>(provider.GetDefault<int>())", stuntSource);
            Assert.Contains("global::System.Threading.Tasks.Task.FromResult<int?>(provider.GetDefault<int?>())", stuntSource);
            Assert.Contains("new global::System.Threading.Tasks.ValueTask<string>(provider.GetDefault<string>()!)", stuntSource);
            Assert.Contains("new global::System.Threading.Tasks.ValueTask<int>(provider.GetDefault<int>())", stuntSource);
            Assert.Contains("new global::System.ValueTuple<string, int>(provider.GetDefault<string>()!, provider.GetDefault<int>())", stuntSource);
            Assert.Contains("global::Stunts.AsyncRegistry.RegisterStream<string>()", stuntSource);
            Assert.Contains("global::Stunts.DefaultValueProvider.RegisterGenerated<global::System.Collections.Generic.IAsyncEnumerable<string>>(", stuntSource);
            Assert.Contains("global::Stunts.AsyncRegistry.EmptyStream<string>()", stuntSource);
        }

        [Fact]
        public void DirectEmitter_SkipsStaticConstructorForBuiltInValueTypesAndNullables()
        {
            const string source = """
                using System;
                using System.Threading;
                using Stunts;

                public interface IBuiltInOnly
                {
                    bool Flag();
                    int Count();
                    long Total();
                    double Ratio();
                    decimal Amount();
                    DateTime When();
                    Guid Id();
                    TimeSpan Duration();
                    DateTimeOffset Stamp();
                    CancellationToken Token();
                    int? Optional();
                    string? Name();
                    void Ping();
                }

                public static class Host
                {
                    public static IBuiltInOnly Make() => Stunt.Of<IBuiltInOnly>();
                }
                """;

            var parseOptions = ParseOptions();
            var compilation = CreateCompilation(
                "BuiltInAotSkip_" + Guid.NewGuid().ToString("N"),
                parseOptions,
                CSharpSyntaxTree.ParseText(source, parseOptions, path: "BuiltIn.cs", encoding: Encoding.UTF8));

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: new[] { new StuntGenerator().AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: DefaultOptionsProvider());
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

            var stuntSource = driver.GetRunResult().Results.Single().GeneratedSources
                .Single(s => s.HintName.Contains("IBuiltInOnlyStunt"))
                .SourceText.ToString();
            Assert.DoesNotContain("static IBuiltInOnlyStunt()", stuntSource);
            Assert.DoesNotContain("DefaultValueProvider.RegisterGenerated", stuntSource);
        }

        [Fact]
        public void NonPublicAbstractInterfaceMembers_EmitExplicitlyAndDispatch_OnBothPaths()
        {
            const string consumerName = "FriendConsumerAssembly";
            var friendSource = $$"""
                #nullable enable
                using System;
                using System.Runtime.CompilerServices;

                [assembly: InternalsVisibleTo("{{consumerName}}")]

                namespace FriendContracts
                {
                    internal sealed class SecretToken
                    {
                        public int Value { get; init; }
                    }

                    public interface ITransition
                    {
                        string Name { get; }
                        internal int Apply(object target, object? oldValue, object? newValue);
                        internal SecretToken Transform(SecretToken token);
                        protected internal string Format(int count);
                        internal event EventHandler? Completed;
                    }

                    public class Control
                    {
                        public virtual string Tag => "control";
                    }

                    public interface ILogicalRoot
                    {
                        bool IsAttached { get; }
                    }

                    public interface IHasTag
                    {
                        string Tag { get; }
                    }

                    public interface IPresentationSource
                    {
                        internal int PointToScreen(int point);
                        internal int PointToClient(int point);
                    }

                    public interface IWithDefaultAndInternal
                    {
                        internal int Apply(int value);
                        int Run(int value) => value + 1;
                    }

                    internal sealed class TransitionImpl : ITransition
                    {
                        public string Name => "real";
                        int ITransition.Apply(object target, object? oldValue, object? newValue) => 100;
                        SecretToken ITransition.Transform(SecretToken token) => new SecretToken { Value = token.Value + 5 };
                        string ITransition.Format(int count) => "real:" + count;
                        event EventHandler? ITransition.Completed { add { } remove { } }
                    }

                    internal sealed class PresentationImpl : Control, ILogicalRoot, IPresentationSource
                    {
                        public bool IsAttached => true;
                        int IPresentationSource.PointToScreen(int point) => point + 50;
                        int IPresentationSource.PointToClient(int point) => point - 50;
                    }
                }
                """;

            var consumerSource = """
                #nullable enable
                using System;
                using System.Collections.Generic;
                using FriendContracts;
                using Stunts;

                public static class Runner
                {
                    public static (int Applied, int Transformed, string Formatted, int EventCalls, string Name, int ForwardedApply, int ForwardedToken, string ForwardedFormat, int Screen, int Client, string BaseTag, bool Attached, int ForwardedScreen, int OverlapScreen, int DefaultRun, int DefaultApplied) Run()
                    {
                        var calls = new List<string>();
                        var transitionRef = Stunt.For<ITransition>().AddBehavior(
                            (invocation, next) =>
                            {
                                if (invocation.ContractType != typeof(ITransition))
                                    throw new InvalidOperationException("Unexpected contract: " + invocation.ContractType);
                                calls.Add($"{invocation.ContractType?.Name}.{invocation.MethodBase.Name}");
                                return invocation.MethodBase.Name switch
                                {
                                    "get_Name" => invocation.CreateValueReturn("stunt"),
                                    var n when n.EndsWith("Apply", StringComparison.Ordinal) => invocation.CreateValueReturn(42),
                                    var n when n.EndsWith("Transform", StringComparison.Ordinal) =>
                                        invocation.CreateValueReturn(new SecretToken { Value = invocation.Arguments.Get<SecretToken>(0).Value * 2 }),
                                    var n when n.EndsWith("Format", StringComparison.Ordinal) =>
                                        invocation.CreateValueReturn("fmt:" + invocation.Arguments.Get<int>(0)),
                                    var n when n.EndsWith("add_Completed", StringComparison.Ordinal) || n.EndsWith("remove_Completed", StringComparison.Ordinal) =>
                                        invocation.CreateReturn(),
                                    _ => next(invocation),
                                };
                            },
                            AppliesTo.ExcludingConstructors);
                        ITransition transition = transitionRef.ToObject();
                        var applied = transition.Apply(new object(), "a", "b");
                        var transformed = transition.Transform(new SecretToken { Value = 7 }).Value;
                        var formatted = transition.Format(3);
                        EventHandler handler = (_, _) => { };
                        transition.Completed += handler;
                        transition.Completed -= handler;
                        var name = transition.Name;

                        var forwardedRef = Stunt.For<ITransition>().AddBehavior(new TargetBehavior(new TransitionImpl()));
                        ITransition forwarded = forwardedRef.ToObject();
                        var forwardedApply = forwarded.Apply(new object(), null, null);
                        var forwardedToken = forwarded.Transform(new SecretToken { Value = 10 }).Value;
                        var forwardedFormat = forwarded.Format(9);

                        var controlRef = Stunt.For<Control, ILogicalRoot, IPresentationSource>().AddBehavior(
                            (invocation, next) =>
                            {
                                if (invocation.MethodBase.Name.EndsWith("PointToScreen", StringComparison.Ordinal))
                                {
                                    if (invocation.ContractType != typeof(IPresentationSource))
                                        throw new InvalidOperationException("Unexpected contract: " + invocation.ContractType);
                                    return invocation.CreateValueReturn(invocation.Arguments.Get<int>(0) + 10);
                                }
                                if (invocation.MethodBase.Name.EndsWith("PointToClient", StringComparison.Ordinal))
                                {
                                    if (invocation.ContractType != typeof(IPresentationSource))
                                        throw new InvalidOperationException("Unexpected contract: " + invocation.ContractType);
                                    return invocation.CreateValueReturn(invocation.Arguments.Get<int>(0) - 10);
                                }
                                return invocation.MethodBase.Name == "get_IsAttached"
                                    ? invocation.CreateValueReturn(true)
                                    : next(invocation);
                            },
                            _ => true);
                        var control = controlRef.ToObject();
                        var presentation = (IPresentationSource)control;
                        var logical = (ILogicalRoot)control;
                        var screen = presentation.PointToScreen(5);
                        var client = presentation.PointToClient(25);
                        var baseTag = control.Tag;
                        var attached = logical.IsAttached;

                        var forwardedControl = Stunt.For<Control, ILogicalRoot, IPresentationSource>()
                            .AddBehavior(new TargetBehavior(new PresentationImpl()))
                            .ToObject();
                        var forwardedScreen = ((IPresentationSource)forwardedControl).PointToScreen(7);

                        var overlapRef = Stunt.For<Control, IHasTag, IPresentationSource>().AddBehavior(
                            (invocation, next) => invocation.MethodBase.Name.EndsWith("PointToScreen", StringComparison.Ordinal)
                                ? invocation.CreateValueReturn(invocation.Arguments.Get<int>(0) + 100)
                                : next(invocation),
                            _ => true);
                        var overlapScreen = ((IPresentationSource)overlapRef.ToObject()).PointToScreen(1);

                        var dimRef = Stunt.For<IWithDefaultAndInternal>().AddBehavior(
                            (invocation, next) => invocation.MethodBase.Name.EndsWith("Apply", StringComparison.Ordinal)
                                ? invocation.CreateValueReturn(invocation.Arguments.Get<int>(0) * 3)
                                : next(invocation),
                            _ => true);
                        IWithDefaultAndInternal dim = dimRef.ToObject();
                        var defaultRun = dim.Run(4);
                        var defaultApplied = dim.Apply(4);

                        return (applied, transformed, formatted, calls.Count, name,
                            forwardedApply, forwardedToken, forwardedFormat,
                            screen, client, baseTag, attached, forwardedScreen, overlapScreen, defaultRun, defaultApplied);
                    }
                }
                """;

            var parseOptions = ParseOptions();
            var friendTree = CSharpSyntaxTree.ParseText(friendSource, parseOptions, path: "FriendContracts.cs", encoding: Encoding.UTF8);
            var args = CompilerArguments();
            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));
            var baseReferences = args.MetadataReferences
                .Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib)
                    ? MetadataReference.CreateFromFile(lib)
                    : MetadataReference.CreateFromFile(x.Reference))
                .ToArray();

            var friendCompilation = CSharpCompilation.Create(
                "FriendContracts",
                new[] { friendTree },
                baseReferences,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));
            using var friendStream = new MemoryStream();
            var friendEmit = friendCompilation.Emit(friendStream);
            Assert.True(friendEmit.Success, string.Join(Environment.NewLine, friendEmit.Diagnostics));
            var friendBytes = friendStream.ToArray();
            var friendRef = MetadataReference.CreateFromImage(friendBytes);

            var consumerTree = CSharpSyntaxTree.ParseText(consumerSource, parseOptions, path: "Consumer.cs", encoding: Encoding.UTF8);
            var consumerCompilation = CSharpCompilation.Create(
                consumerName,
                new[]
                {
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, path: "Stunt.CompiledFactory.cs", encoding: Encoding.UTF8),
                    consumerTree,
                },
                baseReferences.Append(friendRef),
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

            var expected = (42, 14, "fmt:3", 6, "stunt", 100, 15, "real:9", 15, 15, "control", true, 57, 101, 5, 12);

            foreach (var generator in new[]
            {
                new StuntGenerator(),
                new StuntGenerator().WithProcessor(new NonSyntaxOnlyFixup()),
            })
            {
                GeneratorDriver driver = CSharpGeneratorDriver.Create(
                    generators: new[] { generator.AsSourceGenerator() },
                    parseOptions: parseOptions,
                    optionsProvider: DefaultOptionsProvider());
                driver = driver.RunGeneratorsAndUpdateCompilation(consumerCompilation, out var updated, out var diagnostics);

                Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
                var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
                Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

                var sources = driver.GetRunResult().Results.Single().GeneratedSources;
                var transitionSource = sources.Single(s => s.HintName.Contains("ITransitionStunt")).SourceText.ToString();
                Assert.Contains("global::FriendContracts.ITransition.Apply(", transitionSource);
                Assert.Contains("global::FriendContracts.ITransition.Transform(", transitionSource);
                Assert.Contains("global::FriendContracts.ITransition.Format(", transitionSource);
                Assert.Contains("global::FriendContracts.ITransition.Completed", transitionSource);
                Assert.DoesNotContain("internal int Apply(", transitionSource);
                Assert.DoesNotContain("protected internal string Format(", transitionSource);

                var controlSource = sources.Single(s => s.HintName.Contains("ControlILogicalRootIPresentationSourceStunt")).SourceText.ToString();
                Assert.Contains("global::FriendContracts.IPresentationSource.PointToScreen(", controlSource);
                Assert.Contains("global::FriendContracts.IPresentationSource.PointToClient(", controlSource);
                Assert.DoesNotContain("internal int PointToScreen(", controlSource);
                Assert.DoesNotContain("internal int PointToClient(", controlSource);

                var defaultSource = sources.Single(s => s.HintName.Contains("DefaultIWithDefaultAndInternal")).SourceText.ToString();
                Assert.Contains("global::FriendContracts.IWithDefaultAndInternal.Apply(", defaultSource);
                Assert.DoesNotContain("internal int Apply(", defaultSource);

                using var consumerStream = new MemoryStream();
                var consumerEmit = updated.Emit(consumerStream);
                Assert.True(consumerEmit.Success, string.Join(Environment.NewLine, consumerEmit.Diagnostics));

                var alc = new System.Runtime.Loader.AssemblyLoadContext(null, isCollectible: true);
                try
                {
                    using var fms = new MemoryStream(friendBytes);
                    alc.LoadFromStream(fms);
                    consumerStream.Position = 0;
                    var asm = alc.LoadFromStream(consumerStream);
                    var actual = asm.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null);
                    Assert.Equal(expected, actual);
                }
                finally
                {
                    alc.Unload();
                }
            }
        }

        static ImmutableArray<DiscoveredTree> DiscoverNodes(Compilation compilation)
        {
            var builder = ImmutableArray.CreateBuilder<DiscoveredTree>();
            foreach (var tree in compilation.SyntaxTrees)
            {
                if (tree.GetRoot() is CompilationUnitSyntax unit)
                {
                    var discovered = StuntDiscovery.DiscoverTree(unit, hasRegistrationAttribute: true, default);
                    if (!discovered.IsEmpty)
                        builder.Add(discovered);
                }
            }

            return builder.ToImmutable();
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
                CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, path: "Stunt.CompiledFactory.cs", encoding: Encoding.UTF8),
            };
            sources.AddRange(extraTrees);

            return CSharpCompilation.Create(
                assemblyName,
                sources,
                metadata,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));
        }

        [SyntaxOnlyProcessor]
        sealed class CSharpMockedFixup : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
                => new Visitor().Visit(syntax)!;

            sealed class Visitor : CSharpSyntaxRewriter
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

                static TDeclaration Apply<TDeclaration>(TDeclaration node)
                    where TDeclaration : TypeDeclarationSyntax
                {
                    NameSyntax mockSdk = AliasQualifiedName(
                        IdentifierName(Token(SyntaxKind.GlobalKeyword)),
                        IdentifierName("MockSdk"));
                    var iMocked = QualifiedName(mockSdk, IdentifierName("IMocked"));
                    var iMock = QualifiedName(mockSdk, IdentifierName("IMock"));
                    var mockState = QualifiedName(mockSdk, IdentifierName("MockState"));

                    var mockField = FieldDeclaration(
                        VariableDeclaration(
                            NullableType(iMock),
                            SingletonSeparatedList(VariableDeclarator(Identifier("mock")))))
                        .WithModifiers(TokenList(Token(SyntaxKind.PrivateKeyword)));

                    var mockProperty = PropertyDeclaration(iMock, Identifier("Mock"))
                        .WithExplicitInterfaceSpecifier(ExplicitInterfaceSpecifier(iMocked))
                        .WithExpressionBody(
                            ArrowExpressionClause(
                                AssignmentExpression(
                                    SyntaxKind.CoalesceAssignmentExpression,
                                    IdentifierName("mock"),
                                    ObjectCreationExpression(mockState)
                                        .WithArgumentList(ArgumentList(SingletonSeparatedList(Argument(ThisExpression())))))))
                        .WithSemicolonToken(Token(SyntaxKind.SemicolonToken));

                    var initMethod = MethodDeclaration(
                            PredefinedType(Token(SyntaxKind.VoidKeyword)),
                            Identifier("Initialize"))
                        .WithModifiers(TokenList(Token(SyntaxKind.PublicKeyword)))
                        .WithParameterList(ParameterList(SingletonSeparatedList(
                            Parameter(Identifier("mock")).WithType(iMock))))
                        .WithBody(Block(
                            ExpressionStatement(
                                AssignmentExpression(
                                    SyntaxKind.SimpleAssignmentExpression,
                                    MemberAccessExpression(
                                        SyntaxKind.SimpleMemberAccessExpression,
                                        ThisExpression(),
                                        IdentifierName("mock")),
                                    IdentifierName("mock")))));

                    node = (TDeclaration)node.AddBaseListTypes(SimpleBaseType(iMocked));
                    return (TDeclaration)node.AddMembers(mockField, mockProperty, initMethod);
                }
            }
        }

        [SyntaxOnlyProcessor]
        class OrderMarkerFixup(string name) : IConfiguredSyntaxProcessor
        {
            public string Configuration => name;

            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
                => ((CompilationUnitSyntax)syntax).AddMembers(
                    ClassDeclaration("Marker_" + name)
                        .WithModifiers(TokenList(Token(SyntaxKind.StaticKeyword))));
        }

        sealed class DerivedWithoutAttributeFixup : OrderMarkerFixup
        {
            public DerivedWithoutAttributeFixup() : base("Derived") { }
        }

        [SyntaxOnlyProcessor]
        sealed class NoopSyntaxOnlyFixup : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }

        sealed class NonSyntaxOnlyFixup : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }

        [SyntaxOnlyProcessor]
        sealed class SyntaxOnlyPrepareProcessor : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Prepare;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }

        [SyntaxOnlyProcessor]
        sealed class SyntaxOnlyScaffoldProcessor : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Scaffold;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }

        [SyntaxOnlyProcessor]
        sealed class SyntaxOnlyRewriteProcessor : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Rewrite;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }

        sealed class CustomDefaultImports : DefaultImports
        {
            public CustomDefaultImports() : base("Custom.Ns") { }
        }
    }
}
