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

        Assert.Equal(expected, Methods(ProxyAssembly.Compiled(consumer.Assembly), Type(consumer, "Contract")));

        foreach (var generator in new[] { new StuntGenerator(), new StuntGenerator().WithProcessor(new NoopProcessor()) })
        {
            CSharpGeneratorDriver.Create(new[] { generator.AsSourceGenerator() }, parseOptions: ParseOptions)
                .RunGeneratorsAndUpdateCompilation(consumer, out var updated, out _);
            Assert.Empty(updated.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

            var stunt = Type(updated, "Stunts.ContractStunt");
            Assert.Equal(expected, stunt.GetMembers().OfType<IMethodSymbol>()
                .Where(method => method.IsOverride && !IsObjectMember(method.Name))
                .Select(Describe).OrderBy(x => x, StringComparer.Ordinal));
        }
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

        var contract = Assembly.Load(Emit(library)).GetType("Contract", true)!;
        var proxy = new DynamicStuntFactory().CreateStunt(GetType().Assembly, contract, System.Type.EmptyTypes, Array.Empty<object>());
        Assert.Equal(expected, proxy.GetType()
            .GetMethods(BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Where(method => method.GetBaseDefinition().DeclaringType!.IsAssignableFrom(contract) && !IsObjectMember(method.Name))
            .Select(method => $"{method.Name}({string.Join(",", method.GetParameters().Select(parameter => parameter.ParameterType.Name))})")
            .OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void ReadsTheAttributeOfTheAssemblyBeingCompiled()
    {
        var other = Library(Contracts);
        var friend = Library(Castle + Contracts);

        // Its own internals are accessible to compile-time proxies, not to the assembly that Castle emits.
        Assert.Equal(Expected(true), Methods(ProxyAssembly.Compiled(other.Assembly), Type(other, "Contract")));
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
        var proxy = ProxyAssembly.Compiled(library.Assembly);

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
        Assert.Equal(expected, Names(ProxyAssembly.Compiled(compilation.Assembly), Type(compilation, "Employee")).OrderBy(x => x));
        Assert.Equal(expected, Names(ProxyAssembly.DynamicProxy, Type(compilation, "Person")).OrderBy(x => x));
    }

    [Fact]
    public void SkipsPropertiesWithoutAnAccessibleAccessor()
    {
        var consumer = Consumer("""
            public class A { public virtual int Value { get; internal set; } }
            public class B : A { public override int Value { internal set { } } }
            """);

        Assert.Empty(ProxyAssembly.Compiled(consumer.Assembly).GetOverridableMembers(Type(consumer, "B")));
        Assert.Single(ProxyAssembly.Compiled(consumer.Assembly).GetOverridableMembers(Type(consumer, "A")));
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
        var proxy = ProxyAssembly.Compiled(library.Assembly);

        foreach (var name in new[] { "Sealed", "Static", "Struct", "IContract", "Handler" })
        {
            var type = Type(library, name);
            Assert.Empty(proxy.GetOverridableMembers(type));
            Assert.DoesNotContain(type.GetMembers(), proxy.CanOverride);
        }
    }

    [Fact]
    public void RequiresTheCompiledAssembly()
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

    static bool IsObjectMember(string name) => name is nameof(ToString) or nameof(Equals) or nameof(GetHashCode);

    static IEnumerable<string> Names(ProxyAssembly proxy, INamedTypeSymbol contract)
        => proxy.GetOverridableMembers(contract).Select(member => member.ContainingType.Name + "." + member.Name);

    static IEnumerable<string> Methods(ProxyAssembly proxy, INamedTypeSymbol contract)
        => proxy.GetOverridableMembers(contract)
            .SelectMany(member => member switch
            {
                IPropertySymbol property => new[] { property.GetMethod, property.SetMethod },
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

    static CSharpCompilation Consumer(string library, string source = "")
        => Compile("Consumer", source, MetadataReference.CreateFromImage(Emit(Library(library))));

    static CSharpCompilation Compile(string name, string source, params MetadataReference[] references)
        => CSharpCompilation.Create(name,
            new[] { CSharpSyntaxTree.ParseText(source, ParseOptions, name + ".cs", System.Text.Encoding.UTF8) },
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
