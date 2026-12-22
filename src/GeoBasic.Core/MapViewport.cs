namespace GeoBasic.Core;

internal sealed class MapViewport
{
    internal MapViewport(string projection, MapCoordinate geographic, double zoom, int width, int height, SourceSpan span)
    {
        Projection = projection;
        Center = MapProjection.FromGeographic(geographic, projection, span);
        Scale = BaseScale(projection) / Math.Pow(2, zoom);
        Period = MapProjection.WorldPeriod(projection);
        Width = width;
        Height = height;
    }

    internal string Projection { get; }
    internal MapCoordinate Center { get; }
    internal double Scale { get; }
    internal double Period { get; }
    internal int Width { get; }
    internal int Height { get; }

    internal static double BaseScale(string projection) =>
        (projection == MapProjection.Geographic ? 360 : MapProjection.WorldMetres) / 256;

    internal MapCoordinate ProjectedAt(double x, double y) =>
        new(Center.X + (x - Width / 2.0) * Scale, Center.Y - (y - Height / 2.0) * Scale);

    internal MapCoordinate GeographicAt(double x, double y, SourceSpan span) =>
        Inverse(ProjectedAt(x, y), Projection, span);

    internal static MapCoordinate Inverse(MapCoordinate point, string projection, SourceSpan span) => projection switch
    {
        MapProjection.Mercator => MapProjection.MercatorInverse(point),
        MapProjection.Geographic => new(MapProjection.WrapLongitude(point.X), Math.Clamp(point.Y, -90, 90)),
        _ => MapProjection.ToGeographic(point, projection, span)
    };

    internal MapCoordinate ScreenAt(MapCoordinate geographic, SourceSpan span)
    {
        var projected = MapProjection.FromGeographic(geographic, Projection, span);
        return Screen(new(Nearest(projected.X, Center.X, Period), projected.Y));
    }

    private MapCoordinate Screen(MapCoordinate point) =>
        new(Width / 2.0 + (point.X - Center.X) / Scale, Height / 2.0 - (point.Y - Center.Y) / Scale);

    internal IEnumerable<MapCoordinate[][]> VisibleCopies(MapPrimitive primitive, double margin, SourceSpan span)
    {
        MapCoordinate[][]? paths = null;
        MapCoordinate point = default;
        double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;
        double minY = double.PositiveInfinity, maxY = double.NegativeInfinity;

        // Ordinary point primitives need no path storage until they have a
        // visible copy. This is particularly important for dense point layers.
        if (primitive.Kind == MapPrimitiveKind.Point && primitive.Parts.Length == 1 && primitive.Parts[0].Length == 1)
        {
            point = ScreenAt(primitive.Parts[0][0], span);
            minX = maxX = point.X;
            minY = maxY = point.Y;
        }
        else
        {
            paths = new MapCoordinate[primitive.Parts.Length][];
            double reference = Center.X;
            for (int i = 0; i < paths.Length; i++)
            {
                var coordinates = primitive.Parts[i];
                paths[i] = new MapCoordinate[coordinates.Length];
                double previousX = reference, previousCanonical = double.NaN;
                for (int p = 0; p < coordinates.Length; p++)
                {
                    var projected = MapProjection.FromGeographic(coordinates[p], Projection, span);
                    double x = Nearest(projected.X, previousX, Period);
                    if (Period != 0 && Math.Abs(Math.Abs(projected.X - previousCanonical) - Period) < Period * 1e-12)
                        x = previousX + projected.X - previousCanonical;
                    var screen = Screen(new(x, projected.Y));
                    paths[i][p] = screen;
                    if (screen.X < minX) minX = screen.X;
                    if (screen.X > maxX) maxX = screen.X;
                    if (screen.Y < minY) minY = screen.Y;
                    if (screen.Y > maxY) maxY = screen.Y;
                    previousX = x;
                    previousCanonical = projected.X;
                }
                if (i == 0)
                    reference = ProjectedAt((minX + maxX) / 2, 0).X;
            }
        }
        if (minY > Height + margin || maxY < -margin) yield break;
        double periodPixels = Period / Scale;
        if (periodPixels == 0)
        {
            if (minX <= Width + margin && maxX >= -margin) yield return paths ?? [[point]];
            yield break;
        }
        int first = (int)Math.Ceiling((-margin - maxX) / periodPixels);
        int last = (int)Math.Floor((Width + margin - minX) / periodPixels);
        if (last - first > 64)
        {
            int closest = Math.Clamp((int)Math.Round((Width / 2.0 - (minX + maxX) / 2) / periodPixels), first, last);
            first = Math.Max(first, closest - 32);
            last = Math.Min(last, closest + 32);
        }
        for (int copy = first; copy <= last; copy++)
        {
            double shift = copy * periodPixels;
            if (paths is null)
                yield return [[shift == 0 ? point : point with { X = point.X + shift }]];
            else if (shift == 0)
                yield return paths;
            else
            {
                var shifted = new MapCoordinate[paths.Length][];
                for (int i = 0; i < shifted.Length; i++)
                {
                    var path = paths[i];
                    var copyPath = new MapCoordinate[path.Length];
                    for (int p = 0; p < path.Length; p++)
                        copyPath[p] = path[p] with { X = path[p].X + shift };
                    shifted[i] = copyPath;
                }
                yield return shifted;
            }
        }
    }

    internal static double Nearest(double x, double reference, double period) =>
        period == 0 ? x : x + Math.Round((reference - x) / period) * period;
}
