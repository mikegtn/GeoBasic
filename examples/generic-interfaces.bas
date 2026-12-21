' Generic interface contracts, constrained arguments and polymorphic methods.
Interface IProvider(Of T)
    Function GetValue() As T
    Function Echo(Of U As Structure)(value As U) As U
End Interface

Abstract Class Provider(Of T) Implements IProvider(Of T)
    Public Abstract Function GetValue() As T
    Public Abstract Function Echo(Of U As Structure)(value As U) As U
    Public Overridable Function Trace(Of U)(value As U) As U
        Print "Base trace"
        Return value
    End Function
End Class

Class StationProvider Inherits Provider(Of String)
    Public Overrides Function GetValue() As String
        Return "Bath Spa"
    End Function
    Public Overrides Function Echo(Of V As Structure)(value As V) As V
        Return value
    End Function
    Public Overrides Function Trace(Of V)(value As V) As V
        Print "Station trace"
        Return MyBase.Trace(value)
    End Function
End Class

Function Describe(Of T As IProvider(Of String))(item As T) As String
    Return item.GetValue()
End Function

Dim provider As Provider(Of String) = New StationProvider()
Dim contract As IProvider(Of String) = provider
Print Describe(contract)
Print contract.Echo(42)
Print provider.Trace("Bristol")
