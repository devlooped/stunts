#pragma warning disable IDE0079
#pragma warning disable CS0436
#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Stunts.CodeAnalysis;
using Stunts.Processors;
using Xunit;

namespace Stunts.Scenarios.AddedInterfaceOverNonVirtualBase
{
    public interface INamed { string Name { get; set; } }

    public interface IGreeter { string Greet(string name); }

    public interface IIndexed { string this[int index] { get; set; } }

    public interface INotifier { event EventHandler? Changed; }

    public interface ICoded { string Code { get; set; } }

    public interface ILabeled { string Label { get; set; } }

    public interface IKind { string Kind => "default"; }

    public interface ITitled { string Title { get; set; } }

    public interface IDerivedNamed : INamed { }

    public class Base
    {
        public string Name { get; set; } = "base";
        public string Greet(string name) => "base " + name;
        public string this[int index] { get => "base" + index; set { } }
        public event EventHandler? Changed;
        public string Code => "base";
        public virtual string Label => "base";
        public string Kind => "base";
        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }

    public class Grand
    {
        public virtual string Title { get; set; } = "grand";
    }

    public class SealedBase : Grand
    {
        public sealed override string Title { get => "sealed"; set { } }
    }

    public class ImplementedBase : INamed
    {
        public string Name { get; set; } = "implemented";
    }

    public class ExplicitBase : INamed
    {
        string INamed.Name { get => "explicit"; set { } }
    }

    public class DerivedImplementedBase : IDerivedNamed
    {
        public string Name { get; set; } = "derived";
    }

    public class VirtualBase
    {
        public virtual string Name { get; set; } = "virtual";
    }

    public class NamedTarget : INamed
    {
        public string Name { get; set; } = "target";
    }

    /// <summary>
    /// An interface a stunt adds to its base class is intercepted through the pipeline even when
    /// C# would map its members to non-overridable members of the base class, while interfaces the
    /// base class really implements keep its mapping and overridable members stay overrides.
    /// </summary>
    public class Test : IRunnable
    {
        public void Run()
        {
            NonVirtualBaseMembersAreImplementedExplicitly();
            SealedOverrideIsImplementedExplicitly();
            DefaultImplementationOverNonVirtualBaseMember();
            ExplicitImplementationForwardsToTarget();
            BaseThatImplementsTheInterfaceKeepsItsMapping();
            VirtualBaseMemberOverrideInterceptsBoth();
        }

        static List<(string Name, bool HasImplementation)> Record<T>(StuntReference<T> reference, bool defaults = true) where T : class
        {
            var calls = new List<(string, bool)>();
            reference.AddBehavior((invocation, next) =>
            {
                if (invocation.MethodBase.Name != ".ctor")
                    calls.Add((invocation.MethodBase.Name, invocation.HasImplementation));
                return next(invocation);
            });
            if (defaults)
                reference.AddBehavior(new DefaultValueBehavior());
            return calls;
        }

        static bool Is(string actual, string name) => actual == name || actual.EndsWith("." + name);

        static void Called(List<(string Name, bool HasImplementation)> calls, string name, bool hasImplementation = false)
            => Assert.Contains(calls, call => Is(call.Name, name) && call.HasImplementation == hasImplementation);

