' Features added in version 0.48: ElseIf, Exit, Continue, Const and shorthand assignment.
Const SeatsPerCarriage = 72
Const PeakSurcharge As Double = 1
Const Title = "Trains to " & "Bath Spa"

Class Service
    Public Property Departure As String
    Public Property Destination As String
    Public Property Carriages As Integer
    Public Property Booked As Integer

    Public Sub New(departure As String, destination As String, carriages As Integer, booked As Integer)
        Me.Departure = departure
        Me.Destination = destination
        Me.Carriages = carriages
        Me.Booked = booked
    End Sub

    Public Function Seats() As Integer
        Return Me.Carriages * SeatsPerCarriage
    End Function
End Class

Function Advice(service As Service) As String
    Dim remaining = service.Seats() - service.Booked
    If remaining <= 0 Then
        Return "full"
    ElseIf remaining < 10 Then
        Return "nearly full"
    ElseIf remaining < 100 Then
        Return "seats available"
    Else
        Return "plenty of room"
    End If
End Function

Dim services = New List(Of Service)()
services.Add(New Service("07:30", "Bath Spa", 5, 355))
services.Add(New Service("07:42", "Cardiff Central", 9, 120))
services.Add(New Service("08:00", "Bath Spa", 5, 360))
services.Add(New Service("08:13", "Bath Spa", 2, 90))
services.Add(New Service("09:30", "Bath Spa", 9, 65))

Print Title
Dim seatsLeft = 0
For Each service In services
    If service.Destination <> "Bath Spa" Then
        Continue For
    End If
    Print service.Departure & " " & Advice(service)
    seatsLeft += service.Seats() - service.Booked
Next service
Print "Seats left: " & ToStr(seatsLeft)

' Book four seats together on the first train that has room for them.
For Each service In services
    If service.Destination = "Bath Spa" And service.Seats() - service.Booked >= 4 Then
        service.Booked += 4
        Dim fare = 12.4
        If service.Departure < "09:00" Then
            fare += PeakSurcharge
        End If
        fare *= 4
        Print "Booked on the " & service.Departure & " for " & ToStr(fare)
        Exit For
    End If
Next service

' Count the tries before a request succeeds, giving up after five.
Dim tries = 0
While tries < 5
    tries += 1
    If tries Mod 3 = 0 Then
        Print "Succeeded after " & ToStr(tries) & " tries"
        Exit While
    End If
End While
