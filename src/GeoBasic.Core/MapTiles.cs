using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using SkiaSharp;

namespace GeoBasic.Core;

/// <summary>An XYZ raster source in Web Mercator, independent of the UI toolkit.</summary>
internal sealed class MapTileSource
{
    internal const string OsmTemplate = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
    internal const string OsmAttribution = "© OpenStreetMap contributors | openstreetmap.org/copyright";
    private const int MaxTileBytes = 2 * 1024 * 1024;
    private const int MaxVisibleTiles = 64;
    private static readonly string DefaultAgent = $"GeoBasic/{typeof(MapTileSource).Assembly.GetName().Version} (+https://github.com/mikegtn/GeoBasic)";
    private static readonly HttpClient Client = new(new SocketsHttpHandler { AllowAutoRedirect = false })
    {
        DefaultRequestVersion = HttpVersion.Version20,
        DefaultVersionPolicy = HttpVersionPolicy.RequestVersionOrLower,
        Timeout = TimeSpan.FromSeconds(8)
    };
    private static readonly SemaphoreSlim NetworkSlots = new(4);
    private static readonly SemaphoreSlim[] TileSlots = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();
    private readonly MapTileCache cache;
    private readonly bool isFileUri;

    internal string Template { get; }
    internal string Attribution { get; }
    internal string UserAgent { get; }
    internal bool IsRemote { get; }
    internal int MaxZoom { get; }

    internal static MapTileSource Osm() => new(OsmTemplate, OsmAttribution, DefaultAgent, default);

    internal MapTileSource(string template, string attribution, string userAgent, SourceSpan span, string? cacheDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(template) || template.Length > 4096 || template.Any(char.IsControl) ||
            !template.Contains("{z}") || !template.Contains("{x}") || !template.Contains("{y}"))
            throw new BasicException(span, "A tile template must include {z}, {x} and {y}.");
        var sample = Expand(template, new Tile(0, 0, 0));
        if (sample.Contains('{') || sample.Contains('}'))
            throw new BasicException(span, "Only {z}, {x} and {y} placeholders are supported in tile templates.");

        // Absolute local paths and explicit file:// URLs also support offline/custom tiles.
        if (Uri.TryCreate(sample, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            if (uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || string.IsNullOrEmpty(uri.Host))
                throw new BasicException(span, "Tile URLs must have a host and may not contain embedded credentials or fragments.");
            IsRemote = true;
            // Disallow the obsolete OSM subdomains and alternate endpoints. Preserve the
            // public service's exact HTTPS URL and attribution even for a custom source.
            var osm = uri.Host.Equals("tile.openstreetmap.org", StringComparison.OrdinalIgnoreCase) ||
                uri.Host.EndsWith(".tile.openstreetmap.org", StringComparison.OrdinalIgnoreCase);
            if (osm)
            {
                if (!template.Equals(OsmTemplate, StringComparison.Ordinal))
                    throw new BasicException(span, "The standard OpenStreetMap tile service requires its official HTTPS XYZ template.");
                attribution = OsmAttribution;
                if (!string.IsNullOrWhiteSpace(userAgent) && userAgent != DefaultAgent)
                    userAgent += " " + DefaultAgent;
            }
            MaxZoom = osm ? 19 : 22;
        }
        else
        {
            isFileUri = sample.StartsWith("file:", StringComparison.OrdinalIgnoreCase);
            if ((isFileUri && (uri is null || !uri.IsFile || !uri.IsLoopback)) ||
                (uri is not null && !uri.IsFile) || sample.Contains("://", StringComparison.Ordinal) && !isFileUri)
                throw new BasicException(span, "Tile templates must be HTTP(S) URLs or local paths.");
            try { _ = Path.GetFullPath(isFileUri ? uri!.LocalPath : sample); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
            { throw new BasicException(span, "The tile path is invalid."); }
            MaxZoom = 22;
        }

        if (string.IsNullOrWhiteSpace(attribution) || attribution.Length > 512 || attribution.Any(char.IsControl))
            throw new BasicException(span, "A basemap requires a non-empty attribution of at most 512 characters.");
        userAgent = string.IsNullOrWhiteSpace(userAgent) ? DefaultAgent : userAgent;
        try
        {
            using var request = new HttpRequestMessage();
            if (userAgent.Length > 512 || userAgent.Any(char.IsControl)) throw new FormatException();
            request.Headers.UserAgent.ParseAdd(userAgent);
        }
        catch (FormatException) { throw new BasicException(span, "The tile User-Agent is invalid."); }
        Template = template;
        Attribution = attribution;
        UserAgent = userAgent;
        cache = new MapTileCache(cacheDirectory);
    }

    internal void Draw(SKCanvas canvas, int width, int height, double centerLongitude, double centerLatitude,
        double zoom, SourceSpan span, CancellationToken cancellation = default)
    {
        if (!double.IsFinite(zoom) || zoom < 0 || zoom > 30 || !double.IsFinite(centerLongitude) ||
            !double.IsFinite(centerLatitude) || width <= 0 || height <= 0)
            throw new BasicException(span, "Invalid map tile viewport.");

        var placements = VisibleTiles(width, height, centerLongitude, centerLatitude, zoom);
        var unique = placements.Select(placement => placement.Tile).Distinct().ToArray();
        var tiles = new ConcurrentDictionary<Tile, byte[]>();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            Parallel.ForEachAsync(unique, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = deadline.Token },
                async (tile, token) =>
                {
                    var bytes = await LoadTile(tile, token).ConfigureAwait(false);
                    if (bytes is not null) tiles[tile] = bytes;
                }).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { }
        cancellation.ThrowIfCancellationRequested();

        using var paint = new SKPaint { IsAntialias = false };
        foreach (var group in placements.GroupBy(placement => placement.Tile))
        {
            if (!tiles.TryGetValue(group.Key, out var bytes)) continue;
            using var bitmap = Decode(bytes);
            if (bitmap is null) continue;
            using var image = SKImage.FromBitmap(bitmap);
            foreach (var placement in group)
                canvas.DrawImage(image, placement.Bounds, new SKSamplingOptions(SKFilterMode.Linear), paint);
        }
    }

