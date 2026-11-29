using Stunts.CodeAnalysis;
using Xunit;

namespace Stunts.UnitTests
{
    public class ST005_PointerMember
    {
        [Fact]
        public void DiagnosticIdRemainsReserved()
        {
            Assert.Equal("ST005", StuntDiagnostics.PointerMember.Id);
        }
    }
}
