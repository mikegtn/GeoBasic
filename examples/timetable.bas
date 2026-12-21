' Typed array of value records with enum state and standard library calls.

Enum ServiceStatus
    OnTime
    Delayed
    Cancelled
End Enum

Type Service
    Destination As String
    DelayMinutes As Integer
    Status As ServiceStatus
End Type

Function CountDelayed(services As Service[]) As Integer
    Dim count As Integer
    For i As Integer = 0 To services.Length - 1
        If services[i].Status = ServiceStatus.Delayed Then
            count = count + 1
        End If
    Next i
    Return count
End Function

Dim timetable = New Service[2]
timetable[0].Destination = "Bath Spa"
timetable[0].Status = ServiceStatus.OnTime

timetable[1].Destination = "Bristol Temple Meads"
timetable[1].DelayMinutes = 8
timetable[1].Status = ServiceStatus.Delayed

Print UCase(timetable[0].Destination)
Print timetable[1].Destination
Print ToStr(timetable[1].Status)
Print "Delayed services: " & ToStr(CountDelayed(timetable))
