' Wait for a worker and its typed completion handler.
Function Calculate(value As Integer) As Integer
    Return value * 2
End Function

Sub Completed(value As Integer?)
    Print "Result: " & ToStr(value)
End Sub

Try
    Wait(Calculate(21) As Integer?, Completed, Seconds(10))
    Print "Completion handler returned"
Catch error
    Print error.Message
End Try

' Omitting the timeout gives the sender and handler a 60-second deadline.
Wait(Calculate(10) As Integer?, Completed)
