using System.Net;
using System.Text;
using System.Text.Json;

namespace GeoBasic.Core;

internal sealed record LeafletMapSnapshot(double Longitude, double Latitude, double Zoom,
    IReadOnlyList<LeafletLayerSnapshot> Layers, LeafletBasemapSnapshot? Basemap,
    string? SelectedLayer = null, int? SelectedFeatureIndex = null, string Background = "#E8EDF0");

internal sealed record LeafletLayerSnapshot(string Name, bool Visible, double Opacity, string GeoJson,
    LeafletStyle Style, IReadOnlyDictionary<int, LeafletStyle>? FeatureStyles = null);

internal sealed record LeafletStyle(string Stroke, string Fill, double StrokeWidth, double PointRadius);

internal sealed record LeafletBasemapSnapshot(string UrlTemplate, string Attribution, int MaxZoom = 19);

/// <summary>Serialises a portable, independently interactive snapshot of a native map.</summary>
internal static class MapLeaflet
{
    private const string ResourcePrefix = "GeoBasic.Core.Leaflet.";
    private const string OsmUrl = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };
    private static readonly Lazy<string> HtmlTemplate = new(CreateTemplate);

    internal static string Generate(LeafletMapSnapshot snapshot, SourceSpan span)
    {
        try
        {
            var layers = snapshot.Layers.Select(layer =>
            {
                using var json = JsonDocument.Parse(layer.GeoJson);
                return new
                {
                    layer.Name, layer.Visible, layer.Opacity, GeoJson = json.RootElement.Clone(),
                    layer.Style, layer.FeatureStyles
                };
            }).ToArray();

            // JsonSerializer's default encoder escapes HTML-sensitive characters, including
            // '<'. Keep that encoder here because the JSON is inside an HTML script element.
            var jsonData = JsonSerializer.Serialize(new
            {
                snapshot.Longitude, snapshot.Latitude, snapshot.Zoom, Layers = layers,
                Basemap = BrowserBasemap(snapshot.Basemap, span), snapshot.SelectedLayer,
                snapshot.SelectedFeatureIndex, snapshot.Background
            }, JsonOptions);
            return HtmlTemplate.Value.Replace("@@STATE@@", jsonData, StringComparison.Ordinal);
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            throw new BasicException(span, "Unable to create Leaflet HTML: " + error.Message);
        }
    }

    internal static void Save(LeafletMapSnapshot snapshot, string path, SourceSpan span)
    {
        var html = Generate(snapshot, span);
        string? temporary = null;
        bool ownsTemporary = false;
        try
        {
            var fullPath = Path.GetFullPath(path);
            temporary = Path.Combine(Path.GetDirectoryName(fullPath)!, $".geobasic-map-{Guid.NewGuid():N}.tmp");
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                ownsTemporary = true;
                using var writer = new StreamWriter(file, new UTF8Encoding(false));
                writer.Write(html);
            }
            File.Move(temporary, fullPath, overwrite: true);
            ownsTemporary = false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new BasicException(span, "Unable to save Leaflet HTML: " + error.Message);
        }
        finally
        {
            if (ownsTemporary)
            {
                try { File.Delete(temporary!); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            }
        }
    }

    private sealed record BrowserTileSource(string? UrlTemplate, string Attribution, int MaxZoom, bool OpenStreetMap);

    private static BrowserTileSource? BrowserBasemap(LeafletBasemapSnapshot? basemap, SourceSpan span)
    {
        if (basemap is null) return null;
        var probe = basemap.UrlTemplate.Replace("{z}", "0", StringComparison.Ordinal)
            .Replace("{x}", "0", StringComparison.Ordinal).Replace("{y}", "0", StringComparison.Ordinal);
        if (!Uri.TryCreate(probe, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
        {
            // Do not expose a local filesystem path in a shareable HTML file. Native
            // local tiles remain available on the UICanvas backend.
            return new BrowserTileSource(null, basemap.Attribution, basemap.MaxZoom, false);
        }
        if (!string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new BasicException(span, "Leaflet export requires a public tile URL without credentials, query parameters or a fragment.");

        bool osm = string.Equals(uri.Host, "tile.openstreetmap.org", StringComparison.OrdinalIgnoreCase);
        return new BrowserTileSource(osm ? OsmUrl : basemap.UrlTemplate, basemap.Attribution, basemap.MaxZoom, osm);
    }

    private static string CreateTemplate()
    {
        var css = ReadResource("leaflet.css");
        foreach (string image in new[] { "layers.png", "layers-2x.png", "marker-icon.png" })
        {
            using var input = OpenResource("images." + image);
            using var bytes = new MemoryStream();
            input.CopyTo(bytes);
            css = css.Replace("images/" + image, "data:image/png;base64," + Convert.ToBase64String(bytes.ToArray()), StringComparison.Ordinal);
        }
        var leaflet = ReadResource("leaflet.js")
            .Replace("//# sourceMappingURL=leaflet.js.map", "", StringComparison.Ordinal);
        return ReadResource("map.html")
            .Replace("@@LEAFLET_CSS@@", css, StringComparison.Ordinal)
            .Replace("@@LEAFLET_JS@@", leaflet, StringComparison.Ordinal)
            .Replace("@@MAP_JS@@", ReadResource("map.js"), StringComparison.Ordinal)
            .Replace("@@LICENSE@@", WebUtility.HtmlEncode(ReadResource("LICENSE")), StringComparison.Ordinal);
    }

    private static Stream OpenResource(string name) => typeof(MapLeaflet).Assembly.GetManifestResourceStream(ResourcePrefix + name)
        ?? throw new InvalidOperationException($"Leaflet resource '{name}' is missing.");

    private static string ReadResource(string name)
    {
        using var reader = new StreamReader(OpenResource(name));
        return reader.ReadToEnd();
    }
}
