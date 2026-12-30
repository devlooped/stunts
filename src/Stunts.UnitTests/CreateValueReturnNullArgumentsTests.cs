using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Stunts.UnitTests
{
    public class CreateValueReturnNullArgumentsTests
    {
        public interface ILookup
        {
            bool TryGet(string key, out string? value);

            bool TryUpdate(string key, ref string? value);
        }

        [Fact]
        public void CreateValueReturn_WithNullArgumentsCollection_ThrowsArgumentNullException()
        {
            var method = typeof(ILookup).GetMethod(nameof(ILookup.TryGet))!;
            var call = MethodInvocation.Create(new object(), method, "k", "initial");

            var exception = Assert.Throws<ArgumentNullException>(() => call.CreateValueReturn(false, null!));

            Assert.Equal("arguments", exception.ParamName);
            Assert.Contains("Arguments", exception.Message);
            Assert.Contains("default(string?)", exception.Message);
        }

        [Fact]
        public void CreateValueReturn_WithNullArgumentsCollection_DynamicStunt_ThrowsArgumentNullException()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());

            ILookup lookup = Stunt.For<ILookup>()
                .AddBehavior(
                    (call, _) => call.CreateValueReturn(false, null!),
                    call => !call.MethodBase.IsConstructor)
                .ToObject();

            var exception = Assert.Throws<ArgumentNullException>(() => lookup.TryGet("k", out _));

            Assert.Equal("arguments", exception.ParamName);
            Assert.Contains("Arguments", exception.Message);
            Assert.Contains("default(string?)", exception.Message);
        }

        [Fact]
        public void CreateValueReturn_WithTypedNull_DynamicStunt_SetsOutAndRefToNull()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());

            ILookup lookup = Stunt.For<ILookup>()
                .AddBehavior(
                    (call, _) => call.CreateValueReturn(false, default(string?)),
                    call => !call.MethodBase.IsConstructor)
                .ToObject();

            string? outValue = "before";
            Assert.False(lookup.TryGet("k", out outValue));
            Assert.Null(outValue);

            string? refValue = "before";
            Assert.False(lookup.TryUpdate("k", ref refValue));
            Assert.Null(refValue);
        }

        [Fact]
        public void CreateValueReturn_WithInvocationArguments_DynamicStunt_KeepsArguments()
        {
            using var factory = StuntFactory.UseAmbient(new DynamicStuntFactory());

            ILookup lookup = Stunt.For<ILookup>()
                .AddBehavior((call, _) =>
                {
                    if (call.MethodBase.Name == nameof(ILookup.TryGet))
                        call.Arguments.SetValue("value", "kept");

                    return call.CreateValueReturn(false, call.Arguments);
                },
                call => !call.MethodBase.IsConstructor)
                .ToObject();

            string? refValue = "kept";
            Assert.False(lookup.TryUpdate("k", ref refValue));
            Assert.Equal("kept", refValue);

            string? outValue = "before";
            Assert.False(lookup.TryGet("k", out outValue));
            Assert.Equal("kept", outValue);
        }

        [Fact]
        public void CreateValueReturn_CompiledStunt_ThrowsOnNullCollectionAndSetsTypedNullAndKeepsArguments()
        {
            var result = RunCompiled(
                """
                #nullable enable
                using System;
                using Stunts;
                using Xunit;

                public interface ILookup
                {
                    bool TryGet(string key, out string? value);

                    bool TryUpdate(string key, ref string? value);
                }

                public static class Runner
                {
                    public static bool Run()
                    {
                        ILookup nullThrows = Stunt.For<ILookup>()
                            .AddBehavior(
                                (call, _) => call.CreateValueReturn(false, null!),
                                call => !call.MethodBase.IsConstructor)
                            .ToObject();

                        var exception = Assert.Throws<ArgumentNullException>(() => nullThrows.TryGet("k", out _));
                        Assert.Equal("arguments", exception.ParamName);
                        Assert.Contains("Arguments", exception.Message);
                        Assert.Contains("default(string?)", exception.Message);

                        ILookup typedNull = Stunt.For<ILookup>()
                            .AddBehavior(
                                (call, _) => call.CreateValueReturn(false, default(string?)),
                                call => !call.MethodBase.IsConstructor)
                            .ToObject();

                        string? outValue = "before";
                        Assert.False(typedNull.TryGet("k", out outValue));
                        Assert.Null(outValue);

                        string? refValue = "before";
                        Assert.False(typedNull.TryUpdate("k", ref refValue));
                        Assert.Null(refValue);

                        ILookup keepArgs = Stunt.For<ILookup>()
                            .AddBehavior((call, _) =>
                            {
                                if (call.MethodBase.Name == nameof(ILookup.TryGet))
                                    call.Arguments.SetValue("value", "kept");

                                return call.CreateValueReturn(false, call.Arguments);
                            },
                            call => !call.MethodBase.IsConstructor)
                            .ToObject();

                        string? keptRef = "kept";
                        Assert.False(keepArgs.TryUpdate("k", ref keptRef));
                        Assert.Equal("kept", keptRef);

                        string? keptOut = "before";
                        Assert.False(keepArgs.TryGet("k", out keptOut));
                        Assert.Equal("kept", keptOut);

                        return true;
                    }
                }
                """);

            Assert.True(result);
        }

        static bool RunCompiled(string source)
        {
            var args = CSharpCommandLineParser.Default.Parse(
                File.ReadAllLines("csc.txt"),
                ThisAssembly.Project.MSBuildProjectDirectory,
                sdkDirectory: null);

            var parseOptions = ((CSharpParseOptions)args.ParseOptions)
                .WithLanguageVersion(LanguageVersion.Latest)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());

            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));

            var metadata = args.MetadataReferences
                .Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib)
                    ? MetadataReference.CreateFromFile(lib)
                    : MetadataReference.CreateFromFile(x.Reference))
                .ToArray();

            var trees = new[]
            {
                CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs", encoding: Encoding.UTF8),
                CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.CompiledFactory.cs"), parseOptions, path: "Stunt.CompiledFactory.cs", encoding: Encoding.UTF8),
                CSharpSyntaxTree.ParseText(source, parseOptions, path: "Consumer.cs", encoding: Encoding.UTF8),
            };

            var compilation = CSharpCompilation.Create(
                "CreateValueReturnNullArguments_" + Guid.NewGuid().ToString("N"),
                trees,
                metadata,
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

            var optionsProvider = EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                "*.editorconfig", SearchOption.TopDirectoryOnly));

            CSharpGeneratorDriver.Create(
                generators: new[] { new StuntGenerator().AsSourceGenerator() },
                parseOptions: parseOptions,
                optionsProvider: optionsProvider)
                .RunGeneratorsAndUpdateCompilation(compilation, out var updated, out var diagnostics);

            Assert.Empty(diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error));
            Assert.Empty(updated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            return (bool)updated.Emit(false).GetType("Runner")!.GetMethod("Run")!.Invoke(null, null)!;
        }
    }
}
