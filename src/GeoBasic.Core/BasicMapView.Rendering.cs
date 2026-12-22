namespace GeoBasic.Core;

internal sealed partial class BasicMapView
{
    internal void Render(SourceSpan span, CancellationToken cancellation = default)
    {
        lock (gate)
        {
            var snapshots = layers.Select(layer => layer.Snapshot()).Where(layer => layer.Visible && layer.Opacity > 0).ToArray();
            Canvas.RenderMap((canvas, width, height) =>
            {
                cancellation.ThrowIfCancellationRequested();
                var viewport = new MapViewport(projection, center, zoom, width, height, span);
                canvas.Clear(backgroundColor);
                tiles?.Draw(canvas, width, height, center.X, center.Y, zoom, span, cancellation);
                foreach (var layer in snapshots)
                foreach (var feature in layer.Layer.Features)
                {
                    cancellation.ThrowIfCancellationRequested();
                    MapRenderer.Draw(canvas, viewport, feature, layer.StyleFor(feature.Index), layer.Opacity,
                        selectedLayer == layer.Layer && selectedIndex == feature.Index, span);
                }
                tiles?.DrawAttribution(canvas, width, height);
                cancellation.ThrowIfCancellationRequested();
            }, span);
        }
    }

    internal JsonValue? Select(double x, double y, double tolerance, SourceSpan span)
    {
        ValidatePixels(x, y, span);
        if (!double.IsFinite(tolerance) || tolerance is < 0 or > 256)
            throw new BasicException(span, "Map selection tolerance must be between 0 and 256 pixels.");
        lock (gate)
        {
            var viewport = Viewport(span);
            if (x < 0 || y < 0 || x >= viewport.Width || y >= viewport.Height)
            {
                ClearSelection();
                return null;
            }
            for (int layerIndex = layers.Count - 1; layerIndex >= 0; layerIndex--)
            {
                var layer = layers[layerIndex].Snapshot();
                if (!layer.Visible || layer.Opacity == 0) continue;
                for (int featureIndex = layer.Layer.Features.Count - 1; featureIndex >= 0; featureIndex--)
                {
                    var feature = layer.Layer.Features[featureIndex];
                    if (!MapRenderer.Hit(viewport, feature, layer.StyleFor(feature.Index), new(x, y), tolerance, span)) continue;
                    selectedLayer = layer.Layer;
                    selectedIndex = feature.Index;
                    selection = JsonValue.Build(writer =>
                    {
                        writer.WriteStartObject();
                        writer.WriteString("layer", layer.Layer.Name);
                        writer.WriteNumber("index", feature.Index);
                        writer.WritePropertyName("feature");
                        feature.Json.WriteTo(writer);
                        writer.WriteEndObject();
                    });
                    return selection;
                }
            }
            ClearSelection();
            return null;
        }
    }

    internal void ClearSelection()
    {
        lock (gate)
        {
            selectedLayer = null;
            selection = null;
            selectedIndex = 0;
        }
    }

    internal LeafletMapSnapshot GetLeafletSnapshot(SourceSpan span)
    {
        lock (gate)
        {
            var snapshots = layers.Select(layer => layer.Snapshot()).Select(snapshot =>
                new LeafletLayerSnapshot(snapshot.Layer.Name, snapshot.Visible, snapshot.Opacity,
                    snapshot.Layer.GeoJson.ToJson(), snapshot.Style.ToLeaflet(),
                    snapshot.FeatureStyles.ToDictionary(pair => pair.Key, pair => pair.Value.ToLeaflet()))).ToArray();
            LeafletBasemapSnapshot? tileSnapshot = tiles is not null
                ? new(tiles.Template, tiles.Attribution, tiles.MaxZoom) : null;
            string cssBackground = $"#{backgroundColor.Red:X2}{backgroundColor.Green:X2}{backgroundColor.Blue:X2}";
            if (backgroundColor.Alpha != 255) cssBackground += $"{backgroundColor.Alpha:X2}";
            return new(center.X, center.Y, zoom, snapshots, tileSnapshot, selectedLayer?.Name,
                selectedLayer is null ? null : selectedIndex, cssBackground);
        }
    }
}
