Function Work() As Integer
    Dim state As Integer = 7
    Dim total As Integer = 0
    For i As Integer = 0 To 9999
        state = (state * 17 + i) Mod 65521
        total = total + state
    Next i
    Return total
End Function
