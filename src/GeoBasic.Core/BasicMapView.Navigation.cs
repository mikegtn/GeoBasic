namespace GeoBasic.Core;

internal sealed partial class BasicMapView
{
    internal void SetView(double longitude, double latitude, double newZoom, SourceSpan span)
    {
        var geographic = new MapCoordinate(longitude, latitude);
        MapProjection.ValidateGeographic(geographic, span);
        if (!double.IsFinite(newZoom) || newZoom is < 0 or > 22)
            throw new BasicException(span, "Map zoom must be between 0 and 22.");
        lock (gate)
        {
            _ = MapProjection.FromGeographic(geographic, projection, span);
            center = ClampCenter(geographic);
            zoom = newZoom;
        }
    }

    private MapCoordinate ClampCenter(MapCoordinate coordinate) => projection == MapProjection.Mercator
        ? coordinate with { Y = Math.Clamp(coordinate.Y, -MapProjection.MercatorLatitude, MapProjection.MercatorLatitude) }
        : coordinate;

    private MapViewport Viewport(SourceSpan span) => new(projection, center, zoom, (int)Canvas.Width, (int)Canvas.Height, span);

    internal double[] CoordinateToScreen(double longitude, double latitude, SourceSpan span)
    {
        lock (gate)
        {
            var point = Viewport(span).ScreenAt(new(longitude, latitude), span);
            return [point.X, point.Y];
        }
    }

    internal double[] ScreenToCoordinate(double x, double y, SourceSpan span)
    {
        ValidatePixels(x, y, span);
        lock (gate)
        {
            var point = Viewport(span).GeographicAt(x, y, span);
            return [point.X, point.Y];
        }
    }

    internal void Pan(double dx, double dy, SourceSpan span)
    {
        ValidatePixels(dx, dy, span);
        lock (gate)
        {
            var viewport = Viewport(span);
            center = viewport.GeographicAt(viewport.Width / 2.0 - dx, viewport.Height / 2.0 - dy, span);
        }
    }

    internal void ZoomBy(double delta, double? x, double? y, SourceSpan span)
    {
        if (!double.IsFinite(delta) || x.HasValue != y.HasValue)
            throw new BasicException(span, "ZoomBy requires a finite zoom change and either both anchor coordinates or neither.");
        if (x.HasValue) ValidatePixels(x.Value, y!.Value, span);
        lock (gate)
        {
            double newZoom = Math.Clamp(zoom + delta, 0, 22);
            if (x.HasValue)
            {
                var viewport = Viewport(span);
                var anchor = viewport.ProjectedAt(x.Value, y!.Value);
                double scale = MapViewport.BaseScale(projection) / Math.Pow(2, newZoom);
                var projectedCenter = new MapCoordinate(anchor.X - (x.Value - viewport.Width / 2.0) * scale,
                    anchor.Y + (y.Value - viewport.Height / 2.0) * scale);
                center = MapViewport.Inverse(projectedCenter, projection, span);
            }
            zoom = newZoom;
        }
    }

    private static void ValidatePixels(double x, double y, SourceSpan span)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || Math.Abs(x) > 1e10 || Math.Abs(y) > 1e10)
            throw new BasicException(span, "Map screen coordinates must be finite and within ±10,000,000,000 pixels.");
    }

    internal void FitBounds(double west, double south, double east, double north, SourceSpan span)
    {
        MapProjection.ValidateGeographic(new(west, south), span);
        MapProjection.ValidateGeographic(new(east, north), span);
        if (north < south) throw new BasicException(span, "Map bounds must have north greater than or equal to south.");
        lock (gate)
        {
            double unwrappedEast = east < west ? east + 360 : east;
            var corners = new List<MapCoordinate>();
            // Sample the boundary so curved projected edges are included.
            for (int i = 0; i <= 16; i++)
            {
                double fraction = i / 16.0;
                double lon = west + (unwrappedEast - west) * fraction, lat = south + (north - south) * fraction;
                corners.Add(ProjectUnwrapped(lon, south, span));
                corners.Add(ProjectUnwrapped(lon, north, span));
                corners.Add(ProjectUnwrapped(west, lat, span));
                corners.Add(ProjectUnwrapped(unwrappedEast, lat, span));
            }
            FitProjected(corners, span);
        }
    }

    private MapCoordinate ProjectUnwrapped(double longitude, double latitude, SourceSpan span)
    {
        double canonical = MapProjection.WrapLongitude(longitude);
        var result = MapProjection.FromGeographic(new(canonical, latitude), projection, span);
        double period = MapProjection.WorldPeriod(projection);
        return result with { X = result.X + (longitude - canonical) / 360 * period };
    }

    internal void FitLayers(SourceSpan span)
    {
        lock (gate)
        {
            var paths = layers.Where(layer => layer.Visible)
                .SelectMany(layer => layer.Features)
                .SelectMany(feature => feature.Primitives)
                .SelectMany(primitive => primitive.Parts);
            double period = MapProjection.WorldPeriod(projection);
            var longitudes = new List<double>();
            double left = double.PositiveInfinity, bottom = double.PositiveInfinity;
            double right = double.NegativeInfinity, top = double.NegativeInfinity;
            bool wholeWorld = false;
            foreach (var path in paths)
            {
                double previousX = double.NaN;
                foreach (var point in path)
                {
                    var p = MapProjection.FromGeographic(point, projection, span);
                    left = Math.Min(left, p.X); right = Math.Max(right, p.X);
                    bottom = Math.Min(bottom, p.Y); top = Math.Max(top, p.Y);
                    if (period == 0 || wholeWorld) continue;
                    longitudes.Add(p.X);
                    if (Math.Abs(Math.Abs(p.X - previousX) - period) < period * 1e-12)
                    {
                        wholeWorld = true;
                        longitudes.Clear();
                    }
                    previousX = p.X;
                }
            }
            if (!double.IsFinite(left)) throw new BasicException(span, "There are no coordinates in the visible map layers.");
            if (period > 0 && longitudes.Count > 1)
            {
                // Find the smallest longitudinal interval containing every point.
                // This keeps features near the antimeridian together when fitting.
                longitudes.Sort();
                double gap = longitudes[0] + period - longitudes[^1], start = longitudes[0];
                for (int i = 1; i < longitudes.Count; i++)
                    if (longitudes[i] - longitudes[i - 1] > gap)
                    {
                        gap = longitudes[i] - longitudes[i - 1];
                        start = longitudes[i];
                    }
                left = start;
                right = start + period - gap;
            }
            FitProjected(left, bottom, right, top, span);
        }
    }

    private void FitProjected(IReadOnlyList<MapCoordinate> points, SourceSpan span) =>
        FitProjected(points.Min(p => p.X), points.Min(p => p.Y),
            points.Max(p => p.X), points.Max(p => p.Y), span);

    private void FitProjected(double left, double bottom, double right, double top, SourceSpan span)
    {
        double width = Canvas.Width, height = Canvas.Height;
        // Reserve ten percent of the view on each side.
        double scale = Math.Max((right - left) / (width * .8), (top - bottom) / (height * .8));
        var replacement = MapViewport.Inverse(new((left + right) / 2, (bottom + top) / 2), projection, span);
        center = replacement;
        zoom = scale == 0 ? 16 : Math.Clamp(Math.Log2(MapViewport.BaseScale(projection) / scale), 0, 22);
    }
}
