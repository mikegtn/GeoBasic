Module Vehicles
    Import Contracts

    Abstract Class RailVehicle Implements Contracts.IRailVehicle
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

        Public Function Describe() As String
            Return Me.Name & ": " & ToStr(Me.Seats()) & " seats"
        End Function
    End Class

    Class MultipleUnit Inherits RailVehicle
        Private carriages As Integer

        Public Sub New(name As String, numberOfCarriages As Integer)
            MyBase.New(name)
            Me.carriages = numberOfCarriages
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
End Module