    internal void DrawAttribution(SKCanvas canvas, int width, int height)
    {
        using var typeface = SKTypeface.FromFamilyName("sans-serif");
        using var font = new SKFont(typeface, 11);
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        // Wrap the complete notice on narrow canvases before reducing the font size.
        var available = Math.Max(1f, width - 8f);
        var words = Attribution.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        font.Size *= Math.Min(1, available / Math.Max(1, words.Max(word => font.MeasureText(word))));
        List<string> lines = [];
        while (true)
        {
            lines.Clear();
            foreach (string word in words)
            {
                if (lines.Count == 0 || font.MeasureText(lines[^1] + " " + word) > available) lines.Add(word);
                else lines[^1] += " " + word;
            }
            if (lines.Count * font.Size * 1.4f + 4 <= height || font.Size <= .1f) break;
            font.Size *= .9f;
        }
        var panelWidth = Math.Min(width, lines.Max(line => font.MeasureText(line)) + 8);
        var lineHeight = font.Size * 1.4f;
        var panelHeight = Math.Min(height, lineHeight * lines.Count + 4);
        var baseline = height - Math.Max(1, font.Size * .25f + 2) - lineHeight * (lines.Count - 1);
        using var background = new SKPaint { Color = new SKColor(255, 255, 255, 235) };
        canvas.DrawRect(new SKRect(width - panelWidth, height - panelHeight, width, height), background);
        foreach (string line in lines)
        {
            canvas.DrawText(line, new SKPoint(Math.Max(0, width - 4), baseline), SKTextAlign.Right, font, paint);
            baseline += lineHeight;
        }
    }

    private sealed record Placement(Tile Tile, SKRect Bounds);
    private readonly record struct Tile(int Z, int X, int Y);

    private List<Placement> VisibleTiles(int width, int height, double longitude, double latitude, double zoom)
    {
        latitude = Math.Clamp(latitude, -85.0511287798066, 85.0511287798066);
        double x = ((longitude + 180) % 360 + 360) % 360 / 360;
        double y = Math.Clamp(.5 - Math.Asinh(Math.Tan(latitude * Math.PI / 180)) / (2 * Math.PI), 0, 1);
        int level = Math.Min(MaxZoom, (int)Math.Floor(zoom));
        // On unusually large viewports use coarser tiles to bound visible requests.
        while (level > 0)
        {
            double side = 256 * Math.Pow(2, zoom - level);
            if ((Math.Ceiling(width / side) + 1) * (Math.Ceiling(height / side) + 1) <= MaxVisibleTiles) break;
            level--;
        }
        int count = 1 << level;
        double size = 256 * Math.Pow(2, zoom - level);
        double left = x * count - width / (2 * size), top = y * count - height / (2 * size);
        int startX = (int)Math.Floor(left), endX = (int)Math.Ceiling(left + width / size) - 1;
        int startY = Math.Max(0, (int)Math.Floor(top));
        int endY = Math.Min(count - 1, (int)Math.Ceiling(top + height / size) - 1);
        var result = new List<Placement>();
        for (int row = startY; row <= endY; row++)
            for (int column = startX; column <= endX; column++)
            {
                int wrappedX = (column % count + count) % count;
                var bounds = new SKRect((float)Math.Round((column - left) * size), (float)Math.Round((row - top) * size),
                    (float)Math.Round((column + 1 - left) * size), (float)Math.Round((row + 1 - top) * size));
                result.Add(new Placement(new Tile(level, wrappedX, row), bounds));
            }
        return result.OrderBy(p => Math.Abs(p.Bounds.MidX - width / 2f) + Math.Abs(p.Bounds.MidY - height / 2f)).ToList();
    }

