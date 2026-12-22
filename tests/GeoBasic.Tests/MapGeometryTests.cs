using System.Text;
using GeoBasic.Core;
using SkiaSharp;

internal static class MapGeometryTests
{
    private static readonly SourceSpan Span = new(1, 1);

    internal static void Run()
    {
        ProjectionRoundTrips();
        GeometryAndSelection();
        NavigationAndAntimeridian();
        ViewportCopiesAndMargins();
        PointRenderAndHit();
        ValidationAndNormalization();
    }

    private static void ProjectionRoundTrips()
    {
        var mercator = MapProjection.Project(10, 45, "WGS84", "EPSG:3857", Span);
        Near(mercator[0], 1113194.90793, .001);
        Near(mercator[1], 5621521.48619, .001);
        var grid = MapProjection.Project(-0.1278, 51.5074, "4326", "27700", Span);
        Near(grid[0], 530028.75, 5);
        Near(grid[1], 180380.09, 5);
        var utm = MapProjection.Project(3, 0, "4326", "32631", Span);
        Near(utm[0], 500000, .001);
        Near(utm[1], 0, .001);
        var southern = MapProjection.Project(151.2093, -33.8688, "4326", "32756", Span);
        Near(southern[0], 334368.63, 1);
        Near(southern[1], 6250948.35, 1);
        RoundTrip(-0.1278, 51.5074, "27700", .000001);
        RoundTrip(10, 45, "3857", 1e-9);
        RoundTrip(151.2093, -33.8688, "32756", 1e-7);
        RoundTrip(-177.2, 52.3, "32601", 1e-7);
        Reject(() => MapProjection.Project(0, 0, "4326", "EPSG:9999", Span));
        Reject(() => MapProjection.Project(181, 0, "4326", "3857", Span));
        Reject(() => MapProjection.Project(0, 89, "4326", "32631", Span));
    }

    private static void RoundTrip(double longitude, double latitude, string target, double tolerance)
    {
        var converted = MapProjection.Project(longitude, latitude, "4326", target, Span);
        var restored = MapProjection.Project(converted[0], converted[1], target, "4326", Span);
        Near(restored[0], longitude, tolerance);
        Near(restored[1], latitude, tolerance);
    }

    private static void GeometryAndSelection()
    {
        using var canvas = new BasicUiCanvas(320, 240, Span);
        var view = new BasicMapView(canvas, Span);
        view.SetView(0, 0, 5, Span);
        view.SetBackground("white", Span);
        var polygon = view.AddGeoJson("Regions", Parse("""
            {"type":"Feature","id":7,"properties":{"name":"Region"},"geometry":{
              "type":"Polygon","coordinates":[[[-4,-4],[4,-4],[4,4],[-4,4],[-4,-4]],
              [[-1,-1],[1,-1],[1,1],[-1,1],[-1,-1]]]}}
            """), null, Span);
        polygon.SetStyle("red", "red", 1, 5, Span);
        long revision = canvas.Revision;
        view.Render(Span);
        Require(canvas.Revision == revision + 1, "A map frame should publish one canvas revision.");
        Require(canvas.GetPixel(160, 120, Span) == "#FFFFFFFF", "Polygon hole must remain transparent.");
        var inside = view.CoordinateToScreen(2, 0, Span);
        Require(canvas.GetPixel((long)inside[0], (long)inside[1], Span) == "#FFFF0000", "Polygon fill is absent.");
        Require(view.Select(160, 120, 0, Span) is null, "Selection included a polygon hole.");
        Require(view.Select(inside[0], inside[1], 0, Span)?.Get("layer", Span).GetString(Span) == "Regions",
            "Selection did not find the region.");
        var point = view.AddGeoJson("Points", Parse("""{"type":"Point","coordinates":[2,0]}"""), null, Span);
        point.SetFeatureStyle(0, "blue", "blue", 1, 7, Span);
        Require(view.Select(inside[0], inside[1], 0, Span)?.Get("layer", Span).GetString(Span) == "Points",
            "The topmost layer must win selection.");
        point.Visible = false;
        Require(view.Select(inside[0], inside[1], 0, Span)?.Get("layer", Span).GetString(Span) == "Regions",
            "Hidden layer intercepted selection.");
        point.Visible = true;
        view.MoveLayer("Regions", 1, Span);
        Require(view.Select(inside[0], inside[1], 0, Span)?.Get("layer", Span).GetString(Span) == "Regions",
            "Reordering did not change selection priority.");
        Require(view.RemoveLayer("regions") && view.Selection is null, "Removing the selected layer must clear selection.");
        point.SetOpacity(0, Span);
        Require(view.Select(inside[0], inside[1], 0, Span) is null, "Opaque-zero layer intercepted selection.");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        revision = canvas.Revision;
        try { view.Render(Span, cancellation.Token); throw new InvalidOperationException("Cancelled render succeeded."); }
        catch (OperationCanceledException) { }
        Require(canvas.Revision == revision, "Cancelled render published an incomplete frame.");
    }

