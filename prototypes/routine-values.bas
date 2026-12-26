' A routine call supplies a type-checked value at the point of use.
Function PlatformCount() As Integer
    Return 13
End Function

Function WithSpare(count As Integer) As Integer
    Return count + 1
End Function

' A typed object models a value provider when evaluation needs to wait.
Interface IntegerSource
    Function ReadValue() As Integer
End Interface

Class PlatformSource Implements IntegerSource
    Public Function ReadValue() As Integer
        Return PlatformCount()
    End Function
End Class

Function ReadAndAddSpare(source As IntegerSource) As Integer
    Return WithSpare(source.ReadValue())
End Function

Print WithSpare(PlatformCount())
Dim deferred As IntegerSource = New PlatformSource()
Print ReadAndAddSpare(deferred)
