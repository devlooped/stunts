Namespace Global.Stunts
    Partial Friend Class Stunt
        Shared Sub New()
            StuntFactory.Register(GetType(Stunt).Assembly, New DynamicStuntFactory)
            OnInitialized()
        End Sub

        ''' <summary>
        ''' Invoked after the assembly's <see cref="IStuntFactory"/>
        ''' is initialized.
        ''' </summary>
        Partial Private Shared Sub OnInitialized()

        End Sub
    End Class
End Namespace