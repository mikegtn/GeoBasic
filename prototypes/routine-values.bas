Delegate Function IntegerSource() As Integer

Function PlatformCount() As Integer
    Return 13
End Function

Function WithSpare(count As Integer) As Integer
    Return count + 1
End Function

Function ReadAndAddSpare(source As IntegerSource) As Integer
    Return WithSpare(source.Invoke())
End Function

' The first call obtains a count now. The second lets the consumer ask for it.
Print WithSpare(PlatformCount())
Dim deferred = AddressOf PlatformCount As IntegerSource
Print ReadAndAddSpare(deferred)
