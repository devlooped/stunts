#pragma warning disable IDE0079
#pragma warning disable CS0436
#pragma warning disable CS0108
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Stunts.CodeAnalysis;
using Stunts.Processors;
using Xunit;

namespace Stunts.Scenarios.CrossKind
{
    public interface IHasProp { int PropertyChanged { get; set; } }

    public interface ICountProp { int Count { get; } }

    public interface ICountMethod { int Count(); }

    public interface IDoneEvent { event Action Completed; }

    public interface IDoneMethod { void Completed(); }

    public abstract class Base
    {
        public int Id;
        public string Tag() => "base";
        public int State { get; set; }
        public virtual string Name() => "base";
    }

    public interface IMix
    {
        string Tag { get; }
        int Id();
        event Action State;
        string Name { get; }
    }

    public interface IRunInt { int Run(int value); }

    public interface IRunString { int Run(string value); }

    /// <summary>
    /// Members whose names collide across kinds (property/event/method) between interfaces, or
    /// with accessible members of the base class chain, are implemented explicitly instead of
    /// failing with CS0102, whatever the order of the interfaces.
    /// </summary>
    public class Test : IRunnable
    {
        public void Run()
        {
            PropertyAndEventOfSameName_BothOrders();
            PropertyAndMethodOfSameName_BothOrders();
            EventAndMethodOfSameName_BothOrders();
            BaseClassMembersOfOtherKinds();
            OverloadsAcrossInterfacesStayImplicit();
        }

        static (List<string> Names, T Stunt) Create<T>(StuntReference<T> reference) where T : class
        {
            var names = new List<string>();
            reference.AddBehavior((invocation, next) =>
            {
                if (invocation.MethodBase.Name != ".ctor")
                    names.Add(invocation.MethodBase.Name);
                return next(invocation);
            });
            reference.AddBehavior(new DefaultValueBehavior());
            return (names, reference.ToObject());
        }

        static void Called(List<string> names, string name)
            => Assert.Contains(names, n => n == name || n.EndsWith("." + name));

        public void PropertyAndEventOfSameName_BothOrders()
        {
            var (names, first) = Create(Stunt.For<IHasProp, INotifyPropertyChanged>());
            first.PropertyChanged = 5;
            _ = first.PropertyChanged;
            ((INotifyPropertyChanged)first).PropertyChanged += (_, _) => { };
            Called(names, "set_PropertyChanged");
            Called(names, "get_PropertyChanged");
            Called(names, "add_PropertyChanged");

            var (names2, second) = Create(Stunt.For<INotifyPropertyChanged, IHasProp>());
            ((IHasProp)second).PropertyChanged = 5;
            _ = ((IHasProp)second).PropertyChanged;
            second.PropertyChanged += (_, _) => { };
            Called(names2, "set_PropertyChanged");
            Called(names2, "get_PropertyChanged");
            Called(names2, "add_PropertyChanged");
        }

        public void PropertyAndMethodOfSameName_BothOrders()
        {
            var (names, first) = Create(Stunt.For<ICountProp, ICountMethod>());
            Assert.Equal(0, first.Count);
            Assert.Equal(0, ((ICountMethod)first).Count());
            Called(names, "get_Count");
            Called(names, "Count");

            var (names2, second) = Create(Stunt.For<ICountMethod, ICountProp>());
            Assert.Equal(0, second.Count());
            Assert.Equal(0, ((ICountProp)second).Count);
            Called(names2, "get_Count");
            Called(names2, "Count");
        }

        public void EventAndMethodOfSameName_BothOrders()
        {
            var (names, first) = Create(Stunt.For<IDoneEvent, IDoneMethod>());
            first.Completed += () => { };
            ((IDoneMethod)first).Completed();
            Called(names, "add_Completed");
            Called(names, "Completed");

            var (names2, second) = Create(Stunt.For<IDoneMethod, IDoneEvent>());
            second.Completed();
            ((IDoneEvent)second).Completed += () => { };
            Called(names2, "add_Completed");
            Called(names2, "Completed");
        }

        public void BaseClassMembersOfOtherKinds()
        {
            var (names, stunt) = Create(Stunt.For<Base, IMix>());
            var mix = (IMix)stunt;

            Assert.Equal("base", stunt.Tag());
            Assert.Equal(0, stunt.Id);
            Assert.Equal(0, stunt.State);
            Assert.Null(mix.Tag);
            Assert.Equal(0, mix.Id());
            mix.State += () => { };
            Assert.Null(mix.Name);

            Called(names, "get_Tag");
            Called(names, "Id");
            Called(names, "add_State");
            Called(names, "get_Name");
        }

