' Async functions deliver their result to a completion handler.
Function Sender() As Integer
    Return 42
End Function

Sub Handler(value As Integer?)
    If value = Nothing Then
        Print "Completed without a value"
    Else
        Print "Result: " & ToStr(value)
    End If
End Sub

Sub Notify()
    Print "Notification sent"
End Sub

Async(Sender As Integer?, Handler)
Async(Notify As Integer?, Handler)
Print "Main program continues"
