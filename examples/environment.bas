' Read settings and secrets from environment variables, so they stay out of the source file.
' Set TIMETABLE_KEY before running this program to see the other message.
Dim key = Environment("TIMETABLE_KEY")
Dim headers = New Dictionary(Of String, String)()

If key = Nothing Then
    Print "TIMETABLE_KEY is not set, so requests will be anonymous."
Else
    ' ToStr is safe here because key has been checked. Never print the key itself.
    headers.Add("Authorization", HttpBearerAuth(ToStr(key)))
    Print "Requests will be signed in."
End If

' A second argument supplies a default, and the result is then always a String.
Dim port = ToInt(Environment("TIMETABLE_PORT", "8080"))
Print "Port: " & ToStr(port)
