using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Stunts.CodeAnalysis;
using Xunit;

namespace Stunts.UnitTests
{
    public class ST001_BaseTypeNotFist : DiagnosticVerifier
    {
        protected override DiagnosticAnalyzer? GetCSharpDiagnosticAnalyzer() => new ValidateTypesAnalyzer();

        [Theory]
        [InlineData(ThisAssembly.Constants.CodeAnalysis.ST001.Diagnostic.PublicClass, 9, 25)]
        public void Verify_Diagnostic(string path, int line, int column)
        {
            var expected = new DiagnosticResult
            {
                Id = StuntDiagnostics.BaseTypeNotFirst.Id,
                Message = string.Format(Resources.BaseTypeNotFirst_Message, "BaseType"),
                Severity = DiagnosticSeverity.Error,
                Locations = new[] {
                    new DiagnosticResultLocation("Test0.cs", line, column)
                },
            };

            VerifyCSharpDiagnostic(
                new[]
                {
                    File.ReadAllText(path),
                    File.ReadAllText(@"Stunt/Stunt.cs"),
                },
                expected);
        }

        [Fact]
        public void DescriptorTitleUsesLocalizedResource()
        {
            Assert.NotEqual("Title", StuntDiagnostics.BaseTypeNotFirst.Title.ToString());
            Assert.Equal(Resources.BaseTypeNotFirst_Title, StuntDiagnostics.BaseTypeNotFirst.Title.ToString());
        }
    }
}
