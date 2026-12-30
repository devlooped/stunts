using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Stunts.CodeAnalysis;
using Xunit;

namespace Stunts.UnitTests
{
    public class StuntDiscoveryTests
    {
        [Fact]
        public void SpeculativeResolution_ResolvesStaticCallsInMethodsWithUnresolvedErrors()
        {
            const string source = """
                using System;
                using Stunts;

                public interface IFoo { int Value(); }
                public interface IBar { string Name { get; } }
                public interface IBaz { void Execute(); }

                public static class BrokenCaller
                {
                    public static void Run()
                    {
                        var foo = Stunt.Of<IFoo>();
                        foo.UnresolvedExtensionMethod(123);
                        UndefinedType.DoesNotExist();
                        var bar = Stunt.Of<IBar, IDisposable>(MissingArg);
                        var baz = Stunt.For<IBaz>();
                        baz.AnotherUnresolvedCall();
                    }
                }
                """;

            var (diagnostics, output) = RunGenerator(source);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IFooStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IBarIDisposableStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IBazStunt"));
        }

        [Fact]
        public void SpeculativeResolution_SkipsShadowedReceivers()
        {
            const string source = """
                using System;
                using Stunts;

                public interface ILocalShadow { }
                public interface IParamShadow { }
                public interface IPropShadow { }
                public interface IFieldShadow { }
                public interface IInheritedShadow { }
                public interface IPrimaryCtorShadow { }
                public interface IForEachShadow { }
                public interface ICatchShadow { }
                public interface IPatternShadow { }
                public interface IOutVarShadow { }
                public interface IDeconstructShadow { }
                public interface ILambdaShadow { }
                public interface IValueShadow { }
                public interface IGenericParamShadow { }
                public interface IGenericReceiverShadow { }
                public interface IMockShadow { }
                public interface IRealStunt { }

                public interface IStaticOf
                {
                    static virtual T Of<T>() => default!;
                }

                public class FakeStunt
                {
                    public T Of<T>() => default!;
                }

                public class FakeMock
                {
                    public T Of<T>() => default!;
                }

                public static class Mock
                {
                    [StuntGenerator]
                    public static T Of<T>() => Stunt.Of<T>();
                }

                public class FakeStuntException : Exception
                {
                    public T Of<T>() => default!;
                }

                public static class value
                {
                    [StuntGenerator]
                    public static T Of<T>() => Stunt.Of<T>();
                }

                public class BaseWithShadow
                {
                    protected FakeStunt Stunt { get; } = new();
                }

                public class DerivedShadow : BaseWithShadow
                {
                    public IInheritedShadow Run() => Stunt.Of<IInheritedShadow>();
                }

                public class PropShadowHost
                {
                    FakeStunt Stunt { get; } = new();
                    public IPropShadow Run() => Stunt.Of<IPropShadow>();
                    public IPropShadow RunGeneric<T>() => Stunt.Of<IPropShadow>();
                }

                public class FieldShadowHost
                {
                    readonly FakeStunt Stunt = new();
                    public IFieldShadow Run() => Stunt.Of<IFieldShadow>();
                }

                public class PrimaryCtorShadowHost(FakeStunt Stunt)
                {
                    public IPrimaryCtorShadow Run() => Stunt.Of<IPrimaryCtorShadow>();
                }

                public class SetterValueShadowHost
                {
                    public FakeStunt Prop
                    {
                        set => _ = value.Of<IValueShadow>();
                    }
                }

                public class GenericTypeParamShadowHost
                {
                    public static void Run<Stunt>() where Stunt : FakeStunt, new()
                    {
                        _ = new Stunt().Of<IGenericParamShadow>();
                    }

                    public static void RunStatic<Stunt>() where Stunt : IStaticOf
                    {
                        _ = Stunt.Of<IGenericReceiverShadow>();
                    }
                }

                public class MockShadowHost(FakeMock Mock)
                {
                    public IMockShadow Run() => Mock.Of<IMockShadow>();
                }

                public static class MemberShadows
                {
                    static bool TryGet(out FakeStunt result)
                    {
                        result = new FakeStunt();
                        return true;
                    }

                    static (FakeStunt First, int Second) Pair() => (new FakeStunt(), 1);

                    public static void Local()
                    {
                        var Stunt = new FakeStunt();
                        _ = Stunt.Of<ILocalShadow>();
                    }

                    public static void Param(FakeStunt Stunt)
                        => _ = Stunt.Of<IParamShadow>();

                    public static void ForEach(FakeStunt[] items)
                    {
                        foreach (var Stunt in items)
                            _ = Stunt.Of<IForEachShadow>();
                    }

                    public static void Catch()
                    {
                        try { }
                        catch (FakeStuntException Stunt)
                        {
                            _ = Stunt.Of<ICatchShadow>();
                        }
                    }

                    public static void Pattern(object obj)
                    {
                        if (obj is FakeStunt Stunt)
                            _ = Stunt.Of<IPatternShadow>();
                    }

                    public static void OutVar()
                    {
                        if (TryGet(out var Stunt))
                            _ = Stunt.Of<IOutVarShadow>();
                    }

                    public static void Deconstruct()
                    {
                        var (Stunt, _) = Pair();
                        _ = Stunt.Of<IDeconstructShadow>();
                    }

                    public static void Lambda()
                    {
                        Action<FakeStunt> action = Stunt => _ = Stunt.Of<ILambdaShadow>();
                        action(new FakeStunt());
                    }

                    public static IRealStunt Real() => Stunt.Of<IRealStunt>();
                }
                """;

            var (diagnostics, output) = RunGenerator(source);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IRealStuntStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.ILocalShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IParamShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IPropShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IFieldShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IInheritedShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IPrimaryCtorShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IForEachShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.ICatchShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IPatternShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IOutVarShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IDeconstructShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.ILambdaShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IValueShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IGenericParamShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IGenericReceiverShadowStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IMockShadowStunt"));
        }