    private async Task<byte[]?> LoadTile(Tile tile, CancellationToken token)
    {
        string address = Expand(Template, tile);
        try
        {
            if (!IsRemote)
            {
                using var file = File.OpenRead(isFileUri ? new Uri(address).LocalPath : address);
                var localBytes = await ReadBounded(file, file.Length, token).ConfigureAwait(false);
                return localBytes;
            }
            return await DownloadTile(new Uri(address), token).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            ArgumentException or FormatException or NotSupportedException || error is OperationCanceledException && !token.IsCancellationRequested)
        { return null; }
    }

    private async Task<byte[]?> DownloadTile(Uri uri, CancellationToken token)
    {
        // User-Agent is the configurable request header. Keep variants apart, and
        // avoid simultaneous duplicate requests for tiles shared by map views.
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(uri.AbsoluteUri + "\n" + UserAgent));
        string key = Convert.ToHexString(hash);
        var cached = cache.Get(key);
        if (cached is not null && cached.Expires > DateTimeOffset.UtcNow) return cached.Bytes;

        var tileSlot = TileSlots[hash[0] % TileSlots.Length];
        await tileSlot.WaitAsync(token).ConfigureAwait(false);
        try
        {
            // Another render may have populated the shared disk cache while waiting.
            cached = cache.Get(key);
            if (cached is not null && cached.Expires > DateTimeOffset.UtcNow) return cached.Bytes;
            await NetworkSlots.WaitAsync(token).ConfigureAwait(false);
            try { return await RequestTile(uri, cached, key, token).ConfigureAwait(false); }
            finally { NetworkSlots.Release(); }
        }
        finally { tileSlot.Release(); }
    }

    private async Task<byte[]?> RequestTile(Uri uri, MapTileCache.Entry? cached, string key, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Version = Client.DefaultRequestVersion;
        request.VersionPolicy = Client.DefaultVersionPolicy;
        request.Headers.UserAgent.ParseAdd(UserAgent);
        if (cached?.ETag is not null && EntityTagHeaderValue.TryParse(cached.ETag, out var tag)) request.Headers.IfNoneMatch.Add(tag);
        if (cached?.LastModified is not null) request.Headers.IfModifiedSince = cached.LastModified;
        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        bool unchanged = response.StatusCode == HttpStatusCode.NotModified && cached is not null;
        if (!unchanged && !response.IsSuccessStatusCode) return null;
        byte[]? bytes;
        if (unchanged) bytes = cached!.Bytes;
        else
        {
            using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            bytes = await ReadBounded(body, response.Content.Headers.ContentLength, token).ConfigureAwait(false);
            if (bytes is null) return null;
            using var bitmap = Decode(bytes);
            if (bitmap is null) return null;
        }

        var policy = response.Headers.CacheControl;
        if (policy?.NoStore == true || response.Headers.Vary.Contains("*")) cache.Remove(key);
        else
        {
            var now = DateTimeOffset.UtcNow;
            var maxAge = policy?.MaxAge ?? (unchanged ? cached!.MaxAge : null);
            bool noCache = policy?.NoCache ?? (unchanged && cached!.NoCache);
            var age = response.Headers.Age ?? TimeSpan.Zero;
            if (response.Headers.Date is { } date && now - date > age) age = now - date;
            DateTimeOffset expires = noCache ? now : maxAge is { } ttl
                ? now + TimeSpan.FromSeconds(Math.Clamp(ttl.TotalSeconds - age.TotalSeconds, 0, TimeSpan.FromDays(365).TotalSeconds))
                : response.Content.Headers.Expires ?? now.AddDays(7);
            cache.Put(key, new MapTileCache.Entry(bytes, expires, response.Headers.ETag?.ToString() ?? (unchanged ? cached!.ETag : null),
                response.Content.Headers.LastModified ?? (unchanged ? cached!.LastModified : null), maxAge, noCache));
        }
        return bytes;
    }

    private static async Task<byte[]?> ReadBounded(Stream stream, long? length, CancellationToken token)
    {
        if (length is <= 0 or > MaxTileBytes) return null;
        using var output = new MemoryStream(length is { } count ? (int)count : 8192);
        var buffer = new byte[8192];
        int read;
        while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + read > MaxTileBytes) return null;
            output.Write(buffer, 0, read);
        }
        return output.Length == 0 ? null : output.ToArray();
    }

    private static SKBitmap? Decode(byte[] bytes)
    {
        using var encoded = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(encoded);
        if (codec is null || codec.Info.Width is <= 0 or > 1024 || codec.Info.Height is <= 0 or > 1024) return null;
        var bitmap = new SKBitmap(new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Premul));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, SKCodecOptions.Default) == SKCodecResult.Success) return bitmap;
        bitmap.Dispose();
        return null;
    }

    private static string Expand(string template, Tile tile) => template
        .Replace("{z}", tile.Z.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{x}", tile.X.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)
        .Replace("{y}", tile.Y.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
}