        public void OverloadsAcrossInterfacesStayImplicit()
        {
            var (names, stunt) = Create(Stunt.For<IRunInt, IRunString>());
            Assert.Equal(0, stunt.Run(1));
            Assert.Equal(0, ((IRunString)stunt).Run("a"));
            Assert.Equal(2, names.Count(n => n.EndsWith("Run")));

            // Implicit: both overloads are public on the generated type.
            Assert.Equal(2, stunt.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance).Count(m => m.Name == "Run"));
        }
    }

    /// <summary>
    /// The same shapes through the <c>MemberScaffold</c> fallback of the syntax processor driver, which
    /// a processor that is not syntax-only forces.
    /// </summary>
    public class FallbackTests
    {
        const string Source = """
            using System;
            using System.Collections.Generic;
            using System.ComponentModel;
            using System.Linq;
            using Stunts;

            public interface IHasProp { int PropertyChanged { get; set; } }
            public interface ICountProp { int Count { get; } }
            public interface ICountMethod { int Count(); }
            public interface IDoneEvent { event Action Completed; }
            public interface IDoneMethod { void Completed(); }
            public abstract class Base
            {
                public int Id;
                public string Tag() => "base";
                public int State { get; set; }
                public virtual string Name() => "base";
            }
            public interface IMix { string Tag { get; } int Id(); event Action State; string Name { get; } }
            public interface IRunInt { int Run(int value); }
            public interface IRunString { int Run(string value); }

            public static class Runner
            {
                static (List<string>, T) Create<T>(StuntReference<T> reference) where T : class
                {
                    var names = new List<string>();
                    reference.AddBehavior((invocation, next) =>
                    {
                        if (invocation.MethodBase.Name != ".ctor")
                            names.Add(invocation.MethodBase.Name);
                        return next(invocation);
                    });
                    reference.AddBehavior(new DefaultValueBehavior());
                    return (names, reference.ToObject());
                }

                public static int Run()
                {
                    var total = 0;

                    var (n1, a) = Create(Stunt.For<IHasProp, INotifyPropertyChanged>());
                    a.PropertyChanged = 1; _ = a.PropertyChanged; ((INotifyPropertyChanged)a).PropertyChanged += (_, _) => { };
                    total += n1.Count;

                    var (n2, b) = Create(Stunt.For<INotifyPropertyChanged, IHasProp>());
                    ((IHasProp)b).PropertyChanged = 1; _ = ((IHasProp)b).PropertyChanged; b.PropertyChanged += (_, _) => { };
                    total += n2.Count;

                    var (n3, c) = Create(Stunt.For<ICountProp, ICountMethod>());
                    _ = c.Count; _ = ((ICountMethod)c).Count();
                    total += n3.Count;

                    var (n4, d) = Create(Stunt.For<ICountMethod, ICountProp>());
                    _ = d.Count(); _ = ((ICountProp)d).Count;
                    total += n4.Count;

                    var (n5, e) = Create(Stunt.For<IDoneEvent, IDoneMethod>());
                    e.Completed += () => { }; ((IDoneMethod)e).Completed();
                    total += n5.Count;

                    var (n6, f) = Create(Stunt.For<IDoneMethod, IDoneEvent>());
                    f.Completed(); ((IDoneEvent)f).Completed += () => { };
                    total += n6.Count;

                    var (n7, g) = Create(Stunt.For<Base, IMix>());
                    var mix = (IMix)g;
                    _ = g.Tag(); _ = mix.Tag; _ = mix.Id(); mix.State += () => { }; _ = mix.Name; _ = g.Name();
                    total += n7.Count;

                    var (n8, h) = Create(Stunt.For<IRunInt, IRunString>());
                    h.Run(1); ((IRunString)h).Run("a");
                    total += n8.Count;

                    return total;
                }
            }
            """;

        // Every member invoked above reaches the pipeline once, except the non-virtual Base.Tag().
        const int Expected = 3 + 3 + 2 + 2 + 2 + 2 + 5 + 2;

        [Fact]
        public void MemberScaffoldFallback_GeneratesCompilableInterceptedStunts()
        {
            var args = CSharpCommandLineParser.Default.Parse(
                File.ReadAllLines("csc.txt"), AppContext.BaseDirectory, sdkDirectory: null);
            var parseOptions = ((CSharpParseOptions)args.ParseOptions)
                .WithLanguageVersion(LanguageVersion.Latest)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());

            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .GroupBy(x => Path.GetFileName(x))
                .ToDictionary(x => x.Key, x => x.First());

            var compilation = CSharpCompilation.Create(
                "CrossKindFallback",
                new[]
                {
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, path: "Stunt.CompiledFactory.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(Source, parseOptions, path: "CrossKind.cs", encoding: Encoding.UTF8),
                },
                args.MetadataReferences.Select(x => MetadataReference.CreateFromFile(
                    libs.TryGetValue(Path.GetFileName(x.Reference), out var lib) ? lib : x.Reference)),
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

            // A processor that is not syntax-only makes the generator use the processor driver (MemberScaffold).
            var generator = new StuntGenerator().WithProcessor(new ForceFallback());

            GeneratorDriver driver = CSharpGeneratorDriver.Create(new[] { generator.AsSourceGenerator() }, parseOptions: parseOptions);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));
            Assert.NotEmpty(driver.GetRunResult().Results.Single().GeneratedSources);

            using var stream = new MemoryStream();
            var emitted = updated.Emit(stream);
            Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            var assembly = Assembly.Load(stream.ToArray());
            Assert.Equal(Expected, (int)assembly.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!);
        }

        sealed class ForceFallback : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }
    }
}
