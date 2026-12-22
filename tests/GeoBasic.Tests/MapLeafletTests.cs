using System.Text.Json;
using GeoBasic.Core;

internal static class MapLeafletTests
{
    private static readonly SourceSpan Span = new(1, 1);

    internal static void Run()
    {
        var map = Fixture();
        string html = MapLeaflet.Generate(map, Span);
        Require(html.Contains("Leaflet 1.9.4", StringComparison.Ordinal), "The actual Leaflet library is bundled.");
        Require(html.Contains("data:image/png;base64,", StringComparison.Ordinal), "Leaflet images must be inlined.");
        Require(!html.Contains("</script><script>alert", StringComparison.Ordinal), "Feature text must not escape the JSON script element.");
        Require(!html.Contains("sourceMappingURL=leaflet.js.map", StringComparison.Ordinal), "The embedded script does not need a source-map file.");

        using (var json = ReadSnapshot(html))
        {
            var state = json.RootElement;
            Require(state.GetProperty("longitude").GetDouble() == -2.58 && state.GetProperty("zoom").GetDouble() == 12.5, "Map camera is preserved.");
            Require(state.GetProperty("basemap").ValueKind == JsonValueKind.Null, "A map without a basemap remains offline.");
            Require(state.GetProperty("background").GetString() == "#EEF0F3", "Map background is preserved.");
            var layers = state.GetProperty("layers");
            Require(layers[0].GetProperty("visible").GetBoolean() && !layers[1].GetProperty("visible").GetBoolean(), "Layer visibility is preserved.");
            Require(layers[0].GetProperty("opacity").GetDouble() == 0.75, "Layer opacity is preserved.");
            Require(layers[0].GetProperty("featureStyles").GetProperty("0").GetProperty("fill").GetString() == "#FF000080", "Feature styling is preserved.");
            Require(state.GetProperty("selectedFeatureIndex").GetInt32() == 0, "Selected feature ordinal is preserved.");
            var feature = layers[0].GetProperty("geoJson").GetProperty("features")[0];
            Require(feature.GetProperty("properties").GetProperty("name").GetString() == "</script><script>alert(1)</script>", "Untrusted properties survive the safely encoded JSON round trip.");
        }

        var osm = new LeafletBasemapSnapshot("https://tile.openstreetmap.org/{z}/{x}/{y}.png", "© OpenStreetMap contributors");
        using (var json = ReadSnapshot(MapLeaflet.Generate(map with { Basemap = osm }, Span)))
        {
            var source = json.RootElement.GetProperty("basemap");
            Require(source.GetProperty("openStreetMap").GetBoolean(), "Public OSM is identified for browser tile policy enforcement.");
            Require(source.GetProperty("urlTemplate").GetString() == osm.UrlTemplate, "Canonical OSM tile URL is preserved.");
        }
        using (var json = ReadSnapshot(MapLeaflet.Generate(map with { Basemap = new LeafletBasemapSnapshot(@"C:\private\tiles\{z}\{x}\{y}.png", "Local tiles") }, Span)))
            Require(json.RootElement.GetProperty("basemap").GetProperty("urlTemplate").ValueKind == JsonValueKind.Null, "A local path must not be exposed in a portable browser map.");

        Reject(() => MapLeaflet.Generate(map with { Basemap = new LeafletBasemapSnapshot("https://user:password@example.com/{z}/{x}/{y}.png", "Tiles") }, Span));
        Reject(() => MapLeaflet.Generate(map with { Basemap = new LeafletBasemapSnapshot("https://example.com/{z}/{x}/{y}.png?token=private", "Tiles") }, Span));

        var directory = Directory.CreateTempSubdirectory("geobasic-leaflet-");
        try
        {
            var path = Path.Combine(directory.FullName, "map.html");
            File.WriteAllText(path, "Existing content");
            MapLeaflet.Save(map, path, Span);
            Require(File.ReadAllText(path) == html, "Saved map is the complete generated document.");
            Reject(() => MapLeaflet.Save(map with { Basemap = new LeafletBasemapSnapshot("https://user:password@example.com/{z}/{x}/{y}.png", "Tiles") }, path, Span));
            Require(File.ReadAllText(path) == html, "A failed map export preserves the previous file.");
            Require(directory.GetFiles().Length == 1, "No temporary save file is left behind.");
        }
        finally { directory.Delete(true); }
    }

    internal static LeafletMapSnapshot Fixture() => new(-2.58, 51.45, 12.5,
        [
            new LeafletLayerSnapshot("Stations <local>", true, 0.75, """
                {"type":"FeatureCollection","features":[
                  {"type":"Feature","id":"BRI","geometry":{"type":"Point","coordinates":[-2.58,51.45]},"properties":{"name":"</script><script>alert(1)</script>"}}
                ]}
                """, new LeafletStyle("#102030", "#DDEEFF", 2, 9),
                new Dictionary<int, LeafletStyle> { [0] = new("#004080", "#FF000080", 3, 10) }),
            new LeafletLayerSnapshot("Route", false, 1, """
                {"type":"FeatureCollection","features":[
                  {"type":"Feature","geometry":{"type":"LineString","coordinates":[[-2.6,51.44],[-2.57,51.46]]},"properties":{"route":"Local railway"}}
                ]}
                """, new LeafletStyle("#65793C", "#00000000", 4, 5))
        ], null, "Stations <local>", 0, "#EEF0F3");

    private static JsonDocument ReadSnapshot(string html)
    {
        const string marker = "<script type=\"application/json\" id=\"geobasic-state\">";
        int start = html.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        int end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        return JsonDocument.Parse(html[start..end]);
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static void Reject(Action operation)
    {
        try { operation(); }
        catch (BasicException) { return; }
        throw new Exception("Expected Leaflet export to reject an invalid argument.");
    }
}
