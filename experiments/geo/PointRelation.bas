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

    Function ClassifyRing(ring As JsonValue, x As Decimal, y As Decimal) As Location
        ValidatePosition(x, y)
        If JsonKind(ring) <> "Array" Or JsonLength(ring) < 4 Then
            Throw "Ring too short"
        End If
        Dim n = JsonLength(ring)
        If n > 1000000 Then
            Throw "Ring exceeds one million coordinates"
        End If
        Dim xs = New Decimal[n]
        Dim ys = New Decimal[n]
        Dim west As Decimal = 180D
        Dim east As Decimal = -180D
        Dim south As Decimal = 90D
        Dim north As Decimal = -90D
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
            If vx < west Then
                west = vx
            End If
            If vx > east Then
                east = vx
            End If
            If vy < south Then
                south = vy
            End If
            If vy > north Then
                north = vy
            End If
        Next
        If xs[n - 1] <> xs[0] Or ys[n - 1] <> ys[0] Then
            Throw "Open ring"
        End If
        If twiceArea = 0 Then
            Throw "Ring has zero signed area"
        End If
        If x < west Or x > east Or y < south Or y > north Then
            Return Location.Outside
        End If

        Dim hit As Boolean = False
        For i As Integer = 1 To n - 1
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
End Module