        [Fact]
        public void SpeculativeResolution_HandlesLocalFunctionShadowAndParallelBatch()
        {
            var interfaces = string.Join(Environment.NewLine, Enumerable.Range(0, 40).Select(i => $"public interface IBatch{i} {{ int Get{i}(); }}"));
            var calls = string.Join(Environment.NewLine, Enumerable.Range(0, 40).Select(i =>
                $"public static IBatch{i} Create{i}() => Stunt.Of<IBatch{i}>();"));
            var crossCalls = string.Join(Environment.NewLine, Enumerable.Range(0, 10).Select(i =>
                $"public static object Cross{i}() => OtherFactory.Of<IBatch{i}>();"));

            var source = $$"""
                using Stunts;

                {{interfaces}}
                public interface ILocalFunctionShadow { }

                public static class OtherFactory
                {
                    public static T Of<T>() => default!;
                }

                public static class LocalFuncShadowHost
                {
                    public static void Run()
                    {
                        void Stunt() { }
                        Stunt();
                        _ = Stunt.Of<ILocalFunctionShadow>();
                    }
                }

                public static class ParallelBatchHost
                {
                    {{calls}}
                    {{crossCalls}}
                }
                """;

            var (diagnostics, output) = RunGenerator(source);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Null(output.GetTypeByMetadataName("Stunts.ILocalFunctionShadowStunt"));
            for (var i = 0; i < 40; i++)
                Assert.NotNull(output.GetTypeByMetadataName($"Stunts.IBatch{i}Stunt"));
        }

