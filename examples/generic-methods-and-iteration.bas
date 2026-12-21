' A generic class method, inferred routine type arguments and typed iteration.
Class Repository
    Public Function Echo(Of T)(value As T) As T
        Return value
    End Function
End Class

Function Identity(Of T)(value As T) As T
    Return value
End Function

Dim repository = New Repository()
Dim stations = New List(Of String)()
stations.Add(Identity("Bath Spa"))
stations.Add(repository.Echo("Bristol Temple Meads"))

For Each station In stations
    Print station
Next station

Dim platforms = New Dictionary(Of String,Integer)()
platforms.Add("Bath Spa", 2)
platforms.Add("Bristol Temple Meads", 15)

For Each entry In platforms
    Print entry.Key & ": " & ToStr(entry.Value)
Next entry

Dim numbers = New Integer[2]
numbers[0] = 3
numbers[1] = 5
For Each number In numbers
    Print repository.Echo(number)
Next number