        // Explicit implementations are private methods named after the interface.
        static bool HasExplicit(object stunt, Type iface, string accessor)
            => stunt.GetType().GetMethods(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Any(method => method.Name.EndsWith(iface.Name + "." + accessor));

        public void NonVirtualBaseMembersAreImplementedExplicitly()
        {
            var reference = Stunt.For<Base, INamed, IGreeter, IIndexed, INotifier, ICoded, ILabeled>();
            var calls = Record(reference);
            Base stunt = reference.ToObject();

            // The base class members are not intercepted.
            stunt.Name = "Ada";
            Assert.Equal("Ada", stunt.Name);
            Assert.Equal("base x", stunt.Greet("x"));
            Assert.Equal("base1", stunt[1]);
            Assert.Equal("base", stunt.Code);
            var raised = false;
            stunt.Changed += (_, _) => raised = true;
            stunt.RaiseChanged();
            Assert.True(raised);
            Assert.Empty(calls);

            // The added interfaces are.
            ((INamed)stunt).Name = "Grace";
            Assert.Null(((INamed)stunt).Name);
            Assert.Null(((IGreeter)stunt).Greet("x"));
            ((IIndexed)stunt)[1] = "one";
            Assert.Null(((IIndexed)stunt)[1]);
            var notified = false;
            ((INotifier)stunt).Changed += (_, _) => notified = true;
            ((INotifier)stunt).Changed -= (_, _) => notified = true;
            ((ICoded)stunt).Code = "code";
            Assert.Null(((ICoded)stunt).Code);
            ((ILabeled)stunt).Label = "label";
            _ = ((ILabeled)stunt).Label;

            Called(calls, "set_Name");
            Called(calls, "get_Name");
            Called(calls, "Greet");
            Called(calls, "set_Item");
            Called(calls, "get_Item");
            Called(calls, "add_Changed");
            Called(calls, "remove_Changed");
            Called(calls, "set_Code");
            Called(calls, "get_Code");
            Called(calls, "set_Label");
            Called(calls, "get_Label");

            stunt.RaiseChanged();
            Assert.False(notified);
            Assert.Equal("Ada", stunt.Name);

            Assert.True(HasExplicit(stunt, typeof(INamed), "get_Name"));
            Assert.True(HasExplicit(stunt, typeof(IGreeter), "Greet"));
            Assert.True(HasExplicit(stunt, typeof(IIndexed), "get_Item"));
            Assert.True(HasExplicit(stunt, typeof(INotifier), "add_Changed"));
        }

        public void SealedOverrideIsImplementedExplicitly()
        {
            var reference = Stunt.For<SealedBase, ITitled>();
            var calls = Record(reference);
            SealedBase stunt = reference.ToObject();

            Assert.Equal("sealed", stunt.Title);
            Assert.Empty(calls);

            Assert.Null(((ITitled)stunt).Title);
            ((ITitled)stunt).Title = "title";
            Called(calls, "get_Title");
            Called(calls, "set_Title");
            Assert.True(HasExplicit(stunt, typeof(ITitled), "get_Title"));
        }

        public void DefaultImplementationOverNonVirtualBaseMember()
        {
            var reference = Stunt.For<Base, IKind>();
            var calls = Record(reference, defaults: false);
            Base stunt = reference.ToObject();

            Assert.Equal("base", stunt.Kind);
            Assert.Empty(calls);

            // The pipeline proceeds to the default implementation of the interface.
            Assert.Equal("default", ((IKind)stunt).Kind);
            Called(calls, "get_Kind", hasImplementation: true);
        }

        public void ExplicitImplementationForwardsToTarget()
        {
            var reference = Stunt.For<Base, INamed>();
            reference.AddBehavior(new TargetBehavior(new NamedTarget()));
            Base stunt = reference.ToObject();

            Assert.Equal("base", stunt.Name);
            Assert.Equal("target", ((INamed)stunt).Name);
        }

        public void BaseThatImplementsTheInterfaceKeepsItsMapping()
        {
            var added = Stunt.For<ImplementedBase, INamed>();
            var addedCalls = Record(added);
            ImplementedBase first = added.ToObject();
            Assert.Equal("implemented", ((INamed)first).Name);
            Assert.Empty(addedCalls);
            Assert.False(HasExplicit(first, typeof(INamed), "get_Name"));

            var single = Stunt.For<ImplementedBase>();
            var singleCalls = Record(single);
            ImplementedBase second = single.ToObject();
            Assert.Equal("implemented", ((INamed)second).Name);
            Assert.Empty(singleCalls);
            Assert.False(HasExplicit(second, typeof(INamed), "get_Name"));

            var explicitBase = Stunt.For<ExplicitBase, INamed>();
            var explicitCalls = Record(explicitBase);
            ExplicitBase third = explicitBase.ToObject();
            Assert.Equal("explicit", ((INamed)third).Name);
            Assert.Empty(explicitCalls);

            // The base implements INamed through IDerivedNamed.
            var derived = Stunt.For<DerivedImplementedBase, INamed>();
            var derivedCalls = Record(derived);
            DerivedImplementedBase fourth = derived.ToObject();
            Assert.Equal("derived", ((INamed)fourth).Name);
            Assert.Empty(derivedCalls);
            Assert.False(HasExplicit(fourth, typeof(INamed), "get_Name"));
        }

        public void VirtualBaseMemberOverrideInterceptsBoth()
        {
            var reference = Stunt.For<VirtualBase, INamed>();
            var calls = Record(reference, defaults: false);
            VirtualBase stunt = reference.ToObject();

            Assert.Equal("virtual", stunt.Name);
            Assert.Single(calls);
            Assert.Equal("virtual", ((INamed)stunt).Name);
            Assert.Equal(2, calls.Count(call => Is(call.Name, "get_Name") && call.HasImplementation));
            Assert.False(HasExplicit(stunt, typeof(INamed), "get_Name"));
        }
    }

