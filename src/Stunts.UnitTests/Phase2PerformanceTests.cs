using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Stunts.UnitTests
{
    public class Phase2PerformanceTests
    {
        public interface IWideSignature
        {
            int Compute(int p0, int p1, int p2, int p3, int p4, int p5, int p6, int p7, int p8, int p9);
            void WithRefOut(int a, ref string b, out int c, double d);
            void NoRefOut(int a, string b);
            string GenericMethod<T>(T value);
        }

        public delegate int PairOp(int x, int y);

        [Fact]
        public void ArgumentCollection_ManyParameters_UsesNameLookupAndMutation()
        {
            var method = typeof(IWideSignature).GetMethod(nameof(IWideSignature.Compute))!;
            var parameters = method.GetParameters();

            var args = ArgumentCollection.Create(parameters, 0, 1, 2, 3, 4, 5, 6, 7, 8, 9);

            Assert.Equal(10, args.Count);
            Assert.True(args.Contains("p0"));
            Assert.True(args.Contains("p9"));
            Assert.False(args.Contains("missing"));
            Assert.Equal(9, args.Get<int>("p9"));
            Assert.Equal(8, args.Get<int>("p8"));

            args.Set("p8", 88);
            Assert.Equal(88, args.Get<int>("p8"));
            Assert.Equal(88, args.Get<int>(8));

            var same = ArgumentCollection.Create(parameters, 0, 1, 2, 3, 4, 5, 6, 7, 88, 9);
            Assert.Equal(args, same);
            Assert.Equal(args.GetHashCode(), same.GetHashCode());

            // Collection initializer path with 10 parameters
            var extraArgs = new ArgumentCollection(parameters);
            extraArgs.Add("p0", 100);
            extraArgs.Add("p9", 900);
            Assert.Equal(100, extraArgs.Get<int>("p0"));
            Assert.Equal(900, extraArgs.Get<int>("p9"));
        }

        [Fact]
        public void MethodReturn_Outputs_FastPathAndByRefOut()
        {
            var noRefMethod = typeof(IWideSignature).GetMethod(nameof(IWideSignature.NoRefOut))!;
            var noRefInvocation = MethodInvocation.Create(new object(), noRefMethod, 1, "a");
            var noRefReturn = noRefInvocation.CreateReturn();
            Assert.Empty(noRefReturn.Outputs);

            var refOutMethod = typeof(IWideSignature).GetMethod(nameof(IWideSignature.WithRefOut))!;
            var refOutInvocation = MethodInvocation.Create(new object(), refOutMethod, 1, "before", 0, 2.5);
            var outputs = ArgumentCollection.Create(refOutMethod.GetParameters(), 1, "after", 42, 2.5);
            var refOutReturn = refOutInvocation.CreateValueReturn(null, outputs);

            Assert.Equal(2, refOutReturn.Outputs.Count);
            Assert.Equal("after", refOutReturn.Outputs.Get<string>("b"));
            Assert.Equal(42, refOutReturn.Outputs.Get<int>("c"));
            Assert.False(refOutReturn.Outputs.Contains("a"));
            Assert.False(refOutReturn.Outputs.Contains("d"));
        }

        [Fact]
        public void MethodInvocation_LazySkipBehaviors_RespectsPipelineSkip()
        {
            var method = typeof(IWideSignature).GetMethod(nameof(IWideSignature.NoRefOut))!;
            var invocation = MethodInvocation.Create(new object(), method, 1, "a");
            Assert.False(invocation.HasSkipBehaviors);

            var skippedCalled = false;
            var pipeline = new BehaviorPipeline();
            pipeline.Behaviors.Add(new DelegateBehavior((inv, next) =>
            {
                inv.SkipBehaviors.Add(typeof(MarkerBehavior));
                return next(inv, next);
            }));
            pipeline.Behaviors.Add(new MarkerBehavior(() => skippedCalled = true));
            pipeline.Behaviors.Add(new DefaultValueBehavior());

            pipeline.Execute(invocation);

            Assert.True(invocation.HasSkipBehaviors);
            Assert.False(skippedCalled);
        }

        [Fact]
        public async Task DefaultValueProvider_CachesAsyncAndQueryableFactories()
        {
            var provider = new DefaultValueProvider();

            var task1 = provider.GetDefault<Task<int>>();
            var task2 = provider.GetDefault<Task<int>>();
            Assert.NotNull(task1);
            Assert.NotNull(task2);
            Assert.Equal(0, await task1);
            Assert.Equal(0, await task2);

            var vt1 = provider.GetDefault<ValueTask<string?>>();
            var vt2 = provider.GetDefault<ValueTask<string?>>();
            Assert.Null(await vt1);
            Assert.Null(await vt2);

            var q1 = provider.GetDefault<IQueryable<int>>();
            var q2 = provider.GetDefault<IQueryable<int>>();
            Assert.NotNull(q1);
            Assert.NotNull(q2);
            Assert.Empty(q1);
            Assert.Empty(q2);
        }

        sealed class Phase2GeneratorAttribute : Attribute { }

        [Fact]
        public void CompiledStuntFactory_CachesConstructorsAndMultiTypeLookup()
        {
            var assembly = typeof(Phase2PerformanceTests).Assembly;
            var generator = typeof(Phase2GeneratorAttribute).FullName!;
            CompiledStuntFactory.Register(
                generator,
                assembly,
                typeof(MultiTypeStunt),
                new[] { typeof(IA), typeof(IB) },
                new StuntConstructor(Array.Empty<Type>(), _ => new MultiTypeStunt()),
                new StuntConstructor(new[] { typeof(int) }, args => new MultiTypeStunt((int)args[0]!)),
                new StuntConstructor(new[] { typeof(string) }, args => new MultiTypeStunt((string?)args[0])));

            var factory = new CompiledStuntFactory(typeof(Phase2GeneratorAttribute));

            // Reversed interface order must resolve the same stunt type.
            var a1 = (MultiTypeStunt)factory.CreateStunt(assembly, typeof(IB), new[] { typeof(IA) }, Array.Empty<object?>());
            var a2 = (MultiTypeStunt)factory.CreateStunt(assembly, typeof(IA), new[] { typeof(IB) }, Array.Empty<object?>());
            Assert.Equal(0, a1.Number);
            Assert.Equal(0, a2.Number);

            var b1 = (MultiTypeStunt)factory.CreateStunt(assembly, typeof(IA), new[] { typeof(IB) }, new object?[] { 7 });
            var b2 = (MultiTypeStunt)factory.CreateStunt(assembly, typeof(IA), new[] { typeof(IB) }, new object?[] { 9 });
            Assert.Equal(7, b1.Number);
            Assert.Equal(9, b2.Number);

            var c1 = (MultiTypeStunt)factory.CreateStunt(assembly, typeof(IA), new[] { typeof(IB) }, new object?[] { null });
            var c2 = (MultiTypeStunt)factory.CreateStunt(assembly, typeof(IA), new[] { typeof(IB) }, new object?[] { "hi" });
            Assert.Null(c1.Text);
            Assert.Equal("hi", c2.Text);
        }

        [Fact]
        public void GeneratedStunt_CachesMethodBaseAcrossCallsAndGenericInstantiations()
        {
            const string source = """
                using System;
                using System.Collections.Generic;
                using System.Reflection;
                using Stunts;

                public interface IWideSignature
                {
                    void NoRefOut(int a, string b);
                    string GenericMethod<T>(T value);
                }

                public delegate int PairOp(int x, int y);

                public static class Runner
                {
                    public static (bool SameMethod, bool GenericDistinct, bool SameDelegateMethod) Run()
                    {
                        var stunt = Stunt.For<IWideSignature>();
                        IWideSignature proxy = stunt.ToObject();
                        var methods = new List<MethodBase>();
                        stunt.AddBehavior((inv, next) =>
                        {
                            methods.Add(inv.MethodBase);
                            return inv.MethodBase.Name == nameof(IWideSignature.GenericMethod)
                                ? inv.CreateValueReturn(inv.MethodBase.GetGenericArguments()[0].Name)
                                : inv.CreateValueReturn(1);
                        });

                        proxy.NoRefOut(1, "a");
                        proxy.NoRefOut(2, "b");
                        var sameMethod = ReferenceEquals(methods[0], methods[1]);

                        var g1 = proxy.GenericMethod(42);
                        var g2 = proxy.GenericMethod("hello");
                        var genericDistinct = g1 == "Int32" && g2 == "String" &&
                            methods[2].GetGenericArguments()[0] == typeof(int) &&
                            methods[3].GetGenericArguments()[0] == typeof(string);

                        var delStunt = Stunt.For<PairOp>();
                        PairOp op = delStunt.ToObject();
                        var delMethods = new List<MethodBase>();
                        delStunt.AddBehavior((inv, next) =>
                        {
                            delMethods.Add(inv.MethodBase);
                            return inv.CreateValueReturn(inv.Arguments.Get<int>("x") + inv.Arguments.Get<int>("y"));
                        });
                        var sumOk = op(2, 3) == 5 && op(4, 5) == 9;
                        var sameDelegateMethod = sumOk && ReferenceEquals(delMethods[0], delMethods[1]);

                        return (sameMethod, genericDistinct, sameDelegateMethod);
                    }
                }
                """;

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
                "Phase2GeneratedMethodCache_" + Guid.NewGuid().ToString("N"),
                new[]
                {
                    CSharpSyntaxTree.ParseText(File.ReadAllText(@"Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs"),
                    CSharpSyntaxTree.ParseText(File.ReadAllText(@"Stunt/Stunt.StaticFactory.cs"), parseOptions, path: "Stunt.StaticFactory.cs"),
                    CSharpSyntaxTree.ParseText(source, parseOptions, path: "Runner.cs"),
                },
                references,
                csc.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

            var optionsProvider = EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                "*.editorconfig", SearchOption.TopDirectoryOnly));

            var driver = CSharpGeneratorDriver.Create(
                new ISourceGenerator[] { new StuntGenerator().AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: optionsProvider);
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            Assert.Empty(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));

            var generatedSources = updated.SyntaxTrees.Skip(3).Select(t => t.ToString()).ToList();
            Assert.Contains(generatedSources, text => text.Contains("private static MethodBase __stunt_m0;"));
            Assert.Contains(generatedSources, text => text.Contains("private static MethodBase _invokeMethod;"));

            using var stream = new MemoryStream();
            var emit = updated.Emit(stream);
            Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));

            var assembly = Assembly.Load(stream.ToArray());
            var result = ((bool SameMethod, bool GenericDistinct, bool SameDelegateMethod))
                assembly.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!;

            Assert.True(result.SameMethod);
            Assert.True(result.GenericDistinct);
            Assert.True(result.SameDelegateMethod);
        }

        [Fact]
        public void StuntCache_EvictsLeastRecentlyUsedWhenOverBudget()
        {
            var dir = Path.Combine(Path.GetTempPath(), "stunts-lru-tests", Guid.NewGuid().ToString("N"));
            var version = "v-lru";
            var versionDir = Path.Combine(dir, version);
            var previousBudget = StuntCache.MemoryBudget;
            try
            {
                StuntCache.ClearMemory();
                StuntCache.MemoryBudget = 250;

                var cache = StuntCache.Create(new DictOptions(new Dictionary<string, string>
                {
                    ["build_property.StuntsCacheDir"] = dir,
                }), version);
                Assert.NotNull(cache);

                var payload = new string('x', 100);
                cache!.Add("k1", new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), payload));
                cache.Add("k2", new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), payload));

                // Touch k1 so k2 becomes least recently used.
                Assert.NotNull(cache.Get("k1"));

                // Adding k3 pushes total to 300 > 250, evicting down to <= 187 (evicts k2, keeps k1 and k3).
                cache.Add("k3", new StuntCacheEntry(StuntCacheFlags.None, Array.Empty<string>(), payload));

                Assert.False(StuntCache.IsInMemory(versionDir, "k2"));
                Assert.True(StuntCache.IsInMemory(versionDir, "k1") || StuntCache.IsInMemory(versionDir, "k3"));
                // Evicted entry is still readable from disk.
                Assert.NotNull(cache.Get("k2"));
            }
            finally
            {
                StuntCache.MemoryBudget = previousBudget;
                StuntCache.ClearMemory();
                if (Directory.Exists(dir))
                    Directory.Delete(dir, true);
            }
        }

        sealed class MarkerBehavior : IStuntBehavior
        {
            readonly Action onInvoke;
            public MarkerBehavior(Action onInvoke) => this.onInvoke = onInvoke;
            public bool AppliesTo(IMethodInvocation invocation) => true;
            public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next)
            {
                onInvoke();
                return next(invocation, next);
            }
        }

        sealed class DelegateBehavior : IStuntBehavior
        {
            readonly ExecuteHandler invoke;
            public DelegateBehavior(ExecuteHandler invoke) => this.invoke = invoke;
            public bool AppliesTo(IMethodInvocation invocation) => true;
            public IMethodReturn Execute(IMethodInvocation invocation, ExecuteHandler next) => invoke(invocation, next);
        }

        public interface IA { }
        public interface IB { }

        sealed class MultiTypeStunt : IA, IB
        {
            public MultiTypeStunt() { }
            public MultiTypeStunt(int number) => Number = number;
            public MultiTypeStunt(string? text) => Text = text;
            public int Number { get; }
            public string? Text { get; }
        }

        sealed class DictOptions : AnalyzerConfigOptions
        {
            readonly IReadOnlyDictionary<string, string> values;
            public DictOptions(IReadOnlyDictionary<string, string> values) => this.values = values;
            public override bool TryGetValue(string key, out string value) => values.TryGetValue(key, out value!);
        }
    }
}
