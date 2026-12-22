Function Work() As Integer
    Dim size As Integer = 4096
    Dim values = New List(Of Integer)()
    For i As Integer = 0 To size - 1
        values.Add(i * 3 + 1)
    Next i
    For i As Integer = 0 To size - 1
        values[i] = values[i] + 2
    Next i
    Dim total As Integer = 0
    For i As Integer = 0 To size - 1
        total = total + values[i]
    Next i
    Return total
End Function
