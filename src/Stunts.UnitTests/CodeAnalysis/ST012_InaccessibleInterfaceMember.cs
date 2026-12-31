using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Stunts.CodeAnalysis;
using Xunit;

namespace Stunts.UnitTests;

public class ST012_InaccessibleInterfaceMember
{
    const string Contract = "public interface IContract { object Subject { get; internal set; } }";

    [Theory]
    [InlineData("public object Subject { get; }", "CS0535")]
    [InlineData("object IContract.Subject { get; set; }", "CS0122")]
    public void CompilerRejectsBothWaysToImplementExternalInternalSetter(string property, string expected)
    {
        var compilation = Consumer($"public class Implementation : IContract {{ {property} }}");

        Assert.Contains(compilation.GetDiagnostics(), diagnostic =>
            diagnostic.Severity == DiagnosticSeverity.Error && diagnostic.Id == expected);
    }

    [Fact]
    public void ReportsExternalInternalSetter()
    {
        var compilation = Consumer(Factory("IContract"));
        var diagnostic = Assert.Single(Analyze(compilation));

        Assert.Equal("ST012", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("IContract.Subject.set", diagnostic.GetMessage());
    }

    [Fact]
    public void ReportsInheritedInternalSetter()
    {
        var compilation = Consumer(Factory("IDerived"), Contract + " public interface IDerived : IContract { }");

        Assert.Single(Analyze(compilation));
    }

    [Fact]
    public void AllowsSetterInSameAssembly()
    {
        var compilation = Consumer(Contract + Factory("IContract"), "public class Unrelated { }");

        Assert.Empty(Analyze(compilation));
    }

    [Fact]
    public void AllowsFriendAssembly()
    {
        var compilation = Consumer(Factory("IContract"),
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Consumer\")]\n" + Contract);

        Assert.Empty(Analyze(compilation));
    }

    [Fact]
    public void AllowsExistingClassImplementation()
    {
        var compilation = Consumer(Factory("Existing"),
            Contract + " public class Existing : IContract { public object Subject { get; set; } }");

        Assert.Empty(Analyze(compilation));
    }

    [Fact]
    public void ReportsExternalInternalMethod()
    {
        const string methodContract = "public interface IContract { internal int Apply(int value); }";
        var compilation = Consumer(Factory("IContract"), methodContract);
        var diagnostic = Assert.Single(Analyze(compilation));

        Assert.Equal("ST012", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("IContract.Apply(int)", diagnostic.GetMessage());
    }

    [Fact]
    public void ReportsExternalInternalMethodOnAdditionalInterface()
    {
        const string methodContract = "public class BaseControl { } public interface IPresentation { internal int PointToScreen(int point); }";
        var compilation = Consumer("""
            public static class Factory
            {
                [Stunts.StuntGenerator]
                public static T Create<T, T1>() => default;
                public static object Run() => Create<BaseControl, IPresentation>();
            }
            """, methodContract);
        var diagnostic = Assert.Single(Analyze(compilation));

        Assert.Equal("ST012", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("IPresentation.PointToScreen(int)", diagnostic.GetMessage());
    }

    [Fact]
    public void ReportsExternalProtectedInternalMethodWithoutFriendAccess()
    {
        const string methodContract = "public interface IContract { protected internal void Apply(); }";
        var compilation = Consumer(Factory("IContract"), methodContract);
        var diagnostic = Assert.Single(Analyze(compilation));

        Assert.Equal("ST012", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("IContract.Apply()", diagnostic.GetMessage());
    }

    [Fact]
    public void ReportsExternalInternalEvent()
    {
        const string eventContract = "public interface IContract { internal event System.EventHandler? Changed; }";
        var compilation = Consumer(Factory("IContract"), eventContract);
        var diagnostic = Assert.Single(Analyze(compilation));

        Assert.Equal("ST012", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("IContract.Changed", diagnostic.GetMessage());
    }

    [Fact]
    public void AllowsFriendInternalMethodAndAdditionalInterface()
    {
        const string friendContract = """
            [assembly: System.Runtime.CompilerServices.InternalsVisibleTo("Consumer")]
            public class BaseControl { }
            public interface ITransition { internal int Apply(int value); }
            public interface IPresentation { internal int PointToScreen(int point); }
            """;
        var compilation = Consumer("""
            public static class Factory
            {
                [Stunts.StuntGenerator]
                public static T Create<T>() => default;
                [Stunts.StuntGenerator]
                public static T Create<T, T1>() => default;
                public static object Run() => (Create<ITransition>(), Create<BaseControl, IPresentation>());
            }
            """, friendContract);

        Assert.Empty(Analyze(compilation));
    }

    static string Factory(string type) => $$"""
        public static class Factory
        {
            [Stunts.StuntGenerator]
            public static T Create<T>() => default;
            public static object Run() => Create<{{type}}>();
        }
        """;

    static Diagnostic[] Analyze(Compilation compilation)
        => compilation.WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new ValidateTypesAnalyzer()))
            .GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult().ToArray();

    static CSharpCompilation Consumer(string source, string contract = Contract)
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)).ToArray();
        var dependency = CSharpCompilation.Create("Contracts", new[] { CSharpSyntaxTree.ParseText(contract) }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var emitted = dependency.Emit(stream);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics));
        return CSharpCompilation.Create("Consumer", new[] { CSharpSyntaxTree.ParseText(source) },
            references.Append(MetadataReference.CreateFromImage(stream.ToArray())),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }
}
