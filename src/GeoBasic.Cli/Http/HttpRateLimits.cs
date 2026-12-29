using System.Globalization;
using System.Net;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;

namespace GeoBasic.Cli;

// Keep authentication work within a host budget, then apply a separate allowance
// to each verified caller before reading the body or reserving a BASIC worker.
internal sealed class HttpRateLimits : IAsyncDisposable
{
    private readonly FixedWindowRateLimiter host;
    private readonly PartitionedRateLimiter<HttpContext> callers;
    private readonly TimeSpan window;

    private readonly record struct Caller(string? Subject, IPAddress? Peer);

    public HttpRateLimits()
    {
        int globalLimit = Setting("GEOBASIC_HTTP_GLOBAL_RATE_LIMIT", 1200, 1_000_000);
        int callerLimit = Setting("GEOBASIC_HTTP_RATE_LIMIT", 120, 1_000_000);
        window = TimeSpan.FromSeconds(Setting("GEOBASIC_HTTP_RATE_WINDOW_SECONDS", 60, 3600));
        host = new FixedWindowRateLimiter(Options(globalLimit));
        callers = PartitionedRateLimiter.Create<HttpContext, Caller>(context =>
        {
            // Both protected schemes validate the same issuer and require a string sub.
            // Ignore forwarded headers, access token text and user-supplied identities.
            var caller = context.User.Identity?.IsAuthenticated == true
                ? new Caller(context.User.FindFirst("sub")!.Value, null)
                : new Caller(null, context.Connection.RemoteIpAddress);
            return RateLimitPartition.GetFixedWindowLimiter(caller, _ => Options(callerLimit));
        });
    }

    private FixedWindowRateLimiterOptions Options(int permits) => new()
    {
        Window = window, PermitLimit = permits, QueueLimit = 0
    };

    private static int Setting(string key, int fallback, int maximum)
    {
        string? text = Environment.GetEnvironmentVariable(key);
        if (text is null) return fallback;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) ||
            value < 1 || value > maximum)
            throw new ArgumentException($"{key} must be an integer between 1 and {maximum}.");
        return value;
    }

    public Task CheckHost(HttpContext context, RequestDelegate next) =>
        Check(context, next, host.AttemptAcquire());

    public Task CheckCaller(HttpContext context, RequestDelegate next) =>
        Check(context, next, callers.AttemptAcquire(context));

    private Task Check(HttpContext context, RequestDelegate next, RateLimitLease lease)
    {
        using (lease)
        {
            if (lease.IsAcquired) return next(context);
            var delay = lease.TryGetMetadata(MetadataName.RetryAfter, out var retry) ? retry : window;
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = Math.Max(1, Math.Ceiling(delay.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
            context.Response.Headers.CacheControl = "no-store";
            return context.Response.WriteAsJsonAsync(new { error = "Request rate limit exceeded." },
                cancellationToken: context.RequestAborted);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await callers.DisposeAsync();
        await host.DisposeAsync();
    }
}
