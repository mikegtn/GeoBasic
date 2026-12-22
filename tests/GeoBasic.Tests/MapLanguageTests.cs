using GeoBasic.Core;

internal static class MapLanguageTests
{
    internal static void Run()
    {
        Reject("Print Map.Project(0, 0, \"EPSG:4326\", \"EPSG:3857\")");
        Reject("Import Map\nDim view = New MapView()");
        Reject("Import Map\nDim view = Map.Create(10, 10)\nview.Zoom = 5");
        Reject("Import Map\nDim view = Map.Create(10, 10)\nview.Pan(1)");

        var directory = Directory.CreateTempSubdirectory("geobasic-map-language-");
        try
        {
            string source = Path.Combine(directory.FullName, "main.bas");
            string compiled = Path.ChangeExtension(source, ".blc");
            File.WriteAllText(Path.Combine(directory.FullName, "points.geojson"),
                """{"type":"Feature","geometry":{"type":"Point","coordinates":[-2.6,51.45]},"properties":{"name":"Bristol"}}""");
            File.WriteAllText(Path.Combine(directory.FullName, "MapFixture.bas"), """
                Module MapFixture
                Import Map
                Function MakeMap() As MapView
                    Return Map.Create(200, 120)
                End Function
                End Module
                """);
            BasicEngine.CompileFile(Path.Combine(directory.FullName, "MapFixture.bas"), Path.Combine(directory.FullName, "MapFixture.blc"));
            File.Delete(Path.Combine(directory.FullName, "MapFixture.bas"));
            string geojson = Path.Combine(directory.FullName, "points.geojson");
            string export = Path.Combine(directory.FullName, "view.html");
            string program = $$"""
                Import Map
                Import MapFixture
                Dim view = MapFixture.MakeMap()
                Dim layer = view.LoadGeoJson("Stations", "{{geojson}}")
                view.AddGeoJson("Route", ParseJson("{""type"":""LineString"",""coordinates"":[[-2.65,51.45],[-2.55,51.45]]}"))
                layer.SetStyle("#FF0000", "#FF0000", 2, 7)
                view.MoveLayer("Stations", 1)
                Print view.Layers[1].Name
                Print view.LayerCount
                Print layer.FeatureCount
                layer.Visible = False
                Print layer.Visible
                layer.Visible = True
                layer.Opacity = 1
                Print layer.Opacity = 1
                view.Background = "white"
                view.SetView(-2.6, 51.45, 12)
                Dim point = view.CoordinateToScreen(-2.6, 51.45)
                Dim location = view.ScreenToCoordinate(point[0], point[1])
                Print Abs(location[0] - (-2.6)) < 0.000001
                view.Render()
                Print view.Canvas.GetPixel(100, 60)
                Dim selection = view.Select(point[0], point[1])
                Print selection.JsonGet("layer").JsonString()
                Print selection.JsonGet("feature").JsonGet("properties").JsonGet("name").JsonString()
                view.ClearSelection()
                Print view.Selection = Nothing
                Dim projected As Double[]
                Try
                    Transaction
                        projected = Map.Project(0, 0, "EPSG:4326", "EPSG:3857")
                        view.Pan(1, 2)
                    End Transaction
                Catch err
                    Print "blocked"
                End Try
                Print view.Longitude = -2.6
                Dim surface = New UICanvas(20, 20)
                Dim attached = Map.Attach(surface)
                Print attached.Canvas.Width
                view.SaveLeaflet("{{export}}")
                Print Len(view.LeafletHtml()) > 10000
                Print view.RemoveLayer("Route")
                Print view.LayerCount
                """;
            File.WriteAllText(source, program);
            BasicEngine.CompileFile(source, compiled);
            foreach (string entry in new[] { source, compiled })
            {
                using var output = new StringWriter();
                BasicEngine.RunFile(entry, output);
                string expected = "Stations\n2\n1\nFalse\nTrue\nTrue\n#FFFF0000\nStations\nBristol\nTrue\nblocked\nTrue\n20\nTrue\nTrue\n1";
                if (output.ToString().ReplaceLineEndings("\n").TrimEnd() != expected)
                    throw new InvalidOperationException($"Map program output ({entry}):\n{output}");
                if (!File.ReadAllText(export).Contains("leaflet", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Map program did not save Leaflet HTML.");
            }
        }
        finally { directory.Delete(true); }
    }

    private static void Reject(string program)
    {
        try { BasicEngine.Check(program); }
        catch (BasicException) { return; }
        throw new InvalidOperationException($"Expected rejection: {program}");
    }
}
