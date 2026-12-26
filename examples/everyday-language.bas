' Features added in version 0.48: ElseIf, Exit, Continue, Const, shorthand assignment,
' text with values, program arguments, exit codes, random values, number formats, time zones,
' ValueOr and RunProgram.
'
' Give a station name to choose another destination:
'     geobasic run everyday-language.bas "Cardiff Central"
Const SeatsPerCarriage = 72
Const PeakSurcharge As Double = 1
Const TimeZone = "Europe/" & "London"

Class Service
    Public Property Departure As DateTime
    Public Property Destination As String
    Public Property Carriages As Integer
    Public Property Booked As Integer
    Public Property Notice As String?

    Public Sub New(departure As DateTime, destination As String, carriages As Integer, booked As Integer)
        Me.Departure = departure
        Me.Destination = destination
        Me.Carriages = carriages
        Me.Booked = booked
    End Sub

    Public Function Seats() As Integer
        Return Me.Carriages * SeatsPerCarriage
    End Function

    ' Departures are kept in UTC and shown as a clock at the station shows them.
    Public Function Clock() As String
        Return Me.Departure.ToTimeZone(TimeZone).FormatDateTime("HH:mm")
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

Function At(hour As Integer, minute As Integer) As DateTime
    Return FromTimeZone(MakeDateTime(2026, 7, 1, hour, minute, 0), TimeZone)
End Function

Dim services = New List(Of Service)()
services.Add(New Service(At(7, 30), "Bath Spa", 5, 355))
services.Add(New Service(At(7, 42), "Cardiff Central", 9, 120))
services.Add(New Service(At(8, 0), "Bath Spa", 5, 360))
services.Add(New Service(At(8, 13), "Bath Spa", 2, 90))
services.Add(New Service(At(9, 30), "Bath Spa", 9, 65))
services[3].Notice = "calls at all stations"

Dim destination = "Bath Spa"
Dim words = Arguments()
If words.Length > 0 Then
    destination = words[0]
End If

Print $"Trains to {destination}"
Dim seatsLeft = 0
For Each service In services
    If service.Destination <> destination Then
        Continue For
    End If
    Print $"{service.Clock()} {Advice(service)}, {service.Notice.ValueOr("fast train")}"
    seatsLeft += service.Seats() - service.Booked
Next service
Print $"Seats left: {seatsLeft.FormatNumber("N0")}"

' Book four seats together on the first train that has room for them.
Dim reference = ""
For Each service In services
    If service.Destination = destination And service.Seats() - service.Booked >= 4 Then
        service.Booked += 4
        Dim fare = 12.4
        If service.Clock() < "09:00" Then
            fare += PeakSurcharge
        End If
        fare *= 4
        reference = ToStr(RandomInteger(100000, 999999))
        Print $"Booked on the {service.Clock()} for {fare.FormatNumber("0.00")}"
        Exit For
    End If
Next service

' A script that runs this program can test its exit code.
If reference = "" Then
    Print "No seats found"
    SetExitCode(1)
Else
    Print $"Digits in the reference: {Len(reference)}"
End If

' Count the tries before a request succeeds, giving up after five.
Dim tries = 0
While tries < 5
    tries += 1
    If tries Mod 3 = 0 Then
        Print $"Succeeded after {tries} tries"
        Exit While
    End If
End While

' Run another program and read what it prints. Windows and Linux both have whoami.
Dim account = RunProgram("whoami")
If account.ExitCode = 0 And Len(account.Output.Trim()) > 0 Then
    Print "Found the name of the account"
Else
    Print $"whoami ended with {account.ExitCode}: {account.ErrorOutput}"
End If