    /// <summary>
    /// The same shapes through the <c>MemberScaffold</c> fallback of the syntax processor driver, which
    /// a processor that is not syntax-only forces.
    /// </summary>
    public class FallbackTests
    {
        const string Types = """
            using System;
            using System.Collections.Generic;
            using Stunts;

            public interface INamed { string Name { get; set; } }
            public interface IGreeter { string Greet(string name); }
            public interface IIndexed { string this[int index] { get; set; } }
            public interface INotifier { event EventHandler Changed; }
            public interface ICoded { string Code { get; set; } }
            public interface ILabeled { string Label { get; set; } }
            public interface IKind { string Kind => "default"; }
            public interface ITitled { string Title { get; set; } }
            public interface IDerivedNamed : INamed { }

            public class Base
            {
                public string Name { get; set; } = "base";
                public string Greet(string name) => "base " + name;
                public string this[int index] { get => "base" + index; set { } }
                public event EventHandler Changed;
                public string Code => "base";
                public virtual string Label => "base";
                public string Kind => "base";
                public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
            }
            public class Grand { public virtual string Title { get; set; } = "grand"; }
            public class SealedBase : Grand { public sealed override string Title { get => "sealed"; set { } } }
            public class ImplementedBase : INamed { public string Name { get; set; } = "implemented"; }
            public class ExplicitBase : INamed { string INamed.Name { get => "explicit"; set { } } }
            public class DerivedImplementedBase : IDerivedNamed { public string Name { get; set; } = "derived"; }
            public class VirtualBase { public virtual string Name { get; set; } = "virtual"; }
            """;

        const string Source = Types + """

            public static class Runner
            {
                static List<string> Record<T>(StuntReference<T> reference, bool defaults = true) where T : class
                {
                    var names = new List<string>();
                    reference.AddBehavior((invocation, next) =>
                    {
                        if (invocation.MethodBase.Name != ".ctor")
                            names.Add(invocation.MethodBase.Name);
                        return next(invocation);
                    });
                    if (defaults)
                        reference.AddBehavior(new DefaultValueBehavior());
                    return names;
                }

                static void Check(bool condition, string message)
                {
                    if (!condition)
                        throw new InvalidOperationException(message);
                }

                public static int Run()
                {
                    var total = 0;

                    var r1 = Stunt.For<Base, INamed, IGreeter, IIndexed, INotifier, ICoded, ILabeled>();
                    var n1 = Record(r1);
                    Base a = r1.ToObject();
                    a.Name = "Ada";
                    Check(a.Name == "Ada" && a.Greet("x") == "base x" && a[1] == "base1" && a.Code == "base", "base members");
                    Check(n1.Count == 0, "base members intercepted");
                    ((INamed)a).Name = "Grace"; _ = ((INamed)a).Name;
                    _ = ((IGreeter)a).Greet("x");
                    ((IIndexed)a)[1] = "one"; _ = ((IIndexed)a)[1];
                    ((INotifier)a).Changed += (_, _) => { };
                    ((ICoded)a).Code = "code"; _ = ((ICoded)a).Code;
                    ((ILabeled)a).Label = "label"; _ = ((ILabeled)a).Label;
                    Check(a.Name == "Ada", "base value changed");
                    total += n1.Count;

                    var r2 = Stunt.For<SealedBase, ITitled>();
                    var n2 = Record(r2);
                    SealedBase b = r2.ToObject();
                    Check(b.Title == "sealed", "sealed base");
                    _ = ((ITitled)b).Title; ((ITitled)b).Title = "title";
                    total += n2.Count;

                    var r3 = Stunt.For<Base, IKind>();
                    var n3 = Record(r3, defaults: false);
                    Base c = r3.ToObject();
                    Check(c.Kind == "base", "base kind");
                    Check(((IKind)c).Kind == "default", "default kind");
                    total += n3.Count;

                    var r4 = Stunt.For<ImplementedBase, INamed>();
                    var n4 = Record(r4);
                    Check(((INamed)r4.ToObject()).Name == "implemented", "implemented base");
                    total += n4.Count;

                    var r5 = Stunt.For<ImplementedBase>();
                    var n5 = Record(r5);
                    Check(((INamed)r5.ToObject()).Name == "implemented", "implemented single base");
                    total += n5.Count;

                    var r6 = Stunt.For<ExplicitBase, INamed>();
                    var n6 = Record(r6);
                    Check(((INamed)r6.ToObject()).Name == "explicit", "explicit base");
                    total += n6.Count;

                    var r7 = Stunt.For<DerivedImplementedBase, INamed>();
                    var n7 = Record(r7);
                    Check(((INamed)r7.ToObject()).Name == "derived", "derived base");
                    total += n7.Count;

                    var r8 = Stunt.For<VirtualBase, INamed>();
                    var n8 = Record(r8, defaults: false);
                    VirtualBase h = r8.ToObject();
                    Check(h.Name == "virtual" && ((INamed)h).Name == "virtual", "virtual base");
                    total += n8.Count;

                    return total;
                }
            }
            """;