    private static void NavigationAndAntimeridian()
    {
        using var canvas = new BasicUiCanvas(320, 240, Span);
        var view = new BasicMapView(canvas, Span);
        view.AddGeoJson("Line", Parse("""{"type":"LineString","coordinates":[[179,0],[-179,0]]}"""), null, Span);
        view.FitLayers(Span);
        Require(Math.Abs(view.Longitude) > 179.9, "Antimeridian fit centred the wrong hemisphere.");
        view.SetView(180, 0, 6, Span);
        Require(view.Select(160, 120, 1, Span) is not null, "Antimeridian line was not hit at the seam.");
        view.SetView(0, 0, 6, Span);
        Require(view.Select(160, 120, 1, Span) is null, "Antimeridian line erroneously crosses Greenwich.");
        view.AddGeoJson("WorldEdge", Parse("""{"type":"LineString","coordinates":[[-180,0],[180,0]]}"""), null, Span);
        view.FitLayers(Span);
        Require(view.Zoom <= .01 && Math.Abs(view.Longitude) < .01, "A deliberate full-world edge was not fitted.");
        view.RemoveLayer("WorldEdge");
        view.SetView(-2, 50, 10, Span);
        var point = view.ScreenToCoordinate(235, 47, Span);
        view.ZoomBy(1.2, 235, 47, Span);
        var anchored = view.ScreenToCoordinate(235, 47, Span);
        Near(anchored[0], point[0], 1e-9);
        Near(anchored[1], point[1], 1e-9);
        var center = view.CoordinateToScreen(view.Longitude, view.Latitude, Span);
        Near(center[0], 160, 1e-9);
        Near(center[1], 120, 1e-9);
        var previousCenter = view.ScreenToCoordinate(160, 120, Span);
        view.Pan(30, 20, Span);
        var dragged = view.CoordinateToScreen(previousCenter[0], previousCenter[1], Span);
        Near(dragged[0], 190, 1e-8);
        Near(dragged[1], 140, 1e-8);
    }

    private static void ViewportCopiesAndMargins()
    {
        var wide = new MapViewport(MapProjection.Geographic, new(0, 0), 0, 512, 256, Span);
        var centrePoint = new MapPrimitive(MapPrimitiveKind.Point, [[new(0, 0)]]);
        var copies = wide.VisibleCopies(centrePoint, 0, Span).ToArray();
        Require(copies.Length == 3, "Visible point world copies were discarded.");
        for (int i = 0; i < copies.Length; i++)
        {
            Near(copies[i][0][0].X, i * 256, 1e-9);
            Near(copies[i][0][0].Y, 128, 1e-9);
        }

        var local = new MapViewport(MapProjection.Geographic, new(0, 0), 4, 320, 240, Span);
        var nearEdge = new MapPrimitive(MapPrimitiveKind.Point,
            [[new((-160 - 2) * local.Scale, 0)]]);
        copies = local.VisibleCopies(nearEdge, 3, Span).ToArray();
        Require(copies.Length == 1, "Culling ignored the feature's margin.");
        Near(copies[0][0][0].X, -2, 1e-9);
        Require(!local.VisibleCopies(nearEdge, 1, Span).Any(), "A fully offscreen point was retained.");
        var north = new MapPrimitive(MapPrimitiveKind.Point, [[new(0, 80)]]);
        Require(!local.VisibleCopies(north, 3, Span).Any(), "An offscreen latitude was retained.");

        var polygon = new MapPrimitive(MapPrimitiveKind.Polygon,
            [[new(175, -1), new(-175, -1), new(-175, 1), new(175, 1), new(175, -1)],
             [new(178, -.5), new(-178, -.5), new(-178, .5), new(178, .5), new(178, -.5)]]);
        var seam = new MapViewport(MapProjection.Geographic, new(180, 0), 4, 320, 240, Span);
        copies = seam.VisibleCopies(polygon, 0, Span).ToArray();
        Require(copies.Length == 1 && copies[0].Length == 2, "Antimeridian polygon lost a ring or world copy.");
        Near(copies[0][0][0].X, 160 - 5 / seam.Scale, 1e-9);
        Near(copies[0][1][0].X, 160 - 2 / seam.Scale, 1e-9);
    }

