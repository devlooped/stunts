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
            Assert.True(RefStructHolders.Supported(compilation));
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

        [Fact]
        public void NotSupportedWithoutByRefLikeGenericsRuntimeCapability()
        {
            // Even when net9.0/Stunts.dll is referenced, a compilation targeting a pre-.NET 9 runtime
            // (without RuntimeFeature.ByRefLikeGenerics) must not be treated as supporting holders.
            var compilation = CSharpCompilation.Create(
                "RefStructHolders",
                new[]
                {
                    CSharpSyntaxTree.ParseText("""
                        namespace System
                        {
                            public class Object { }
                            public abstract class ValueType { }
                            public abstract class Enum : ValueType { }
                            public class Attribute { }
                            public class String { }
                            public struct Void { }
                            public struct Boolean { }
                            public struct Int32 { }
                        }
                        """, new CSharpParseOptions(LanguageVersion.Latest)),
                },
                new[] { MetadataReference.CreateFromFile(typeof(StructRef).Assembly.Location) },
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            Assert.False(compilation.SupportsRuntimeCapability(RuntimeCapability.ByRefLikeGenerics));
            Assert.NotNull(compilation.GetTypeByMetadataName("Stunts.StructRef`1"));
            Assert.NotNull(compilation.GetTypeByMetadataName("Stunts.SpanRef`1"));
            Assert.NotNull(compilation.GetTypeByMetadataName("Stunts.ReadOnlySpanRef`1"));
            Assert.False(RefStructHolders.Referenced(compilation));
            Assert.False(RefStructHolders.Supported(compilation, new CSharpParseOptions(LanguageVersion.Latest)));
            Assert.False(RefStructHolders.Supported(compilation));
        }

        [Theory]
        [InlineData(true, true, true, true)]
        [InlineData(false, true, true, false)]
        [InlineData(true, false, true, false)]
        [InlineData(true, true, false, false)]
        public void RequiresAllHolderTypes(bool hasStructRef, bool hasSpanRef, bool hasReadOnlySpanRef, bool expected)
        {
            var declarations = string.Join("\n", new[]
            {
                hasStructRef ? "public class StructRef<T> where T : allows ref struct { }" : "",
                hasSpanRef ? "public sealed class SpanRef<T> { }" : "",
                hasReadOnlySpanRef ? "public sealed class ReadOnlySpanRef<T> { }" : "",
            });
            var compilation = CompilationWithSource($"namespace Stunts {{ {declarations} }}");

            Assert.True(compilation.SupportsRuntimeCapability(RuntimeCapability.ByRefLikeGenerics));
            Assert.Equal(expected, RefStructHolders.Referenced(compilation));
            Assert.Equal(expected, RefStructHolders.Supported(compilation, new CSharpParseOptions(LanguageVersion.CSharp13)));
        }

        static CSharpCompilation CompilationWith(params string[] references)
            => CompilationWithSource("class C {}", references);

        static CSharpCompilation CompilationWithSource(string source, params string[] references)
        {
            var framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;

            return CSharpCompilation.Create(
                "RefStructHolders",
                new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp13)) },
                new[] { typeof(object).Assembly.Location, Path.Combine(framework, "System.Runtime.dll") }
                    .Concat(references)
                    .Select(path => MetadataReference.CreateFromFile(path)),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        }
    }
}
