' Each fare calculator keeps its own price in pence per zone.
Delegate Function Fare(zones As Integer) As Integer

Function MakeFare(rate As Integer) As Fare
    Return Function(zones) Captures(rate As Integer) As Fare
        Return zones * rate
    End Function
End Function

Dim adult = MakeFare(120)
Dim child = MakeFare(60)
Print child.Invoke(3)
Print adult.Invoke(3)
Print child.Invoke(1)
