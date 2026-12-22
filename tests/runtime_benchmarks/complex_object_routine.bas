Class AccumulatorBase
    Protected seed As Integer
    Public Property Value As Integer

    Protected Sub New(seed As Integer)
        Me.seed = seed
        Me.Value = seed Mod 7
    End Sub

    Public Overridable Function Adjust(input As Integer) As Integer
        Return (Me.seed + input + Me.Value) Mod 97
    End Function

    Public Function Process(batch As Integer) As Integer
        Dim checksum As Integer = 0
        For stepIndex As Integer = 0 To 15
            If (stepIndex + batch) Mod 2 = 0 Then
                Me.Value = (Me.Value + 3 + stepIndex) Mod 251
            Else
                Me.Value = (Me.Value + batch + 1) Mod 251
            End If
            Dim adjusted = Me.Adjust((stepIndex + batch) Mod 19)
            Me.Value = (Me.Value + adjusted) Mod 251
            checksum = checksum + adjusted + Me.Value
        Next stepIndex
        Return checksum
    End Function
End Class

Class AccumulatorA Inherits AccumulatorBase
    Public Sub New(seed As Integer)
        MyBase.New(seed)
    End Sub

    Public Overrides Function Adjust(input As Integer) As Integer
        Return (Me.seed * 2 + input + Me.Value) Mod 97
    End Function
End Class

Class AccumulatorB Inherits AccumulatorBase
    Public Sub New(seed As Integer)
        MyBase.New(seed)
    End Sub

    Public Overrides Function Adjust(input As Integer) As Integer
        Return (Me.seed + input * 2 + Me.Value) Mod 97
    End Function
End Class

Function Work() As Integer
    Dim items = New AccumulatorBase[64]
    For i As Integer = 0 To items.Length - 1
        If i Mod 2 = 0 Then
            items[i] = New AccumulatorA(i + 5)
        Else
            items[i] = New AccumulatorB(i + 5)
        End If
    Next i

    Dim checksum As Integer = 0
    For roundIndex As Integer = 0 To 7
        For i As Integer = 0 To items.Length - 1
            checksum = checksum + items[i].Process((i + roundIndex) Mod 17)
        Next i
    Next roundIndex
    Return checksum
End Function
