using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Stunts.UnitTests
{
    /// <summary>
    /// Runs all the scenarios in the Scenarios and Castle folders using the source
    /// generator to process them.
    /// </summary>
    public class Scenarios
    {
        static readonly HashSet<string> additionalSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "IRunnable.cs",
            "Stunt.cs",
            "Stunt.StaticFactory.cs"
        };

        // Run particular scenarios using the TD.NET ad-hoc runner.
        public void RunScenario() => new Scenarios().Run(ThisAssembly.Constants.Scenarios.ClassBaseAbstractType);

        [Theory]
        [MemberData(nameof(GetScenarios))]
        public void Run(string path)
        {
            // Getting the generated output can be flaky sometimes, so retry
            var (diagnostics, compilation) = Retry(() => GetGeneratedOutput(
                Path.IsPathRooted(path) ? path :
                Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, path)));

            Assert.True(diagnostics.IsEmpty,
                "Generated code produced diagnostics:\r\n" +
                Environment.NewLine +
                string.Join(Environment.NewLine, diagnostics.Where(d => d.Id != "CS0436").Select(d => d.ToString())));

            var assembly = compilation.Emit();
            var type = assembly.GetTypes().FirstOrDefault(t => t.GetInterfaces().Any(i => i.Name == nameof(IRunnable)));

            Assert.NotNull(type);

            try
            {
                var runnable = Activator.CreateInstance(type);
                type.InvokeMember("Run", BindingFlags.Public | BindingFlags.Instance | BindingFlags.InvokeMethod, null, runnable, null);
            }
            catch (TargetInvocationException tie)
            {
                ExceptionDispatchInfo.Capture(tie.InnerException).Throw();
            }
        }

        T Retry<T>(Func<T> func, int times = 2)
        {
            for (var i = 1; i <= times; i++)
            {
                try
                {
                    return func();
                }
                catch (Exception) when (i < times)
                {
                    Thread.Sleep(500);
                    GC.Collect();
                }
            }

            return default;
        }

        public static IEnumerable<object[]> GetScenarios()
            => new[] { "Scenarios", "Castle" }
                .SelectMany(folder => Directory.EnumerateFiles(
                    Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, folder), "*.cs"))
                .Select(file => new object[]
                {
                    Path.Combine(
                        Path.GetFileName(Path.GetDirectoryName(file)),
                        Path.GetFileName(file))
                });

        static ISourceGenerator NativeValidationGenerator()
        {
            var path = Path.Combine(AppContext.BaseDirectory, "NativeValidation.Generator.dll");
            var assembly = Assembly.LoadFrom(path);
            var type = assembly.GetType("Devlooped.DataAnnotations.NativeValidationGenerator", throwOnError: true);
            return ((IIncrementalGenerator)Activator.CreateInstance(type)).AsSourceGenerator();
        }

        static Scenarios()
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                var requested = new AssemblyName(args.Name);
                if (requested.Name == null)
                    return null;

                var file = Path.GetFullPath(requested.Name + ".dll");
                if (File.Exists(file))
                    return Assembly.LoadFrom(file);

                return null;
            };
        }

        static (ImmutableArray<Diagnostic>, Compilation) GetGeneratedOutput(string path)
        {
            var libs = new HashSet<string>(File.ReadAllLines("lib.txt"), StringComparer.OrdinalIgnoreCase)
                .Distinct(FileNameEqualityComparer.Default)
                .ToDictionary(x => Path.GetFileName(x));

            var args = CSharpCommandLineParser.Default.Parse(
                File.ReadAllLines("csc.txt"), ThisAssembly.Project.MSBuildProjectDirectory, sdkDirectory: null);

            // net10 csc passes /features:InterceptorsNamespaces. The generator builds its
            // trees with default parse options, and Roslyn refuses to mix those features.
            var parseOptions = args.ParseOptions
                .WithLanguageVersion(LanguageVersion.Latest)
                .WithFeatures(Enumerable.Empty<KeyValuePair<string, string>>());

            var syntaxTree = CSharpSyntaxTree.ParseText(
                File.ReadAllText(path),
                options: parseOptions,
                path: new FileInfo(path).FullName,
                encoding: Encoding.UTF8);

            var sources = new List<SyntaxTree>
            {
                syntaxTree
            };

            foreach (var source in args.SourceFiles.Where(x => additionalSources.Contains(Path.GetFileName(x.Path))))
            {
                var filePath = source.Path;
                var fileName = filePath.StartsWith(ThisAssembly.Project.MSBuildProjectDirectory) ?
                    filePath.Substring(ThisAssembly.Project.MSBuildProjectDirectory.Length).TrimStart(Path.DirectorySeparatorChar) :
                    filePath;

                sources.Add(CSharpSyntaxTree.ParseText(
                    File.ReadAllText(filePath),
                    options: parseOptions,
                    path: filePath,
                    encoding: Encoding.UTF8));
            }

            foreach (var thisAssemblyFile in Directory.EnumerateFiles(
                Path.Combine(
                    ThisAssembly.Project.MSBuildProjectDirectory,
                    ThisAssembly.Project.IntermediateOutputPath,
                    "generated"),
                "ThisAssembly.*.cs",
                SearchOption.AllDirectories))
            {
                sources.Add(CSharpSyntaxTree.ParseText(
                    File.ReadAllText(thisAssemblyFile),
                    options: parseOptions,
                    path: thisAssemblyFile,
                    encoding: Encoding.UTF8));
            }

            Compilation compilation = CSharpCompilation.Create(
                Path.GetFileNameWithoutExtension(path),
                sources,
                args.MetadataReferences.Select(x => libs.TryGetValue(Path.GetFileName(x.Reference), out var lib) ?
                    MetadataReference.CreateFromFile(lib) :
                    MetadataReference.CreateFromFile(x.Reference)),
                args.CompilationOptions.WithCryptoKeyFile(null).WithOutputKind(OutputKind.DynamicallyLinkedLibrary));

            Predicate<Diagnostic> ignored = d =>
                d.Severity == DiagnosticSeverity.Hidden ||
                d.Severity == DiagnosticSeverity.Info;

            // Warnings in the scenario itself still fail here. Errors may name types
            // the generator emits, so those are checked on the compilation after generation.
            var before = compilation.GetDiagnostics().RemoveAll(ignored);
            if (before.Any(d => d.Severity != DiagnosticSeverity.Error))
                return (before, compilation);

            GeneratorDriver driver = CSharpGeneratorDriver.Create(
                new ISourceGenerator[] { new StuntGenerator().AsSourceGenerator(), new SignatureRefGenerator().AsSourceGenerator(), NativeValidationGenerator() },
                parseOptions: parseOptions,
                optionsProvider: EditorConfigOptionsProvider.Create(Directory.EnumerateFiles(
                    Path.Combine(ThisAssembly.Project.MSBuildProjectDirectory, ThisAssembly.Project.IntermediateOutputPath),
                    "*.editorconfig", SearchOption.TopDirectoryOnly)));

            // Don't timeout if we're debugging.
            var token = Debugger.IsAttached ? default : new CancellationTokenSource(5000).Token;

            driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics, token);
            diagnostics = output.GetDiagnostics().RemoveAll(ignored).RemoveAll(d => d.Severity != DiagnosticSeverity.Error);

            if (bool.TryParse(ThisAssembly.Project.EmitCompilerGeneratedFiles, out var emit) && emit)
            {
                // Not under "generated", since ThisAssembly.*.cs sources are collected recursively from there.
                var outputDir = Path.Combine(
                    ThisAssembly.Project.MSBuildProjectDirectory,
                    ThisAssembly.Project.IntermediateOutputPath,
                    "scenarios",
                    Path.GetFileNameWithoutExtension(path));

                if (Directory.Exists(outputDir))
                    Directory.Delete(outputDir, true);

                Directory.CreateDirectory(outputDir);

                foreach (var source in driver.GetRunResult().Results.SelectMany(x => x.GeneratedSources))
                    File.WriteAllText(Path.Combine(outputDir, source.HintName), source.SourceText.ToString(), Encoding.UTF8);
            }

            return (diagnostics, output);
        }
    }
}
