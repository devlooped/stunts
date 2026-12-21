using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace Stunts.UnitTests
{
    public class CompactInterfaceProxyTests
    {
        [Fact]
        public void ContractNamesCanOverlapDispatchHelpers()
        {
            const string source = """
                using Stunts;
                public interface IService
                {
                    int Read(int __stunt_m);
                    int __stunt_init();
                    int __stunt_fwd { get; }
                }
                public static class Runner
                {
                    public static IService Create() => Stunt.Of<IService>();
                }
                """;
            var (updated, _) = GenerateAndCompile("HelperNames", source, new StuntGenerator());
            var assembly = Emit(updated);
            Assert.IsAssignableFrom<IStunt>(assembly.GetType("Runner")!.GetMethod("Create")!.Invoke(null, null));
        }

        [Fact]
        public void OrdinaryInterfaceStunt_EmitsCompactDispatchWithClassicProxyShape()
        {
            const string source = """
                using System;
                using System.Collections.Generic;
                using System.Linq;
                using Stunts;

                public interface IService
                {
                    int Read(int key);
                    string? Format(string prefix, int? count);
                    void Notify(string message);
                    int Count { get; set; }
                    string Label { get; }
                    event EventHandler? Changed;
                }

                public sealed class ServiceImpl : IService
                {
                    public int Count { get; set; }
                    public string Label => "impl";
                    public event EventHandler? Changed;
                    public int Read(int key) => key * 10;
                    public string? Format(string prefix, int? count) => count == null ? null : $"{prefix}:{count}";
                    public void Notify(string message) => Changed?.Invoke(this, EventArgs.Empty);
                }

                public static class Runner
                {
                    public static (int Read, string? Formatted, string? NullFormatted, int Count, string Label, bool EventFired, string ContractName, bool EqualityIntercepted, int CtorCount) Run()
                    {
                        var impl = new ServiceImpl();
                        var contracts = new List<Type?>();
                        var ctors = 0;

                        var builder = Stunt.Builder()
                            .AddBehavior((call, next) =>
                            {
                                if (call.MethodBase.IsConstructor)
                                {
                                    ctors++;
                                    return next(call);
                                }
                                contracts.Add(call.ContractType);
                                if (call.MethodBase.Name == nameof(IService.Read))
                                    call.Arguments.Set(0, call.Arguments.Get<int>(0) + 1);
                                return next(call);
                            })
                            .AddBehavior(new TargetBehavior(impl));

                        IService service = builder.Build<IService>();

                        var read = service.Read(4); // (4 + 1) * 10 = 50
                        var formatted = service.Format("k", 3);
                        var nullFormatted = service.Format("k", null);
                        service.Count = 7;
                        var count = service.Count;
                        var label = service.Label;

                        var fired = false;
                        EventHandler handler = (_, _) => fired = true;
                        service.Changed += handler;
                        service.Notify("go");
                        service.Changed -= handler;

                        var eqIntercepted = false;
                        var eqStunt = Stunt.For<IService>()
                            .AddBehavior((call, next) =>
                            {
                                if (call.MethodBase.Name == nameof(object.ToString))
                                {
                                    eqIntercepted = true;
                                    return call.CreateValueReturn("custom-to-string");
                                }
                                return next(call);
                            })
                            .ToObject();
                        var ts = eqStunt.ToString();
                        eqIntercepted = eqIntercepted && ts == "custom-to-string";

                        return (read, formatted, nullFormatted, count, label, fired, contracts.Distinct().Single()!.Name, eqIntercepted, ctors);
                    }
                }
                """;

            var (updated, sources) = GenerateAndCompile("CompactInterfaceProxy", source, new StuntGenerator());

            var proxySource = sources.Single(s => s.HintName.Contains("IServiceStunt")).SourceText.ToString();
            Assert.Contains(": global::IService, IStunt", proxySource);
            Assert.Contains("readonly BehaviorPipeline pipeline = BehaviorPipelineFactory.Default.CreatePipeline<IServiceStunt>();", proxySource);
            Assert.Contains("IList<IStuntBehavior> IStunt.Behaviors => pipeline.Behaviors;", proxySource);
            Assert.Contains("public IServiceStunt() => StuntDispatch.ExecuteConstructor(this.pipeline, this);", proxySource);
            Assert.Contains("StuntDispatch.ExecuteEquals(this.pipeline, this,", proxySource);
            Assert.Contains("StuntDispatch.ExecuteGetHashCode(this.pipeline, this)", proxySource);
            Assert.Contains("StuntDispatch.ExecuteToString(this.pipeline, this)", proxySource);
            Assert.Contains("StuntDispatch.Execute<int, int>(this.pipeline, this, __stunt_m ??= __stunt_init(),", proxySource);
            Assert.Contains("__stunt_fwd", proxySource);
            Assert.DoesNotContain("MethodBase.GetCurrentMethod", proxySource);
            Assert.DoesNotContain("UnconditionalSuppressMessage", proxySource);
            Assert.DoesNotContain("static IServiceStunt()", proxySource);
            Assert.DoesNotContain("GetParameters()", proxySource);

            var regSource = sources.Single(s => s.HintName.Contains("StuntRegistrations")).SourceText.ToString();
            Assert.Contains("CompiledStuntFactory.Register<global::IService, global::Stunts.IServiceStunt>", regSource);
            Assert.Contains("static () => new global::Stunts.IServiceStunt()", regSource);
            Assert.DoesNotContain("args => new", regSource);

            var asm = Emit(updated);
            var proxyType = asm.GetType("Stunts.IServiceStunt")!;
            Assert.Equal(typeof(object), proxyType.BaseType);
            Assert.Empty(proxyType.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));

            var result = ((int Read, string? Formatted, string? NullFormatted, int Count, string Label, bool EventFired, string ContractName, bool EqualityIntercepted, int CtorCount))
                asm.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!;

            Assert.Equal(50, result.Read);
            Assert.Equal("k:3", result.Formatted);
            Assert.Null(result.NullFormatted);
            Assert.Equal(7, result.Count);
            Assert.Equal("impl", result.Label);
            Assert.True(result.EventFired);
            Assert.Equal("IService", result.ContractName);
            Assert.True(result.EqualityIntercepted);
            Assert.Equal(1, result.CtorCount);
        }

        [Fact]
        public void CompactProxy_WorksWithMoqStyleLazyPipelineAndUnaryFastPathFixup()
        {
            const string source = """
                using System;
                using Stunts;

                namespace MockSdk
                {
                    public interface IMockRuntime { object Target { get; } }
                    public interface IMocked { IMockRuntime Runtime { get; } }
                    public interface ICompactMock { CompactMock? Compact { get; } }

                    public sealed class DefaultMockRuntime(object target) : IMockRuntime
                    {
                        public object Target { get; } = target;
                    }

                    public sealed class CompactMock(object target, Type contract)
                    {
                        BehaviorPipeline? pipeline;
                        IMockRuntime? runtime;
                        public int FastHits;
                        public int Materializations;
                        public bool IsMaterialized => pipeline != null;
                        public Type Contract { get; } = contract;

                        public IMockRuntime Runtime => runtime ?? Initialize();

                        public BehaviorPipeline Pipeline
                        {
                            get
                            {
                                if (runtime == null)
                                    Initialize();
                                return pipeline!;
                            }
                        }

                        public bool TryInvoke<TArg, TResult>(string name, TArg argument, out TResult value)
                        {
                            if (!IsMaterialized && name == "Read1" && argument is int k && k == 2)
                            {
                                FastHits++;
                                value = (TResult)(object)200;
                                return true;
                            }
                            value = default!;
                            return false;
                        }

                        IMockRuntime Initialize()
                        {
                            if (runtime != null)
                                return runtime;

                            Materializations++;
                            pipeline = new BehaviorPipeline((call, _) =>
                                call.CreateValueReturn(call.Arguments.Get<int>(0) * 10));
                            return runtime = new DefaultMockRuntime(target);
                        }
                    }

                    public static class MockInitializer
                    {
                        public static BehaviorPipeline? CreatePipeline<T>(Type contract) => null;
                        public static CompactMock CreateCompact(object target, Type contract) => new CompactMock(target, contract);
                    }
                }

                public interface IBenchService
                {
                    int Read1(int key);
                    int Read2(int key);
                }

                public static class Runner
                {
                    public static (int FastResult, bool MaterializedAfterFast, int FallbackResult, bool MaterializedAfterFallback, int FastHits, int Materializations, bool IsMocked) Run()
                    {
                        IBenchService svc = Stunt.Of<IBenchService>();
                        var compact = ((MockSdk.ICompactMock)svc).Compact!;

                        var fastResult = svc.Read1(2);
                        var materializedAfterFast = compact.IsMaterialized;

                        var fallbackResult = svc.Read2(5);
                        var materializedAfterFallback = compact.IsMaterialized;

                        var mocked = (MockSdk.IMocked)svc;
                        return (fastResult, materializedAfterFast, fallbackResult, materializedAfterFallback, compact.FastHits, compact.Materializations, ReferenceEquals(mocked.Runtime.Target, svc));
                    }
                }
                """;

            var generator = new StuntGenerator().WithProcessor(new MoqLikeCSharpMocked());
            var (updated, sources) = GenerateAndCompile("CompactMoqFixup", source, generator);

            var proxySource = sources.Single(s => s.HintName.Contains("IBenchServiceStunt")).SourceText.ToString();
            Assert.Contains("global::MockSdk.IMocked", proxySource);
            Assert.Contains("global::MockSdk.ICompactMock", proxySource);
            Assert.Contains("BehaviorPipeline pipeline => this.__pipeline ?? this.__compact!.Pipeline;", proxySource);
            Assert.Contains("StuntDispatch.Execute<int, int>(this.pipeline, this, __stunt_m ??= __stunt_init(),", proxySource);

            var asm = Emit(updated);
            var result = ((int FastResult, bool MaterializedAfterFast, int FallbackResult, bool MaterializedAfterFallback, int FastHits, int Materializations, bool IsMocked))
                asm.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!;

            Assert.Equal(200, result.FastResult);
            Assert.False(result.MaterializedAfterFast);
            Assert.Equal(50, result.FallbackResult);
            Assert.True(result.MaterializedAfterFallback);
            Assert.Equal(1, result.FastHits);
            Assert.Equal(1, result.Materializations);
            Assert.True(result.IsMocked);
        }

        [Fact]
        public void CompiledStuntFactory_GenericRegister_PropagatesCtorExceptionsAndRejectsArgs()
        {
            var assembly = typeof(CompactInterfaceProxyTests).Assembly;
            var gen = typeof(GenericRegAttr).FullName!;
            CompiledStuntFactory.Register<ISample, SampleStunt>(gen, assembly, static () => new SampleStunt());
            CompiledStuntFactory.Register<IThrowing, ThrowingStunt>(gen, assembly, static () => new ThrowingStunt());

            var factory = new CompiledStuntFactory(typeof(GenericRegAttr));
            var instance = factory.CreateStunt(assembly, typeof(ISample), Type.EmptyTypes, Array.Empty<object?>());
            Assert.IsType<SampleStunt>(instance);

            Assert.Throws<MissingMethodException>(() =>
                factory.CreateStunt(assembly, typeof(ISample), Type.EmptyTypes, new object?[] { 123 }));

            Assert.Throws<InvalidOperationException>(() =>
                factory.CreateStunt(assembly, typeof(IThrowing), Type.EmptyTypes, Array.Empty<object?>()));
        }

        public interface ISample { int Echo(int value); }
        public interface IThrowing { }
        sealed class SampleStunt : ISample { public int Echo(int value) => value; }
        sealed class ThrowingStunt : IThrowing { public ThrowingStunt() => throw new InvalidOperationException("ctor-boom"); }
        sealed class GenericRegAttr : Attribute { }

        [SyntaxOnlyProcessor]
        sealed class MoqLikeCSharpMocked : ISyntaxProcessor
        {
            static readonly SimpleBaseTypeSyntax mockedBaseType =
                SimpleBaseType(ParseTypeName("global::MockSdk.IMocked"));

            static readonly FieldDeclarationSyntax mockField =
                (FieldDeclarationSyntax)ParseMemberDeclaration("        global::MockSdk.IMockRuntime mock;\n")!;

            static readonly PropertyDeclarationSyntax runtimeProperty =
                (PropertyDeclarationSyntax)ParseMemberDeclaration(
                    "        [global::System.Runtime.CompilerServices.CompilerGenerated]\n" +
                    "        global::MockSdk.IMockRuntime global::MockSdk.IMocked.Runtime => this.mock ??= new global::MockSdk.DefaultMockRuntime(this);\n")!;

            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context)
                => syntax is CompilationUnitSyntax unit ? (CompilationUnitSyntax)new Visitor().Visit(unit)! : syntax;

            sealed class Visitor : CSharpSyntaxRewriter
            {
                public override SyntaxNode? VisitClassDeclaration(ClassDeclarationSyntax node)
                {
                    if (node.BaseList == null)
                        return node;

                    node = node.AddBaseListTypes(mockedBaseType);
                    node = node.WithMembers(node.Members.Insert(0, mockField).Add(runtimeProperty));

                    var bases = node.BaseList!.Types;
                    if (bases.Count != 3 || bases[1].Type.ToString() != "IStunt" || bases[0].Type.ToString() == "object")
                        return node;

                    var contract = bases[0].Type.ToString();
                    var members = node.Members.ToArray();
                    var constructor = -1;
                    var pipeline = -1;
                    var runtime = -1;
                    for (var i = 0; i < members.Length; i++)
                    {
                        switch (members[i])
                        {
                            case ConstructorDeclarationSyntax ctor when !ctor.Modifiers.Any(SyntaxKind.StaticKeyword):
                                if (ctor.ParameterList.Parameters.Count != 0 || ctor.ExpressionBody == null || constructor >= 0)
                                    return node;
                                constructor = i;
                                break;
                            case FieldDeclarationSyntax field when field.Declaration.Variables[0].Identifier.ValueText == "pipeline":
                                pipeline = i;
                                break;
                            case PropertyDeclarationSyntax property when property.Identifier.ValueText == "Runtime" && property.ExplicitInterfaceSpecifier != null:
                                runtime = i;
                                break;
                        }
                    }

                    if (constructor < 0 || pipeline < 0 || runtime < 0)
                        return node;

                    members[pipeline] = ParseMemberDeclaration(
                        $"        readonly BehaviorPipeline? __pipeline = global::MockSdk.MockInitializer.CreatePipeline<{node.Identifier}>(typeof({contract}));\n")!;
                    var ctorNode = (ConstructorDeclarationSyntax)members[constructor];
                    var body = IfStatement(ParseExpression("this.__pipeline == null"),
                        ParseStatement($"this.__compact = global::MockSdk.MockInitializer.CreateCompact(this, typeof({contract}));"),
                        ElseClause(Block(ExpressionStatement(ctorNode.ExpressionBody!.Expression))));
                    members[constructor] = ctorNode.WithExpressionBody(null).WithSemicolonToken(default)
                        .WithBody(Block(body).WithTrailingTrivia(LineFeed));
                    var propertyNode = (PropertyDeclarationSyntax)members[runtime];
                    members[runtime] = propertyNode.WithExpressionBody(ArrowExpressionClause(
                        BinaryExpression(SyntaxKind.CoalesceExpression, ParseExpression("this.__compact?.Runtime"),
                            ParenthesizedExpression(propertyNode.ExpressionBody!.Expression))));

                    for (var i = 0; i < members.Length; i++)
                    {
                        if (members[i] is not MethodDeclarationSyntax
                            {
                                TypeParameterList: null,
                                ExplicitInterfaceSpecifier: null,
                                ParameterList.Parameters.Count: 1,
                                ExpressionBody: { } exprBody,
                            } method || method.Modifiers.Any(SyntaxKind.OverrideKeyword) ||
                            method.ReturnType.ToString() is "void" or "dynamic")
                            continue;

                        var parameter = method.ParameterList.Parameters[0];
                        var result = parameter.Identifier.ValueText == "__result" ? "__value" : "__result";
                        var condition = ParseExpression(
                            $"this.__compact?.TryInvoke<{parameter.Type}, {method.ReturnType}>(\"{method.Identifier.ValueText}\", {parameter.Identifier}, out var {result}) == true");
                        members[i] = method.WithExpressionBody(exprBody.WithExpression(ConditionalExpression(condition, IdentifierName(result), exprBody.Expression)));
                    }

                    return node.AddBaseListTypes(SimpleBaseType(ParseTypeName("global::MockSdk.ICompactMock")))
                        .WithMembers(List(members))
                        .AddMembers(
                            ParseMemberDeclaration("        readonly global::MockSdk.CompactMock? __compact;\n")!,
                            ParseMemberDeclaration("        global::MockSdk.CompactMock? global::MockSdk.ICompactMock.Compact => this.__compact;\n")!,
                            ParseMemberDeclaration("        BehaviorPipeline pipeline => this.__pipeline ?? this.__compact!.Pipeline;\n")!);
                }
            }
        }

        static (Compilation Updated, ImmutableArray<GeneratedSourceResult> Sources) GenerateAndCompile(
            string assemblyName,
            string source,
            StuntGenerator generator)
        {
            var csc = CSharpCommandLineParser.Default.Parse(
                File.ReadAllLines("csc.txt"), ThisAssembly.Project.MSBuildProjectDirectory, sdkDirectory: null);
            var parseOptions = ((CSharpParseOptions)csc.ParseOptions)
                .WithLanguageVersion(LanguageVersion.Latest)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());
            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));
            var references = csc.MetadataReferences
                .Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib)
                    ? MetadataReference.CreateFromFile(lib)
                    : MetadataReference.CreateFromFile(x.Reference))
                .ToArray();

            var compilation = CSharpCompilation.Create(
                assemblyName + "_" + Guid.NewGuid().ToString("N"),
                new[]
                {
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.StaticFactory.cs"), parseOptions, path: "Stunt.StaticFactory.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(source, parseOptions, path: "Source.cs", encoding: Encoding.UTF8),
                },
                references,
                csc.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

            var optionsProvider = EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                "*.editorconfig", SearchOption.TopDirectoryOnly));

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                generators: new[] { generator.AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: optionsProvider);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

            return (updated, driver.GetRunResult().Results.Single().GeneratedSources);
        }

        static Assembly Emit(Compilation compilation)
        {
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
            return Assembly.Load(stream.ToArray());
        }
    }
}
