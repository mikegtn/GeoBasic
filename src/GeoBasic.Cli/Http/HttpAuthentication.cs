using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace GeoBasic.Cli;

internal sealed record HttpAuthentication(Uri Authority, string Audience, Uri? PublicResource)
{
    public const string ApiPolicy = "HttpApi";
    public const string McpPolicy = "Mcp";
    public const string MetadataPath = "/.well-known/oauth-protected-resource/mcp";
    private const string McpScope = "mcp:tools";

    public static HttpAuthentication? FromEnvironment()
    {
        string? authority = Environment.GetEnvironmentVariable("GEOBASIC_HTTP_AUTHORITY");
        string? audience = Environment.GetEnvironmentVariable("GEOBASIC_HTTP_AUDIENCE");
        string? resource = Environment.GetEnvironmentVariable("GEOBASIC_HTTP_MCP_RESOURCE");
        if (authority is null && audience is null && resource is null)
            return null;

        if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri) ||
            uri.Host.Length == 0 || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            string.IsNullOrWhiteSpace(audience))
        {
            throw new ArgumentException("Set GEOBASIC_HTTP_AUTHORITY to an HTTPS issuer URL and " +
                "GEOBASIC_HTTP_AUDIENCE to the API audience.");
        }

        bool allowLoopback = Environment.GetEnvironmentVariable("GEOBASIC_HTTP_ALLOW_LOOPBACK_AUTHORITY") == "1";
        if (uri.Scheme != Uri.UriSchemeHttps && !(allowLoopback && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback))
            throw new ArgumentException("The authority must use HTTPS. The test override only permits loopback HTTP.");

        Uri? publicResource = null;
        if (resource is not null && (!Uri.TryCreate(resource, UriKind.Absolute, out publicResource) ||
            publicResource.Scheme != Uri.UriSchemeHttps || publicResource.Host.Length == 0 ||
            publicResource.UserInfo.Length != 0 || publicResource.AbsolutePath != "/mcp" ||
            publicResource.Query.Length != 0 || publicResource.Fragment.Length != 0))
            throw new ArgumentException("Set GEOBASIC_HTTP_MCP_RESOURCE to the public HTTPS URL ending in /mcp.");

        return new HttpAuthentication(uri, audience, publicResource);
    }

    // The host listens on a single loopback address. Never derive OAuth URLs from the request Host header.
    private Uri Resource(IServer server) => PublicResource ??
        new Uri(server.Features.Get<IServerAddressesFeature>()!.Addresses.Single() + "/mcp");

    public IResult Metadata(IServer server) => Results.Json(new
    {
        resource = Resource(server).AbsoluteUri,
        authorization_servers = new[] { Authority.OriginalString },
        scopes_supported = new[] { McpScope },
        bearer_methods_supported = new[] { "header" }
    });

    public bool AcceptsOrigin(HttpContext context)
    {
        if (!context.Request.Headers.TryGetValue("Origin", out var origin))
            return true;

        var resource = Resource(context.RequestServices.GetRequiredService<IServer>());
        return origin.Count == 1 && string.Equals(origin[0], resource.GetLeftPart(UriPartial.Authority),
            StringComparison.OrdinalIgnoreCase);
    }

    public void AddServices(IServiceCollection services)
    {
        services.AddAuthentication()
            .AddJwtBearer(ApiPolicy, options => ConfigureBearer(options, Audience))
            .AddJwtBearer(McpPolicy);
        services.AddOptions<JwtBearerOptions>(McpPolicy).Configure<IServer>((options, server) =>
        {
            var resource = Resource(server);
            ConfigureBearer(options, resource.AbsoluteUri, new Uri(resource, MetadataPath));
        });
        var policies = services.AddAuthorizationBuilder();
        AddPolicy(ApiPolicy);
        AddPolicy(McpPolicy);

        void AddPolicy(string scheme) => policies.AddPolicy(scheme, policy => policy
            .AddAuthenticationSchemes(scheme)
            .RequireAuthenticatedUser()
            .RequireAssertion(context => context.Resource is HttpContext http &&
                Scopes(context.User).Contains(RequiredScope(scheme, http), StringComparer.Ordinal)));
    }

    private static string RequiredScope(string scheme, HttpContext context) =>
        scheme == McpPolicy ? McpScope : HttpRoute.For(context).Scope;

    private void ConfigureBearer(JwtBearerOptions options, string audience, Uri? metadata = null)
    {
        options.Authority = Authority.AbsoluteUri;
        options.RequireHttpsMetadata = Authority.Scheme == Uri.UriSchemeHttps;
        options.BackchannelTimeout = TimeSpan.FromSeconds(5);
        if (!options.RequireHttpsMetadata)
            options.BackchannelHttpHandler = new LoopbackMetadataHandler(Authority);

        options.MapInboundClaims = false;
        options.SaveToken = false;
        options.IncludeErrorDetails = false;
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidAudience = audience,
            IgnoreTrailingSlashWhenValidatingAudience = false,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            ValidateLifetime = true,
            RequireExpirationTime = true,
            ClockSkew = TimeSpan.FromSeconds(30)
        };
        string Challenge(string scheme, HttpContext context) =>
            $"scope=\"{RequiredScope(scheme, context)}\"" +
            (metadata is null ? "" : $", resource_metadata=\"{metadata.AbsoluteUri}\"");
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                var subjects = context.Principal!.FindAll("sub").ToArray();
                if (subjects.Length != 1 || !HasStringSubject(context.SecurityToken))
                    context.Fail("An access token must identify one subject as a string.");
                return Task.CompletedTask;
            },
            OnChallenge = context =>
            {
                if (metadata is null)
                {
                    if (context.AuthenticateFailure is not null)
                        context.Error = "invalid_token";
                    return Task.CompletedTask;
                }
                context.HandleResponse();
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                var error = context.AuthenticateFailure is null ? "" : "error=\"invalid_token\", ";
                context.Response.Headers.WWWAuthenticate = $"Bearer {error}{Challenge(context.Scheme.Name, context.HttpContext)}";
                return Task.CompletedTask;
            },
            OnForbidden = context =>
            {
                context.Response.Headers.WWWAuthenticate =
                    $"Bearer error=\"insufficient_scope\", {Challenge(context.Scheme.Name, context.HttpContext)}";
                return Task.CompletedTask;
            }
        };
    }

    public static RequestIdentity IdentityFor(ClaimsPrincipal user) => new(user.FindFirst("sub")!.Value, Scopes(user));

    private static bool HasStringSubject(SecurityToken token)
    {
        if (token is not JsonWebToken jwt)
            return false;

        // IdentityModel can expose a numeric sub as a string claim. Check the validated JSON type.
        try
        {
            using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(jwt.EncodedPayload));
            return payload.RootElement.ValueKind == JsonValueKind.Object &&
                payload.RootElement.TryGetProperty("sub", out var subject) &&
                subject.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(subject.GetString());
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string[] Scopes(ClaimsPrincipal user) => user.Claims
        .Where(claim => claim.Type is "scope" or "scp")
        .SelectMany(claim => claim.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        .Distinct(StringComparer.Ordinal)
        .ToArray();

    // Keep the HTTP discovery exception within the explicitly configured test issuer.
    private sealed class LoopbackMetadataHandler(Uri authority)
        : DelegatingHandler(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.GetLeftPart(UriPartial.Authority) != authority.GetLeftPart(UriPartial.Authority))
                throw new HttpRequestException("Loopback discovery and signing keys must use the configured issuer origin.");

            return base.SendAsync(request, cancellationToken);
        }
    }
}

internal sealed record RequestIdentity(string Subject, string[] Scopes);
