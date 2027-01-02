' For worker cancellation tests only. Stop this program from the host.
Dim started = False
While True
    If Not started Then
        Print "started"
        started = True
    End If
End While
