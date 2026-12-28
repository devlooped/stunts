using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TypeNameFormatter;
using Xunit;

namespace Stunts.AcceptanceTests
{
    public partial class StuntGeneration
    {
        [Theory]
        [InlineData(typeof(IDisposable))]
        [InlineData(typeof(IDisposable), typeof(IComparable))]
        [InlineData(typeof(Newtonsoft.Json.IJsonLineInfo))]
#if NETFRAMEWORK
        [InlineData(typeof(System.Data.Entity.Infrastructure.IDbAsyncEnumerable))]
        [InlineData(typeof(System.Web.Mvc.IController))]
        [InlineData(typeof(System.Web.Http.IHttpActionResult))]
#else
        [InlineData(typeof(Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction))]
        [InlineData(typeof(Microsoft.AspNetCore.Mvc.IActionResult))]
#endif
        public void GenerateCode(params Type[] types)
        {
            var code = @"
using System;
using Stunts;

namespace IntegrationTests
{
    public class Test
    {
        public void Do()
        {
            var stunt = Stunt.Of<$$>();
            Console.WriteLine(stunt.ToString());
        }
    }
}".Replace("$$", string.Join(", ", types.Select(t =>
                     t.GetFormattedName(TypeNameFormatOptions.Namespaces))));

            var (diagnostics, compilation) = GetGeneratedOutput(code, types);

            Assert.Empty(diagnostics);

            var assembly = Emit(compilation);

            var name = StuntNaming.GetFullName(types.First(), types.Skip(1).ToArray());
            var type = assembly.GetType(name, true);
            var stunt = Activator.CreateInstance(type!);

            Assert.IsAssignableFrom<IStunt>(stunt);
            foreach (var t in types)
            {
                Assert.IsAssignableFrom(t, stunt);
            }
        }

        [LongRunningTheory]
        [Trait("LongRunning", "true")]
        [MemberData(nameof(GetTargetTypes), DisableDiscoveryEnumeration = true)]
        public void GenerateCodeFromAssemblies(Type type)
            => GenerateCode(type);

        public static IEnumerable<object[]> GetTargetTypes() => Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll")
            .Select(TryGetAssemblyName)
            .Where(name => name?.Name is string assemblyName &&
                !assemblyName.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal) &&
                !assemblyName.StartsWith("Microsoft.TestPlatform", StringComparison.Ordinal) &&
                !assemblyName.StartsWith("Microsoft.VisualStudio", StringComparison.Ordinal) &&
                !assemblyName.StartsWith("testhost", StringComparison.OrdinalIgnoreCase) &&
                !assemblyName.StartsWith("xunit", StringComparison.OrdinalIgnoreCase) &&
                !assemblyName.StartsWith("Stunt", StringComparison.Ordinal) &&
                !assemblyName.StartsWith("ManualStunts", StringComparison.Ordinal))
            .Select(TryLoadAssembly)
            .Where(assembly => assembly != null)
            .SelectMany(assembly => TryGetExportedTypes(assembly!))
            .Where(type => type.IsInterface && !type.IsGenericTypeDefinition && !type.ContainsGenericParameters && !typeof(Delegate).IsAssignableFrom(type)
                    // Hard-coded exclusions we know don't work
                    && !type.GetCustomAttributesData().Any(d =>
                        d.AttributeType == typeof(ObsoleteAttribute) || // Obsolete types could generate build errors
                        d.AttributeType == typeof(CompilerGeneratedAttribute))
                    && type.Name[0] != '_')  // These are sort of internal too...
            .OrderBy(type => type.FullName, StringComparer.Ordinal)
            .Select(type => new object[] { type });

        static AssemblyName? TryGetAssemblyName(string path)
        {
            try
            {
                return AssemblyName.GetAssemblyName(path);
            }
            catch
            {
                return null;
            }
        }

        static Assembly? TryLoadAssembly(AssemblyName? name)
        {
            if (name == null)
                return null;

            try
            {
                return Assembly.Load(name);
            }
            catch
            {
                return null;
            }
        }

        static Type[] TryGetExportedTypes(Assembly assembly)
        {
            try
            {
                return assembly.GetExportedTypes();
            }
            catch
            {
                return Array.Empty<Type>();
            }
        }

        sealed class LongRunningTheoryAttribute : TheoryAttribute
        {
            const string EnvVar = "STUNTS_LONG_RUNNING";

            public LongRunningTheoryAttribute()
            {
                var value = Environment.GetEnvironmentVariable(EnvVar);
                if (!string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(value, "1", StringComparison.Ordinal))
                {
                    Skip = $"Long-running assembly scan. Set {EnvVar}=true to run.";
                }
            }
        }
    }
}