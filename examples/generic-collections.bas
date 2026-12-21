' A generic class and routine, typed collections, and safe array lengths.
Class Box(Of T)
    Public Property Value As T
    Public Sub New(value As T)
        Me.Value = value
    End Sub
End Class

Function First(Of T)(items As List(Of T)) As T
    Return items[0]
End Function

Dim stations = New List(Of String)()
stations.Add("Bath Spa")
stations.Add("Bristol Temple Meads")
Dim selected = New Box(Of String)(First(Of String)(stations))
Print selected.Value

Dim platforms = New Dictionary(Of String,Integer)()
platforms.Add("Bath Spa", 2)
platforms["Bristol Temple Meads"] = 15
Print platforms["Bath Spa"]
Print stations.Count

Dim missing As Integer[]
Dim empty = New Integer[0]
Print ArrayLen(missing)
Print empty.Len
Print stations.ToArray().Len
