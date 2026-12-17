using System;
using System.Reflection;
using Stunts.CodeAnalysis;
using Xunit;

namespace Stunts.UnitTests
{
    public class RuntimeAssemblyVersionTests
    {
        static readonly Version PinnedVersion = new(1, 0, 0, 0);

        [Theory]
        [InlineData(typeof(IStunt))]
        [InlineData(typeof(CacheBehavior))]
        [InlineData(typeof(DynamicStuntFactory))]
        public void RuntimeAssemblies_PinAssemblyVersionTo1_0_0_0_AndKeepBuildVersions(Type markerType)
        {
            var assembly = markerType.Assembly;
            var testAssembly = typeof(RuntimeAssemblyVersionTests).Assembly;

            Assert.Equal(PinnedVersion, assembly.GetName().Version);

            var expectedFileVersion = testAssembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
            var actualFileVersion = assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;
            Assert.False(string.IsNullOrEmpty(expectedFileVersion));
            Assert.Equal(expectedFileVersion, actualFileVersion);

            var actualInfoVersion = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            Assert.False(string.IsNullOrEmpty(actualInfoVersion));

            var infoVersionPrefix = actualInfoVersion!.Split('+')[0];
            Assert.Equal(ThisAssembly.Project.Version, infoVersionPrefix);

            if (testAssembly.GetName().Version != PinnedVersion)
                Assert.NotEqual("1.0.0.0", actualFileVersion);

            if (ThisAssembly.Project.Version != "1.0.0")
                Assert.NotEqual("1.0.0", infoVersionPrefix);
        }

        [Theory]
        [InlineData(typeof(StuntGenerator))]
        [InlineData(typeof(ValidateTypesAnalyzer))]
        [InlineData(typeof(AddPartialCodeFix))]
        public void CompilerAssemblies_KeepUnpinnedAssemblyVersion(Type markerType)
        {
            var assemblyVersion = markerType.Assembly.GetName().Version;
            var expectedAssemblyVersion = typeof(RuntimeAssemblyVersionTests).Assembly.GetName().Version;

            Assert.Equal(expectedAssemblyVersion, assemblyVersion);

            if (expectedAssemblyVersion != PinnedVersion)
                Assert.NotEqual(PinnedVersion, assemblyVersion);
        }
    }
}
