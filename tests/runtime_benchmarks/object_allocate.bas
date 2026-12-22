Class CounterItem
    Private identifier As Integer
    Public Property Value As Integer

    Public Sub New(identifier As Integer)
        Me.identifier = identifier
        Me.Value = identifier * 3
    End Sub

    Public Sub Add(delta As Integer)
        Me.Value = Me.Value + delta
    End Sub

    Public Function Score(weight As Integer) As Integer
        Return Me.identifier * weight + Me.Value
    End Function
End Class

Function Work() As Integer
    Dim items = New CounterItem[800]
    For i As Integer = 0 To items.Length - 1
        items[i] = New CounterItem(i)
    Next i

    Dim checksum As Integer = 0
    For i As Integer = 0 To items.Length - 1
        Dim item = items[i]
        item.Add(i Mod 7)
        item.Value = item.Value + 1
        checksum = checksum + item.Score(2) + item.Value
    Next i
    Return checksum
End Function
