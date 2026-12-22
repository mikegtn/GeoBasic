using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using GeoBasic.Core;
using SkiaSharp;

internal static class MapTilesTests
{
    private static readonly SourceSpan Span = new(1, 1);

    internal static void Run()
    {
        TemplatesAndLocalFiles();
        HttpViewportAndCache();
    }

    private static void TemplatesAndLocalFiles()
    {
        var osm = MapTileSource.Osm();
        Require(osm.Template == "https://tile.openstreetmap.org/{z}/{x}/{y}.png" && osm.IsRemote && osm.MaxZoom == 19,
            "OSM must use its official HTTPS XYZ endpoint.");
        Require(osm.Attribution.Contains("OpenStreetMap contributors") && osm.Attribution.Contains("openstreetmap.org/copyright") &&
            osm.UserAgent.Contains("GeoBasic/"), "OSM must identify both data source and application.");
        Reject(() => new MapTileSource("https://tile.openstreetmap.org/{x}/{y}/{z}.png", "provider", "", Span));
        Reject(() => new MapTileSource("https://example.test/{x}/{z}.png", "provider", "", Span));
        Reject(() => new MapTileSource("https://example.test/{x}/{y}/{z}/{bad}.png", "provider", "", Span));
        Reject(() => new MapTileSource("https://example.test/{x}/{y}/{z}.png", "", "", Span));
        Reject(() => new MapTileSource("https://example.test/{x}/{y}/{z}.png", "provider", "bad\nagent", Span));

        var directory = Directory.CreateTempSubdirectory("geobasic-map-local-");
        try
        {
            var template = Path.Combine(directory.FullName, "{z}", "{x}", "{y}.png");
            string tile = Path.Combine(directory.FullName, "0", "0", "0.png");
            Directory.CreateDirectory(Path.GetDirectoryName(tile)!);
            File.WriteAllBytes(tile, Image(SKColors.Blue));
            var source = new MapTileSource(template, "Local tiles", "", Span);
            Require(!source.IsRemote, "An absolute file path must identify a local basemap.");
            using var image = Render(source, 256, 256, 179.9, 0, 0);
            Require(image.GetPixel(25, 100) == SKColors.Blue && image.GetPixel(225, 100) == SKColors.Blue,
                "Local basemap must wrap the tile at the antimeridian.");
            using var canvas = new SKCanvas(image);
            source.DrawAttribution(canvas, image.Width, image.Height);
            canvas.Flush();
            Require(image.GetPixel(254, 254) != SKColors.Blue, "Attribution must be visible over the map.");
            File.WriteAllText(tile, "invalid tile image");
            using var invalid = Render(source, 256, 256, 0, 0, 0);
            Require(invalid.GetPixel(128, 128) == SKColors.Magenta, "Invalid raster data must preserve the map fallback.");
            File.Delete(tile);
            using var absent = Render(source, 256, 256, 0, 0, 0);
            Require(absent.GetPixel(128, 128) == SKColors.Magenta, "Missing local tile must preserve the map fallback.");
        }
        finally { directory.Delete(recursive: true); }
    }

    private static void HttpViewportAndCache()
    {
        var cache = Directory.CreateTempSubdirectory("geobasic-map-cache-");
        try
        {
            using var server = new TileServer();
            MapTileSource Source(string mode) => new(server.Url + mode + "/{z}/{x}/{y}.png", "Test provider", "GeoBasicFixture/1.0", Span, cache.FullName);
            using (var map = Render(Source("fresh"), 256, 256, 0, 0, 1))
            {
                Require(map.GetPixel(20, 20) == SKColors.Red && map.GetPixel(236, 20) == SKColors.Green &&
                    map.GetPixel(20, 236) == SKColors.Blue && map.GetPixel(236, 236) == SKColors.Yellow,
                    "XYZ tiles must be placed in the correct viewport quadrants.");
            }
            var first = server.Requests.ToArray();
            var expected = new[] { "/fresh/1/0/0.png", "/fresh/1/0/1.png", "/fresh/1/1/0.png", "/fresh/1/1/1.png" };
            Require(first.Select(request => request.Path).Order().SequenceEqual(expected), "Only visible XYZ tiles should be requested.");
            Require(first.All(request => request.Agent == "GeoBasicFixture/1.0"), "Native requests must carry the configured User-Agent.");
            Require(cache.GetFiles("*.tile").Length == 4, "Tiles should be cached persistently.");
            using (Render(Source("fresh"), 256, 256, 0, 0, 1)) { }
            Require(server.Requests.Count == 4, "A second render should use the fresh cache, including a new source object.");

            using (Render(Source("revalidate"), 256, 256, 0, 0, 0)) { }
            using (var revalidated = Render(Source("revalidate"), 256, 256, 0, 0, 0))
                Require(revalidated.GetPixel(128, 128) == SKColors.Red, "A 304 must reuse the cached body.");
            var conditional = server.Requests.Where(request => request.Path.StartsWith("/revalidate/")).ToArray();
            Require(conditional.Length == 2 && conditional[0].ETag is null && conditional[1].ETag == "\"test-tile\"" && conditional[1].Modified is not null,
                "Expired tiles must be revalidated using ETag and Last-Modified.");
            using (Render(Source("revalidate"), 256, 256, 0, 0, 0)) { }
            Require(server.Requests.Count(request => request.Path.StartsWith("/revalidate/")) == 2, "304 HTTP caching directives must update freshness.");

            using (Render(Source("fallback"), 256, 256, 0, 0, 0)) { }
            using (Render(Source("fallback"), 256, 256, 0, 0, 0)) { }
            Require(server.Requests.Count(request => request.Path.StartsWith("/fallback/")) == 1, "Absent HTTP cache headers must default to seven-day freshness.");

            using (Render(Source("no-store"), 256, 256, 0, 0, 0)) { }
            using (Render(Source("no-store"), 256, 256, 0, 0, 0)) { }
            Require(server.Requests.Count(request => request.Path.StartsWith("/no-store/")) == 2, "Cache-Control no-store must be honoured.");
            using var missing = Render(Source("missing"), 256, 256, 0, 0, 0);
            Require(missing.GetPixel(128, 128) == SKColors.Magenta, "A missing HTTP tile should preserve the canvas fallback.");

            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            try
            {
                using var canvas = new SKCanvas(missing);
                Source("cancelled").Draw(canvas, 256, 256, 0, 0, 0, Span, cancelled.Token);
                throw new InvalidOperationException("A cancelled render must stop.");
            }
            catch (OperationCanceledException) { }
            Require(!server.Requests.Any(request => request.Path.StartsWith("/cancelled/")), "Cancelled renders must make no HTTP requests.");
        }
        finally { cache.Delete(recursive: true); }
    }

