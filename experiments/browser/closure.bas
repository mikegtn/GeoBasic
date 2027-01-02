Delegate Function Add(n As Integer) As Integer
Dim offset = 10
Dim addOffset = Function(n) Captures(offset As Integer) As Add
    Return n + offset
End Function
offset = 20
Print addOffset.Invoke(5)
