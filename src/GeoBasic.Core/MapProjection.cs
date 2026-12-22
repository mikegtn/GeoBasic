namespace GeoBasic.Core;

internal readonly record struct MapCoordinate(double X, double Y);

/// <summary>Two-dimensional CRS transformations, with longitude/easting first.</summary>
internal static class MapProjection
{
    internal const string Geographic = "EPSG:4326";
    internal const string Mercator = "EPSG:3857";
    internal const string NationalGrid = "EPSG:27700";
    internal const double EarthRadius = 6378137;
    internal const double WorldMetres = 2 * Math.PI * EarthRadius;
    internal const double MercatorLatitude = 85.0511287798066;
    private const double Degrees = Math.PI / 180;

    private readonly record struct Ellipsoid(double A, double B)
    {
        internal double E2 => 1 - B * B / (A * A);
    }
    private readonly record struct Grid(Ellipsoid Ellipsoid, double Scale, double Lat0,
        double Lon0, double East0, double North0);
    private static readonly Ellipsoid Wgs84 = new(EarthRadius, 6356752.314245);
    private static readonly Ellipsoid Airy = new(6377563.396, 6356256.909);
    private static readonly Grid BritishGrid = new(Airy, .9996012717, 49 * Degrees, -2 * Degrees, 400000, -100000);

    internal static string Normalize(string name, SourceSpan span)
    {
        string key = name.Trim().ToUpperInvariant().Replace(" ", "");
        if (key is "WGS84" or "4326" or Geographic) return Geographic;
        if (key is "WEBMERCATOR" or "3857" or Mercator) return Mercator;
        if (key is "BRITISHNATIONALGRID" or "BNG" or "27700" or NationalGrid) return NationalGrid;
        if (key.StartsWith("EPSG:", StringComparison.Ordinal)) key = key[5..];
        if (int.TryParse(key, out int code) &&
            (code is >= 32601 and <= 32660 || code is >= 32701 and <= 32760))
            return $"EPSG:{code}";
        throw new BasicException(span, $"Unsupported map projection '{name}'.");
    }

    internal static double[] Project(double x, double y, string source, string target, SourceSpan span)
    {
        string from = Normalize(source, span), to = Normalize(target, span);
        var geographic = ToGeographic(new(x, y), from, span);
        var projected = from == to ? new MapCoordinate(x, y) : FromGeographic(geographic, to, span);
        return [projected.X, projected.Y];
    }

    internal static MapCoordinate FromGeographic(MapCoordinate point, string projection, SourceSpan span)
    {
        ValidateGeographic(point, span);
        if (projection == Geographic) return point;
        if (projection == Mercator)
        {
            double latitude = Math.Clamp(point.Y, -MercatorLatitude, MercatorLatitude) * Degrees;
            return new(EarthRadius * point.X * Degrees, EarthRadius * Math.Asinh(Math.Tan(latitude)));
        }
        if (projection == NationalGrid)
        {
            if (point.X is < -12 or > 7 || point.Y is < 45 or > 65)
                throw new BasicException(span, "Coordinate is outside the supported British National Grid region.");
            return ForwardGrid(ChangeDatum(point, true), BritishGrid);
        }
        var grid = UtmGrid(projection);
        double central = grid.Lon0 / Degrees;
        double longitude = central + WrapLongitude(point.X - central);
        if (Math.Abs(longitude - central) > 12 || point.Y is < -80 or > 84 ||
            (grid.North0 == 0 && point.Y < -0.000001) || (grid.North0 != 0 && point.Y > 0.000001))
            throw new BasicException(span, $"Coordinate is outside the supported region for {projection}.");
        return ForwardGrid(new(longitude, point.Y), grid);
    }

