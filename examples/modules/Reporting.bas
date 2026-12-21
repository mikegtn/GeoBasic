Module Reporting
    Import Contracts

    Function FleetCapacity(fleet As Contracts.IRailVehicle[]) As Integer
        Dim total As Integer
        For i As Integer = 0 To fleet.Length - 1
            total = total + fleet[i].Seats()
        Next i
        Return total
    End Function

    Sub PrintFleet(fleet As Contracts.IRailVehicle[])
        For i As Integer = 0 To fleet.Length - 1
            Print fleet[i].Describe()
        Next i
    End Sub
End Module
