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
using Stunts.CodeAnalysis;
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

            // Unchanged generated stunt sources must also be cached so Roslyn does not re-parse them.
            Assert.True(runResult.TrackedSteps.TryGetValue("StuntSources", out var sourceSteps));
            var sourceOutputs = sourceSteps.SelectMany(step => step.Outputs).ToList();
            Assert.NotEmpty(sourceOutputs);
            Assert.All(sourceOutputs, output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
        }

        [Fact]
        public void DirectEmitter_MatchesSyntaxPipelineAcrossComplexShapes()
        {
            const string source = """
                using System;
                using Stunts;

                [AttributeUsage(AttributeTargets.All)]
                public sealed class TagAttribute : Attribute
                {
                    public TagAttribute(string name) => Name = name;
                    public string Name { get; }
                }

                public interface IComplex
                {
                    [Tag("m")]
                    int Add(int x, int y = 2);
                    void OutRef(in int a, ref int b, out int c);
                    ref int GetRef();
                    T Echo<T>(T value) where T : notnull;
                    int SpanLen(ReadOnlySpan<int> values);
                    unsafe int ReadPtr(int* ptr);
                    dynamic EchoDynamic(dynamic value);
                    event EventHandler? Changed;
                    int Many(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8,
                             int a9, int a10, int a11, int a12, int a13, int a14, int a15, int a16, int a17);
                    string DefaultGreet() => "hello";
                    int DefaultSpan(ReadOnlySpan<int> values) => values.Length;
                }

                public interface IHideObjectMembers
                {
                    Type GetType();
                    int GetHashCode();
                    string ToString();
                    bool Equals(object other);
                }

                public abstract class BaseWidget
                {
                    protected BaseWidget(int id) => Id = id;
                    public int Id { get; }
                    public virtual int Compute(int x) => x + Id;
                    public abstract string Label { get; protected set; }
                }

                public record PersonRecord(string Name);

                public delegate int CalcDelegate(int a, ref int b);

                public partial class OuterHost
                {
                    class Secret { public virtual int Value() => 7; }
                    public static object MakeSecret() => Stunt.Of<Secret>();
                }

                public static class Runner
                {
                    public static (int, int, string, int, int) Run()
                    {
                        var complexRef = Stunt.For<IComplex>();
                        IComplex complex = complexRef.ToObject();
                        var greeting = complex.DefaultGreet();
                        complexRef.AddBehavior(new DefaultValueBehavior());
                        var b = 5;
                        complex.OutRef(1, ref b, out var c);
                        var spanResult = complex.SpanLen(stackalloc int[] { 1, 2, 3 });

                        var widgetRef = Stunt.For<BaseWidget>(10).AddBehavior(new DefaultValueBehavior());
                        BaseWidget widget = widgetRef.ToObject();

                        var person = Stunt.Of<PersonRecord>("Ada");
                        var del = Stunt.Of<CalcDelegate>((int x, ref int y) => { y += x; return y; });
                        var d = 3;
                        var delResult = del(4, ref d);

                        var hidden = Stunt.Of<IHideObjectMembers>();
                        var secret = OuterHost.MakeSecret();
                        return (c, spanResult, greeting, widget.Id, delResult + d + (person is IStunt ? 1 : 0) + (secret is IStunt ? 1 : 0) + (hidden is IStunt ? 1 : 0));
                    }
                }
                """;

            var parseOptions = ParseOptions();
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: "Complex.cs", encoding: Encoding.UTF8);
            var compilation = CreateCompilation("DirectParity", parseOptions, tree);

            static (int, int, string, int, int) RunWith(CSharpCompilation comp, CSharpParseOptions opts, StuntGenerator generator)
            {
                CSharpGeneratorDriver.Create(
                    generators: new[] { generator.AsSourceGenerator() },
                    parseOptions: opts,
                    optionsProvider: DefaultOptionsProvider())
                    .RunGeneratorsAndUpdateCompilation(comp, out var updated, out var diagnostics);

                Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
                Assert.Empty(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

                var asm = updated.Emit(false);
                return ((int, int, string, int, int))asm.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!;
            }

            var directResult = RunWith(compilation, parseOptions, new StuntGenerator());
            var astResult = RunWith(compilation, parseOptions, new StuntGenerator().WithProcessor(new NoopProcessor()));

            Assert.Equal(astResult, directResult);
            Assert.Equal((0, 0, "hello", 10, 17), directResult);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GeneratedCalls_InheritSubstitutedClassConstraints(bool syntaxPipeline)
        {
            Assert.True(RunConsumer<bool>(syntaxPipeline, """
                using Xunit;

                public class Entity { }
                public sealed class Derived : Entity { }
                public interface ISet<TEntity> where TEntity : class
                {
                    TDerived Create<TDerived>() where TDerived : class, TEntity;
                    TDerived Find<TDerived>() where TDerived : TEntity;
                }

                public static class Runner
                {
                    public static bool Run()
                    {
                        var expected = new Derived();
                        var stunt = Stunt.For<ISet<Entity>>();
                        ISet<Entity> set = stunt.ToObject();
                        stunt.AddBehavior((call, next) => call.ContractType == typeof(ISet<Entity>)
                            ? call.CreateValueReturn(expected)
                            : next(call));
                        Assert.Same(expected, set.Create<Derived>());
                        Assert.Null(set.GetType().GetMethod("Create"));
                        Assert.NotNull(set.GetType().GetMethod("Find"));

                        // A sealed class cannot even appear on its own as a constraint.
                        Assert.Null(Stunt.Of<ISet<Derived>>().GetType().GetMethod("Find"));
                        Assert.NotNull(Stunt.Of<ISet<IDisposable>>().GetType().GetMethod("Create"));
                        return true;
                    }
                }
                """));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GeneratedCalls_PreserveManagedReferences(bool syntaxPipeline)
        {
            var result = RunConsumer<(int, int, int, int)>(syntaxPipeline, """
                public class Cell
                {
                    public int Data = 1;
                    public virtual ref int Value() => ref Data;
                    public virtual void Change(ref int x, ref int y) { x = 2; y++; }
                    public virtual void Fail(ref int x) { x = 2; throw new InvalidOperationException(); }
                }

                public static class Runner
                {
                    public static (int, int, int, int) Run()
                    {
                        var cell = Stunt.Of<Cell>();
                        ref var value = ref cell.Value();
                        value = 42;
                        var written = cell.Data;
                        cell.Data = 7;
                        var shared = 0;
                        cell.Change(ref shared, ref shared);
                        var changed = 0;
                        try { cell.Fail(ref changed); }
                        catch (InvalidOperationException) { }
                        return (written, value, shared, changed);
                    }
                }
                """);

            Assert.Equal((42, 7, 3, 2), result);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GeneratedCalls_PreserveManagedReferencesAcrossMembersAndTargetBehavior(bool syntaxPipeline)
        {
            var result = RunConsumer<bool>(syntaxPipeline, """
                using Xunit;

                public interface IStore
                {
                    ref int Value();
                    ref int Prop { get; }
                    ref int this[int index] { get; }
                    void Change(ref int x, ref int y);
                    void RefOut(ref int x, out int y);
                    void Fail(ref int x);
                }

                public class Store : IStore
                {
                    public int Calls;
                    public int MethodData = 1;
                    public int PropData = 2;
                    public int[] Items = new[] { 3 };

                    public virtual ref int Value() { Calls++; return ref MethodData; }
                    public virtual ref int Prop { get { Calls++; return ref PropData; } }
                    public virtual ref int this[int index] { get { Calls++; return ref Items[index]; } }
                    public virtual void Change(ref int x, ref int y) { Calls++; x = 2; y++; }
                    public virtual void RefOut(ref int x, out int y) { Calls++; y = 5; x++; }
                    public virtual void Fail(ref int x) { Calls++; x = 2; throw new InvalidOperationException(); }
                }

                public delegate ref int Slot();
                public delegate void Pair(ref int x, ref int y);
                public delegate void Failing(ref int x);

                public static class Runner
                {
                    static void Exercise(IStore proxy, Store backing)
                    {
                        ref var method = ref proxy.Value();
                        ref var property = ref proxy.Prop;
                        ref var item = ref proxy[0];
                        method = 10;
                        property = 20;
                        item = 30;
                        Assert.Equal((10, 20, 30), (backing.MethodData, backing.PropData, backing.Items[0]));
                        backing.MethodData++;
                        backing.PropData++;
                        backing.Items[0]++;
                        Assert.Equal((11, 21, 31), (method, property, item));

                        var shared = 0;
                        proxy.Change(ref shared, ref shared);
                        Assert.Equal(3, shared);
                        proxy.RefOut(ref shared, out shared);
                        Assert.Equal(6, shared);
                        Assert.Throws<InvalidOperationException>(() => proxy.Fail(ref shared));
                        Assert.Equal(2, shared);
                    }

                    static void VerifyRejected(IStore proxy, Store backing)
                    {
                        var count = backing.Calls;
                        Assert.Throws<NotSupportedException>(() => { proxy.Value() = 1; });
                        Assert.Throws<NotSupportedException>(() => { proxy.Prop = 1; });
                        Assert.Throws<NotSupportedException>(() => { proxy[0] = 1; });
                        var shared = 9;
                        Assert.Throws<NotSupportedException>(() => proxy.Change(ref shared, ref shared));
                        Assert.Throws<NotSupportedException>(() => proxy.RefOut(ref shared, out shared));
                        Assert.Equal(9, shared);
                        Assert.Equal(count, backing.Calls);

                        var other = 10;
                        proxy.Change(ref shared, ref other);
                        Assert.Equal((2, 11), (shared, other));
                    }

                    public static bool Run()
                    {
                        var direct = Stunt.Of<Store>();
                        Exercise(direct, direct);
                        var target = new Store();
                        IStore proxy = Stunt.Builder().Forward(target).Build<IStore>();
                        Exercise(proxy, target);
                        Exercise(Stunt.Builder().Forward(target).Build<Store>(), target);

                        Stunt.Get(direct).AddBehavior((call, next) => next(call));
                        VerifyRejected(direct, direct);
                        Stunt.Get(proxy).InsertBehavior(0, (call, next) => next(call));
                        VerifyRejected(proxy, target);

                        var held = new Ref<int>(10);
                        Stunt.Get(proxy).InsertBehavior(0, (call, next) => call.CreateValueReturn(held));
                        proxy.Value() = 20;
                        Assert.Equal(20, held.Value);
                        proxy.Prop = 30;
                        Assert.Equal(30, held.Value);
                        proxy[0] = 40;
                        Assert.Equal(40, held.Value);

                        Slot slot = Stunt.Of<Slot>(() => ref target.MethodData);
                        slot() = 42;
                        Assert.Equal(42, target.MethodData);
                        Stunt.Get(slot).AddBehavior((call, next) => next(call));
                        Assert.Throws<NotSupportedException>(() => { slot() = 22; });
                        Assert.Equal(42, target.MethodData);

                        Pair pair = Stunt.Of<Pair>((ref int x, ref int y) => { x = 2; y++; });
                        var a = 0;
                        pair(ref a, ref a);
                        Assert.Equal(3, a);
                        Stunt.Get(pair).AddBehavior((call, next) => next(call));
                        Assert.Throws<NotSupportedException>(() => pair(ref a, ref a));

                        Failing fail = Stunt.Of<Failing>((ref int x) => { x = 5; throw new InvalidOperationException(); });
                        Assert.Throws<InvalidOperationException>(() => fail(ref a));
                        Assert.Equal(5, a);
                        return true;
                    }
                }
                """);

            Assert.True(result);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GeneratedCalls_ForwardHeldArguments(bool syntaxPipeline)
        {
            var result = RunConsumer<(int, int)>(syntaxPipeline, """
                public interface IReader
                {
                    int Read(in int value);
                    int Read(ReadOnlySpan<char> text);
                }

                public class Reader : IReader
                {
                    public int Read(in int value) => value;
                    public int Read(ReadOnlySpan<char> text) => text.Length;
                }

                public static class Runner
                {
                    public static (int, int) Run()
                    {
                        IReader reader = Stunt.Builder().Forward(new Reader()).Build<IReader>();
                        var value = 7;
                        return (reader.Read(in value), reader.Read("hello".AsSpan()));
                    }
                }
                """);

            Assert.Equal((7, 5), result);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GeneratedCalls_ReadReplacedHoldersInPropertySetters(bool syntaxPipeline)
        {
            var result = RunConsumer<string>(syntaxPipeline, """
                public ref struct Slot { public int Id; }

                public unsafe interface IHeld
                {
                    ReadOnlySpan<char> Text { get; set; }
                    int* Pointer { get; set; }
                }

                public unsafe class Held : IHeld
                {
                    public string RawText = "";
                    public int[] RawNumbers = new int[0];
                    public int RawSlot;
                    public nint RawPointer;

                    public virtual ReadOnlySpan<char> Text { get => RawText; set => RawText = value.ToString(); }
                    public virtual Span<int> Numbers { get => RawNumbers; set => RawNumbers = value.ToArray(); }
                    public virtual Slot Slot { get => default; set => RawSlot = value.Id; }
                    public virtual int* Pointer { get => null; set => RawPointer = (nint)value; }
                }

                // Its constructor runs the overrides of the init accessors.
                public unsafe class InitHeld
                {
                    public string RawText = "";
                    public int RawSlot;
                    public nint RawPointer;

                    public InitHeld()
                    {
                        Text = "original";
                        Slot = new Slot { Id = 1 };
                        Pointer = (int*)1;
                    }

                    public virtual ReadOnlySpan<char> Text { get => RawText; init => RawText = value.ToString(); }
                    public virtual Slot Slot { get => default; init => RawSlot = value.Id; }
                    public virtual int* Pointer { get => null; init => RawPointer = (nint)value; }
                }

                public unsafe interface IDefault
                {
                    static string RawText = "";
                    static nint RawPointer;

                    ReadOnlySpan<char> Text { get => RawText; set => RawText = value.ToString(); }
                    int* Pointer { get => null; set => RawPointer = (nint)value; }
                }

                public static unsafe class Runner
                {
                    static IMethodReturn Replace(IMethodInvocation call, NextHandler next)
                    {
                        var text = "other".AsSpan();
                        var numbers = new Span<int>(new[] { 7, 8 });
                        var slot = new Slot { Id = 5 };
                        call.Arguments.SetValue("value", call.Arguments.GetValue("value") switch
                        {
                            ReadOnlySpanRef<char> => new ReadOnlySpanRef<char>(ref text),
                            SpanRef<int> => new SpanRef<int>(ref numbers),
                            StructRef<Slot> => new StructRef<Slot>(ref slot),
                            _ => (object)new PointerRef((void*)42),
                        });
                        return next(call);
                    }

                    static bool IsSetter(IMethodInvocation call) => call.MethodBase.Name.StartsWith("set_");

                    public static string Run()
                    {
                        Held held = Stunt.For<Held>().AddBehavior(Replace, IsSetter).ToObject();
                        held.Text = "original";
                        held.Numbers = new[] { 1 };
                        held.Slot = new Slot { Id = 1 };
                        held.Pointer = (int*)1;

                        // Another instance, from a class stunt and from an interface one.
                        var classTarget = new Held();
                        Held forwarded = Stunt.For<Held>().AddBehavior(Replace, IsSetter).AddBehavior(new TargetBehavior(classTarget)).ToObject();
                        forwarded.Text = "original";
                        forwarded.Pointer = (int*)1;

                        var interfaceTarget = new Held();
                        IHeld contract = Stunt.For<IHeld>().AddBehavior(Replace, IsSetter).AddBehavior(new TargetBehavior(interfaceTarget)).ToObject();
                        contract.Text = "original";
                        contract.Pointer = (int*)1;

                        IDefault defaults = Stunt.For<IDefault>().AddBehavior(Replace, IsSetter).ToObject();
                        defaults.Text = "original";
                        defaults.Pointer = (int*)1;

                        InitHeld init = Stunt.For<InitHeld>().AddBehavior(Replace, IsSetter).ToObject();

                        return string.Join("; ",
                            $"base {held.RawText} {string.Join(",", held.RawNumbers)} {held.RawSlot} {held.RawPointer}",
                            $"class target {classTarget.RawText} {classTarget.RawPointer}",
                            $"interface target {interfaceTarget.RawText} {interfaceTarget.RawPointer}",
                            $"default {IDefault.RawText} {IDefault.RawPointer}",
                            $"init {init.RawText} {init.RawSlot} {init.RawPointer}");
                    }
                }
                """);

            Assert.Equal("base other 7,8 5 42; class target other 42; interface target other 42; default other 42; init other 5 42", result);
        }

        [Theory]
        [InlineData(false, "withBody")]
        [InlineData(true, "withBody")]
        [InlineData(false, "withoutBody")]
        [InlineData(true, "withoutBody")]
        [InlineData(false, "builder")]
        [InlineData(true, "builder")]
        public void GeneratedCalls_HonorDelegateTarget(bool syntaxPipeline, string setup)
        {
            var result = RunConsumer<int>(syntaxPipeline, $$"""
                public static class Runner
                {
                    public static int Run()
                    {
                        Func<int> target = () => 42;
                        Func<int> withBody = Stunt.For<Func<int>>(() => 1).AddBehavior(new TargetBehavior(target)).ToObject();
                        Func<int> withoutBody = Stunt.For<Func<int>>().AddBehavior(new TargetBehavior(target)).ToObject();
                        Func<int> builder = Stunt.Builder().Forward<Func<int>>(target).Build<Func<int>>();
                        return {{setup}}();
                    }
                }
                """);

            Assert.Equal(42, result);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GeneratedCalls_HonorDelegateTargetAcrossPipelinesAndSignatures(bool syntaxPipeline)
        {
            var result = RunConsumer<bool>(syntaxPipeline, """
                using Xunit;

                public delegate int Transform(int seed, ref int factor, out int total);
                public delegate int ReadIn(in int value);
                public delegate int MeasureText(ReadOnlySpan<char> text);
                public delegate Span<int> SliceSpan(Span<int> data, int start);
                public delegate int Many(int a1, int a2, int a3, int a4, int a5, int a6, int a7, int a8,
                    int a9, int a10, int a11, int a12, int a13, int a14, int a15, int a16, int a17);
                public delegate int CollidingNames(int target, int invocation);
                public delegate dynamic DynEcho(dynamic value);
                public delegate dynamic DynTransform(dynamic seed, ref dynamic state);

                public static class Runner
                {
                    public static bool Run()
                    {
                        // 1. Sole TargetBehavior, intercepted pipelines, builder, and HasImplementation
                        var implCalls = 0;
                        Func<int> impl = () => { implCalls++; return 1; };
                        Func<int> target = () => 42;

                        Func<int> soleWithBody = Stunt.For<Func<int>>(impl).AddBehavior(new TargetBehavior(target)).ToObject();
                        Func<int> soleWithoutBody = Stunt.For<Func<int>>().AddBehavior(new TargetBehavior(target)).ToObject();
                        Func<int> builderSole = Stunt.Builder().Forward<Func<int>>(target).Build<Func<int>>();
                        Assert.Equal(42, soleWithBody());
                        Assert.Equal(42, soleWithoutBody());
                        Assert.Equal(42, builderSole());
                        Assert.Equal(0, implCalls);

                        bool? seenWithBody = null;
                        var recorderWithBody = new RecordingBehavior();
                        Func<int> interceptedWithBody = Stunt.For<Func<int>>(impl)
                            .AddBehavior(recorderWithBody)
                            .AddBehavior((call, next) => { seenWithBody = call.HasImplementation; return next(call); })
                            .AddBehavior(new TargetBehavior(target))
                            .ToObject();
                        Assert.Equal(42, interceptedWithBody());
                        Assert.True(seenWithBody);
                        Assert.Equal(typeof(Func<int>), Assert.Single(recorderWithBody.Invocations).Invocation.ContractType);
                        Assert.Equal(0, implCalls);

                        bool? seenWithoutBody = null;
                        var recorderWithoutBody = new RecordingBehavior();
                        Func<int> interceptedWithoutBody = Stunt.For<Func<int>>()
                            .AddBehavior(recorderWithoutBody)
                            .AddBehavior((call, next) => { seenWithoutBody = call.HasImplementation; return next(call); }, call => !call.MethodBase.IsConstructor)
                            .AddBehavior(new TargetBehavior(target))
                            .ToObject();
                        Assert.Equal(42, interceptedWithoutBody());
                        Assert.False(seenWithoutBody);
                        Assert.Single(recorderWithoutBody.Invocations, i => !i.Invocation.MethodBase.IsConstructor);

                        var builderRecorder = new RecordingBehavior();
                        Func<int> builderIntercepted = Stunt.Builder()
                            .AddBehavior(builderRecorder)
                            .Forward<Func<int>>(target)
                            .Build<Func<int>>();
                        Assert.Equal(42, builderIntercepted());
                        Assert.Single(builderRecorder.Invocations, i => !i.Invocation.MethodBase.IsConstructor);

                        // 2. Argument edits and ref/out write-backs to and from target delegate
                        var transformImplCalls = 0;
                        Transform transformImpl = (int seed, ref int factor, out int total) =>
                        {
                            transformImplCalls++;
                            total = -1;
                            return -1;
                        };
                        Transform transformTarget = (int seed, ref int factor, out int total) =>
                        {
                            total = seed * factor;
                            factor += 10;
                            return total + 1;
                        };

                        foreach (var proxy in new[]
                        {
                            Stunt.For<Transform>(transformImpl).AddBehavior(new TargetBehavior(transformTarget)).ToObject(),
                            Stunt.For<Transform>().AddBehavior(new TargetBehavior(transformTarget)).ToObject(),
                            Stunt.Builder().Forward<Transform>(transformTarget).Build<Transform>(),
                        })
                        {
                            var factor = 5;
                            Assert.Equal(11, proxy(2, ref factor, out var total));
                            Assert.Equal(15, factor);
                            Assert.Equal(10, total);
                        }

                        foreach (var proxy in new[]
                        {
                            Stunt.For<Transform>(transformImpl)
                                .AddBehavior((call, next) =>
                                {
                                    call.Arguments.SetValue("seed", 7);
                                    call.Arguments.SetValue("factor", 3);
                                    return next(call);
                                })
                                .AddBehavior(new TargetBehavior(transformTarget))
                                .ToObject(),
                            Stunt.For<Transform>()
                                .AddBehavior((call, next) =>
                                {
                                    call.Arguments.SetValue("seed", 7);
                                    call.Arguments.SetValue("factor", 3);
                                    return next(call);
                                }, call => !call.MethodBase.IsConstructor)
                                .AddBehavior(new TargetBehavior(transformTarget))
                                .ToObject(),
                        })
                        {
                            var factor = 2;
                            Assert.Equal(22, proxy(1, ref factor, out var total));
                            Assert.Equal(13, factor);
                            Assert.Equal(21, total);
                        }
                        Assert.Equal(0, transformImplCalls);

                        // 3. in parameters, ReadOnlySpan<char>, and returned Span<int> with StructRef invalidation
                        var inImplCalls = 0;
                        ReadIn inImpl = (in int value) => { inImplCalls++; return -1; };
                        ReadIn inTarget = (in int value) => value * 3;
                        var input = 7;
                        Assert.Equal(21, Stunt.For<ReadIn>(inImpl).AddBehavior(new TargetBehavior(inTarget)).ToObject()(in input));
                        Assert.Equal(21, Stunt.For<ReadIn>().AddBehavior(new TargetBehavior(inTarget)).ToObject()(in input));
                        Assert.Equal(21, Stunt.Builder().Forward<ReadIn>(inTarget).Build<ReadIn>()(in input));
                        Assert.Equal(24, Stunt.For<ReadIn>(inImpl)
                            .AddBehavior((call, next) => { call.Arguments.SetValue("value", 8); return next(call); })
                            .AddBehavior(new TargetBehavior(inTarget))
                            .ToObject()(in input));
                        Assert.Equal(24, Stunt.For<ReadIn>()
                            .AddBehavior((call, next) => { call.Arguments.SetValue("value", 8); return next(call); }, call => !call.MethodBase.IsConstructor)
                            .AddBehavior(new TargetBehavior(inTarget))
                            .ToObject()(in input));
                        Assert.Equal(0, inImplCalls);

                        var textImplCalls = 0;
                        MeasureText textImpl = _ => { textImplCalls++; return -1; };
                        MeasureText textTarget = text => text.Length;
                        Assert.Equal(5, Stunt.For<MeasureText>(textImpl).AddBehavior(new TargetBehavior(textTarget)).ToObject()("hello".AsSpan()));
                        Assert.Equal(5, Stunt.For<MeasureText>().AddBehavior(new TargetBehavior(textTarget)).ToObject()("hello".AsSpan()));

                        foreach (var withBody in new[] { true, false })
                        {
                            ReadOnlySpanRef<char>? textHolder = null;
                            var measureRef = withBody ? Stunt.For<MeasureText>(textImpl) : Stunt.For<MeasureText>();
                            MeasureText measure = measureRef
                                .AddBehavior((call, next) =>
                                {
                                    textHolder = (ReadOnlySpanRef<char>)call.Arguments.GetValue("text")!;
                                    Assert.Equal(5, textHolder.Value.Length);
                                    return next(call);
                                }, call => !call.MethodBase.IsConstructor)
                                .AddBehavior(new TargetBehavior(textTarget))
                                .ToObject();
                            Assert.Equal(5, measure("hello".AsSpan()));
                            Assert.Throws<InvalidOperationException>(() => { _ = textHolder!.Value.Length; });
                        }
                        Assert.Equal(0, textImplCalls);

                        var sliceImplCalls = 0;
                        SliceSpan sliceImpl = (_, _) => { sliceImplCalls++; return Span<int>.Empty; };
                        SliceSpan sliceTarget = (data, start) => data[start..];
                        var sourceData = new[] { 4, 5, 6 };

                        foreach (var proxy in new[]
                        {
                            Stunt.For<SliceSpan>(sliceImpl).AddBehavior(new TargetBehavior(sliceTarget)).ToObject(),
                            Stunt.For<SliceSpan>().AddBehavior(new TargetBehavior(sliceTarget)).ToObject(),
                        })
                        {
                            var slice = proxy(sourceData, 1);
                            Assert.Equal(2, slice.Length);
                            Assert.Equal(5, slice[0]);
                            Assert.Equal(6, slice[1]);
                        }

                        foreach (var withBody in new[] { true, false })
                        {
                            SpanRef<int>? argHolder = null;
                            SpanRef<int>? retHolder = null;
                            var sliceRef = withBody ? Stunt.For<SliceSpan>(sliceImpl) : Stunt.For<SliceSpan>();
                            SliceSpan slice = sliceRef
                                .AddBehavior((call, next) =>
                                {
                                    argHolder = (SpanRef<int>)call.Arguments.GetValue("data")!;
                                    Assert.Equal(3, argHolder.Value.Length);
                                    var ret = next(call);
                                    retHolder = (SpanRef<int>)ret.ReturnValue!;
                                    Assert.Equal(2, retHolder.Value.Length);
                                    Assert.Equal(5, retHolder.Value[0]);
                                    return ret;
                                }, call => !call.MethodBase.IsConstructor)
                                .AddBehavior(new TargetBehavior(sliceTarget))
                                .ToObject();
                            var resultSlice = slice(sourceData, 1);
                            Assert.Equal(2, resultSlice.Length);
                            Assert.Equal(5, resultSlice[0]);
                            Assert.Equal(6, resultSlice[1]);
                            Assert.Throws<InvalidOperationException>(() => { _ = argHolder!.Value.Length; });
                            Assert.Throws<InvalidOperationException>(() => { _ = retHolder!.Value.Length; });
                        }
                        Assert.Equal(0, sliceImplCalls);

                        // 4. >16 parameters forward to target delegate (with and without initial implementation)
                        var manyImplCalls = 0;
                        Many manyImpl = (a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14, a15, a16, a17) =>
                        {
                            manyImplCalls++;
                            return -1;
                        };
                        Many manyTarget = (a1, a2, a3, a4, a5, a6, a7, a8, a9, a10, a11, a12, a13, a14, a15, a16, a17)
                            => a1 + a2 + a3 + a4 + a5 + a6 + a7 + a8 + a9 + a10 + a11 + a12 + a13 + a14 + a15 + a16 + a17;

                        foreach (var withBody in new[] { true, false })
                        {
                            Many soleMany = (withBody ? Stunt.For<Many>(manyImpl) : Stunt.For<Many>())
                                .AddBehavior(new TargetBehavior(manyTarget))
                                .ToObject();
                            Assert.Equal(153, soleMany(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17));

                            Many interceptedMany = (withBody ? Stunt.For<Many>(manyImpl) : Stunt.For<Many>())
                                .AddBehavior((call, next) => { call.Arguments.SetValue("a17", 100); return next(call); }, call => !call.MethodBase.IsConstructor)
                                .AddBehavior(new TargetBehavior(manyTarget))
                                .ToObject();
                            Assert.Equal(236, interceptedMany(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17));
                        }
                        Assert.Equal(0, manyImplCalls);

                        // 5. Delegate parameters named (int target, int invocation)
                        var collidingImplCalls = 0;
                        CollidingNames collidingImpl = (_, _) => { collidingImplCalls++; return -1; };
                        CollidingNames collidingTarget = (targetArg, invocationArg) => targetArg * 10 + invocationArg;

                        foreach (var withBody in new[] { true, false })
                        {
                            CollidingNames soleColliding = (withBody ? Stunt.For<CollidingNames>(collidingImpl) : Stunt.For<CollidingNames>())
                                .AddBehavior(new TargetBehavior(collidingTarget))
                                .ToObject();
                            Assert.Equal(34, soleColliding(3, 4));

                            CollidingNames interceptedColliding = (withBody ? Stunt.For<CollidingNames>(collidingImpl) : Stunt.For<CollidingNames>())
                                .AddBehavior((call, next) =>
                                {
                                    call.Arguments.SetValue("target", 5);
                                    call.Arguments.SetValue("invocation", 6);
                                    return next(call);
                                }, call => !call.MethodBase.IsConstructor)
                                .AddBehavior(new TargetBehavior(collidingTarget))
                                .ToObject();
                            Assert.Equal(56, interceptedColliding(3, 4));
                        }
                        Assert.Equal(0, collidingImplCalls);

                        // 6. TargetBehavior(() => null) falls back to implementation or throws NotImplementedException
                        Func<int> nullTargetSoleWithBody = Stunt.For<Func<int>>(() => 7)
                            .AddBehavior(new TargetBehavior(() => null))
                            .ToObject();
                        Assert.Equal(7, nullTargetSoleWithBody());

                        var fallbackRecorder = new RecordingBehavior();
                        Func<int> nullTargetInterceptedWithBody = Stunt.For<Func<int>>(() => 7)
                            .AddBehavior(fallbackRecorder)
                            .AddBehavior(new TargetBehavior(() => null))
                            .ToObject();
                        Assert.Equal(7, nullTargetInterceptedWithBody());
                        Assert.Single(fallbackRecorder.Invocations);

                        Func<int> nullTargetSoleWithoutBody = Stunt.For<Func<int>>()
                            .AddBehavior(new TargetBehavior(() => null))
                            .ToObject();
                        Assert.Throws<NotImplementedException>(() => nullTargetSoleWithoutBody());

                        Func<int> nullTargetInterceptedWithoutBody = Stunt.For<Func<int>>()
                            .AddBehavior(new RecordingBehavior())
                            .AddBehavior(new TargetBehavior(() => null))
                            .ToObject();
                        Assert.Throws<NotImplementedException>(() => nullTargetInterceptedWithoutBody());

                        // 7. Dynamic parameter and return delegates (by-value and ref)
                        DynEcho dynEchoTarget = value => (object)($"{value}!");
                        DynTransform dynTransformTarget = (dynamic seed, ref dynamic state) =>
                        {
                            state = $"{state}:{seed}";
                            return state;
                        };
                        foreach (var withBody in new[] { true, false })
                        {
                            DynEcho dynEcho = (withBody ? Stunt.For<DynEcho>(_ => "wrong") : Stunt.For<DynEcho>())
                                .AddBehavior((call, next) => { call.Arguments.SetValue("value", "ok"); return next(call); }, call => !call.MethodBase.IsConstructor)
                                .AddBehavior(new TargetBehavior(dynEchoTarget))
                                .ToObject();
                            Assert.Equal("ok!", (string)dynEcho("in"));

                            DynTransform dynTransform = (withBody
                                ? Stunt.For<DynTransform>((dynamic s, ref dynamic st) => "wrong")
                                : Stunt.For<DynTransform>())
                                .AddBehavior((call, next) =>
                                {
                                    call.Arguments.SetValue("seed", "next");
                                    return next(call);
                                }, call => !call.MethodBase.IsConstructor)
                                .AddBehavior(new TargetBehavior(dynTransformTarget))
                                .ToObject();
                            dynamic dynState = "start";
                            Assert.Equal("start:next", (string)dynTransform("in", ref dynState));
                            Assert.Equal("start:next", (string)dynState);
                        }

                        return true;
                    }
                }
                """);

            Assert.True(result);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GeneratedCalls_SupportInitAccessors(bool syntaxPipeline)
        {
            Assert.True(RunConsumer<bool>(syntaxPipeline, """
                public interface IEntry { string Name { get; init; } }

                public static class Runner
                {
                    public static bool Run() => Stunt.Of<IEntry>() is IStunt;
                }
                """));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GeneratedCalls_SupportInitAccessorsAcrossShapes(bool syntaxPipeline)
        {
            Assert.True(RunConsumer<bool>(syntaxPipeline, """
                using System.Reflection;
                using System.Runtime.ExceptionServices;
                using Xunit;

                public interface IInitMembers
                {
                    string Name { get; init; }
                    string WriteOnly { init; }
                    string this[int i] { get; init; }
                }

                public class InitMembersTarget : IInitMembers
                {
                    readonly string[] items = new[] { "target" };
                    public string Name { get; init; } = "target";
                    public string WriteOnly { init => LastWriteOnly = value; }
                    public string LastWriteOnly { get; private set; } = "target";
                    public string this[int i]
                    {
                        get => items[i];
                        init => items[i] = value;
                    }
                }

                public interface IDefaultInit
                {
                    string Name { get => "default"; init { } }
                }

                public class DefaultInitTarget : IDefaultInit
                {
                    public string Name { get; init; } = "target";
                }

                public abstract class AbstractEntry
                {
                    public abstract string Name { get; init; }
                }

                public class ConcreteEntry : AbstractEntry
                {
                    public override string Name { get; init; } = "target";
                }

                public class BaseEntry
                {
                    int[] spanStorage = new[] { 0, 0 };
                    string[] items = new[] { "", "" };
                    string name = "";

                    public BaseEntry() : this("seed", "item") { }

                    public BaseEntry(string name, string item)
                    {
                        Name = name;
                        this[0] = item;
                        Numbers = new[] { 1, 2 };
                    }

                    public virtual string Name
                    {
                        get => name;
                        init => name = value;
                    }

                    public virtual string this[int index]
                    {
                        get => items[index];
                        init => items[index] = value;
                    }

                    public virtual Span<int> Numbers
                    {
                        get => spanStorage;
                        init
                        {
                            spanStorage = new int[value.Length];
                            value.CopyTo(spanStorage);
                        }
                    }

                    public string RawName => name;
                    public string RawItem(int index) => items[index];
                    public int[] RawNumbers => spanStorage;
                }

                public static class Runner
                {
                    static void InvokeInit(MethodInfo setter, object instance, params object?[] args)
                    {
                        try
                        {
                            setter.Invoke(instance, args);
                        }
                        catch (TargetInvocationException ex) when (ex.InnerException != null)
                        {
                            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                        }
                    }

                    public static bool Run()
                    {
                        // 1. Interface init property (get; init; and init-only), interface init indexer,
                        //    interface default init implementation, and abstract class init property.
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<IInitMembers>());
                        var defaultInit = Stunt.Of<IDefaultInit>();
                        Assert.IsAssignableFrom<IStunt>(defaultInit);
                        Assert.Equal("default", defaultInit.Name);
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<AbstractEntry>());

                        var nameSetter = typeof(IInitMembers).GetProperty(nameof(IInitMembers.Name))!.SetMethod!;
                        var writeOnlySetter = typeof(IInitMembers).GetProperty(nameof(IInitMembers.WriteOnly))!.SetMethod!;
                        var indexerSetter = typeof(IInitMembers).GetProperty("Item")!.SetMethod!;
                        var defaultInitSetter = typeof(IDefaultInit).GetProperty(nameof(IDefaultInit.Name))!.SetMethod!;
                        var abstractSetter = typeof(AbstractEntry).GetProperty(nameof(AbstractEntry.Name))!.SetMethod!;

                        // Behavior sees HasImplementation == false, can handle the init call,
                        // and call.Invoke(other) throws NotSupportedException.
                        var initTarget = new InitMembersTarget();
                        string? seenName = null;
                        string? seenWriteOnly = null;
                        (int Index, string Value)? seenIndexer = null;
                        bool? nameHasImpl = null;
                        bool? writeOnlyHasImpl = null;
                        bool? indexerHasImpl = null;

                        IInitMembers handledInit = Stunt.For<IInitMembers>()
                            .AddBehavior((call, next) =>
                            {
                                Assert.Throws<NotSupportedException>(() => call.Invoke(initTarget));
                                if (call.MethodBase.Name == "set_Name")
                                {
                                    nameHasImpl = call.HasImplementation;
                                    seenName = (string)call.Arguments.GetValue("value")!;
                                }
                                else if (call.MethodBase.Name == "set_WriteOnly")
                                {
                                    writeOnlyHasImpl = call.HasImplementation;
                                    seenWriteOnly = (string)call.Arguments.GetValue("value")!;
                                }
                                else if (call.MethodBase.Name == "set_Item")
                                {
                                    indexerHasImpl = call.HasImplementation;
                                    seenIndexer = ((int)call.Arguments.GetValue("i")!, (string)call.Arguments.GetValue("value")!);
                                }
                                return call.CreateReturn();
                            }, call => !call.MethodBase.IsConstructor)
                            .ToObject();

                        InvokeInit(nameSetter, handledInit, "alpha");
                        InvokeInit(writeOnlySetter, handledInit, "beta");
                        InvokeInit(indexerSetter, handledInit, 3, "gamma");
                        Assert.False(nameHasImpl);
                        Assert.False(writeOnlyHasImpl);
                        Assert.False(indexerHasImpl);
                        Assert.Equal("alpha", seenName);
                        Assert.Equal("beta", seenWriteOnly);
                        Assert.Equal((3, "gamma"), seenIndexer);

                        // TargetBehavior throws NotSupportedException (both sole and intercepted) and leaves target untouched.
                        foreach (var forwardedInit in new[]
                        {
                            Stunt.For<IInitMembers>().AddBehavior(new TargetBehavior(initTarget)).ToObject(),
                            Stunt.For<IInitMembers>()
                                .AddBehavior((call, next) => next(call))
                                .AddBehavior(new TargetBehavior(initTarget))
                                .ToObject(),
                        })
                        {
                            Assert.Throws<NotSupportedException>(() => InvokeInit(nameSetter, forwardedInit, "x"));
                            Assert.Throws<NotSupportedException>(() => InvokeInit(writeOnlySetter, forwardedInit, "y"));
                            Assert.Throws<NotSupportedException>(() => InvokeInit(indexerSetter, forwardedInit, 0, "z"));
                        }
                        Assert.Equal("target", initTarget.Name);
                        Assert.Equal("target", initTarget.LastWriteOnly);
                        Assert.Equal("target", initTarget[0]);

                        var defaultTarget = new DefaultInitTarget();
                        bool? defaultInitHasImpl = null;
                        string? seenDefaultInit = null;
                        IDefaultInit handledDefault = Stunt.For<IDefaultInit>()
                            .AddBehavior((call, next) =>
                            {
                                Assert.Throws<NotSupportedException>(() => call.Invoke(defaultTarget));
                                defaultInitHasImpl = call.HasImplementation;
                                seenDefaultInit = (string)call.Arguments.GetValue("value")!;
                                return call.CreateReturn();
                            }, call => !call.MethodBase.IsConstructor)
                            .ToObject();
                        InvokeInit(defaultInitSetter, handledDefault, "delta");
                        Assert.False(defaultInitHasImpl);
                        Assert.Equal("delta", seenDefaultInit);

                        IDefaultInit forwardedDefault = Stunt.For<IDefaultInit>().AddBehavior(new TargetBehavior(defaultTarget)).ToObject();
                        Assert.Throws<NotSupportedException>(() => InvokeInit(defaultInitSetter, forwardedDefault, "x"));
                        Assert.Equal("target", defaultTarget.Name);

                        var concreteTarget = new ConcreteEntry();
                        bool? abstractHasImpl = null;
                        string? seenAbstract = null;
                        AbstractEntry handledAbstract = Stunt.For<AbstractEntry>()
                            .AddBehavior((call, next) =>
                            {
                                Assert.Throws<NotSupportedException>(() => call.Invoke(concreteTarget));
                                abstractHasImpl = call.HasImplementation;
                                seenAbstract = (string)call.Arguments.GetValue("value")!;
                                return call.CreateReturn();
                            }, call => !call.MethodBase.IsConstructor)
                            .ToObject();
                        InvokeInit(abstractSetter, handledAbstract, "epsilon");
                        Assert.False(abstractHasImpl);
                        Assert.Equal("epsilon", seenAbstract);

                        AbstractEntry forwardedAbstract = Stunt.For<AbstractEntry>().AddBehavior(new TargetBehavior(concreteTarget)).ToObject();
                        Assert.Throws<NotSupportedException>(() => InvokeInit(abstractSetter, forwardedAbstract, "x"));
                        Assert.Equal("target", concreteTarget.Name);

                        // 2. Virtual base class init property, init indexer, and Span<int> init property.
                        var direct = Stunt.Of<BaseEntry>();
                        Assert.Equal("seed", direct.RawName);
                        Assert.Equal("item", direct.RawItem(0));
                        Assert.Equal(new[] { 1, 2 }, direct.RawNumbers);

                        bool? baseNameHasImpl = null;
                        bool? baseItemHasImpl = null;
                        bool? baseSpanHasImpl = null;
                        SpanRef<int>? capturedSpan = null;
                        BaseEntry edited = Stunt.For<BaseEntry>()
                            .AddBehavior((call, next) =>
                            {
                                if (call.MethodBase.Name == "set_Name")
                                {
                                    baseNameHasImpl = call.HasImplementation;
                                    call.Arguments.SetValue("value", "edited");
                                }
                                else if (call.MethodBase.Name == "set_Item")
                                {
                                    baseItemHasImpl = call.HasImplementation;
                                    call.Arguments.SetValue("index", 1);
                                    call.Arguments.SetValue("value", "edited-item");
                                }
                                else if (call.MethodBase.Name == "set_Numbers")
                                {
                                    baseSpanHasImpl = call.HasImplementation;
                                    capturedSpan = (SpanRef<int>)call.Arguments.GetValue("value")!;
                                    capturedSpan.Value[0] = 9;
                                }
                                return next(call);
                            }, call => !call.MethodBase.IsConstructor)
                            .ToObject();

                        Assert.True(baseNameHasImpl);
                        Assert.True(baseItemHasImpl);
                        Assert.True(baseSpanHasImpl);
                        Assert.Equal("edited", edited.RawName);
                        Assert.Equal("", edited.RawItem(0));
                        Assert.Equal("edited-item", edited.RawItem(1));
                        Assert.Equal(new[] { 9, 2 }, edited.RawNumbers);
                        Assert.Throws<InvalidOperationException>(() => { _ = capturedSpan!.Value.Length; });

                        // Short-circuiting behavior skips base init assignments.
                        BaseEntry skipped = Stunt.For<BaseEntry>()
                            .AddBehavior((call, next) => call.CreateReturn(),
                                call => !call.MethodBase.IsConstructor && call.MethodBase.Name.StartsWith("set_", StringComparison.Ordinal))
                            .ToObject();
                        Assert.Equal("", skipped.RawName);
                        Assert.Equal("", skipped.RawItem(0));
                        Assert.Equal(new[] { 0, 0 }, skipped.RawNumbers);

                        // Forwarding to another BaseEntry throws NotSupportedException and leaves 'other' unmodified.
                        var other = new BaseEntry("other", "other-item");
                        Assert.Throws<NotSupportedException>(() => Stunt.Builder().Forward(other).Build<BaseEntry>());
                        Assert.Equal("other", other.RawName);
                        Assert.Equal("other-item", other.RawItem(0));
                        Assert.Equal(new[] { 1, 2 }, other.RawNumbers);

                        return true;
                    }
                }
                """));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GeneratedCalls_DefaultStructWithRequiredMembers(bool syntaxPipeline)
        {
            Assert.Equal(0, RunConsumer<int>(syntaxPipeline, """
                public struct Dto { public required int Id { get; init; } }
                public interface IQuery { Dto Get(); }

                public static class Runner
                {
                    public static int Run()
                    {
                        IQuery query = Stunt.For<IQuery>().AddBehavior<DefaultValueBehavior>().ToObject();
                        return query.Get().Id;
                    }
                }
                """));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GeneratedCalls_DefaultStructWithRequiredMembersAcrossShapes(bool syntaxPipeline)
        {
            Assert.True(RunConsumer<bool>(syntaxPipeline, """
                using System.Diagnostics.CodeAnalysis;
                using System.Threading.Tasks;
                using Xunit;

                public struct RequiredPropDto
                {
                    public required int Id { get; init; }
                }

                public struct RequiredFieldDto
                {
                    public required int Id;
                }

                public struct UnmarkedDto
                {
                    public required int Id { get; init; }
                    public UnmarkedDto() { Id = 5; }
                }

                public struct MarkedDto
                {
                    public required int Id { get; init; }
                    [SetsRequiredMembers]
                    public MarkedDto() { Id = 99; }
                }

                public struct CustomDto
                {
                    public int Id { get; init; }
                    public CustomDto() { Id = 77; }
                }

                public interface IShapes<T> where T : struct
                {
                    T Get();
                    T Current { get; }
                    bool TryGet(out T value);
                    Task<T> GetTask();
                    ValueTask<T> GetValueTask();
                    T? GetNullable();
                    T[] GetArray();
                    (T, int) GetTuple();
                }

                public static class Runner
                {
                    static void VerifyShapes<T>(IShapes<T> shapes, Func<T> func, Func<T, int> getId, int expectedId)
                        where T : struct
                    {
                        Assert.Equal(expectedId, getId(shapes.Get()));
                        Assert.Equal(expectedId, getId(shapes.Current));
                        Assert.False(shapes.TryGet(out var outValue));
                        Assert.Equal(expectedId, getId(outValue));
                        Assert.Equal(expectedId, getId(shapes.GetTask().GetAwaiter().GetResult()));
                        Assert.Equal(expectedId, getId(shapes.GetValueTask().GetAwaiter().GetResult()));
                        Assert.Null(shapes.GetNullable());
                        Assert.Empty(shapes.GetArray());
                        var (tupleDto, tupleInt) = shapes.GetTuple();
                        Assert.Equal(expectedId, getId(tupleDto));
                        Assert.Equal(0, tupleInt);
                        Assert.Equal(expectedId, getId(func()));
                    }

                    public static bool Run()
                    {
                        // Without DefaultValueBehavior: compilation and materialization succeed for every shape.
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<IShapes<RequiredPropDto>>());
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<IShapes<RequiredFieldDto>>());
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<IShapes<UnmarkedDto>>());
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<IShapes<MarkedDto>>());
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<IShapes<CustomDto>>());
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<Func<RequiredPropDto>>().Target);
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<Func<RequiredFieldDto>>().Target);
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<Func<UnmarkedDto>>().Target);
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<Func<MarkedDto>>().Target);
                        Assert.IsAssignableFrom<IStunt>(Stunt.Of<Func<CustomDto>>().Target);

                        // With DefaultValueBehavior: verify runtime default values across all shapes.
                        VerifyShapes(
                            Stunt.For<IShapes<RequiredPropDto>>().AddBehavior<DefaultValueBehavior>().ToObject(),
                            Stunt.For<Func<RequiredPropDto>>().AddBehavior<DefaultValueBehavior>().ToObject(),
                            x => x.Id,
                            0);
                        VerifyShapes(
                            Stunt.For<IShapes<RequiredFieldDto>>().AddBehavior<DefaultValueBehavior>().ToObject(),
                            Stunt.For<Func<RequiredFieldDto>>().AddBehavior<DefaultValueBehavior>().ToObject(),
                            x => x.Id,
                            0);
                        VerifyShapes(
                            Stunt.For<IShapes<UnmarkedDto>>().AddBehavior<DefaultValueBehavior>().ToObject(),
                            Stunt.For<Func<UnmarkedDto>>().AddBehavior<DefaultValueBehavior>().ToObject(),
                            x => x.Id,
                            System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ? 5 : 0);
                        VerifyShapes(
                            Stunt.For<IShapes<MarkedDto>>().AddBehavior<DefaultValueBehavior>().ToObject(),
                            Stunt.For<Func<MarkedDto>>().AddBehavior<DefaultValueBehavior>().ToObject(),
                            x => x.Id,
                            99);
                        VerifyShapes(
                            Stunt.For<IShapes<CustomDto>>().AddBehavior<DefaultValueBehavior>().ToObject(),
                            Stunt.For<Func<CustomDto>>().AddBehavior<DefaultValueBehavior>().ToObject(),
                            x => x.Id,
                            77);

                        // DefaultValueProvider.Register / Unregister fallback behavior.
                        var provider = new DefaultValueProvider();
                        provider.Register<RequiredPropDto>(() => new RequiredPropDto { Id = 123 });
                        provider.Register<UnmarkedDto>(() => new UnmarkedDto { Id = 123 });
                        provider.Register<MarkedDto>(() => new MarkedDto { Id = 123 });
                        provider.Register<CustomDto>(() => new CustomDto { Id = 123 });

                        IShapes<RequiredPropDto> reqShapes = Stunt.For<IShapes<RequiredPropDto>>().AddBehavior(new DefaultValueBehavior(provider)).ToObject();
                        IShapes<UnmarkedDto> unmarkedShapes = Stunt.For<IShapes<UnmarkedDto>>().AddBehavior(new DefaultValueBehavior(provider)).ToObject();
                        IShapes<MarkedDto> markedShapes = Stunt.For<IShapes<MarkedDto>>().AddBehavior(new DefaultValueBehavior(provider)).ToObject();
                        IShapes<CustomDto> customShapes = Stunt.For<IShapes<CustomDto>>().AddBehavior(new DefaultValueBehavior(provider)).ToObject();

                        Assert.Equal(123, reqShapes.Get().Id);
                        Assert.Equal(123, unmarkedShapes.Get().Id);
                        Assert.Equal(123, markedShapes.Get().Id);
                        Assert.Equal(123, customShapes.Get().Id);

                        Assert.True(provider.Unregister<RequiredPropDto>());
                        Assert.True(provider.Unregister<UnmarkedDto>());
                        Assert.True(provider.Unregister<MarkedDto>());
                        Assert.True(provider.Unregister<CustomDto>());

                        Assert.Equal(0, reqShapes.Get().Id);
                        Assert.Equal(System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported ? 5 : 0, unmarkedShapes.Get().Id);
                        Assert.Equal(99, markedShapes.Get().Id);
                        Assert.Equal(77, customShapes.Get().Id);

                        Assert.True(provider.Unregister(typeof(Array)));
                        Assert.Null(markedShapes.GetArray());
                        Assert.True(provider.Unregister(typeof(Task<>)));
                        Assert.Null(markedShapes.GetTask());
                        Assert.True(provider.Unregister(typeof(ValueTuple<,>)));
                        var (unregisteredTupleDto, unregisteredTupleInt) = markedShapes.GetTuple();
                        Assert.Equal(0, unregisteredTupleDto.Id);
                        Assert.Equal(0, unregisteredTupleInt);

                        return true;
                    }
                }
                """,
                updated =>
                {
                    var generated = string.Join("\n", updated.SyntaxTrees.Select(t => t.ToString()));
                    Assert.Contains("RegisterGenerated<global::RequiredPropDto>(provider => default(global::RequiredPropDto), () => default(global::RequiredPropDto))", generated);
                    Assert.Contains("RegisterGenerated<global::RequiredFieldDto>(provider => default(global::RequiredFieldDto), () => default(global::RequiredFieldDto))", generated);
                    Assert.Contains("RegisterGenerated<global::UnmarkedDto>(provider => default(global::UnmarkedDto), () => default(global::UnmarkedDto))", generated);
                    Assert.Contains("RegisterGenerated<global::MarkedDto>(provider => new global::MarkedDto(), () => new global::MarkedDto())", generated);
                    Assert.Contains("RegisterGenerated<global::CustomDto>(provider => new global::CustomDto(), () => new global::CustomDto())", generated);
                }));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void OverridesInternalPropertyAccessorsOnlyForFriends(bool syntaxPipeline)
        {
            var options = ParseOptions();
            var consumer = CreateCompilation("Friend", options, CSharpSyntaxTree.ParseText("""
                using Stunts;
                public static class Test { public static Widget Create() => Stunt.Of<Widget>(); }
                """, options, path: "Test.cs", encoding: Encoding.UTF8));
            var source = CSharpSyntaxTree.ParseText("""
                [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Friend")]
                public class Widget
                {
                    internal virtual int Offset => -2;
                    internal virtual int Count { get; set; }
                    public virtual int Value { get; internal set; }
                }
                """, options, path: "Library.cs", encoding: Encoding.UTF8);
            var library = CSharpCompilation.Create("Library", new[] { source }, consumer.References, consumer.Options);
            using var stream = new MemoryStream();
            library.Emit(stream).AssertSuccess();
            consumer = consumer.AddReferences(MetadataReference.CreateFromImage(stream.ToArray()));

            INamedTypeSymbol Generate(CSharpCompilation compilation)
                => GenerateConsumer(compilation, options, syntaxPipeline).GetTypeByMetadataName("Stunts.WidgetStunt")!;

            var friend = Generate(consumer);
            var offset = Assert.Single(friend.GetMembers("Offset").OfType<IPropertySymbol>());
            Assert.True(offset.GetMethod?.IsOverride);
            var count = Assert.Single(friend.GetMembers("Count").OfType<IPropertySymbol>());
            Assert.True(count.GetMethod?.IsOverride);
            Assert.True(count.SetMethod?.IsOverride);
            var value = Assert.Single(friend.GetMembers("Value").OfType<IPropertySymbol>());
            Assert.True(value.GetMethod?.IsOverride);
            Assert.Equal(Accessibility.Internal, value.SetMethod?.DeclaredAccessibility);

            var other = Generate(consumer.WithAssemblyName("Other"));
            Assert.Empty(other.GetMembers("Offset"));
            Assert.Empty(other.GetMembers("Count"));
            var readOnly = Assert.Single(other.GetMembers("Value").OfType<IPropertySymbol>());
            Assert.True(readOnly.GetMethod?.IsOverride);
            Assert.Null(readOnly.SetMethod);
        }

        static T RunConsumer<T>(bool syntaxPipeline, string source, Action<Compilation>? inspect = null)
        {
            var options = ParseOptions();
            var tree = CSharpSyntaxTree.ParseText("using System;\nusing Stunts;\n" + source,
                options, path: "Consumer.cs", encoding: Encoding.UTF8);
            var compilation = CreateCompilation("Consumer_" + Guid.NewGuid().ToString("N"), options, tree);
            var updated = GenerateConsumer(compilation, options, syntaxPipeline);
            inspect?.Invoke(updated);
            return (T)updated.Emit(false).GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!;
        }

        static Compilation GenerateConsumer(CSharpCompilation compilation, CSharpParseOptions options, bool syntaxPipeline)
        {
            var generator = new StuntGenerator();
            if (syntaxPipeline)
                generator = generator.WithProcessor(new NoopProcessor());

            CSharpGeneratorDriver.Create(
                generators: new[] { generator.AsSourceGenerator() },
                parseOptions: options,
                optionsProvider: DefaultOptionsProvider())
                .RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Empty(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            return updated;
        }

        [Fact]
        public void MetadataReader_DiscoversReferencedGenericWrapperNames()
        {
            const string libSource = """
                using System.Runtime.CompilerServices;
                using Stunts;

                [assembly: InternalsVisibleTo("FriendConsumer")]

                public interface IItem { int Id { get; } }

                public static class LibFactory
                {
                    [StuntGenerator]
                    public static T MakePublic<T>() where T : class => Stunt.Of<T>();

                    [StuntGenerator]
                    internal static T MakeInternal<T>() where T : class => Stunt.Of<T>();
                }
                """;

            var parseOptions = ParseOptions();
            var libComp = CreateCompilation(
                "WrapperLib",
                parseOptions,
                CSharpSyntaxTree.ParseText(libSource, parseOptions, path: "Lib.cs", encoding: Encoding.UTF8));

            CSharpGeneratorDriver.Create(
                generators: new[] { new StuntGenerator().AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: DefaultOptionsProvider())
                .RunGeneratorsAndUpdateCompilation(libComp, out var updatedLib, out var libDiagnostics);
            Assert.Empty(libDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));

            using var peStream = new MemoryStream();
            var emitResult = updatedLib.Emit(peStream);
            Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
            var libRef = MetadataReference.CreateFromImage(peStream.ToArray());

            const string friendSource = """
                using Stunts;
                public interface IExtra { string Name { get; } }
                public static class Caller
                {
                    public static IItem CallPublic() => LibFactory.MakePublic<IItem>();
                    public static IExtra CallInternal() => LibFactory.MakeInternal<IExtra>();
                }
                """;

            var friendComp = CreateCompilation(
                "FriendConsumer",
                parseOptions,
                CSharpSyntaxTree.ParseText(friendSource, parseOptions, path: "Caller.cs", encoding: Encoding.UTF8))
                .AddReferences(libRef);

            CSharpGeneratorDriver.Create(
                generators: new[] { new StuntGenerator().AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: DefaultOptionsProvider())
                .RunGeneratorsAndUpdateCompilation(friendComp, out var updatedFriend, out var friendDiagnostics);

            Assert.Empty(friendDiagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Empty(updatedFriend.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Contains(updatedFriend.SyntaxTrees, t => t.ToString().Contains("class IItemStunt"));
            Assert.Contains(updatedFriend.SyntaxTrees, t => t.ToString().Contains("class IExtraStunt"));

            const string strangerSource = """
                using Stunts;
                public static class StrangerCaller
                {
                    public static IItem CallPublic() => LibFactory.MakePublic<IItem>();
                }
                """;

            var strangerComp = CreateCompilation(
                "StrangerConsumer",
                parseOptions,
                CSharpSyntaxTree.ParseText(strangerSource, parseOptions, path: "Stranger.cs", encoding: Encoding.UTF8))
                .AddReferences(libRef);

            var closure = StuntClosure.Create(strangerComp, typeof(StuntGeneratorAttribute))!;
            var names = new HashSet<string>(StringComparer.Ordinal);
            closure.AddReferencedGeneratorNames(names);
            Assert.Contains("MakePublic", names);
            Assert.DoesNotContain("MakeInternal", names);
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
                CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, path: "Stunt.CompiledFactory.cs", encoding: Encoding.UTF8),
            };
            sources.AddRange(extraTrees);

            return CSharpCompilation.Create(
                assemblyName,
                sources,
                metadata,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));
        }

        sealed class NoopProcessor : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Fixup;
            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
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
