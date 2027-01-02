' G2. Headless prototype for the small, valid, planar polygons in areas.geojson.
' All fixture positions are exact binary fractions. No general tolerance is implied.
Const Outside As Integer = 0
Const Inside As Integer = 1
Const Boundary As Integer = 2

Function ClassifyRing(ring As JsonValue, x As Double, y As Double) As Integer
    Dim n = JsonLength(ring)
    If n < 4 Then
        Throw "Ring too short"
    End If
    Dim first = JsonAt(ring, 0)
    Dim x0 = JsonDbl(JsonAt(first, 0))
    Dim y0 = JsonDbl(JsonAt(first, 1))
    Dim ax = x0
    Dim ay = y0
    Dim west = x0
    Dim east = x0
    Dim south = y0
    Dim north = y0
    For i As Integer = 1 To n - 1
        Dim vertex = JsonAt(ring, i)
        Dim vx = JsonDbl(JsonAt(vertex, 0))
        Dim vy = JsonDbl(JsonAt(vertex, 1))
        If Abs(vx - ax) > 180 Then
            Throw "Antimeridian not supported"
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
        ax = vx
        ay = vy
    Next
    If ax <> x0 Or ay <> y0 Then
        Throw "Open ring"
    End If
    If x < west Or x > east Or y < south Or y > north Then
        Return Outside
    End If
    Dim hit As Boolean = False
    For i As Integer = 1 To n - 1
        Dim nextPoint = JsonAt(ring, i)
        Dim bx = JsonDbl(JsonAt(nextPoint, 0))
        Dim by = JsonDbl(JsonAt(nextPoint, 1))
        Dim cross = (x - ax) * (by - ay) - (y - ay) * (bx - ax)
        If cross = 0 And (x - ax) * (x - bx) <= 0 And (y - ay) * (y - by) <= 0 Then
            Return Boundary
        End If
        If (ay > y) <> (by > y) Then
            If (cross < 0) = (by > ay) Then
                hit = Not hit
            End If
        End If
        ax = bx
        ay = by
    Next
    If hit Then
        Return Inside
    End If
    Return Outside
End Function

Function ClassifyPolygon(rings As JsonValue, x As Double, y As Double) As Integer
    Dim shell = ClassifyRing(JsonAt(rings, 0), x, y)
    If shell <> Inside Then
        Return shell
    End If
    For i As Integer = 1 To JsonLength(rings) - 1
        Dim hole = ClassifyRing(JsonAt(rings, i), x, y)
        If hole = Boundary Then
            Return Boundary
        ElseIf hole = Inside Then
            Return Outside
        End If
    Next
    Return Inside
End Function

Function Classify(geometry As JsonValue, x As Double, y As Double) As Integer
    Dim kind = JsonString(JsonGet(geometry, "type"))
    Dim coords = JsonGet(geometry, "coordinates")
    If kind = "Polygon" Then
        Return ClassifyPolygon(coords, x, y)
    End If
    If kind <> "MultiPolygon" Or JsonLength(coords) = 0 Then
        Throw "Expected Polygon or nonempty MultiPolygon"
    End If
    For i As Integer = 0 To JsonLength(coords) - 1
        Dim found = ClassifyPolygon(JsonAt(coords, i), x, y)
        If found <> Outside Then
            Return found
        End If
    Next
    Return Outside
End Function

Sub CheckPoint(features As JsonValue, x As Double, y As Double, expected As String)
    Dim matches = New List(Of String)()
    For i As Integer = 0 To JsonLength(features) - 1
        Dim feature = JsonAt(features, i)
        Dim code = JsonString(JsonGet(JsonGet(feature, "properties"), "authority_code"))
        Dim result = Classify(JsonGet(feature, "geometry"), x, y)
        If result = Inside Then
            matches.Add(code & " inside")
        ElseIf result = Boundary Then
            matches.Add(code & " boundary")
        End If
    Next
    Dim actual = Join(matches.ToArray(), ",")
    If actual <> expected Then
        Throw $"Point ({x},{y}) got [{actual}], expected [{expected}]"
    End If
End Sub

Dim features = JsonGet(ParseJson(ReadText("areas.geojson")), "features")
CheckPoint(features, 3, 3, "TEST-A inside")
CheckPoint(features, -1, 0, "")
CheckPoint(features, 1.5, 1.5, "")
CheckPoint(features, 1, 1.5, "TEST-A boundary")
CheckPoint(features, 0, 0, "TEST-A boundary")
CheckPoint(features, 4, 2, "TEST-A boundary,TEST-B boundary")
CheckPoint(features, 4, 4, "TEST-A boundary,TEST-B boundary,TEST-C boundary")
CheckPoint(features, 6.5, 5.5, "TEST-B inside")
CheckPoint(features, 5, 5, "")
CheckPoint(features, 2, 5, "TEST-C inside")
Print "PASS 10 headless point checks"
