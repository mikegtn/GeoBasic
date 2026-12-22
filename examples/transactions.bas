' An unsuccessful transaction restores the model and discards its output.
Dim available = 3
Dim reservations = New List(Of String)()

Try
    Transaction
        reservations.Add("BTH")
        available = available - 1
        Print "Bath Spa reserved"
        Transaction
            reservations.Add("BRI")
            available = available - 3
            Print "Bristol reserved"
        End Transaction
        If available < 0 Then
            Throw "Insufficient availability"
        End If
    End Transaction
Catch err
    Print err.Message
End Try

Print available
Print reservations.Count

' An inner failure can be recovered from without discarding the outer work.
Transaction
    reservations.Add("BTH")
    available = available - 1
    Print "Bath Spa reserved"
    Try
        Transaction
            reservations.Add("BRI")
            available = available - 3
            Print "Bristol reserved"
            If available < 0 Then
                Throw "Bristol reservation rejected"
            End If
        End Transaction
    Catch err
        Print err.Message
    End Try
    reservations.Add("WSM")
    available = available - 1
    Print "Weston-super-Mare reserved"
End Transaction

Print available
Print reservations.Count
