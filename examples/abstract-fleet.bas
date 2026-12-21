' The common rail vehicle is abstract, and the interface inherits two contracts.

Interface INamed
    ReadOnly Property Name As String
End Interface

Interface ICapacity
    Function Seats() As Integer
End Interface

Interface IRailVehicle Inherits INamed, ICapacity
    Function Description() As String
End Interface

Interface ICarriages
    ReadOnly Property Carriages As Integer
End Interface

Abstract Class RailVehicle Implements IRailVehicle
    Protected vehicleName As String

    Protected Sub New(name As String)
        Me.vehicleName = name
    End Sub

    Public ReadOnly Property Name As String
        Get
            Return Me.vehicleName
        End Get
    End Property

    Public Abstract Function Seats() As Integer

    Public Function Description() As String
        Return Me.Name & ": " & ToStr(Me.Seats()) & " seats"
    End Function
End Class

Class MultipleUnit Inherits RailVehicle Implements ICarriages
    Private numberOfCarriages As Integer

    Public Sub New(name As String, carriages As Integer)
        MyBase.New(name)
        Me.numberOfCarriages = carriages
    End Sub

    Public ReadOnly Property Carriages As Integer
        Get
            Return Me.numberOfCarriages
        End Get
    End Property

    Public Overrides Function Seats() As Integer
        Return Me.numberOfCarriages * 72
    End Function
End Class

Class LocomotiveHauled Inherits RailVehicle
    Private capacity As Integer

    Public Sub New(name As String, capacity As Integer)
        MyBase.New(name)
        Me.capacity = capacity
    End Sub

    Public Overrides Function Seats() As Integer
        Return Me.capacity
    End Function
End Class

Dim fleet = New IRailVehicle[2]
fleet[0] = New MultipleUnit("Three-car unit", 3)
fleet[1] = New LocomotiveHauled("Excursion train", 480)

Dim total As Integer
For i As Integer = 0 To fleet.Length - 1
    Print fleet[i].Description()
    Dim reporting = TryCast(fleet[i], ICarriages)
    If reporting <> Nothing Then
        Print "Carriages: " & ToStr(reporting.Carriages)
    End If
    total = total + fleet[i].Seats()
Next i

Print "Fleet capacity: " & ToStr(total)
Dim first = Cast(fleet[0], MultipleUnit)
Print "First unit carriages: " & ToStr(first.Carriages)
