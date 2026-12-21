Function Total(fromNumber As Integer, toNumber As Integer) As Integer
    Dim result As Integer = 0
    For i As Integer = fromNumber To toNumber
        result = result + i
    Next i
    Return result
End Function

Dim sum = Total(1, 10)
If sum = 55 Then
    Print "Total: " & "55"
Else
    Print "Unexpected result"
End If
