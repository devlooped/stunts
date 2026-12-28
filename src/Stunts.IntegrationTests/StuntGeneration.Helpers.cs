using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Stunts.AcceptanceTests
{
    partial class StuntGeneration
    {
        static readonly ConcurrentDictionary<string, MetadataReference> referenceCache = new(StringComparer.OrdinalIgnoreCase);
        static readonly Lazy<SyntaxTree> stuntTree = new(() =>
            CSharpSyntaxTree.ParseText(
                File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Stunt", "Stunt.cs")),
                path: "Stunt.cs"));

        static (ImmutableArray<Diagnostic>, Compilation) GetGeneratedOutput(string source, Type[] targetTypes, [CallerMemberName] string? test = null)
        {
            var syntaxTree = CSharpSyntaxTree.ParseText(source, path: test + ".cs");
            var references = GetMetadataReferences(targetTypes);

            var compilation = CSharpCompilation.Create(
                $"{test}_{Guid.NewGuid():N}",
                new SyntaxTree[]
                {
                    syntaxTree,
                    stuntTree.Value,
                },
                references,
                new CSharpCompilationOptions(
                    OutputKind.DynamicallyLinkedLibrary,
                    allowUnsafe: true,
                    specificDiagnosticOptions: new Dictionary<string, ReportDiagnostic>
                    {
                        ["CS1701"] = ReportDiagnostic.Suppress,
                        ["CS1702"] = ReportDiagnostic.Suppress,
                    }));

            var diagnostics = compilation.GetDiagnostics()
                .RemoveAll(d => d.Severity is DiagnosticSeverity.Hidden or DiagnosticSeverity.Info);
            if (diagnostics.Any())
                return (diagnostics, compilation);

            var driver = CSharpGeneratorDriver.Create(new StuntGenerator().AsSourceGenerator());
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out diagnostics);
            diagnostics = diagnostics
                .RemoveAll(d => d.Severity is DiagnosticSeverity.Hidden or DiagnosticSeverity.Info);

            return (diagnostics, output);
        }

        static List<MetadataReference> GetMetadataReferences(Type[] targetTypes)
        {
            var locations = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            {
                foreach (var path in tpa.Split(new[] { Path.PathSeparator }, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (File.Exists(path))
                        locations.Add(path);
                }
            }

            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<Assembly>();

            void Enqueue(Assembly? assembly)
            {
                if (assembly == null || assembly.IsDynamic || string.IsNullOrEmpty(assembly.Location))
                    return;

                if (visited.Add(assembly.FullName ?? assembly.Location))
                    queue.Enqueue(assembly);
            }

            Enqueue(typeof(StuntGeneration).Assembly);
            Enqueue(typeof(StuntNaming).Assembly);

            foreach (var type in targetTypes)
                Enqueue(type.Assembly);

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                Enqueue(assembly);

            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                locations.Add(current.Location);

                foreach (var referenced in current.GetReferencedAssemblies())
                {
                    if (!visited.Contains(referenced.FullName))
                    {
                        try
                        {
                            Enqueue(Assembly.Load(referenced));
                        }
                        catch
                        {
                        }
                    }
                }
            }

            return locations
                .Select(path => referenceCache.GetOrAdd(path, static p => MetadataReference.CreateFromFile(p)))
                .ToList();
        }

        static Assembly Emit(Compilation compilation)
        {
            using var stream = new MemoryStream();
            var result = compilation.Emit(stream);

            if (!result.Success)
            {
                Assert.Fail(
                    "Emit failed:\r\n" +
                    Environment.NewLine +
                    string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.ToString())));
            }

            stream.Seek(0, SeekOrigin.Begin);
            return Assembly.Load(stream.ToArray());
        }
    }
}