    internal static MapCoordinate ToGeographic(MapCoordinate point, string projection, SourceSpan span)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y))
            throw new BasicException(span, "Map coordinates must be finite numbers.");
        if (projection == Geographic)
        {
            ValidateGeographic(point, span);
            return point;
        }
        if (projection == Mercator)
        {
            if (Math.Abs(point.X) > WorldMetres / 2 + .00001 || Math.Abs(point.Y) > WorldMetres / 2 + .00001)
                throw new BasicException(span, "Web Mercator coordinates are outside the projected world.");
            return MercatorInverse(point);
        }
        if (Math.Abs(point.X) > 2_500_000 || Math.Abs(point.Y) > 11_000_000)
            throw new BasicException(span, $"Coordinate is outside the supported region for {projection}.");
        MapCoordinate result = projection == NationalGrid
            ? ChangeDatum(InverseGrid(point, BritishGrid), false)
            : InverseGrid(point, UtmGrid(projection));
        result = new(WrapLongitude(result.X), result.Y);
        _ = FromGeographic(result, projection, span);
        return result;
    }

    internal static void ValidateGeographic(MapCoordinate point, SourceSpan span)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            point.X is < -180 or > 180 || point.Y is < -90 or > 90)
            throw new BasicException(span, "Longitude must be between -180 and 180 and latitude between -90 and 90.");
    }

    internal static MapCoordinate MercatorInverse(MapCoordinate point) => new(
        WrapLongitude(point.X / EarthRadius / Degrees),
        Math.Atan(Math.Sinh(Math.Clamp(point.Y / EarthRadius, -Math.PI, Math.PI))) / Degrees);

    internal static double WrapLongitude(double longitude) => longitude is >= -180 and <= 180
        ? longitude : longitude - 360 * Math.Floor((longitude + 180) / 360);

    internal static double WorldPeriod(string projection) => projection switch
    {
        Geographic => 360, Mercator => WorldMetres, _ => 0
    };

    internal static MapCoordinate DefaultCenter(string projection)
    {
        if (projection == NationalGrid) return new(-2, 54);
        if (projection is Geographic or Mercator) return new(0, 0);
        var grid = UtmGrid(projection);
        return new(grid.Lon0 / Degrees, grid.North0 == 0 ? 30 : -30);
    }

    private static Grid UtmGrid(string projection)
    {
        int code = int.Parse(projection.AsSpan(5), System.Globalization.CultureInfo.InvariantCulture);
        return new(Wgs84, .9996, 0, ((code % 100) * 6 - 183) * Degrees,
            500000, code >= 32701 ? 10000000 : 0);
    }

    // Ordnance Survey, A Guide to Coordinate Systems in Great Britain, Annex C.
    private static double Meridian(double latitude, Grid grid)
    {
        double a = grid.Ellipsoid.A, b = grid.Ellipsoid.B;
        double n = (a - b) / (a + b), n2 = n * n, n3 = n2 * n;
        double difference = latitude - grid.Lat0, sum = latitude + grid.Lat0;
        return b * grid.Scale * ((1 + n + 1.25 * n2 + 1.25 * n3) * difference
            - (3 * n + 3 * n2 + 2.625 * n3) * Math.Sin(difference) * Math.Cos(sum)
            + (1.875 * n2 + 1.875 * n3) * Math.Sin(2 * difference) * Math.Cos(2 * sum)
            - 35.0 / 24 * n3 * Math.Sin(3 * difference) * Math.Cos(3 * sum));
    }

    private static (double Nu, double Rho, double Eta2) Curvature(double latitude, Grid grid)
    {
        double e2 = grid.Ellipsoid.E2, factor = 1 - e2 * Math.Pow(Math.Sin(latitude), 2);
        double nu = grid.Ellipsoid.A * grid.Scale / Math.Sqrt(factor);
        double rho = nu * (1 - e2) / factor;
        return (nu, rho, nu / rho - 1);
    }

    private static MapCoordinate ForwardGrid(MapCoordinate point, Grid grid)
    {
        double latitude = point.Y * Degrees, d = point.X * Degrees - grid.Lon0;
        double cos = Math.Cos(latitude), sin = Math.Sin(latitude), tan = Math.Tan(latitude);
        double tan2 = tan * tan, tan4 = tan2 * tan2;
        var (nu, _, eta2) = Curvature(latitude, grid);
        double north = Meridian(latitude, grid) + grid.North0
            + nu / 2 * sin * cos * Math.Pow(d, 2)
            + nu / 24 * sin * Math.Pow(cos, 3) * (5 - tan2 + 9 * eta2) * Math.Pow(d, 4)
            + nu / 720 * sin * Math.Pow(cos, 5) * (61 - 58 * tan2 + tan4) * Math.Pow(d, 6);
        double east = grid.East0 + nu * cos * d
            + nu / 6 * Math.Pow(cos, 3) * (1 + eta2 - tan2) * Math.Pow(d, 3)
            + nu / 120 * Math.Pow(cos, 5) * (5 - 18 * tan2 + tan4 + 14 * eta2 - 58 * tan2 * eta2) * Math.Pow(d, 5);
        return new(east, north);
    }

    private static MapCoordinate InverseGrid(MapCoordinate point, Grid grid)
    {
        double latitude = grid.Lat0, deltaNorth = point.Y - grid.North0;
        for (int i = 0; i < 20; i++)
        {
            double residual = deltaNorth - Meridian(latitude, grid);
            if (Math.Abs(residual) < .00001) break;
            latitude += residual / (grid.Ellipsoid.A * grid.Scale);
        }
        double tan = Math.Tan(latitude), sec = 1 / Math.Cos(latitude);
        double tan2 = tan * tan, tan4 = tan2 * tan2, tan6 = tan4 * tan2;
        var (nu, rho, eta2) = Curvature(latitude, grid);
        double e = point.X - grid.East0;
        double lat = latitude - tan / (2 * rho * nu) * Math.Pow(e, 2)
            + tan / (24 * rho * Math.Pow(nu, 3)) * (5 + 3 * tan2 + eta2 - 9 * tan2 * eta2) * Math.Pow(e, 4)
            - tan / (720 * rho * Math.Pow(nu, 5)) * (61 + 90 * tan2 + 45 * tan4) * Math.Pow(e, 6);
        double lon = grid.Lon0 + sec / nu * e
            - sec / (6 * Math.Pow(nu, 3)) * (nu / rho + 2 * tan2) * Math.Pow(e, 3)
            + sec / (120 * Math.Pow(nu, 5)) * (5 + 28 * tan2 + 24 * tan4) * Math.Pow(e, 5)
            - sec / (5040 * Math.Pow(nu, 7)) * (61 + 662 * tan2 + 1320 * tan4 + 720 * tan6) * Math.Pow(e, 7);
        return new(lon / Degrees, lat / Degrees);
    }

    // Approximate OSGB36 datum change using the seven-parameter Helmert
    // transformation (OS guide, sections 6.2 and 6.6). OSTN15 grid shifts
    // are required for survey-grade transformations.
    private static MapCoordinate ChangeDatum(MapCoordinate point, bool toAiry)
    {
        Ellipsoid source = toAiry ? Wgs84 : Airy, destination = toAiry ? Airy : Wgs84;
        double latitude = point.Y * Degrees, longitude = point.X * Degrees;
        double sin = Math.Sin(latitude), cos = Math.Cos(latitude);
        double nu = source.A / Math.Sqrt(1 - source.E2 * sin * sin);
        double x = nu * cos * Math.Cos(longitude), y = nu * cos * Math.Sin(longitude);
        double z = nu * (1 - source.E2) * sin;
        double sign = toAiry ? 1 : -1;
        double rx = sign * -.1502 * Degrees / 3600, ry = sign * -.2470 * Degrees / 3600;
        double rz = sign * -.8421 * Degrees / 3600, scale = 1 + sign * 20.4894e-6;
        double xx = sign * -446.448 + scale * x - rz * y + ry * z;
        double yy = sign * 125.157 + rz * x + scale * y - rx * z;
        double zz = sign * -542.060 - ry * x + rx * y + scale * z;
        double p = Math.Sqrt(xx * xx + yy * yy), e2 = destination.E2;
        double phi = Math.Atan2(zz, p * (1 - e2));
        for (int i = 0; i < 12; i++)
        {
            double radius = destination.A / Math.Sqrt(1 - e2 * Math.Pow(Math.Sin(phi), 2));
            double next = Math.Atan2(zz + e2 * radius * Math.Sin(phi), p);
            if (Math.Abs(next - phi) < 1e-13) { phi = next; break; }
            phi = next;
        }
        return new(Math.Atan2(yy, xx) / Degrees, phi / Degrees);
    }
}
