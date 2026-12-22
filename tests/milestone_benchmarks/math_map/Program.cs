using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using SkiaSharp;

long MathWork(List<long> values)
{
    Int128 total = 0;
    foreach (long value in values) total += value;
    double mean = (double)total / values.Count;
    long[] sorted = values.ToArray();
    Array.Sort(sorted);
    double median = (double)((Int128)sorted[(sorted.Length - 1) / 2] + sorted[sorted.Length / 2]) / 2;
    return checked((long)mean + (long)median);
}

long MapWork((double X, double Y)[] points)
{
    const double radius = 6378137;
    const double period = 2 * Math.PI * radius;
    const double scale = period / 256 / 1024;
    const double periodPixels = period / scale;
    const double maxLatitude = 85.0511287798066;
    const int width = 320, height = 240;
    const double pointRadius = 5, margin = 10;
    using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul));
    bitmap.Erase(SKColors.Transparent);
    using var canvas = new SKCanvas(bitmap);
    canvas.Clear(SKColors.White);
    using var paint = new SKPaint { Color = SKColors.Red, IsAntialias = true, Style = SKPaintStyle.Fill };
    foreach (var (longitude, latitude) in points)
    {
        if (!double.IsFinite(longitude) || longitude is < -180 or > 180 || !double.IsFinite(latitude) || latitude is < -90 or > 90)
            throw new InvalidOperationException("Invalid geographic coordinates.");
        double projectedX = radius * longitude * (Math.PI / 180);
        double projectedY = radius * Math.Asinh(Math.Tan(Math.Clamp(latitude, -maxLatitude, maxLatitude) * (Math.PI / 180)));
        // Choose the nearest world copy and draw every overlapping wrapped point.
        projectedX += Math.Round(-projectedX / period) * period;
        double x = width / 2.0 + projectedX / scale, y = height / 2.0 - projectedY / scale;
        if (y < -margin || y > height + margin) continue;
        int first = (int)Math.Ceiling((-margin - x) / periodPixels);
        int last = (int)Math.Floor((width + margin - x) / periodPixels);
        for (int copy = first; copy <= last; copy++)
            canvas.DrawCircle((float)(x + copy * periodPixels), (float)y, (float)pointRadius, paint);
    }
    canvas.Flush();
    return bitmap.GetPixel(160, 120) == SKColors.Red && bitmap.GetPixel(0, 0) == SKColors.White ? 1 : 0;
}

Func<long> work;
long expected;
switch (args[0])
{
    case "math_numeric_list":
        List<long> values = Enumerable.Range(1, 100001).Reverse().Select(value => (long)value).ToList();
        work = () => MathWork(values);
        expected = 100002;
        break;
    case "map_offscreen_points":
        using (var json = JsonDocument.Parse(File.ReadAllBytes(args[1])))
        {
            var points = json.RootElement.GetProperty("features").EnumerateArray().Select(feature =>
            {
                var coords = feature.GetProperty("geometry").GetProperty("coordinates");
                return (coords[0].GetDouble(), coords[1].GetDouble());
            }).ToArray();
            work = () => MapWork(points);
        }
        expected = 1;
        break;
    default:
        throw new ArgumentException($"Unknown benchmark '{args[0]}'.");
}

int warmups = int.Parse(args[2], CultureInfo.InvariantCulture);
int repetitions = int.Parse(args[3], CultureInfo.InvariantCulture);
for (int i = 0; i < warmups; i++)
    if (work() != expected) throw new InvalidOperationException("Incorrect warmup result.");
var timer = Stopwatch.StartNew();
long checksum = 0;
for (int i = 0; i < repetitions; i++) checksum += work();
timer.Stop();
Console.WriteLine(checksum);
Console.WriteLine((timer.Elapsed.TotalMilliseconds / repetitions).ToString("R", CultureInfo.InvariantCulture));