    private static void PointRenderAndHit()
    {
        using var bitmap = new SKBitmap(512, 256);
        using var canvas = new SKCanvas(bitmap);
        var wrappedViewport = new MapViewport(MapProjection.Geographic, new(0, 0), 0, 512, 256, Span);
        var feature = new MapFeature(0, default, [new(MapPrimitiveKind.Point, [[new(0, 0)]])]);
        var style = MapStyle.Create("red", "blue", 2, 5, Span);
        canvas.Clear(SKColors.White);
        MapRenderer.Draw(canvas, wrappedViewport, feature, style, 1, false, Span);
        canvas.Flush();
        Require(bitmap.GetPixel(0, 128) == SKColors.Red && bitmap.GetPixel(256, 128) == SKColors.Red &&
            bitmap.GetPixel(511, 128) == SKColors.Red, "Rendering dropped wrapped point copies.");
        Require(MapRenderer.Hit(wrappedViewport, feature, style, new(511, 128), 0, Span), "Hit test dropped a wrapped point copy.");
        Require(!MapRenderer.Hit(wrappedViewport, feature, style, new(64, 128), 0, Span), "Hit test included a point outside its radius.");

        var outline = MapStyle.Create("transparent", "blue", 2, 5, Span);
        Require(!MapRenderer.Hit(wrappedViewport, feature, outline, new(256, 128), 0, Span), "Stroke-only point included its unfilled centre.");
        Require(MapRenderer.Hit(wrappedViewport, feature, outline, new(261, 128), 0, Span), "Stroke-only point lost its outline hit.");

        var localViewport = new MapViewport(MapProjection.Mercator, new(0, 0), 10, 320, 240, Span);
        var offscreen = new MapFeature(0, default, [new(MapPrimitiveKind.Point, [[new(0, 70)]])]);
        MapRenderer.Draw(canvas, localViewport, offscreen, style, 1, false, Span);
        Require(!MapRenderer.Hit(localViewport, offscreen, style, new(160, 120), 0, Span), "Offscreen point was selectable.");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            MapRenderer.Draw(canvas, localViewport, offscreen, style, 1, false, Span);
            _ = MapRenderer.Hit(localViewport, offscreen, style, new(160, 120), 0, Span);
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Require(bytes < 32768, $"Offscreen point rendering and hit tests allocated {bytes} bytes.");
    }

    private static void ValidationAndNormalization()
    {
        using var canvas = new BasicUiCanvas(200, 100, Span);
        var view = new BasicMapView(canvas, Span);
        var layer = view.AddGeoJson("Mixed", Parse("""
            {"type":"GeometryCollection","geometries":[
              {"type":"MultiPoint","coordinates":[[0,0],[1,2,3]]},
              {"type":"MultiLineString","coordinates":[[[0,0],[1,1]]]},
              {"type":"MultiPolygon","coordinates":[[[[0,0],[1,0],[1,1],[0,0]]]]}]}
            """), null, Span);
        Require(layer.Features[0].Primitives.Count == 4, "Multipart geometry was not fully parsed.");
        var projected = view.AddGeoJson("Projected", Parse("""{"type":"Point","coordinates":[1113194.90793,5621521.48619]}"""), "3857", Span);
        Near(projected.Features[0].Primitives[0].Parts[0][0].X, 10, 1e-8);
        Near(projected.Features[0].Primitives[0].Parts[0][0].Y, 45, 1e-8);
        Reject(() => view.AddGeoJson("mixed", Parse("""{"type":"Point","coordinates":[0,0]}"""), null, Span));
        Reject(() => view.AddGeoJson("Invalid", Parse("""{"type":"Polygon","coordinates":[[[0,0],[1,0],[1,1],[2,0]]]}"""), null, Span));
        Require(view.LayerCount == 2, "Invalid GeoJSON modified the map.");
        Reject(() => layer.SetOpacity(1.1, Span));
        Reject(() => layer.SetFeatureStyle(1, "red", "red", 1, 2, Span));
        view.SetProjection("BNG", Span);
        Reject(() => view.SetBasemap("OSM", Span));
        view.SetProjection("3857", Span);
        view.SetBasemap("OSM", Span);
        Reject(() => view.SetProjection("4326", Span));
        view.SetBasemap("None", Span);
        view.SetProjection("4326", Span);
        var snapshot = view.GetLeafletSnapshot(Span);
        Require(snapshot.Layers.Count == 2 && snapshot.Basemap is null, "Leaflet snapshot lost map layers.");
    }

    private static JsonValue Parse(string text) => JsonValue.Parse(Encoding.UTF8.GetBytes(text));

    private static void Near(double value, double expected, double tolerance) =>
        Require(Math.Abs(value - expected) <= tolerance, $"Expected {expected} ± {tolerance}, received {value}.");

    private static void Reject(Action action)
    {
        try { action(); }
        catch (BasicException) { return; }
        throw new InvalidOperationException("Expected a language error.");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
