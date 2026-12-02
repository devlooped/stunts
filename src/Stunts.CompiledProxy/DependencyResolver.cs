using System;
using System.Collections.Immutable;
using System.IO;
using System.Reflection;

namespace Stunts
{
    /// <summary>
    /// Resolves the dependencies of the generator from the directories registered with
    /// <see cref="AddSearchPath"/>, which the compiler does not probe.
    /// </summary>
    /// <remarks>
    /// <c>Stunts.targets</c> sets the compiler-visible <c>StuntsAnalyzerDir</c> property to the
    /// <c>tools/5.0</c> folder of the package, and <see cref="StuntGenerator"/> registers it
    /// before it runs, so the generator's dependencies there need no <c>Analyzer</c> items.
    /// </remarks>
    static class DependencyResolver
    {
        static ImmutableHashSet<string> searchPaths = ImmutableHashSet<string>.Empty;

        static DependencyResolver() => AppDomain.CurrentDomain.AssemblyResolve += OnAssemblyResolve;

        static Assembly? OnAssemblyResolve(object? sender, ResolveEventArgs args)
        {
            var requested = new AssemblyName(args.Name);
            if (requested.Name == null)
                return null;

            foreach (var dir in searchPaths)
            {
                var file = Path.GetFullPath(Path.Combine(dir, requested.Name + ".dll"));
                if (File.Exists(file))
                {
                    var actual = AssemblyName.GetAssemblyName(file);
                    // A simple-name probe has no version. Otherwise, only allow
                    // compatible major/minor versions.
                    if (requested.Version == null ||
                        actual.Version != null &&
                        actual.Version.Major == requested.Version.Major &&
                        actual.Version.Minor >= requested.Version.Minor)
                        return Assembly.LoadFrom(file);
                }
            }

            return null;
        }

        /// <summary>
        /// Adds a directory to the <see cref="AppDomain.AssemblyResolve"/> probing paths when 
        /// loading the generator.
        /// </summary>
        /// <returns>Whether the directory was added or it was already registered.</returns>
        public static bool AddSearchPath(string path)
            => ImmutableInterlocked.Update(ref searchPaths, paths => paths.Add(path));
    }
}
