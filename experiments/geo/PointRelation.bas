' Experimental planar predicates on the 0.000000001 degree grid.
' Callers must supply valid simple rings, interior holes and disjoint polygon interiors.
Module PointRelation
    Enum Location
        Outside
        Inside
        Boundary
    End Enum

    Sub ValidatePosition(x As Decimal, y As Decimal)
        If x < -180 Or x > 180 Or y < -90 Or y > 90 Then
            Throw "Position outside longitude/latitude range"
        End If
        If Round(x, 9) <> x Or Round(y, 9) <> y Then
            Throw "Position outside the nine-place grid"
        End If
    End Sub

    Function Coordinate(token As JsonValue) As Decimal
        If JsonKind(token) <> "Number" Then
            Throw "Expected a numeric coordinate"
        End If
        ' Parse the original token directly. The strict Decimal reader rejects exponents.
        Return ToDecimal(JsonText(token))
    End Function

    ' One inclusive envelope per ring. Each shell also bounds its polygon.
    Class Bounds
        Private west As Decimal
        Private east As Decimal
        Private south As Decimal
        Private north As Decimal

        Public Sub New()
            Me.west = 180D
            Me.east = -180D
            Me.south = 90D
            Me.north = -90D
        End Sub

        Public Sub Include(x As Decimal, y As Decimal)
            If x < Me.west Then
                Me.west = x
            End If
            If x > Me.east Then
                Me.east = x
            End If
            If y < Me.south Then
                Me.south = y
            End If
            If y > Me.north Then
                Me.north = y
            End If
        End Sub

        Public Sub Expand(target As Bounds)
            target.Include(Me.west, Me.south)
            target.Include(Me.east, Me.north)
        End Sub

        Public Function Contains(x As Decimal, y As Decimal) As Boolean
            Return x >= Me.west And x <= Me.east And y >= Me.south And y <= Me.north
        End Function
    End Class

    ' The reference and prepared paths share token validation and the exact edge test.
    Class PreparedRing
        Private longitudes As Decimal[]
        Private latitudes As Decimal[]
        Private extent As Bounds

        Public Sub New(ring As JsonValue)
            If JsonKind(ring) <> "Array" Or JsonLength(ring) < 4 Then
                Throw "Ring too short"
            End If
            Dim n = JsonLength(ring)
            If n > 1000000 Then
                Throw "Ring exceeds one million coordinates"
            End If
            Dim xs = New Decimal[n]
            Dim ys = New Decimal[n]
            Me.extent = New Bounds()
            Dim twiceArea As Decimal
            For i As Integer = 0 To n - 1
                Dim vertex = JsonAt(ring, i)
                If JsonKind(vertex) <> "Array" Or JsonLength(vertex) <> 2 Then
                    Throw "Expected a two-dimensional position"
                End If
                Dim vx = Coordinate(JsonAt(vertex, 0))
                Dim vy = Coordinate(JsonAt(vertex, 1))
                ValidatePosition(vx, vy)
                xs[i] = vx
                ys[i] = vy
                If i > 0 Then
                    Dim dx = vx - xs[i - 1]
                    If dx < -180 Or dx > 180 Then
                        Throw "Antimeridian not supported"
                    End If
                    twiceArea += xs[i - 1] * vy - vx * ys[i - 1]
                End If
                Me.extent.Include(vx, vy)
            Next
            If xs[n - 1] <> xs[0] Or ys[n - 1] <> ys[0] Then
                Throw "Open ring"
            End If
            If twiceArea = 0 Then
                Throw "Ring has zero signed area"
            End If
            Me.longitudes = xs
            Me.latitudes = ys
        End Sub

        Public Sub Expand(target As Bounds)
            Me.extent.Expand(target)
        End Sub

        Public Function Locate(x As Decimal, y As Decimal) As Location
            If Not Me.extent.Contains(x, y) Then
                Return Location.Outside
            End If
            Dim xs = Me.longitudes
            Dim ys = Me.latitudes
            Dim hit As Boolean = False
            For i As Integer = 1 To xs.Length - 1
                Dim ax = xs[i - 1]
                Dim ay = ys[i - 1]
                Dim bx = xs[i]
                Dim by = ys[i]
                ' All products fit 18 decimal places. Reversing an edge negates its determinant.
                Dim cross = (x - ax) * (by - ay) - (y - ay) * (bx - ax)
                If cross = 0 And (x - ax) * (x - bx) <= 0 And (y - ay) * (y - by) <= 0 Then
                    Return Location.Boundary
                End If
                ' A half-open vertical interval counts a vertex crossing exactly once.
                If (ay > y) <> (by > y) Then
                    If (cross < 0) = (by > ay) Then
                        hit = Not hit
                    End If
                End If
            Next
            If hit Then
                Return Location.Inside
            End If
            Return Location.Outside
        End Function
    End Class

    ' Uncached reference. All rings are still re-read on every reference query.
    Function ClassifyRing(ring As JsonValue, x As Decimal, y As Decimal) As Location
        ValidatePosition(x, y)
        Dim prepared = New PreparedRing(ring)
        Return prepared.Locate(x, y)
    End Function

    Function ClassifyPolygon(rings As JsonValue, x As Decimal, y As Decimal) As Location
        If JsonKind(rings) <> "Array" Or JsonLength(rings) = 0 Then
            Throw "Polygon has no exterior ring"
        End If
        Dim result = ClassifyRing(JsonAt(rings, 0), x, y)
        ' Visit all holes even for an outside query, so malformed later rings still fail.
        For i As Integer = 1 To JsonLength(rings) - 1
            Dim hole = ClassifyRing(JsonAt(rings, i), x, y)
            If hole = Location.Boundary Then
                result = Location.Boundary
            ElseIf hole = Location.Inside Then
                result = Location.Outside
            End If
        Next
        Return result
    End Function

    Function Classify(geometry As JsonValue, x As Decimal, y As Decimal) As Location
        Dim kind = JsonString(JsonGet(geometry, "type"))
        Dim coords = JsonGet(geometry, "coordinates")
        If kind = "Polygon" Then
            Return ClassifyPolygon(coords, x, y)
        End If
        If kind <> "MultiPolygon" Or JsonKind(coords) <> "Array" Or JsonLength(coords) = 0 Then
            Throw "Expected Polygon or nonempty MultiPolygon"
        End If
        Dim result = Location.Outside
        For i As Integer = 0 To JsonLength(coords) - 1
            Dim found = ClassifyPolygon(JsonAt(coords, i), x, y)
            If found = Location.Boundary Or result = Location.Outside Then
                result = found
            End If
        Next
        Return result
    End Function

    ' One relation per input feature. Keep all ambiguous matches in feature order.
    Function ClassifyAll(features As JsonValue, x As Decimal, y As Decimal) As Location[]
        ValidatePosition(x, y)
        If JsonKind(features) <> "Array" Then
            Throw "Expected an array of features"
        End If
        Dim results = New Location[JsonLength(features)]
        For i As Integer = 0 To results.Length - 1
            Dim feature = JsonAt(features, i)
            If JsonString(JsonGet(feature, "type")) <> "Feature" Then
                Throw "Expected a feature"
            End If
            results[i] = Classify(JsonGet(feature, "geometry"), x, y)
        Next
        Return results
    End Function

    Class PreparedPart
        Private rings As PreparedRing[]

        Public Sub New(coords As JsonValue, featureBounds As Bounds)
            If JsonKind(coords) <> "Array" Or JsonLength(coords) = 0 Then
                Throw "Polygon has no exterior ring"
            End If
            Me.rings = New PreparedRing[JsonLength(coords)]
            For i As Integer = 0 To Me.rings.Length - 1
                Me.rings[i] = New PreparedRing(JsonAt(coords, i))
            Next
            Me.rings[0].Expand(featureBounds)
        End Sub

        Public Function Locate(x As Decimal, y As Decimal) As Location
            ' With valid topology a point outside the shell cannot touch any hole.
            Dim shell = Me.rings[0].Locate(x, y)
            If shell <> Location.Inside Then
                Return shell
            End If
            For i As Integer = 1 To Me.rings.Length - 1
                Dim hole = Me.rings[i].Locate(x, y)
                If hole = Location.Boundary Then
                    Return Location.Boundary
                ElseIf hole = Location.Inside Then
                    Return Location.Outside
                End If
            Next
            Return Location.Inside
        End Function
    End Class

    Class PreparedGeometry
        Private parts As PreparedPart[]
        Private extent As Bounds

        Public Sub New(geometry As JsonValue)
            Dim kind = JsonString(JsonGet(geometry, "type"))
            Dim coords = JsonGet(geometry, "coordinates")
            Me.extent = New Bounds()
            If kind = "Polygon" Then
                Me.parts = New PreparedPart[1]
                Me.parts[0] = New PreparedPart(coords, Me.extent)
            Else
                If kind <> "MultiPolygon" Or JsonKind(coords) <> "Array" Or JsonLength(coords) = 0 Then
                    Throw "Expected Polygon or nonempty MultiPolygon"
                End If
                Me.parts = New PreparedPart[JsonLength(coords)]
                For i As Integer = 0 To Me.parts.Length - 1
                    Me.parts[i] = New PreparedPart(JsonAt(coords, i), Me.extent)
                Next
            End If
        End Sub

        Public Function Locate(x As Decimal, y As Decimal) As Location
            If Not Me.extent.Contains(x, y) Then
                Return Location.Outside
            End If
            Dim result = Location.Outside
            For Each part In Me.parts
                Dim found = part.Locate(x, y)
                If found = Location.Boundary Then
                    Return found
                ElseIf found = Location.Inside Then
                    result = found
                End If
            Next
            Return result
        End Function
    End Class

    Class PreparedLayer
        Private features As JsonValue[]
        Private shapes As PreparedGeometry[]

        Public Sub New(items As JsonValue)
            If JsonKind(items) <> "Array" Then
                Throw "Expected an array of features"
            End If
            Me.features = New JsonValue[JsonLength(items)]
            Me.shapes = New PreparedGeometry[Me.features.Length]
            For i As Integer = 0 To Me.features.Length - 1
                Dim feature = JsonAt(items, i)
                If JsonString(JsonGet(feature, "type")) <> "Feature" Then
                    Throw "Expected a feature"
                End If
                Me.features[i] = feature
                Me.shapes[i] = New PreparedGeometry(JsonGet(feature, "geometry"))
            Next
        End Sub

        Public ReadOnly Property Count As Integer
            Get
                Return Me.features.Length
            End Get
        End Property

        Public Function Source(index As Integer) As JsonValue
            Return Me.features[index]
        End Function

        Public Function ClassifyAll(x As Decimal, y As Decimal) As Location[]
            ValidatePosition(x, y)
            Dim results = New Location[Me.shapes.Length]
            For i As Integer = 0 To Me.shapes.Length - 1
                results[i] = Me.shapes[i].Locate(x, y)
            Next
            Return results
        End Function
    End Class

    Function Prepare(features As JsonValue) As PreparedLayer
        Return New PreparedLayer(features)
    End Function
End Module
