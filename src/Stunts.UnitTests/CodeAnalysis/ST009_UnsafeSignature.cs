using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Stunts.CodeAnalysis;
using Stunts.UnitTests.CustomGenerator;
using Xunit;

namespace Stunts.UnitTests
{
    public class ST009_UnsafeSignature
    {
        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(false, false)]
        public void ReportsWhenEitherFlagIsOff(bool compileTimeStunts, bool allowUnsafe)
        {
            var diagnostic = Assert.Single(Analyze(SpanStunt, compileTimeStunts, allowUnsafe));

            Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal(
                "'Buffer.Sum' uses a ref struct or pointer and requires compile-time stunts and AllowUnsafeBlocks",
                diagnostic.GetMessage());
        }

        [Fact]
        public void DoesNotReportWhenBothFlagsAreOn()
        {
            Assert.Empty(Analyze(SpanStunt, compileTimeStunts: true, allowUnsafe: true));
        }

        [Fact]
        public void ReportsWhenPropertiesAreMissing()
        {
            var diagnostic = Assert.Single(Analyze(SpanStunt, options: null));

            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Contains("Buffer.Sum", diagnostic.GetMessage());
        }

        [Fact]
        public void DoesNotReportRefReadonlyOfAnOrdinaryType()
        {
            Assert.Empty(Analyze("""
                using Stunts;

                public class Counter
                {
                    int value;
                    public virtual ref readonly int Current() => ref value;
                }

                public class Test
                {
                    public void Run() => Stunt.Of<Counter>();
                }
                """, compileTimeStunts: false, allowUnsafe: false));
        }

        [Fact]
        public void DoesNotReportAnOrdinaryInterface()
        {
            Assert.Empty(Analyze("""
                using Stunts;

                public interface ICounter
                {
                    int Next();
                }

                public class Test
                {
                    public void Run() => Stunt.Of<ICounter>();
                }
                """, compileTimeStunts: false, allowUnsafe: false));
        }

        [Fact]
        public void ReportsAPointerParameter()
        {
            var diagnostic = Assert.Single(Analyze("""
                using Stunts;

                public unsafe interface IPointers
                {
                    void Do(int* value);
                }

                public class Test
                {
                    public void Run() => Stunt.Of<IPointers>();
                }
                """, compileTimeStunts: true, allowUnsafe: false));

            Assert.Contains("IPointers.Do", diagnostic.GetMessage());
        }

        [Fact]
        public void ReportsARefStructParameter()
        {
            var diagnostic = Assert.Single(Analyze("""
                using Stunts;

                public ref struct Token
                {
                    public int Value;
                }

                public class Parser
                {
                    public virtual int Read(Token token) => token.Value;
                }

                public class Test
                {
                    public void Run() => Stunt.Of<Parser>();
                }
                """, compileTimeStunts: false, allowUnsafe: true));

            Assert.Contains("Parser.Read", diagnostic.GetMessage());
        }

