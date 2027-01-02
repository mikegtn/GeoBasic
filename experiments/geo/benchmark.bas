' Fixed M1 workload. Keep CLI startup, GeoJSON loading and printing outside the timers.
Import "PointRelation.bas"

Dim mode = Arguments()[0]
Dim features = JsonGet(ParseJson(ReadText("areas.geojson")), "features")
Dim layer As PointRelation.PreparedLayer
Dim useCache = mode <> "reference"
Dim inside As Integer
Dim boundary As Integer
Dim outside As Integer
Dim start = Now()
If useCache Then
    layer = PointRelation.Prepare(features)
End If
Dim ready = Now()
If mode <> "prepare" Then
    For iy As Integer = -4 To 28
        For ix As Integer = -8 To 40
            Dim x = ToDecimal(ix) / 4D
            Dim y = ToDecimal(iy) / 4D
            Dim results As PointRelation.Location[]
            If useCache Then
                results = layer.ClassifyAll(x, y)
            Else
                results = PointRelation.ClassifyAll(features, x, y)
            End If
            For Each r In results
                If r = PointRelation.Location.Inside Then
                    inside += 1
                ElseIf r = PointRelation.Location.Boundary Then
                    boundary += 1
                Else
                    outside += 1
                End If
            Next
        Next
    Next
End If
Dim finish = Now()
Print start
Print ready
Print finish
Print $"{inside} {boundary} {outside}"
