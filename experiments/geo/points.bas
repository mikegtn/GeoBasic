' Desktop entry point. The browser supplies the same fixture in memory.
Import "PointChecks.bas"

Dim features = JsonGet(ParseJson(ReadText("areas.geojson")), "features")
PointChecks.Run(features)
