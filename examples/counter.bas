' Prototype example: encapsulated state and typed methods.

Class Counter
    Private count As Integer
    Public Property Name As String

    Public Sub New(name As String)
        Me.Name = name
        Me.count = 0
    End Sub

    Public Sub Increment(amount As Integer)
        Me.count = Me.count + amount
    End Sub

    Public ReadOnly Property Value As Integer
        Get
            Return Me.count
        End Get
    End Property
End Class

Dim visits As Counter = New Counter("Website visits")
visits.Increment(10)
visits.Increment(5)

Print visits.Name
Print visits.Value

Dim another As Counter = New Counter("Another counter")
Print another.Value
