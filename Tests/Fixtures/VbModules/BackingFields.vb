Imports System

Namespace VbModules.BackingFields
    ' Auto-implemented properties whose fields code outside their accessors reads and writes, and a
    ' WithEvents variable, for the tests on the fields the compiler adds for them. Visual Basic lets
    ' code name such a field, _Size, and writes a ReadOnly property set in the constructor through
    ' its field: Grow reads and writes _Size, Peek reads _Label, the constructor writes _Label and
    ' sets Size's initial value through its setter, Reset writes the Shared _Total, Inner.Bump writes
    ' another instance's _Size, Holder(Of T).Clear writes _Value of its generic class, and
    ' Ringer.Drop writes the field of its WithEvents variable. Read goes through the accessors.
    ' Tally.Bump passes _Count by reference to a method of another assembly, whose body is not read,
    ' so it may read and may write the field.
    Public Class Counter
        Public Property Size As Integer = 5

        Public ReadOnly Property Label As String

        Public Shared Property Total As Integer

        Public Sub New()
            Label = "start"
        End Sub

        Public Sub Grow()
            _Size += 1
        End Sub

        Public Function Peek() As String
            Return _Label
        End Function

        Public Shared Sub Reset()
            _Total = 0
        End Sub

        Public Function Read() As Integer
            Return Size + Label.Length
        End Function

        Public Class Inner
            Public Shared Sub Bump(other As Counter)
                other._Size += 2
            End Sub
        End Class
    End Class

    Public Class Holder(Of T)
        Public Property Value As T

        Public Sub Clear()
            _Value = Nothing
        End Sub
    End Class

    Public Class Ringer
        Private WithEvents Bell As VbModules.Events.Bell

        Public Sub Drop()
            _Bell = Nothing
        End Sub

        Public Sub Hang(other As VbModules.Events.Bell)
            Bell = other
        End Sub
    End Class

    Public Class Tally
        Public Property Count As Integer

        Public Sub Bump()
            System.Threading.Interlocked.Increment(_Count)
        End Sub

        Public Function Read() As Integer
            Return Count
        End Function
    End Class
End Namespace
