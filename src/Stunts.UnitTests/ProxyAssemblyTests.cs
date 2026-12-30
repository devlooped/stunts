using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Stunts.CodeAnalysis;
using Xunit;

namespace Stunts.UnitTests;

public class ProxyAssemblyTests
{
    const string Castle = "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"DynamicProxyGenAssembly2\")]\n";
    const string Friend = "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Consumer\")]\n";

    // Every shape whose eligibility differs, without abstract members a proxy could not implement.
    const string Contracts = """
        public class Base<TValue>
        {
            public virtual void Inherited(TValue value) { }
            public virtual void Overridden() { }
            public virtual void Sealed() { }
            public virtual void Hidden() { }
            public virtual void HiddenByVirtual(int value) { }
            public virtual void HiddenGeneric<T>(T value) { }
            public virtual void Overload(int value) { }
            public virtual int SealedValue { get; set; }
            public virtual int this[int index] => index;
            public void NonVirtual() { }
            public static void Static() { }
        }

        public class Contract : Base<string>
        {
            public override void Overridden() { }
            public sealed override void Sealed() { }
            public sealed override int SealedValue { get; set; }
            public new void Hidden() { }
            public new virtual void HiddenByVirtual(int value) { }
            public new virtual void HiddenGeneric<U>(U value) { }
            public virtual void Overload(string value) { }

            protected virtual void Protected() { }
            protected internal virtual void ProtectedInternal() { }
            private protected virtual void PrivateProtected() { }
            internal virtual void Internal() { }

            public virtual int ProtectedSetter { get; protected set; }
            public virtual int InternalSetter { get; internal set; }
            public virtual int InternalGetter { private protected get; set; }
            public virtual int PrivateSetter { get; private set; }
            internal virtual int InternalValue { get; set; }
            public virtual int ReadOnly => 0;
            public virtual int WriteOnly { set { } }
            public virtual event System.EventHandler Changed;
            internal virtual event System.EventHandler InternalChanged;
        }
        """;

    static readonly string[] Always =
    {
        "HiddenByVirtual(Int32)", "HiddenGeneric(U)", "Inherited(String)", "Overload(Int32)", "Overload(String)", "Overridden()",
        "Protected()", "ProtectedInternal()", "add_Changed(EventHandler)", "remove_Changed(EventHandler)",
        "get_InternalSetter()", "get_Item(Int32)", "get_PrivateSetter()", "get_ProtectedSetter()", "get_ReadOnly()",
        "set_InternalGetter(Int32)", "set_ProtectedSetter(Int32)", "set_WriteOnly(Int32)",
    };

    static readonly string[] Friends =
    {
        "Internal()", "PrivateProtected()", "add_InternalChanged(EventHandler)", "remove_InternalChanged(EventHandler)",
        "get_InternalGetter()", "get_InternalValue()", "set_InternalSetter(Int32)", "set_InternalValue(Int32)",
    };

    [Theory]
    [InlineData("", false)]
    [InlineData(Friend, true)]
    [InlineData(Castle, false)]
    public void MatchesTheOverridesOfCompiledStunts(string friends, bool internals)
    {
        var consumer = Consumer(friends + Contracts, "[assembly: Stunts.Stunt<Contract>]");
        var expected = Expected(internals);

        Assert.Equal(expected, Methods(ProxyAssembly.Compiled(consumer), Type(consumer, "Contract")));

        foreach (var overrides in CompiledOverrides(consumer, "Contract"))
            Assert.Equal(expected, overrides);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(Friend, false)]
    [InlineData(Castle, true)]
    public void MatchesTheOverridesOfDynamicProxy(string friends, bool internals)
    {
        var library = Library(friends + Contracts);
        var expected = Expected(internals);

        Assert.Equal(expected, Methods(ProxyAssembly.DynamicProxy, Type(library, "Contract")));
        Assert.Equal(expected, DynamicOverrides(library, "Contract"));
    }