    private static SKBitmap Render(MapTileSource source, int width, int height, double longitude, double latitude, double zoom)
    {
        var bitmap = new SKBitmap(width, height);
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Magenta);
        source.Draw(canvas, width, height, longitude, latitude, zoom, Span);
        canvas.Flush();
        return bitmap;
    }

    private static byte[] Image(SKColor color)
    {
        using var bitmap = new SKBitmap(32, 32);
        bitmap.Erase(color);
        using var image = SKImage.FromBitmap(bitmap);
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        return png.ToArray();
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (BasicException) { return; }
        throw new InvalidOperationException("Invalid tile source was accepted.");
    }

    private sealed record Request(string Path, string? Agent, string? ETag, string? Modified);

    private sealed class TileServer : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly Task loop;
        private readonly Dictionary<(int X, int Y), byte[]> images = new()
        {
            [(0, 0)] = Image(SKColors.Red), [(1, 0)] = Image(SKColors.Green),
            [(0, 1)] = Image(SKColors.Blue), [(1, 1)] = Image(SKColors.Yellow)
        };
        internal string Url { get; }
        internal ConcurrentQueue<Request> Requests { get; } = new();

        internal TileServer()
        {
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            int port = ((IPEndPoint)socket.LocalEndpoint).Port;
            socket.Stop();
            Url = $"http://127.0.0.1:{port}/";
            listener.Prefixes.Add(Url);
            listener.Start();
            loop = Task.Run(Serve);
        }

        private async Task Serve()
        {
            try
            {
                while (listener.IsListening)
                {
                    var context = await listener.GetContextAsync();
                    string path = context.Request.Url!.AbsolutePath;
                    string? etag = context.Request.Headers["If-None-Match"];
                    Requests.Enqueue(new Request(path, context.Request.UserAgent, etag, context.Request.Headers["If-Modified-Since"]));
                    string[] parts = path.Trim('/').Split('/');
                    using var response = context.Response;
                    if (parts[0] == "missing") { response.StatusCode = 404; continue; }
                    if (parts[0] == "fresh") response.Headers["Cache-Control"] = "public, max-age=3600";
                    if (parts[0] == "no-store") response.Headers["Cache-Control"] = "no-store";
                    if (parts[0] == "revalidate")
                    {
                        response.Headers["ETag"] = "\"test-tile\"";
                        response.Headers["Last-Modified"] = "Mon, 01 Jan 2024 00:00:00 GMT";
                        response.Headers["Cache-Control"] = etag is null ? "max-age=0" : "max-age=3600";
                        if (etag is not null) { response.StatusCode = 304; continue; }
                    }
                    var data = images[(int.Parse(parts[2]), int.Parse(Path.GetFileNameWithoutExtension(parts[3])))];
                    response.ContentLength64 = data.Length;
                    response.ContentType = "image/png";
                    await response.OutputStream.WriteAsync(data);
                }
            }
            catch (Exception error) when (!listener.IsListening && error is HttpListenerException or ObjectDisposedException) { }
        }

        public void Dispose()
        {
            listener.Close();
            loop.GetAwaiter().GetResult();
        }
    }
}
