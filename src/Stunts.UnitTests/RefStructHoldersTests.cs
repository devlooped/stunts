using System;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Stunts.UnitTests
{
    public class RefStructHoldersTests
    {
        [Fact]
        public void HoldersAreInStunts()
        {
            Assert.Same(typeof(StructRef).Assembly, typeof(StructRef<>).Assembly);
            Assert.Same(typeof(StructRef).Assembly, typeof(SpanRef<>).Assembly);
            Assert.Same(typeof(StructRef).Assembly, typeof(ReadOnlySpanRef<>).Assembly);
            Assert.False(typeof(StructRef<>).IsSealed);
            Assert.True(typeof(SpanRef<>).IsSealed);
            Assert.True(typeof(ReadOnlySpanRef<>).IsSealed);
        }

        [Fact]
        public void HolderRefersToTheLiveSpanUntilInvalidated()
        {
            Span<int> span = new[] { 1, 2, 3 };
            var holder = new SpanRef<int>(ref span);

            holder.Value[1] = 42;
            Assert.Equal(42, span[1]);

            holder.Invalidate(ref span);
            Assert.Throws<InvalidOperationException>(() => holder.Value.Length);
        }

        [Fact]
        public void SupportedWhenTheCompilationSeesStunts()
        {
            var compilation = CompilationWith(typeof(StructRef).Assembly.Location);

            Assert.True(RefStructHolders.Referenced(compilation));
            Assert.True(RefStructHolders.Supported(compilation, new CSharpParseOptions(LanguageVersion.CSharp13)));
        }

        [Theory]
        [InlineData(LanguageVersion.CSharp9)]
        [InlineData(LanguageVersion.CSharp12)]
        public void NotSupportedBeforeCSharp13(LanguageVersion languageVersion)
        {
            var compilation = CompilationWith(typeof(StructRef).Assembly.Location);

            Assert.False(RefStructHolders.Supported(compilation, new CSharpParseOptions(languageVersion)));
        }

        [Fact]
        public void NotSupportedWithoutTheHoldersOfStunts()
        {
            // A .NET 9 or later runtime is not enough: the holders come from Stunts.dll.
            var compilation = CompilationWith();

            Assert.True(compilation.SupportsRuntimeCapability(RuntimeCapability.ByRefLikeGenerics));
            Assert.False(RefStructHolders.Referenced(compilation));
            Assert.False(RefStructHolders.Supported(compilation, new CSharpParseOptions(LanguageVersion.Latest)));
        }

        static CSharpCompilation CompilationWith(params string[] references)
        {
            var framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

            return CSharpCompilation.Create(
                "RefStructHolders",
                new[] { CSharpSyntaxTree.ParseText("class C {}") },
                new[] { typeof(object).Assembly.Location, Path.Combine(framework, "System.Runtime.dll") }
                    .Concat(references)
                    .Select(path => MetadataReference.CreateFromFile(path)),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        }
    }
}
