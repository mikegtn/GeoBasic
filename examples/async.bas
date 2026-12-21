' Async functions deliver their result to a completion handler.
Function Sender(value As Integer) As Integer
    Return value * 2
End Function

Class Worker
    Public Function Add(left As Integer, right As Integer) As Integer
        Return left + right
    End Function
End Class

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

Dim task = New Worker()
Async(Sender(21) As Integer?, Handler)
Async(task.Add(30, 12) As Integer?, Handler)
Async(Notify As Integer?, Handler)
Print "Main program continues"