        // Every interface call on r1 (10), r2 (2) and r3 (1) reaches the pipeline, base class calls
        // and the interfaces the base classes implement (r4-r7) do not, and both calls of r8 do.
        const int Expected = 10 + 2 + 1 + 0 + 0 + 0 + 0 + 2;

        static (CSharpParseOptions, CSharpCompilation) Compile(string name, string source)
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
                name,
                new[]
                {
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, path: "Stunt.CompiledFactory.cs", encoding: Encoding.UTF8),
                    CSharpSyntaxTree.ParseText(source, parseOptions, path: name + ".cs", encoding: Encoding.UTF8),
                },
                args.MetadataReferences.Select(x => MetadataReference.CreateFromFile(
                    libs.TryGetValue(Path.GetFileName(x.Reference), out var lib) ? lib : x.Reference)),
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

            return (parseOptions, compilation);
        }

        [Fact]
        public void MemberScaffoldFallback_ImplementsAddedInterfacesOverNonVirtualBaseExplicitly()
        {
            var (parseOptions, compilation) = Compile("AddedInterfaceFallback", Source);

            // A processor that is not syntax-only makes the generator use the processor driver (MemberScaffold).
            var generator = new StuntGenerator().WithProcessor(new ForceFallback());

            GeneratorDriver driver = CSharpGeneratorDriver.Create(new[] { generator.AsSourceGenerator() }, parseOptions: parseOptions);
            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning));
            var errors = updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToArray();
            Assert.True(errors.Length == 0, string.Join(Environment.NewLine, errors.Select(e => e.ToString())));

            var stunt = string.Join("\n", driver.GetRunResult().Results.Single().GeneratedSources.Select(source => source.SourceText.ToString()));
            Assert.Contains("global::INamed.Name", stunt);
            Assert.Contains("global::IGreeter.Greet", stunt);
            Assert.Contains("global::IIndexed.this[", stunt);
            Assert.Contains("global::INotifier.Changed", stunt);

            using var stream = new MemoryStream();
            var emitted = updated.Emit(stream);
            Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            var assembly = Assembly.Load(stream.ToArray());
            Assert.Equal(Expected, (int)assembly.GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!);
        }

        [Fact]
        public void UnimplementedInterfaceMembersKeepTheBaseClassMapping()
        {
            var (_, compilation) = Compile("AddedInterfaceProbe", Types + """

                public class Probe : Base, INamed, IGreeter, IIndexed, INotifier, IKind { }
                public class SealedProbe : SealedBase, ITitled { }
                public class ImplementedProbe : ImplementedBase, INamed { }
                public class VirtualProbe : VirtualBase, INamed { }
                """);

            static IEnumerable<string> Unimplemented(Compilation compilation, string type)
                => compilation.GetTypeByMetadataName(type)!.GetUnimplementedInterfaceMembers()
                    .Select(member => member.ContainingType.Name + "." + member.Name);

            // C# maps the added interface members to the base class members, so they are not
            // unimplemented, whether the base member can be overridden or not.
            Assert.Empty(Unimplemented(compilation, "Probe"));
            Assert.Empty(Unimplemented(compilation, "SealedProbe"));
            Assert.Empty(Unimplemented(compilation, "ImplementedProbe"));
            Assert.Empty(Unimplemented(compilation, "VirtualProbe"));
        }

        sealed class ForceFallback : ISyntaxProcessor
        {
            public ProcessorPhase Phase => ProcessorPhase.Fixup;

            public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
        }
    }
}
