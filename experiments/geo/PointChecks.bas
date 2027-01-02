' Both desktop and browser consume this exact suite and the same fixture features.
Module PointChecks
    Import "PointRelation.bas"
    Import Map

    Sub CheckPoint(features As JsonValue, x As Decimal, y As Decimal, expected As String)
        Dim matches = New List(Of String)()
        Dim results = PointRelation.ClassifyAll(features, x, y)
        For i As Integer = 0 To results.Length - 1
            Dim feature = JsonAt(features, i)
            Dim code = JsonString(JsonGet(JsonGet(feature, "properties"), "authority_code"))
            If results[i] = PointRelation.Location.Inside Then
                matches.Add(code & " inside")
            ElseIf results[i] = PointRelation.Location.Boundary Then
                matches.Add(code & " boundary")
            End If
        Next
        Dim actual = Join(matches.ToArray(), ",")
        If actual <> expected Then
            Throw $"Point ({x},{y}) got [{actual}], expected [{expected}]"
        End If
    End Sub

    Sub RejectRing(text As String, reason As String)
        Try
            Dim result = PointRelation.ClassifyRing(ParseJson(text), 0, 0)
        Catch err As Exception
            If err.Message = reason Then
                Return
            End If
            Throw err.Message
        End Try
        Throw "Invalid ring accepted"
    End Sub

    Sub RejectGeometry(text As String, x As Decimal, y As Decimal, reason As String)
        Try
            Dim result = PointRelation.Classify(ParseJson(text), x, y)
        Catch err As Exception
            If err.Message = reason Then
                Return
            End If
            Throw err.Message
        End Try
        Throw "Invalid geometry or position accepted"
    End Sub

    Sub CheckRing(ring As JsonValue, x As Decimal, y As Decimal, expected As PointRelation.Location)
        If PointRelation.ClassifyRing(ring, x, y) <> expected Then
            Throw $"Wrong ring relation at ({x},{y})"
        End If
    End Sub

    Sub CheckPrecision()
        ' Regression: Double cross products once gave Outside clockwise and Boundary reversed.
        Dim forward = ParseJson("[[0.1,0.1],[0.3,0.7],[0.7,0.1],[0.1,0.1]]")
        Dim reverse = ParseJson("[[0.1,0.1],[0.7,0.1],[0.3,0.7],[0.1,0.1]]")
        For i As Integer = 0 To 1
            Dim ring = forward
            If i = 1 Then
                ring = reverse
            End If
            CheckRing(ring, 0.2D, 0.4D, PointRelation.Location.Boundary)
            CheckRing(ring, 0.199999999D, 0.4D, PointRelation.Location.Outside)
            CheckRing(ring, 0.200000001D, 0.4D, PointRelation.Location.Inside)
        Next
        Dim neighbours = ParseJson("[{""type"":""Feature"",""properties"":{""authority_code"":""R""},""geometry"":{""type"":""Polygon"",""coordinates"":[[[0.1,0.1],[0.3,0.7],[0.7,0.1],[0.1,0.1]]]}},{""type"":""Feature"",""properties"":{""authority_code"":""L""},""geometry"":{""type"":""Polygon"",""coordinates"":[[[0.3,0.7],[0.1,0.1],[0.1,0.7],[0.3,0.7]]]}}]")
        CheckPoint(neighbours, 0.2D, 0.4D, "R boundary,L boundary")
        CheckPoint(neighbours, 0.199999999D, 0.4D, "L inside")
        CheckPoint(neighbours, 0.200000001D, 0.4D, "R inside")

        Dim west = ParseJson("[[-180,-90],[0,-90],[0,90],[-180,90],[-180,-90]]")
        CheckRing(west, -180, -90, PointRelation.Location.Boundary)
        CheckRing(west, -179.999999999D, -89.999999999D, PointRelation.Location.Inside)
        Dim east = ParseJson("[[0,-90],[180,-90],[180,90],[0,90],[0,-90]]")
        CheckRing(east, 180, 90, PointRelation.Location.Boundary)
        CheckRing(east, 179.999999999D, 89.999999999D, PointRelation.Location.Inside)
        ' Its doubled area is exactly 10^-18 even at the upper coordinate limits.
        Dim sliver = ParseJson("[[179.999999999,89.999999999],[180,89.999999999],[180,90],[179.999999999,89.999999999]]")
        CheckRing(sliver, 180, 90, PointRelation.Location.Boundary)
        CheckRing(sliver, 179.999999999D, 90, PointRelation.Location.Outside)

        RejectRing("[[0,0],[0.0000000001,0],[0,1],[0,0]]", "Position outside the nine-place grid")
        RejectRing("[[0,0],[1e-3,0],[0,1],[0,0]]", "Cannot convert value to Decimal.")
        RejectRing("[[0,0],[""1"",0],[0,1],[0,0]]", "Expected a numeric coordinate")
        RejectRing("[[0,0],[1,0,0],[0,1],[0,0]]", "Expected a two-dimensional position")
        RejectRing("[[0,0],[1,0],[2,0],[0,0]]", "Ring has zero signed area")
        Dim geometry = "{""type"":""Polygon"",""coordinates"":[[[0,0],[1,0],[1,1],[0,0]]]}"
        RejectGeometry(geometry, 180.000000001D, 0, "Position outside longitude/latitude range")
        RejectGeometry(geometry, 0, -90.000000001D, "Position outside longitude/latitude range")
        RejectGeometry(geometry, 0, 0.0000000001D, "Position outside the nine-place grid")
        RejectGeometry("{""type"":""Point"",""coordinates"":[1,2]}", 1, 2, "Expected Polygon or nonempty MultiPolygon")
        RejectGeometry("{""type"":""Polygon"",""coordinates"":[]}", 0, 0, "Polygon has no exterior ring")
        ' The first polygon contains this query. The second still needs validation.
        RejectGeometry("{""type"":""MultiPolygon"",""coordinates"":[[[[0,0],[3,0],[3,3],[0,0]]],[[[4,0],[5,0],[5,1],[4,1]]]]}", 2, 1, "Open ring")
        Print "PASS geometry precision and topology checks"
    End Sub

    Sub Run(features As JsonValue)
        CheckPoint(features, 3, 3, "TEST-A inside")
        CheckPoint(features, -1, 0, "")
        CheckPoint(features, 1.5D, 1.5D, "")
        CheckPoint(features, 1, 1.5D, "TEST-A boundary")
        CheckPoint(features, 0, 0, "TEST-A boundary")
        CheckPoint(features, 4, 2, "TEST-A boundary,TEST-B boundary")
        CheckPoint(features, 4, 4, "TEST-A boundary,TEST-B boundary,TEST-C boundary")
        CheckPoint(features, 6.5D, 5.5D, "TEST-B inside")
        CheckPoint(features, 5, 5, "")
        CheckPoint(features, 2, 5, "TEST-C inside")
        Dim reversed = ParseJson("[[0,0],[0,4],[4,4],[4,0],[0,0]]")
        CheckRing(reversed, 3, 2, PointRelation.Location.Inside)
        Dim extra = ParseJson("{""type"":""Feature"",""properties"":{""authority_code"":""TEST-D""},""geometry"":{""type"":""Polygon"",""coordinates"":[[[2,2],[5,2],[5,5],[2,5],[2,2]]]}}")
        CheckPoint(JsonAppend(features, extra), 3, 3, "TEST-A inside,TEST-D inside")

        ' This fixture alone explicitly quantises a projected Double onto the decimal grid.
        Dim position = Map.Project(333958.47238, 334111.17140, "EPSG:3857", "EPSG:4326")
        Dim x = ToDecimal(FormatNumber(position[0], "0.000000000"))
        Dim y = ToDecimal(FormatNumber(position[1], "0.000000000"))
        CheckPoint(features, x, y, "TEST-A inside")
        RejectRing("[[0,0],[181,0],[3,4],[0,0]]", "Position outside longitude/latitude range")
        RejectRing("[[179,1],[-179,1],[-179,3],[179,1]]", "Antimeridian not supported")
        RejectRing("[[0,0],[1,0],[1,1],[0,2]]", "Open ring")
        Print "PASS 16 headless point checks"
        CheckPrecision()
    End Sub
End Module
