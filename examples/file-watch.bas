' Handle files as they arrive in a folder. The watch ends after two seconds.
Dim inbox = CreateTempDirectory()

Sub Arrived(path As String)
    ' The handler is also told when a file has gone, including one it deleted itself.
    If path.FileExists() Then
        Print path.FileName() & ": " & ReadText(path)
        DeleteFile(path)
    Else
        Print path.FileName() & " has been dealt with"
    End If
End Sub

inbox.Watch(Arrived, 2)
WriteText(inbox.JoinPath("booking.txt"), "Two seats to Bath Spa")
Print "The program carries on while it watches"