    [Fact]
    public void ReadsTheAttributeOfTheAssemblyBeingCompiled()
    {
        var other = Library(Contracts);
        var friend = Library(Castle + Contracts);

        // Its own internals are accessible to compile-time proxies, not to the assembly that Castle emits.
        Assert.Equal(Expected(true), Methods(ProxyAssembly.Compiled(other), Type(other, "Contract")));
        Assert.Equal(Expected(false), Methods(ProxyAssembly.DynamicProxy, Type(other, "Contract")));
        Assert.Equal(Expected(true), Methods(ProxyAssembly.DynamicProxy, Type(friend, "Contract")));
    }

    [Theory]
    [InlineData("DynamicProxyGenAssembly2, PublicKey=0024000004800000940000000602000000240000525341310004000001000100c547cac37abd99c8db225ef2f6c8a3602f3b3606cc9891605d02baa56104f4cfc0734aa39b93bf7852f7d9266654753cc297e7d2edfe0bac1cdcf9f717241550e0a7b191195b7667bb4f64bcb8e2121380fd1d9d46ad2d92d2d15605093924cceaf74c4861eff62abf69b9291ed0a340e113be11e6a7d3113e92484cf7045cc7", true)]
    [InlineData("DynamicProxyGenAssembly2.Other", false)]
    public void MatchesTheNameOfTheFriendAssembly(string friend, bool expected)
    {
        var library = Library($"[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"{friend}\")]\n{Contracts}");
        var member = Type(library, "Contract").GetMembers("Internal").Single();

        Assert.Equal(expected, ProxyAssembly.DynamicProxy.CanOverride(member));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadsEachAccessorOfSourceAndMetadataSymbols(bool metadata)
    {
        var compilation = metadata ? Consumer(Contracts) : Library(Contracts);
        var contract = Type(compilation, "Contract");
        var proxy = ProxyAssembly.DynamicProxy;

        (bool, bool, bool) Eligible(string name)
        {
            var property = contract.GetMembers(name).OfType<IPropertySymbol>().Single();
            return (proxy.CanOverride(property),
                property.GetMethod is { } getter && proxy.CanOverride(getter),
                property.SetMethod is { } setter && proxy.CanOverride(setter));
        }

        Assert.Equal((true, true, true), Eligible("ProtectedSetter"));
        Assert.Equal((true, true, false), Eligible("InternalSetter"));
        Assert.Equal((true, false, true), Eligible("InternalGetter"));
        Assert.Equal((true, true, false), Eligible("PrivateSetter"));
        Assert.Equal((false, false, false), Eligible("InternalValue"));
        Assert.Equal((false, false, false), Eligible("SealedValue"));
        Assert.Equal((true, false, true), Eligible("WriteOnly"));
    }

    [Fact]
    public void ReturnsMembersFromTheContractTowardItsBase()
    {
        var library = Library("""
            public class A { public virtual void A1() { } public virtual void Shared() { } public virtual void A2() { } }
            public abstract class B : A { public abstract void B1(); public override void Shared() { } }
            public class C : B { public override void B1() { } public virtual int C1 { get; set; } public override string ToString() => ""; }
            """);
        var proxy = ProxyAssembly.Compiled(library);

        Assert.Equal(new[] { "C.B1", "C.C1", "C.ToString", "B.Shared", "A.A1", "A.A2" }, Names(proxy, Type(library, "C")));
        Assert.Equal(new[] { "B.B1", "B.Shared", "A.A1", "A.A2" }, Names(proxy, Type(library, "B")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeavesOutTheMembersThatRecordsSynthesize(bool metadata)
    {
        const string source = """
            public record Person(string Name)
            {
                public virtual int Age { get; init; }
                public virtual bool Equals(string name) => false;
            }
            public record Employee(string Name) : Person(Name);
            """;
        var compilation = metadata ? Consumer(source) : Library(source);

        // Metadata symbols list the methods of a type before its properties.
        var expected = new[] { "Person.Age", "Person.Equals" };
        Assert.Equal(expected, Names(ProxyAssembly.Compiled(compilation), Type(compilation, "Employee")).OrderBy(x => x));
        Assert.Equal(expected, Names(ProxyAssembly.DynamicProxy, Type(compilation, "Person")).OrderBy(x => x));
    }

    [Fact]
    public void SkipsPropertiesWithoutAnAccessibleAccessor()
    {
        var consumer = Consumer("""
            public class A { public virtual int Value { get; internal set; } internal virtual int Internal { get; set; } }
            public class B : A { public override int Value { internal set { } } internal override int Internal { get => 1; } }
            """);
        var proxy = ProxyAssembly.Compiled(consumer);

        // The override declares only the setter, which is inaccessible, and inherits the getter.
        var property = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(proxy.GetOverridableMembers(Type(consumer, "B"))));
        Assert.Equal("Value", property.Name);
        Assert.Null(property.GetMethod);
        Assert.Equal("A", proxy.GetOverridableGetter(property)!.ContainingType.Name);
        Assert.Null(proxy.GetOverridableSetter(property));
    }

    // Every way a class can override one accessor of a property and inherit the other.
    const string Partials = """
        public class A<TValue>
        {
            public virtual TValue Getter { get; set; }
            public virtual TValue Setter { get; set; }
            public virtual TValue Twice { get; set; }
            public virtual int Init { get; init; }
            public virtual int ProtectedSetter { get; protected set; }
            public virtual int ProtectedGetter { protected get; set; }
            public virtual int PrivateSetter { get; private set; }
            public virtual int InternalSetter { get; internal set; }
            public virtual int InternalGetter { internal get; set; }
            protected internal virtual int ProtectedInternal { get; set; }
            protected internal virtual int Mixed { get; protected set; }
            public virtual int Sealed { get; set; }
            public virtual int Hidden { get; set; }
            public virtual int this[int index] { get => index; set { } }
            public virtual int this[string index] { get => 0; set { } }
        }

        public class B : A<string>
        {
            public override string Getter { get => ""; }
            public override string Setter { set { } }
            public override string Twice { get => ""; }
            public override int Init { get => 1; }
            public override int ProtectedSetter { get => 1; }
            public override int ProtectedGetter { set { } }
            public override int PrivateSetter { get => 1; }
            public override int InternalSetter { get => 1; }
            public override int InternalGetter { set { } }
            protected internal override int ProtectedInternal { get => 1; }
            protected internal override int Mixed { get => 1; }
            public sealed override int Sealed { get => 1; }
            public new virtual int Hidden { get => 1; }
            public override int this[int index] { get => 1; }
            public override int this[string index] { set { } }
        }

        public class C : B
        {
            public override string Twice { get => ""; }
        }
        """;

    static readonly string[] PartialAccessors =
    {
        "get_Getter()", "set_Getter(String)", "get_Setter()", "set_Setter(String)", "get_Twice()", "set_Twice(String)",
        "get_Init()", "set_Init(Int32)", "get_ProtectedSetter()", "set_ProtectedSetter(Int32)",
        "get_ProtectedGetter()", "set_ProtectedGetter(Int32)", "get_PrivateSetter()", "get_InternalSetter()", "set_InternalGetter(Int32)",
        "get_ProtectedInternal()", "set_ProtectedInternal(Int32)", "get_Mixed()", "set_Mixed(Int32)", "get_Hidden()",
        "get_Item(Int32)", "set_Item(Int32,Int32)", "get_Item(String)", "set_Item(String,Int32)",
    };

    [Theory]
    [InlineData("", false)]
    [InlineData(Friend, true)]
    public void CompiledStuntsOverrideInheritedAccessors(string friends, bool internals)
    {
        var consumer = Consumer(friends + Partials, "[assembly: Stunts.Stunt<C>]");
        var expected = PartialAccessors
            .Concat(internals ? new[] { "set_InternalSetter(Int32)", "get_InternalGetter()" } : Array.Empty<string>())
            .OrderBy(x => x, StringComparer.Ordinal);

        Assert.Equal(expected, Methods(ProxyAssembly.Compiled(consumer), Type(consumer, "C")));
        foreach (var overrides in CompiledOverrides(consumer, "C"))
            Assert.Equal(expected, overrides);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(Castle, true)]
    public void DynamicProxyOverridesInheritedAccessors(string friends, bool internals)
    {
        var library = Library(friends + Partials);
        var expected = PartialAccessors
            .Concat(internals ? new[] { "set_InternalSetter(Int32)", "get_InternalGetter()" } : Array.Empty<string>())
            .OrderBy(x => x, StringComparer.Ordinal);

        Assert.Equal(expected, Methods(ProxyAssembly.DynamicProxy, Type(library, "C")));
        // Castle overrides slots, so it also reaches the setter of the hidden property, which C# cannot name.
        Assert.Equal(expected.Append("set_Hidden(Int32)").OrderBy(x => x, StringComparer.Ordinal), DynamicOverrides(library, "C"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FindsTheClosestDeclarationOfAnAccessor(bool metadata)
    {
        var compilation = metadata ? Consumer(Partials) : Library(Partials);
        var proxy = ProxyAssembly.Compiled(compilation);
        var contract = Type(compilation, "B");

        (string?, string?) Declaring(INamedTypeSymbol type, string name)
        {
            var property = type.GetMembers(name).OfType<IPropertySymbol>().Single();
            return (proxy.GetOverridableGetter(property)?.ContainingType.ToDisplayString(),
                proxy.GetOverridableSetter(property)?.ContainingType.ToDisplayString());
        }

        Assert.Equal(("B", "A<string>"), Declaring(contract, "Getter"));
        Assert.Equal(("A<string>", "B"), Declaring(contract, "Setter"));
        Assert.Equal(("C", "A<string>"), Declaring(Type(compilation, "C"), "Twice"));
        Assert.Equal(("B", null), Declaring(contract, "PrivateSetter"));
        Assert.Equal(("B", null), Declaring(contract, "Hidden"));
        Assert.Equal((null, null), Declaring(contract, "Sealed"));
        Assert.Equal(metadata ? (null, "B") : ("A<string>", "B"), Declaring(contract, "InternalGetter"));
    }

    // The override is in an assembly without friend access to the one of the base class.
    [Theory]
    [InlineData("", "set_Both(Int32)", "set_Narrow(Int32)", "set_Mixed(Int32)")]
    // The setter must be protected internal, which the protected property does not allow (CS0273).
    [InlineData(Friend, "set_Narrow(Int32)", "set_Mixed(Int32)", "set_Internal(Int32)")]
    public void OverridesAccessorsInheritedAcrossAssemblies(string friends, params string[] setters)
    {
        var contracts = MetadataReference.CreateFromImage(Emit(Library(friends + """
            public class A
            {
                protected internal virtual int Both { get; set; }
                public virtual int Narrow { get; protected internal set; }
                protected internal virtual int Mixed { get; protected set; }
                public virtual int Internal { get; internal set; }
            }
            """)));
        var overrides = MetadataReference.CreateFromImage(Emit(Compile("Overrides", """
            public class B : A
            {
                protected override int Both { get => 1; }
                public override int Narrow { get => 1; }
                protected override int Mixed { get => 1; }
                public override int Internal { get => 1; }
            }
            """, contracts)));
        var consumer = Compile("Consumer", "[assembly: Stunts.Stunt<A>]\n[assembly: Stunts.Stunt<B>]", contracts, overrides);
        var expected = setters.Concat(new[] { "get_Both()", "get_Narrow()", "get_Mixed()", "get_Internal()" })
            .OrderBy(x => x, StringComparer.Ordinal);

        Assert.Equal(expected, Methods(ProxyAssembly.Compiled(consumer), Type(consumer, "B")));
        foreach (var actual in CompiledOverrides(consumer, "B"))
            Assert.Equal(expected, actual);
    }

    // Ref structs and pointers go through the pipeline in holders, which both emitters write apart.
    [Fact]
    public void OverridesInheritedAccessorsOfHeldTypes()
    {
        var consumer = Consumer("""
            public abstract unsafe class A
            {
                public virtual System.Span<int> Span { get => default; set { } }
                public virtual System.Span<int> Init { get => default; protected init { } }
                public virtual int* Pointer { get => null; set { } }
                public abstract int* Abstract { get; set; }
            }
            public abstract unsafe class B : A
            {
                public override System.Span<int> Span { get => default; }
                public override System.Span<int> Init { get => default; }
                public override int* Pointer { set { } }
                public override int* Abstract { get => null; }
            }
            """, "[assembly: Stunts.Stunt<B>]");
        var expected = new[]
        {
            "get_Abstract()", "get_Init()", "get_Pointer()", "get_Span()",
            "set_Abstract(Int32*)", "set_Init(Span`1)", "set_Pointer(Int32*)", "set_Span(Span`1)",
        };

        Assert.Equal(expected, Methods(ProxyAssembly.Compiled(consumer), Type(consumer, "B")).Select(Pointer));
        foreach (var overrides in CompiledOverrides(consumer, "B"))
            Assert.Equal(expected, overrides.Select(Pointer));

        // A pointer symbol has no metadata name.
        static string Pointer(string method) => method.StartsWith("set_", StringComparison.Ordinal) ? method.Replace("()", "(Int32*)") : method;
    }

    const string RefStructs = """
        public class Contract
        {
            public virtual int Read(System.Span<byte> buffer) => 0;
            public virtual int Read(byte[] buffer) => 0;
            public virtual System.ReadOnlySpan<char> Text => default;
            public virtual System.Span<byte> Buffer { get => default; set { } }
            public virtual int this[System.ReadOnlySpan<char> key] { get => 0; set { } }
            public virtual event System.Action Changed;
        }
        """;

    // Without the holders, which need .NET 9 and C# 13, the stunts inherit the virtual members with a ref struct.
    [Theory]
    [InlineData(LanguageVersion.CSharp12, false)]
    [InlineData(LanguageVersion.CSharp13, true)]
    public void MatchesTheRefStructOverridesOfTheLanguageVersion(LanguageVersion version, bool holders)
    {
        var consumer = Consumer(RefStructs, "[assembly: Stunts.Stunt<Contract>]", version);
        var expected = new[] { "Read(Byte[])", "add_Changed(Action)", "remove_Changed(Action)" }
            .Concat(holders
                ? new[] { "Read(Span`1)", "get_Text()", "get_Buffer()", "set_Buffer(Span`1)", "get_Item(ReadOnlySpan`1)", "set_Item(ReadOnlySpan`1,Int32)" }
                : Array.Empty<string>())
            .OrderBy(x => x, StringComparer.Ordinal);
        var contract = Type(consumer, "Contract");
        var proxy = ProxyAssembly.Compiled(consumer);

        Assert.Equal(expected, Methods(proxy, contract).Select(ArrayRead));
        foreach (var overrides in CompiledOverrides(consumer, "Contract", version))
            Assert.Equal(expected, overrides.Select(ArrayRead));

        // Asking about a single member or accessor gives the same answer.
        Assert.Equal(expected, contract.GetMembers().OfType<IMethodSymbol>()
            .Where(method => proxy.CanOverride(method)).Select(Describe).Select(ArrayRead).OrderBy(x => x, StringComparer.Ordinal));
        foreach (var property in contract.GetMembers().OfType<IPropertySymbol>())
        {
            Assert.Equal(holders, proxy.CanOverride(property));
            Assert.Equal(holders, proxy.GetOverridableGetter(property) != null);
            Assert.Equal(holders && property.Name != "Text", proxy.GetOverridableSetter(property) != null);
        }

        // An array symbol has no metadata name.
        static string ArrayRead(string method) => method == "Read()" ? "Read(Byte[])" : method;
    }

    [Fact]
    public void MatchesTheRefStructOverridesOfDynamicProxy()
    {
        var library = Library(RefStructs);

        Assert.Equal(
            DynamicOverrides(library, "Contract").Select(method => method.Replace("Byte[]", "")),
            Methods(ProxyAssembly.DynamicProxy, Type(library, "Contract")));
    }

    // A proxy must implement them, so UnsafeSignatureAnalyzer reports them instead.
    [Fact]
    public void ReturnsAbstractRefStructMembersWithoutHolders()
    {
        var consumer = Consumer("""
            public abstract class Contract
            {
                public abstract int Read(System.Span<byte> buffer);
                public abstract System.Span<byte> Buffer { get; }
            }
            """, version: LanguageVersion.CSharp12);

        Assert.Equal(new[] { "Read(Span`1)", "get_Buffer()" }, Methods(ProxyAssembly.Compiled(consumer), Type(consumer, "Contract")));
    }

    [Fact]
    public void ReturnsNoAccessorsForInterfacesAndSealedClasses()
    {
        var library = Library("""
            public interface IContract { int Value { get; set; } }
            public class A { public virtual int Value { get; set; } public int NonVirtual { get; set; } }
            public sealed class B : A { public override int Value { get => 1; } }
            """);

        foreach (var proxy in new[] { ProxyAssembly.Compiled(library), ProxyAssembly.DynamicProxy })
        {
            foreach (var property in new[] { ("IContract", "Value"), ("A", "NonVirtual"), ("B", "Value") }
                .Select(x => (IPropertySymbol)Type(library, x.Item1).GetMembers(x.Item2).Single()))
            {
                Assert.Null(proxy.GetOverridableGetter(property));
                Assert.Null(proxy.GetOverridableSetter(property));
            }
        }
    }

    [Fact]
    public void ReturnsNoneForContractsWithoutOverrides()
    {
        var library = Library("""
            public sealed class Sealed { public override string ToString() => ""; }
            public static class Static { }
            public struct Struct { public override string ToString() => ""; }
            public interface IContract { void Run(); }
            public delegate void Handler();
            """);
        var proxy = ProxyAssembly.Compiled(library);

        foreach (var name in new[] { "Sealed", "Static", "Struct", "IContract", "Handler" })
        {
            var type = Type(library, name);
            Assert.Empty(proxy.GetOverridableMembers(type));
            Assert.DoesNotContain(type.GetMembers(), proxy.CanOverride);
        }
    }

    [Fact]
    public void RequiresTheCompilation()
        => Assert.Throws<ArgumentNullException>(() => ProxyAssembly.Compiled(null!));

    [Fact]
    public void AnalyzersIgnoreHiddenSignatures()
    {
        var library = Library("""
            public class A { public virtual ref System.Span<int> Get() => throw null; }
            public class B : A { public new virtual int Get() => 0; }
            """);

        Assert.NotNull(RuntimeSignature.UnsupportedInfo(Type(library, "A"), library));
        Assert.Null(RuntimeSignature.UnsupportedInfo(Type(library, "B"), library));
    }

    static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);

    static IEnumerable<string> Expected(bool internals)
        => (internals ? Always.Concat(Friends) : Always).OrderBy(x => x, StringComparer.Ordinal);

    // The methods the stunt of each emitter overrides, after checking that it compiles.
    static IEnumerable<IEnumerable<string>> CompiledOverrides(Compilation consumer, string contract, LanguageVersion version = LanguageVersion.Latest)
    {
        foreach (var generator in new[] { new StuntGenerator(), new StuntGenerator().WithProcessor(new NoopProcessor()) })
        {
            CSharpGeneratorDriver.Create(new[] { generator.AsSourceGenerator() }, parseOptions: ParseOptions.WithLanguageVersion(version))
                .RunGeneratorsAndUpdateCompilation(consumer, out var updated, out _);
            Assert.Empty(updated.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

            yield return Type(updated, "Stunts." + contract + "Stunt").GetMembers().OfType<IMethodSymbol>()
                .Where(method => method.IsOverride && !IsObjectMember(method.Name))
                .Select(Describe).OrderBy(x => x, StringComparer.Ordinal);
        }
    }

    static IEnumerable<string> DynamicOverrides(Compilation library, string name)
    {
        var contract = Assembly.Load(Emit(library)).GetType(name, true)!;
        var proxy = new DynamicStuntFactory().CreateStunt(typeof(ProxyAssemblyTests).Assembly, contract, System.Type.EmptyTypes, Array.Empty<object>());
        return proxy.GetType()
            .GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(method => method.GetBaseDefinition().DeclaringType!.IsAssignableFrom(contract) && !IsObjectMember(method.Name))
            .Select(method => $"{method.Name}({string.Join(",", method.GetParameters().Select(parameter => parameter.ParameterType.Name))})")
            .OrderBy(x => x, StringComparer.Ordinal);
    }

    static bool IsObjectMember(string name) => name is nameof(ToString) or nameof(Equals) or nameof(GetHashCode);

    static IEnumerable<string> Names(ProxyAssembly proxy, INamedTypeSymbol contract)
        => proxy.GetOverridableMembers(contract).Select(member => member.ContainingType.Name + "." + member.Name);

    static IEnumerable<string> Methods(ProxyAssembly proxy, INamedTypeSymbol contract)
        => proxy.GetOverridableMembers(contract)
            .SelectMany(member => member switch
            {
                IPropertySymbol property => new[] { proxy.GetOverridableGetter(property), proxy.GetOverridableSetter(property) },
                IEventSymbol symbol => new[] { symbol.AddMethod, symbol.RemoveMethod },
                _ => new[] { (IMethodSymbol)member },
            })
            .Where(method => method != null && proxy.CanOverride(method))
            .Select(method => Describe(method!))
            .OrderBy(x => x, StringComparer.Ordinal);

    static string Describe(IMethodSymbol method)
        => $"{method.Name}({string.Join(",", method.Parameters.Select(parameter => parameter.Type.MetadataName))})";

    static INamedTypeSymbol Type(Compilation compilation, string name) => compilation.GetTypeByMetadataName(name)!;

    static CSharpCompilation Library(string source) => Compile("Library_" + Guid.NewGuid().ToString("N"), source);

    static CSharpCompilation Consumer(string library, string source = "", LanguageVersion version = LanguageVersion.Latest)
        => Compile("Consumer", source, version, MetadataReference.CreateFromImage(Emit(Library(library))));

    static CSharpCompilation Compile(string name, string source, params MetadataReference[] references)
        => Compile(name, source, LanguageVersion.Latest, references);

    static CSharpCompilation Compile(string name, string source, LanguageVersion version, params MetadataReference[] references)
        => CSharpCompilation.Create(name,
            new[] { CSharpSyntaxTree.ParseText(source, ParseOptions.WithLanguageVersion(version), name + ".cs", System.Text.Encoding.UTF8) },
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
                .Where(path => Path.GetFileName(path).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(path) == "Stunts.dll")
                .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
                .Concat(references),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

    static byte[] Emit(Compilation compilation)
    {
        using var stream = new MemoryStream();
        compilation.Emit(stream).AssertSuccess();
        return stream.ToArray();
    }

    sealed class NoopProcessor : ISyntaxProcessor
    {
        public ProcessorPhase Phase => ProcessorPhase.Fixup;
        public SyntaxNode Process(SyntaxNode syntax, ProcessorContext context) => syntax;
    }
}
