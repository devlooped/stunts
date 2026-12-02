Imports Library
Imports Xunit

Namespace Transitive

    Public Class Tests

        <Fact>
        Public Sub CompilesNoStuntClass()
            Assert.Null(GetType(Tests).Assembly.GetType("Stunts.Stunt"))
        End Sub

        <Fact>
        Public Sub LibraryCreatesItsStunts()
            Assert.Equal(0, Calculators.Create().Add(1, 2))
        End Sub

    End Class

End Namespace