        [Theory]
        [InlineData(LanguageVersion.CSharp9)]
        [InlineData(LanguageVersion.CSharp12)]
        public void ReportsARefStructWhenTheLanguageVersionLacksTheHolders(LanguageVersion languageVersion)
        {
            var diagnostic = Assert.Single(Analyze(AbstractSpanStunt, languageVersion: languageVersion));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
            Assert.Equal(
                "'Buffer.Sum' uses a ref struct, which requires .NET 9 and C# 13 or later. Set LangVersion to 13 or later.",
                diagnostic.GetMessage());
            Assert.Equal("Stunt.Of<Buffer>()", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void DoesNotReportARefStructWithTheFirstLanguageVersionThatHasTheHolders()
        {
            Assert.Empty(Analyze(SpanStunt, languageVersion: LanguageVersion.CSharp13));
            Assert.Empty(Analyze(AbstractSpanStunt, languageVersion: LanguageVersion.CSharp13));
        }

        [Theory]
        [InlineData(true, true)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(false, false)]
        public void DoesNotReportNonAbstractVirtualRefStructWithoutHolders(bool compileTimeStunts, bool allowUnsafe)
        {
            Assert.Empty(Analyze(SpanStunt, compileTimeStunts, allowUnsafe, LanguageVersion.CSharp12));
            Assert.Empty(Analyze("""
                using System;
                using System.IO;
                using Stunts;

                public class VirtualRefStructs
                {
                    public virtual int Read(Span<byte> buffer) => 0;
                    public virtual void Write(ReadOnlySpan<byte> buffer) { }
                    public virtual ReadOnlySpan<char> Text => default;
                    public virtual int this[ReadOnlySpan<char> key] => 0;
                }

                public class Test
                {
                    public void Run()
                    {
                        Stunt.Of<Stream>();
                        Stunt.Of<VirtualRefStructs>();
                    }
                }
                """, compileTimeStunts, allowUnsafe, LanguageVersion.CSharp12));
        }

        [Fact]
        public void DoesNotReportNonAbstractVirtualRefStructWhenTheRuntimeLacksTheHolders()
        {
            Assert.Empty(AnalyzeWithoutByRefLikeGenerics(LanguageVersion.CSharp13, abstractMember: false));
            Assert.Empty(AnalyzeWithoutByRefLikeGenerics(LanguageVersion.CSharp12, abstractMember: false));
        }

        [Fact]
        public void ReportsAbstractOverrideAndPartialAbstractRefStructPropertyWithoutHolders()
        {
            var abstractOverride = Assert.Single(Analyze("""
                using System;
                using Stunts;

                public class BaseBuffer
                {
                    public virtual int Sum(Span<int> data) => 0;
                }

                public abstract class AbstractOverrideBuffer : BaseBuffer
                {
                    public abstract override int Sum(Span<int> data);
                }

                public class Test
                {
                    public void Run() => Stunt.Of<AbstractOverrideBuffer>();
                }
                """, languageVersion: LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, abstractOverride.Id);
            Assert.Contains("'AbstractOverrideBuffer.Sum'", abstractOverride.GetMessage());

            var partialAbstract = Assert.Single(Analyze("""
                using System;
                using Stunts;

                public abstract class BaseIndexer
                {
                    public abstract int this[ReadOnlySpan<char> key] { get; set; }
                }

                public abstract class PartialOverrideIndexer : BaseIndexer
                {
                    public override int this[ReadOnlySpan<char> key] { get => 0; }
                }

                public class FullOverrideIndexer : BaseIndexer
                {
                    public override int this[ReadOnlySpan<char> key] { get => 0; set { } }
                }

                public class Test
                {
                    public void Run()
                    {
                        Stunt.Of<PartialOverrideIndexer>();
                        Stunt.Of<FullOverrideIndexer>();
                    }
                }
                """, languageVersion: LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, partialAbstract.Id);
            Assert.Contains("'PartialOverrideIndexer.this[]'", partialAbstract.GetMessage());
        }

        [Fact]
        public void ReportsARefStructWhenTheRuntimeLacksTheHolders()
        {
            var diagnostic = Assert.Single(AnalyzeWithoutByRefLikeGenerics(LanguageVersion.CSharp13));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Equal(
                "'Buffer.Sum' uses a ref struct, which requires .NET 9 and C# 13 or later. Target .NET 9 or later.",
                diagnostic.GetMessage());
        }

        [Fact]
        public void ReportsBothChangesWhenTheRuntimeAndTheLanguageVersionLackTheHolders()
        {
            var diagnostic = Assert.Single(AnalyzeWithoutByRefLikeGenerics(LanguageVersion.CSharp12));

            Assert.Equal(
                "'Buffer.Sum' uses a ref struct, which requires .NET 9 and C# 13 or later. Target .NET 9 or later and set LangVersion to 13 or later.",
                diagnostic.GetMessage());
        }

        [Fact]
        public void ReportsARefStructPropertyOfAnInterfaceWithoutTheHolders()
        {
            var diagnostic = Assert.Single(Analyze("""
                using System;
                using Stunts;

                public interface IText
                {
                    ReadOnlySpan<char> Value { get; }
                }

                public class Test
                {
                    public void Run() => Stunt.Of<IText>();
                }
                """, languageVersion: LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Contains("IText.Value", diagnostic.GetMessage());
        }

        [Fact]
        public void DoesNotReportAPointerWithoutTheHolders()
        {
            Assert.Empty(Analyze("""
                using Stunts;

                public unsafe interface IPointers
                {
                    void Do(int* value);
                }

                public class Test
                {
                    public void Run() => Stunt.Of<IPointers>();
                }
                """, languageVersion: LanguageVersion.CSharp12));
        }

        [Fact]
        public void ReportsBothDiagnosticsWhenUnsafeBlocksAreOffWithoutTheHolders()
        {
            var diagnostics = Analyze(AbstractSpanStunt, compileTimeStunts: true, allowUnsafe: false, LanguageVersion.CSharp12);

            Assert.Equal(
                new[] { StuntDiagnostics.UnsafeSignature.Id, StuntDiagnostics.RefStructSignature.Id },
                diagnostics.Select(diagnostic => diagnostic.Id).OrderBy(id => id));
        }

        [Fact]
        public void ReportsAConstructorParameterWhenUnsafeBlocksAreOff()
        {
            var diagnostic = Assert.Single(Analyze(SpanConstructor, compileTimeStunts: true, allowUnsafe: false));

            Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
            Assert.Equal(
                "'Buffer.Buffer' uses a ref struct or pointer and requires compile-time stunts and AllowUnsafeBlocks",
                diagnostic.GetMessage());
        }

        [Fact]
        public void ReportsAConstructorParameterWithoutTheHolders()
        {
            var diagnostic = Assert.Single(Analyze(SpanConstructor, languageVersion: LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Equal(
                "'Buffer.Buffer' uses a ref struct, which requires .NET 9 and C# 13 or later. Set LangVersion to 13 or later.",
                diagnostic.GetMessage());
        }

        [Fact]
        public void DoesNotReportAConstructorOfARunTimeStunt()
        {
            Assert.Empty(Analyze(SpanConstructor, compileTimeStunts: false, allowUnsafe: true, LanguageVersion.CSharp12));
        }

        [Fact]
        public void DoesNotReportAnInaccessibleConstructor()
        {
            Assert.Empty(Analyze("""
                using System;
                using Stunts;

                public class Buffer
                {
                    public Buffer() { }
                    Buffer(Span<int> data) { }
                }

                public class Test
                {
                    public void Run() => Stunt.Of<Buffer>();
                }
                """, compileTimeStunts: true, allowUnsafe: false, LanguageVersion.CSharp12));
        }

        [Fact]
        public void ReportsARegistrationWithoutTheHolders()
        {
            var diagnostic = Assert.Single(Analyze(AbstractSpanRegistration, languageVersion: LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            Assert.Equal("Stunt<Buffer>", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void ReportsARegistrationWithInterfacesWhenUnsafeBlocksAreOff()
        {
            var diagnostic = Assert.Single(Analyze(
                SpanRegistration.Replace("Stunt<Buffer>", "Stunt<Buffer, IDisposable>"), compileTimeStunts: true, allowUnsafe: false));

            Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
            Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            Assert.Equal("Stunt<Buffer, IDisposable>", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void DoesNotReportARegistrationWhenBothFlagsAreOn()
        {
            Assert.Empty(Analyze(SpanRegistration));
        }

        [Fact]
        public void ReadsNoRegistrationAttributeForACustomGeneratorAttribute()
        {
            // Like StuntGenerator: [assembly: Stunt<T>] asks for a stunt, which a custom generator does not create.
            var diagnostic = Assert.Single(Analyze(CustomGenerator, new MockSignatureAnalyzer(), LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Equal("Mocks.Of<Buffer>()", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void ReadsTheRegistrationAttributeOfACustomGenerator()
        {
            var diagnostics = Analyze(CustomGenerator, new MockSignatureAnalyzer(typeof(MockAttribute<>)), LanguageVersion.CSharp12);

            Assert.All(diagnostics, diagnostic => Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id));
            Assert.Equal(
                ["Mock<Buffer>", "Mocks.Of<Buffer>()"],
                diagnostics.Select(diagnostic => diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan)).Order());
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void ReportsObjectCreationWithConstructorGeneratorAttributeWhenUnsafeFlagIsOff(bool compileTimeStunts, bool allowUnsafe)
        {
            var diagnostic = Assert.Single(Analyze(
                ConstructorGeneratorObjectCreation,
                new MockSignatureAnalyzer(),
                compileTimeStunts,
                allowUnsafe));

            Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
            Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            Assert.Equal("new Mock<Buffer>()", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void ReportsObjectCreationWithConstructorGeneratorAttributeWithoutTheHolders()
        {
            var diagnostic = Assert.Single(Analyze(
                ConstructorGeneratorObjectCreation,
                new MockSignatureAnalyzer(),
                LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            Assert.Equal("new Mock<Buffer>()", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void ReportsTargetTypedObjectCreationWithConstructorGeneratorAttributeWhenUnsafeBlocksAreOff()
        {
            var source = ConstructorGeneratorObjectCreation.Replace(
                "public void Run() => new Mock<Buffer>();",
                "public void Run() { Mock<Buffer> mock = new(); }");

            var diagnostic = Assert.Single(Analyze(source, new MockSignatureAnalyzer(), compileTimeStunts: true, allowUnsafe: false));

            Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
            Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            Assert.Equal("new()", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void ReportsTargetTypedObjectCreationWithConstructorGeneratorAttributeWithoutTheHolders()
        {
            var source = ConstructorGeneratorObjectCreation.Replace(
                "public void Run() => new Mock<Buffer>();",
                "public void Run() { Mock<Buffer> mock = new(); }");

            var diagnostic = Assert.Single(Analyze(source, new MockSignatureAnalyzer(), LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            Assert.Equal("new()", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void ReportsObjectCreationWithTypeGeneratorAttributeWhenUnsafeFlagIsOff(bool compileTimeStunts, bool allowUnsafe)
        {
            var diagnostic = Assert.Single(Analyze(
                TypeGeneratorObjectCreation,
                new MockSignatureAnalyzer(),
                compileTimeStunts,
                allowUnsafe));

            Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
            Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            Assert.Equal("new Mock<Buffer>()", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void ReportsObjectCreationWithTypeGeneratorAttributeWithoutTheHolders()
        {
            var diagnostic = Assert.Single(Analyze(
                TypeGeneratorObjectCreation,
                new MockSignatureAnalyzer(),
                LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            Assert.Equal("new Mock<Buffer>()", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void ReportsTargetTypedObjectCreationWithTypeGeneratorAttributeWhenUnsafeBlocksAreOff()
        {
            var source = TypeGeneratorObjectCreation.Replace(
                "public void Run() => new Mock<Buffer>();",
                "public void Run() { Mock<Buffer> mock = new(); }");

            var diagnostic = Assert.Single(Analyze(source, new MockSignatureAnalyzer(), compileTimeStunts: true, allowUnsafe: false));

            Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
            Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            Assert.Equal("new()", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void ReportsTargetTypedObjectCreationWithTypeGeneratorAttributeWithoutTheHolders()
        {
            var source = TypeGeneratorObjectCreation.Replace(
                "public void Run() => new Mock<Buffer>();",
                "public void Run() { Mock<Buffer> mock = new(); }");

            var diagnostic = Assert.Single(Analyze(source, new MockSignatureAnalyzer(), LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            Assert.Equal("new()", diagnostic.Location.SourceTree!.GetText().ToString(diagnostic.Location.SourceSpan));
        }

        [Fact]
        public void ReportsObjectCreationWithMultipleTypeArguments()
        {
            const string source = """
                using System;
                using Stunts.UnitTests.CustomGenerator;

                public abstract class Buffer
                {
                    public abstract int Sum(Span<int> data);
                }

                public class Mock<T1, T2>
                {
                    [MockGenerator]
                    public Mock() { }
                }

                [MockGenerator]
                public class TypeMock<T1, T2> { }

                public class Test
                {
                    public void Run()
                    {
                        _ = new Mock<Buffer, IDisposable>();
                        _ = new TypeMock<IDisposable, Buffer>();
                    }
                }
                """;

            var unsafeDiagnostics = Analyze(source, new MockSignatureAnalyzer(), compileTimeStunts: true, allowUnsafe: false);
            Assert.Equal(2, unsafeDiagnostics.Length);
            Assert.All(unsafeDiagnostics, diagnostic =>
            {
                Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
                Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            });
            Assert.Equal(
                ["new Mock<Buffer, IDisposable>()", "new TypeMock<IDisposable, Buffer>()"],
                unsafeDiagnostics.Select(d => d.Location.SourceTree!.GetText().ToString(d.Location.SourceSpan)).Order());

            var holderDiagnostics = Analyze(source, new MockSignatureAnalyzer(), LanguageVersion.CSharp12);
            Assert.Equal(2, holderDiagnostics.Length);
            Assert.All(holderDiagnostics, diagnostic =>
            {
                Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
                Assert.Contains("'Buffer.Sum'", diagnostic.GetMessage());
            });
        }

        [Fact]
        public void DoesNotReportOpenGenericTypeParametersInObjectCreation()
        {
            const string source = """
                using System;
                using Stunts.UnitTests.CustomGenerator;

                public class Buffer
                {
                    public virtual int Sum(Span<int> data) => 0;
                }

                public class Box<T>
                {
                    public virtual int Sum(Span<int> data) => 0;
                }

                [MockGenerator]
                public class Mock<T>
                {
                    [MockGenerator]
                    public Mock() { }
                }

                [MockGenerator]
                public class Mock<T1, T2> { }

                public class Wrapper<T>
                {
                    public Mock<T> FromType() => new Mock<T>();
                    public Mock<T> TargetTyped() { Mock<T> mock = new(); return mock; }
                    public Mock<Box<T>> FromNested() => new Mock<Box<T>>();
                    public Mock<Buffer, T> FromPartial() => new Mock<Buffer, T>();
                }

                public static class Helpers
                {
                    public static Mock<T> Create<T>() => new Mock<T>();
                    public static Mock<T> CreateTargetTyped<T>() { Mock<T> mock = new(); return mock; }
                    public static Mock<Box<T>> CreateNested<T>() => new Mock<Box<T>>();
                    public static Mock<Buffer, T> CreatePartial<T>() => new Mock<Buffer, T>();
                }
                """;

            Assert.Empty(Analyze(source, new MockSignatureAnalyzer(), compileTimeStunts: false, allowUnsafe: false, LanguageVersion.CSharp12));
        }

        [Fact]
        public void DoesNotReportObjectCreationWithoutGeneratorAttribute()
        {
            const string source = """
                using System;

                public class Buffer
                {
                    public virtual int Sum(Span<int> data) => 0;
                }

                public class Plain<T> { }

                public class Test
                {
                    public void Run() => new Plain<Buffer>();
                }
                """;

            Assert.Empty(Analyze(source, new MockSignatureAnalyzer(), compileTimeStunts: false, allowUnsafe: false, LanguageVersion.CSharp12));
        }

        [Fact]
        public void ReportsObjectCreationOnceWhenGeneratorAttributeIsOnTypeAndConstructor()
        {
            const string source = """
                using System;
                using Stunts.UnitTests.CustomGenerator;

                public abstract class Buffer
                {
                    public abstract int Sum(Span<int> data);
                }

                [MockGenerator]
                public class Mock<T>
                {
                    [MockGenerator]
                    public Mock() { }
                }

                public class Test
                {
                    public void Run() => new Mock<Buffer>();
                }
                """;

            var diagnostic = Assert.Single(Analyze(source, new MockSignatureAnalyzer(), LanguageVersion.CSharp12));
            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
        }

        [Fact]
        public void ReportsADelegateParameterWhenUnsafeBlocksAreOff()
        {
            var diagnostic = Assert.Single(Analyze(SpanDelegate, compileTimeStunts: true, allowUnsafe: false));

            Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
            Assert.Equal(
                "'Sum.Invoke' uses a ref struct or pointer and requires compile-time stunts and AllowUnsafeBlocks",
                diagnostic.GetMessage());
        }

        [Fact]
        public void ReportsADelegateParameterWithoutTheHolders()
        {
            var diagnostic = Assert.Single(Analyze(SpanDelegate, languageVersion: LanguageVersion.CSharp12));

            Assert.Equal(StuntDiagnostics.RefStructSignature.Id, diagnostic.Id);
            Assert.Equal(
                "'Sum.Invoke' uses a ref struct, which requires .NET 9 and C# 13 or later. Set LangVersion to 13 or later.",
                diagnostic.GetMessage());
        }

        [Fact]
        public void ReportsAFrameworkDelegateClosedOverARefStruct()
        {
            var diagnostic = Assert.Single(Analyze(
                SpanDelegate.Replace("Stunt.Of<Sum>()", "Stunt.Of<System.Buffers.SpanAction<int, int>>()"),
                compileTimeStunts: true, allowUnsafe: false));

            Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
            Assert.Contains("'SpanAction.Invoke'", diagnostic.GetMessage());
        }

        [Fact]
        public void ReportsADelegateReturningAPointer()
        {
            var diagnostic = Assert.Single(Analyze("""
                using Stunts;

                public unsafe delegate int* Next(int* value);

                public class Test
                {
                    public void Run() => Stunt.Of<Next>();
                }
                """, compileTimeStunts: false, allowUnsafe: true));

            Assert.Equal(StuntDiagnostics.UnsafeSignature.Id, diagnostic.Id);
            Assert.Contains("'Next.Invoke'", diagnostic.GetMessage());
        }

        [Fact]
        public void DoesNotReportADelegateWhenBothFlagsAreOn()
        {
            Assert.Empty(Analyze(SpanDelegate));
        }

        [Fact]
        public void DoesNotReportAnOrdinaryDelegate()
        {
            Assert.Empty(Analyze(
                SpanDelegate.Replace("Span<int> data", "int[] data"),
                compileTimeStunts: false, allowUnsafe: false, LanguageVersion.CSharp12));
        }

        const string SpanStunt = """
            using System;
            using Stunts;

            public class Buffer
            {
                public virtual int Sum(Span<int> data) => 0;
            }

            public class Test
            {
                public void Run() => Stunt.Of<Buffer>();
            }
            """;

        const string AbstractSpanStunt = """
            using System;
            using Stunts;

            public abstract class Buffer
            {
                public abstract int Sum(Span<int> data);
            }

            public class Test
            {
                public void Run() => Stunt.Of<Buffer>();
            }
            """;

        const string SpanConstructor = """
            using System;
            using Stunts;

            public class Buffer
            {
                public Buffer(Span<int> data) { }
            }

            public class Test
            {
                public void Run() => Stunt.Of<Buffer>();
            }
            """;

        const string SpanDelegate = """
            using System;
            using Stunts;

            public delegate int Sum(Span<int> data);

            public class Test
            {
                public void Run() => Stunt.Of<Sum>();
            }
            """;

        const string SpanRegistration = """
            using System;
            using Stunts;

            [assembly: Stunt<Buffer>]

            public class Buffer
            {
                public virtual int Sum(Span<int> data) => 0;
            }
            """;

        const string AbstractSpanRegistration = """
            using System;
            using Stunts;

            [assembly: Stunt<Buffer>]

            public abstract class Buffer
            {
                public abstract int Sum(Span<int> data);
            }
            """;

        // The attributes of a custom generator are those of the test assembly, which the compilation references.
        const string CustomGenerator = """
            using System;
            using Stunts;
            using Stunts.UnitTests.CustomGenerator;

            [assembly: Stunt<Buffer>]
            [assembly: Mock<Buffer>]

            public abstract class Buffer
            {
                public abstract int Sum(Span<int> data);
            }

            public static class Mocks
            {
                [MockGenerator]
                public static T Of<T>() => default!;
            }

            public class Test
            {
                public void Run() => Mocks.Of<Buffer>();
            }
            """;

        const string ConstructorGeneratorObjectCreation = """
            using System;
            using Stunts.UnitTests.CustomGenerator;

            public abstract class Buffer
            {
                public abstract int Sum(Span<int> data);
            }

            public class Mock<T>
            {
                [MockGenerator]
                public Mock() { }
            }

            public class Test
            {
                public void Run() => new Mock<Buffer>();
            }
            """;

        const string TypeGeneratorObjectCreation = """
            using System;
            using Stunts.UnitTests.CustomGenerator;

            public abstract class Buffer
            {
                public abstract int Sum(Span<int> data);
            }

            [MockGenerator]
            public class Mock<T> { }

            public class Test
            {
                public void Run() => new Mock<Buffer>();
            }
            """;

        sealed class MockSignatureAnalyzer : UnsafeSignatureAnalyzer
        {
            public MockSignatureAnalyzer() : base(typeof(MockGeneratorAttribute)) { }

            public MockSignatureAnalyzer(Type? registrationAttribute) : base(typeof(MockGeneratorAttribute), registrationAttribute) { }
        }

        // A core library without RuntimeFeature.ByRefLikeGenerics, as the ones before .NET 9.
        const string SpanStuntWithoutByRefLikeGenerics = """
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
                public ref struct Span<T> { }
            }

            namespace Stunts
            {
                public class StuntGeneratorAttribute : System.Attribute { }

                public static class Stunt
                {
                    [StuntGenerator]
                    public static T Of<T>() => default;
                }
            }

            public abstract class Buffer
            {
                public abstract int Sum(System.Span<int> data);
            }

            public class Test
            {
                public void Run() => Stunts.Stunt.Of<Buffer>();
            }
            """;

        static Diagnostic[] Analyze(string source, bool compileTimeStunts = true, bool allowUnsafe = true,
            LanguageVersion languageVersion = LanguageVersion.Latest)
            => Analyze(source, Options(compileTimeStunts, allowUnsafe), languageVersion);

        static Diagnostic[] Analyze(string source, DiagnosticAnalyzer analyzer, LanguageVersion languageVersion)
            => Analyze(source, Options(compileTimeStunts: true, allowUnsafe: true), languageVersion, analyzer);

        static Diagnostic[] Analyze(string source, DiagnosticAnalyzer analyzer, bool compileTimeStunts, bool allowUnsafe,
            LanguageVersion languageVersion = LanguageVersion.Latest)
            => Analyze(source, Options(compileTimeStunts, allowUnsafe), languageVersion, analyzer);

        static Diagnostic[] Analyze(string source, AnalyzerConfigOptionsProvider? options,
            LanguageVersion languageVersion = LanguageVersion.Latest, DiagnosticAnalyzer? analyzer = null)
        {
            // A compilation takes one language version, as a project does.
            var parseOptions = new CSharpParseOptions(languageVersion);

            return Analyze(
                CSharpCompilation.Create(
                    "UnsafeSignature",
                    new[]
                    {
                        CSharpSyntaxTree.ParseText(source, parseOptions, path: "Test.cs"),
                        CSharpSyntaxTree.ParseText(File.ReadAllText("Stunt/Stunt.cs"), parseOptions, path: "Stunt.cs"),
                    },
                    MetadataReferences(),
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true)),
                options, analyzer);
        }

        static Diagnostic[] AnalyzeWithoutByRefLikeGenerics(LanguageVersion languageVersion, bool abstractMember = true)
        {
            var source = abstractMember
                ? SpanStuntWithoutByRefLikeGenerics
                : SpanStuntWithoutByRefLikeGenerics
                    .Replace("public abstract class Buffer", "public class Buffer")
                    .Replace("public abstract int Sum(System.Span<int> data);", "public virtual int Sum(System.Span<int> data) => 0;");

            var compilation = CSharpCompilation.Create(
                "UnsafeSignature",
                new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(languageVersion), path: "Test.cs") },
                options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));

            Assert.False(compilation.SupportsRuntimeCapability(RuntimeCapability.ByRefLikeGenerics));

            return Analyze(compilation, Options(compileTimeStunts: true, allowUnsafe: true));
        }

        static Diagnostic[] Analyze(Compilation compilation, AnalyzerConfigOptionsProvider? options, DiagnosticAnalyzer? analyzer = null)
        {
            var analyzers = compilation.WithAnalyzers(
                ImmutableArray.Create(analyzer ?? new UnsafeSignatureAnalyzer()),
                options == null ? null : new AnalyzerOptions(ImmutableArray<AdditionalText>.Empty, options));

            return analyzers.GetAnalyzerDiagnosticsAsync().GetAwaiter().GetResult()
                .Where(diagnostic =>
                    diagnostic.Id == StuntDiagnostics.UnsafeSignature.Id ||
                    diagnostic.Id == StuntDiagnostics.RefStructSignature.Id)
                .ToArray();
        }

        static AnalyzerConfigOptionsProvider Options(bool compileTimeStunts, bool allowUnsafe)
            => new ConfigOptions(
                (BuildProperties.Name.EnableCompileTimeStunts, compileTimeStunts ? "true" : "false"),
                (BuildProperties.Name.AllowUnsafeBlocks, allowUnsafe ? "true" : "false"));

        static IEnumerable<MetadataReference> MetadataReferences()
            => AppDomain.CurrentDomain.GetAssemblies()
                .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
                .Select(assembly => MetadataReference.CreateFromFile(assembly.Location));

        sealed class ConfigOptions : AnalyzerConfigOptionsProvider
        {
            readonly AnalyzerConfigOptions global;

            public ConfigOptions(params (string Key, string Value)[] values)
                => global = new Map(values);

            public override AnalyzerConfigOptions GlobalOptions => global;

            public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => Map.Empty;

            public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => Map.Empty;

            sealed class Map : AnalyzerConfigOptions
            {
                public static AnalyzerConfigOptions Empty { get; } = new Map();

                readonly Dictionary<string, string> values;

                public Map(params (string Key, string Value)[] values)
                    => this.values = values.ToDictionary(pair => pair.Key, pair => pair.Value);

                public override bool TryGetValue(string key, out string? value)
                    => values.TryGetValue(key, out value);
            }
        }
    }
}

namespace Stunts.UnitTests.CustomGenerator
{
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.Class)]
    public class MockGeneratorAttribute : Attribute { }

    [AttributeUsage(AttributeTargets.Assembly, AllowMultiple = true)]
    public class MockAttribute<T> : Attribute { }
}