        [Fact]
        public void SpeculativeResolution_IgnoresCrossGeneratorStaticCalls()
        {
            const string source = """
                using System;
                using Stunts;
                using Stunts.UnitTests;

                public interface ICrossOne { int A(); }
                public interface ICrossTwo { int B(); }
                public interface IStuntOnly { int C(); }

                public static class MockLike
                {
                    [FakeGenerator]
                    public static T Of<T>(params object[] args) => default!;
                }

                public static class TestSuite
                {
                    public static void MockTest()
                    {
                        var one = MockLike.Of<ICrossOne>();
                        one.UnresolvedTypedSetup(x => x.A());
                        var two = MockLike.Of<ICrossTwo>(MissingValue);
                    }

                    public static IStuntOnly StuntTest() => Stunt.Of<IStuntOnly>();
                }
                """;

            var (stuntDiags, stuntOutput) = RunGenerator(source);
            Assert.Empty(stuntDiags.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.NotNull(stuntOutput.GetTypeByMetadataName("Stunts.IStuntOnlyStunt"));
            Assert.Null(stuntOutput.GetTypeByMetadataName("Stunts.ICrossOneStunt"));
            Assert.Null(stuntOutput.GetTypeByMetadataName("Stunts.ICrossTwoStunt"));

            var fakeGenerator = new StuntGenerator()
                .WithNamingConvention(new FakeNamingConvention())
                .WithGeneratorAttribute(typeof(FakeGeneratorAttribute));

            var (fakeDiags, fakeOutput) = RunGenerator(source, generator: fakeGenerator);
            Assert.Empty(fakeDiags.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.NotNull(fakeOutput.GetTypeByMetadataName("Fakes.ICrossOneFake"));
            Assert.NotNull(fakeOutput.GetTypeByMetadataName("Fakes.ICrossTwoFake"));
            Assert.Null(fakeOutput.GetTypeByMetadataName("Fakes.IStuntOnlyFake"));
        }

        [Fact]
        public void SpeculativeResolution_HandlesGenericMethodAndTypeParameters()
        {
            const string source = """
                using System.Collections.Generic;
                using Stunts;

                // Outer interface with the same name as the generic method type parameter `T`.
                public interface T { }
                public interface IFoo { int Value(); }
                public interface IBar { string Name { get; } }

                public static class GenericMethodHost
                {
                    public static void Run<T>()
                    {
                        _ = Stunt.Of<T>();
                        _ = Stunt.Of<IList<T>>();
                        _ = Stunt.Of<IFoo>();
                    }
                }

                public class GenericTypeHost<T>
                {
                    public void Run()
                    {
                        _ = Stunt.Of<T>();
                        _ = Stunt.Of<IList<T>>();
                        _ = Stunt.Of<IBar>();
                    }
                }
                """;

            var (diagnostics, output) = RunGenerator(source);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IFooStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IBarStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.TStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.System.Collections.Generic.IListOfTStunt"));
        }

        [Fact]
        public void SpeculativeResolution_ResolvesNestedTypesAliasesAndGlobal()
        {
            const string source = """
                using System;
                using S = Stunts.Stunt;
                using Ns = Stunts;
                using AliasTarget = Aliased.ITarget;

                namespace Aliased
                {
                    public interface ITarget { int Id { get; } }
                }

                public interface IAliasReceiver { }
                public interface INsAliasReceiver { }
                public interface IGlobalTarget { }

                public partial class OuterBase
                {
                    protected class ProtectedNested { public virtual int P() => 1; }
                }

                public partial class OuterDerived : OuterBase
                {
                    class PrivateNested { public virtual int Q() => 2; }

                    public static object MakePrivate() => Stunts.Stunt.Of<PrivateNested>();
                    public static object MakeProtected() => Stunts.Stunt.Of<ProtectedNested>();
                    public static IAliasReceiver MakeAlias() => S.Of<IAliasReceiver>();
                    public static INsAliasReceiver MakeNsAlias() => Ns.Stunt.Of<INsAliasReceiver>();
                    public static AliasTarget MakeAliasedArg() => Stunts.Stunt.Of<AliasTarget>();

                    public static IGlobalTarget MakeGlobalDespiteShadowLocals()
                    {
                        var Stunts = new object();
                        var Stunt = new object();
                        _ = (Stunts, Stunt);
                        return global::Stunts.Stunt.Of<global::IGlobalTarget>();
                    }
                }
                """;

            var (diagnostics, output) = RunGenerator(source);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            var assembly = output.Emit(false);
            var derived = assembly.GetType("OuterDerived")!;
            Assert.IsAssignableFrom<IStunt>(derived.GetMethod("MakePrivate")!.Invoke(null, null));
            Assert.IsAssignableFrom<IStunt>(derived.GetMethod("MakeProtected")!.Invoke(null, null));
            Assert.IsAssignableFrom<IStunt>(derived.GetMethod("MakeAlias")!.Invoke(null, null));
            Assert.IsAssignableFrom<IStunt>(derived.GetMethod("MakeNsAlias")!.Invoke(null, null));
            Assert.IsAssignableFrom<IStunt>(derived.GetMethod("MakeAliasedArg")!.Invoke(null, null));
            Assert.IsAssignableFrom<IStunt>(derived.GetMethod("MakeGlobalDespiteShadowLocals")!.Invoke(null, null));
        }

        [Fact]
        public void SpeculativeResolution_HandlesStaticWrappersInheritedAndMixedOverloads()
        {
            const string source = """
                using System;
                using System.Collections.Generic;
                using Stunts;

                public interface IMixedGen { }
                public interface IMixedNonGen { }

                public class BaseFactory
                {
                    [StuntGenerator]
                    public static IList<T> Inherited<T>() => Stunt.Of<IList<T>>();
                }

                public class Factory : BaseFactory
                {
                    [StuntGenerator]
                    public static IDictionary<string, T> MakeMap<T>() => Stunt.Of<IDictionary<string, T>>();

                    [StuntGenerator]
                    public static IList<T> MakeList<T>() => Stunt.Of<IList<T>>();

                    [StuntGenerator]
                    public static IList<T> MakeList<T>(int capacity) => Stunt.Of<IList<T>>();

                    [StuntGenerator]
                    public static T Mixed<T>() => Stunt.Of<T>();

                    public static T Mixed<T>(int nonGenerator) => default!;

                    [StuntGenerator]
                    public static IList<T> Divergent<T>() => Stunt.Of<IList<T>>();

                    [StuntGenerator]
                    public static ISet<T> Divergent<T>(int chooseSet) => Stunt.Of<ISet<T>>();
                }

                public static class Caller
                {
                    public static IDictionary<string, int> Map() => Factory.MakeMap<int>();
                    public static IList<string> ListA() => Factory.MakeList<string>();
                    public static IList<Guid> ListB() => Factory.MakeList<Guid>(10);
                    public static IList<long> Inherited() => Factory.Inherited<long>();
                    public static IMixedGen MixedGen() => Factory.Mixed<IMixedGen>();
                    public static IMixedNonGen MixedNonGen() => Factory.Mixed<IMixedNonGen>(42);
                    public static IList<short> DivList() => Factory.Divergent<short>();
                    public static ISet<byte> DivSet() => Factory.Divergent<byte>(1);
                }
                """;

            var (diagnostics, output) = RunGenerator(source);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IMixedGenStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.IMixedNonGenStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.System.Collections.Generic.IListOfInt16Stunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.System.Collections.Generic.ISetOfInt16Stunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.System.Collections.Generic.ISetOfByteStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.System.Collections.Generic.IListOfByteStunt"));

            var assembly = output.Emit(false);
            var caller = assembly.GetType("Caller")!;
            Assert.IsAssignableFrom<IDictionary<string, int>>(caller.GetMethod("Map")!.Invoke(null, null));
            Assert.IsAssignableFrom<IList<string>>(caller.GetMethod("ListA")!.Invoke(null, null));
            Assert.IsAssignableFrom<IList<Guid>>(caller.GetMethod("ListB")!.Invoke(null, null));
            Assert.IsAssignableFrom<IList<long>>(caller.GetMethod("Inherited")!.Invoke(null, null));
            var mixedGen = caller.GetMethod("MixedGen")!.Invoke(null, null);
            Assert.IsAssignableFrom(assembly.GetType("IMixedGen")!, mixedGen);
            Assert.IsAssignableFrom<IStunt>(mixedGen);
            Assert.Null(caller.GetMethod("MixedNonGen")!.Invoke(null, null));
            Assert.IsAssignableFrom<IList<short>>(caller.GetMethod("DivList")!.Invoke(null, null));
            Assert.IsAssignableFrom<ISet<byte>>(caller.GetMethod("DivSet")!.Invoke(null, null));
        }

        [Fact]
        public void SpeculativeResolution_FallsBackForUsingStaticInstanceBuilderLocalFunctionsAndInitializers()
        {
            const string source = """
                using Stunts;
                using static Stunts.Stunt;

                public interface IUsingStatic { }
                public interface IBuilderLocal { }
                public interface IBuilderField { }
                public interface IBuilderChained { }
                public interface IGenericLocal { }
                public interface ILocalFuncParamShadow { }
                public interface IInferred { }
                public interface IFieldInit { }
                public interface IPropInit { }
                public interface IBracelessRecord { }

                public class FakeStunt { public T Of<T>() => default!; }

                public record RecordBase(object Value);
                public record BracelessDerived() : RecordBase(Stunt.Of<IBracelessRecord>());

                public static class InferredFactory
                {
                    [StuntGenerator]
                    public static T Make<T>(T prototype) => Stunt.Of<T>();
                }

                public class Caller
                {
                    static readonly IFieldInit Field = Stunt.Of<IFieldInit>();
                    readonly StuntBuilder builderField = Stunt.Builder();

                    public static IPropInit Prop => Stunt.Of<IPropInit>();

                    public void Run()
                    {
                        _ = Of<IUsingStatic>();

                        var builder = Stunt.Builder();
                        _ = builder.Build<IBuilderLocal>();
                        _ = builderField.Build<IBuilderField>();
                        _ = Stunt.Builder().Build<IBuilderChained>();
                        _ = InferredFactory.Make(default(IInferred)!);
                        _ = new BracelessDerived();
                        _ = Field;

                        LocalGeneric<int>();
                        LocalShadow(new FakeStunt());

                        static void LocalGeneric<T>()
                        {
                            _ = Stunt.Of<T>();
                            _ = Stunt.Of<IGenericLocal>();
                        }

                        static void LocalShadow(FakeStunt Stunt)
                        {
                            _ = Stunt.Of<ILocalFuncParamShadow>();
                        }
                    }
                }
                """;

            var (diagnostics, output) = RunGenerator(source);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IUsingStaticStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IBuilderLocalStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IBuilderFieldStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IBuilderChainedStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IGenericLocalStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IInferredStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IFieldInitStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IPropInitStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IBracelessRecordStunt"));
            Assert.Null(output.GetTypeByMetadataName("Stunts.ILocalFuncParamShadowStunt"));
        }

        [Fact]
        public void SpeculativeResolution_FallsBackForTopLevelStatements()
        {
            const string source = """
                using Stunts;

                var top = Stunt.Of<ITopLevel>();
                var inClass = Helper.Create();
                _ = (top, inClass);

                public interface ITopLevel { }
                public interface IInClass { }

                public static class Helper
                {
                    public static IInClass Create() => Stunt.Of<IInClass>();
                }
                """;

            var (diagnostics, output) = RunGenerator(source, outputKind: OutputKind.ConsoleApplication);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.ITopLevelStunt"));
            Assert.NotNull(output.GetTypeByMetadataName("Stunts.IInClassStunt"));
        }

        [Fact]
        public void Discovery_SkipsSemanticModelsForUnrelatedFilesAndEmptyGeneratorNames()
        {
            var parseOptions = ParseOptions();
            var helperTree = CSharpSyntaxTree.ParseText("""
                using System.Runtime.CompilerServices;
                public static class AttributedHelper
                {
                    [MethodImpl(MethodImplOptions.NoInlining)]
                    public static T Pass<T>(T value) => value;
                }
                """, parseOptions, path: "AttributedHelper.cs", encoding: Encoding.UTF8);

            var extraTrees = new List<SyntaxTree>();
            for (var i = 0; i < 20; i++)
            {
                extraTrees.Add(CSharpSyntaxTree.ParseText($$"""
                    using System;
                    public static class Unrelated{{i}}
                    {
                        public static string Format(int x) => AttributedHelper.Pass(string.Join(",", new[] { x.ToString(), Console.Title }));
                    }
                    """, parseOptions, path: $"Unrelated{i}.cs", encoding: Encoding.UTF8));
            }

            var callerTree = CSharpSyntaxTree.ParseText("""
                using Stunts;
                public interface ITarget { int Value(); }
                public static class Caller
                {
                    public static ITarget Create() => Stunt.Of<ITarget>();
                }
                """, parseOptions, path: "Caller.cs", encoding: Encoding.UTF8);
            extraTrees.Add(helperTree);
            extraTrees.Add(callerTree);

            var compilation = CreateCompilation(nameof(Discovery_SkipsSemanticModelsForUnrelatedFilesAndEmptyGeneratorNames),
                parseOptions, OutputKind.DynamicallyLinkedLibrary, extraTrees.ToArray());

            var discovered = DiscoverTrees(compilation, hasRegistrationAttribute: true);
            var closure = StuntClosure.Create(compilation, typeof(StuntGeneratorAttribute))!;
            var models = new Dictionary<SyntaxTree, SemanticModel>();
            var context = new ProcessorContext(compilation, parseOptions, DefaultOptionsProvider());

            var stunts = StuntDiscovery.GetStunts(
                context,
                closure,
                typeof(StuntAttribute<>),
                discovered,
                ImmutableArray<DiscoveredProviderNode>.Empty,
                ImmutableArray<IStuntCandidatesProvider>.Empty,
                models);

            var single = Assert.Single(stunts);
            Assert.Equal("ITarget", single.Types[0].Name);
            Assert.True(models.ContainsKey(callerTree));
            for (var i = 0; i < 20; i++)
                Assert.False(models.ContainsKey(extraTrees[i]));

            // With a generator attribute that has no matching methods in source or references
            // and no registration attribute, neither Caller.cs nor any unrelated file is bound.
            var emptyClosure = StuntClosure.Create(compilation, typeof(FakeGeneratorAttribute))!;
            var emptyModels = new Dictionary<SyntaxTree, SemanticModel>();
            var emptyStunts = StuntDiscovery.GetStunts(
                context,
                emptyClosure,
                registrationAttribute: null,
                DiscoverTrees(compilation, hasRegistrationAttribute: false),
                ImmutableArray<DiscoveredProviderNode>.Empty,
                ImmutableArray<IStuntCandidatesProvider>.Empty,
                emptyModels);

            Assert.Empty(emptyStunts);
            Assert.False(emptyModels.ContainsKey(callerTree));
            for (var i = 0; i < 20; i++)
                Assert.False(emptyModels.ContainsKey(extraTrees[i]));

            // When no Stunt.cs / generator declarations exist at all (e.g. transitive reference),
            // zero semantic models are created across the entire compilation.
            var noFactoryCompilation = CSharpCompilation.Create(
                "NoFactory",
                extraTrees.Take(20),
                compilation.References,
                (CSharpCompilationOptions)compilation.Options);
            var noFactoryClosure = StuntClosure.Create(noFactoryCompilation, typeof(FakeGeneratorAttribute))!;
            var noFactoryModels = new Dictionary<SyntaxTree, SemanticModel>();
            var noFactoryStunts = StuntDiscovery.GetStunts(
                new ProcessorContext(noFactoryCompilation, parseOptions, DefaultOptionsProvider()),
                noFactoryClosure,
                registrationAttribute: null,
                DiscoverTrees(noFactoryCompilation, hasRegistrationAttribute: false),
                ImmutableArray<DiscoveredProviderNode>.Empty,
                ImmutableArray<IStuntCandidatesProvider>.Empty,
                noFactoryModels);

            Assert.Empty(noFactoryStunts);
            Assert.Empty(noFactoryModels);
        }

        [Fact]
        public void IncrementalDiscovery_CachesUnchangedTreesWhenEditingFileWithInvocations()
        {
            const string treeASource = """
                using Stunts;
                public interface IFoo { int GetValue(); }
                public static class Caller
                {
                    public static IFoo Create() => Stunt.Of<IFoo>();
                }
                """;

            const string treeBV1Source = """
                public static class Helper
                {
                    public static string Join() => string.Join(",", new[] { "a", "b" });
                }
                """;

            const string treeBV2Source = """
                public static class Helper
                {
                    public static string Join() => string.Join(";", new[] { "a", "c" });
                }
                """;

            var parseOptions = ParseOptions();
            var treeA = CSharpSyntaxTree.ParseText(treeASource, parseOptions, path: "TreeA.cs", encoding: Encoding.UTF8);
            var treeBV1 = CSharpSyntaxTree.ParseText(treeBV1Source, parseOptions, path: "TreeB.cs", encoding: Encoding.UTF8);
            var treeBV2 = CSharpSyntaxTree.ParseText(treeBV2Source, parseOptions, path: "TreeB.cs", encoding: Encoding.UTF8);

            var compilation1 = CreateCompilation(nameof(IncrementalDiscovery_CachesUnchangedTreesWhenEditingFileWithInvocations),
                parseOptions, OutputKind.DynamicallyLinkedLibrary, treeA, treeBV1);

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: new[] { new StuntGenerator().AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: DefaultOptionsProvider(),
                driverOptions: new GeneratorDriverOptions(
                    disabledOutputs: IncrementalGeneratorOutputKind.None,
                    trackIncrementalGeneratorSteps: true));

            driver = driver.RunGeneratorsAndUpdateCompilation(compilation1, out var output1, out var diagnostics1);
            Assert.Empty(diagnostics1.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Contains(output1.SyntaxTrees, t => t.ToString().Contains("class IFooStunt"));

            var compilation2 = compilation1.ReplaceSyntaxTree(treeBV1, treeBV2);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation2, out var output2, out var diagnostics2);
            Assert.Empty(diagnostics2.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(output2.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            var runResult = driver.GetRunResult().Results.Single();
            Assert.True(runResult.TrackedSteps.TryGetValue("StuntDiscovery", out var discoverySteps));
            var discoveryOutputs = discoverySteps.SelectMany(step => step.Outputs).ToList();
            Assert.NotEmpty(discoveryOutputs);
            Assert.Contains(discoveryOutputs, o => o.Reason == IncrementalStepRunReason.Cached);

            Assert.True(runResult.TrackedSteps.TryGetValue("StuntSources", out var sourceSteps));
            var sourceOutputs = sourceSteps.SelectMany(step => step.Outputs).ToList();
            Assert.NotEmpty(sourceOutputs);
            Assert.All(sourceOutputs, o => Assert.Equal(IncrementalStepRunReason.Cached, o.Reason));
        }

        static ImmutableArray<DiscoveredTree> DiscoverTrees(Compilation compilation, bool hasRegistrationAttribute)
        {
            var builder = ImmutableArray.CreateBuilder<DiscoveredTree>();
            foreach (var tree in compilation.SyntaxTrees)
            {
                if (tree.GetRoot() is CompilationUnitSyntax unit)
                {
                    var discovered = StuntDiscovery.DiscoverTree(unit, hasRegistrationAttribute, default);
                    if (!discovered.IsEmpty)
                        builder.Add(discovered);
                }
            }

            return builder.ToImmutable();
        }

        static (ImmutableArray<Diagnostic> Diagnostics, Compilation Output) RunGenerator(
            string source,
            StuntGenerator? generator = null,
            OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary,
            [CallerMemberName] string? test = null)
        {
            var parseOptions = ParseOptions();
            var tree = CSharpSyntaxTree.ParseText(source, parseOptions, path: test + ".cs", encoding: Encoding.UTF8);
            var compilation = CreateCompilation(test!, parseOptions, outputKind, tree);

            var driver = CSharpGeneratorDriver.Create(
                generators: new[] { (generator ?? new StuntGenerator()).AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: DefaultOptionsProvider());

            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);
            return (diagnostics, output);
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

        static CSharpCompilation CreateCompilation(string assemblyName, CSharpParseOptions parseOptions, OutputKind outputKind, params SyntaxTree[] extraTrees)
        {
            var args = CompilerArguments();
            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));

            var metadata = args.MetadataReferences
                .Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib)
                    ? MetadataReference.CreateFromFile(lib)
                    : MetadataReference.CreateFromFile(x.Reference))
                .ToList();

            var testAssembly = typeof(StuntDiscoveryTests).Assembly.Location;
            if (!string.IsNullOrEmpty(testAssembly) &&
                !metadata.Any(r => string.Equals(r.Display, testAssembly, StringComparison.OrdinalIgnoreCase)))
            {
                metadata.Add(MetadataReference.CreateFromFile(testAssembly));
            }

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
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(outputKind));
        }
    }
}
