' Different train classes share an interface and a base implementation.

Interface IRailVehicle
    ReadOnly Property Name As String
    Function Seats() As Integer
    Function Description() As String
End Interface

Class RailVehicle Implements IRailVehicle
    Protected vehicleName As String

    Protected Sub New(name As String)
        Me.vehicleName = name
    End Sub

    Public ReadOnly Property Name As String
        Get
            Return Me.vehicleName
        End Get
    End Property

    Public Overridable Function Seats() As Integer
        Return 0
    End Function

    Public Function Description() As String
        Return Me.Name & ": " & ToStr(Me.Seats()) & " seats"
    End Function
End Class

Class MultipleUnit Inherits RailVehicle
    Private carriages As Integer

    Public Sub New(name As String, carriages As Integer)
        MyBase.New(name)
        Me.carriages = carriages
    End Sub

    Public Overrides Function Seats() As Integer
        Return Me.carriages * 72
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
    total = total + fleet[i].Seats()
Next i

Print "Fleet capacity: " & ToStr(total)
