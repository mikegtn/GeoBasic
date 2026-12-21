' Recover from invalid data and perform guaranteed cleanup.
Function ReadDelay(delay As Integer) As Integer
    Try
        If delay < 0 Then
            Throw New Exception("Delay must be non-negative")
        End If
        Return delay
    Catch err As Exception
        Print err.Message
        Return 0
    Finally
        Print "Validation finished"
    End Try
End Function

Dim delay = ReadDelay(-5)
Print delay

Try
    Dim values = New Integer[2]
    Print values[4]
Catch err
    Print err.Message
    Print err.Line
Finally
    Print "Cleanup finished"
End Try
