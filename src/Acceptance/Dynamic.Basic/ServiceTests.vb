Imports Microsoft.Extensions.DependencyInjection
Imports Stunts
Imports Xunit

Namespace Sample
    Public Class ServiceTests
        <Fact>
        Public Sub ResolvesWithoutCallingTheStuntApi()
            Dim services = New ServiceCollection()
            services.AddStunt(Of ICalculator)(ServiceLifetime.Singleton, Sub(stunt) stunt.AddBehavior(Of DefaultValueBehavior)())
            Using provider = services.BuildServiceProvider()
                Dim calculator = provider.GetRequiredService(Of ICalculator)()
                Assert.True(calculator.GetType().Assembly.IsDynamic)
                Assert.Equal(0, calculator.Add(1, 2))
            End Using
        End Sub
    End Class
End Namespace
