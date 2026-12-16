Imports System
Imports Stunts
Imports Xunit

Namespace Sample

    Public Class Tests

        <Fact>
        Public Sub CanConfigureDefaultValues()
            Dim reference = Stunt.[For](Of ICalculator, IDisposable)()
            Dim calculator As ICalculator = reference.ToObject()

            Assert.IsNotType(Of CompiledStuntFactory)(StuntFactory.[Default])

            Dim recorder = New RecordingBehavior()
            reference.AddBehavior(recorder)
            reference.AddBehavior(New DefaultValueBehavior())

            Assert.IsAssignableFrom(Of IDisposable)(calculator)

            Assert.Equal(0, calculator.Add(5, 10))
            Assert.Single(recorder.Invocations)

            Console.WriteLine(recorder.ToString())
        End Sub

        <Fact>
        Public Sub ContinuationForwardsEditedArgument()
            Dim reference = Stunt.[For](Of ICalculator)()
            Dim calculator As ICalculator = reference.ToObject()
            reference.AddBehavior(Function(invocation, proceed)
                                      invocation.Arguments.SetValue(0, 42)
                                      Return proceed(invocation)
                                  End Function)
            reference.AddBehavior(Function(invocation, proceed) invocation.CreateValueReturn(invocation.Arguments.GetValue(0)))

            Assert.Equal(42, calculator.Add(5, 10))
        End Sub

        <Fact>
        Public Sub BuilderBehaviorsReachTheStunt()
            Dim calculator = New StuntBuilder().AddBehavior(New DefaultValueBehavior()).Build(Of ICalculator)()

            Assert.Equal(0, calculator.Add(5, 10))
        End Sub

    End Class

End Namespace
