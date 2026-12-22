Class DispatchBase
    Protected initialValue As Integer
    Public Property Adjustment As Integer

    Protected Sub New(initialValue As Integer)
        Me.initialValue = initialValue
        Me.Adjustment = initialValue Mod 7
    End Sub

    Public Overridable Function Compute(value As Integer) As Integer
        Return Me.initialValue + value + Me.Adjustment
    End Function
End Class

Class DispatchA Inherits DispatchBase
    Public Sub New(initialValue As Integer)
        MyBase.New(initialValue)
    End Sub

    Public Overrides Function Compute(value As Integer) As Integer
        Return Me.initialValue + value * 2 + Me.Adjustment
    End Function
End Class

Class DispatchB Inherits DispatchBase
    Public Sub New(initialValue As Integer)
        MyBase.New(initialValue)
    End Sub

    Public Overrides Function Compute(value As Integer) As Integer
        Return Me.initialValue * 2 + value + Me.Adjustment
    End Function
End Class

Function Work() As Integer
    Dim items = New DispatchBase[96]
    For i As Integer = 0 To items.Length - 1
        If i Mod 2 = 0 Then
            items[i] = New DispatchA(i + 5)
        Else
            items[i] = New DispatchB(i + 5)
        End If
    Next i

    Dim checksum As Integer = 0
    For roundIndex As Integer = 0 To 39
        For i As Integer = 0 To items.Length - 1
            Dim item = items[i]
            item.Adjustment = (item.Adjustment + roundIndex) Mod 17
            checksum = checksum + item.Compute((i + roundIndex) Mod 19)
        Next i
    Next roundIndex
    Return checksum
End Function
