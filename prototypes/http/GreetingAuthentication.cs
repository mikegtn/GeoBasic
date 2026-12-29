using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

internal sealed record GreetingAuthentication(Uri Authority, string Audience)
{
    public const string Policy = "Greeting";
    public const string Scope = "greeting:write";

    public static GreetingAuthentication? FromEnvironment()
    {
        string? authority = Environment.GetEnvironmentVariable("GEOBASIC_HTTP_AUTHORITY");
        string? audience = Environment.GetEnvironmentVariable("GEOBASIC_HTTP_AUDIENCE");
        if (authority is null && audience is null)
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

        return new GreetingAuthentication(uri, audience);
    }

    public void AddServices(IServiceCollection services)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(options =>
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
                ValidAudience = Audience,
                IgnoreTrailingSlashWhenValidatingAudience = false,
                ValidateIssuerSigningKey = true,
                RequireSignedTokens = true,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ClockSkew = TimeSpan.FromSeconds(30)
            };
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    if (context.HttpContext.GetEndpoint()?.Metadata.GetMetadata<IAuthorizeData>() is null)
                        context.NoResult();
                    return Task.CompletedTask;
                },
                OnTokenValidated = context =>
                {
                    var subjects = context.Principal!.FindAll("sub").ToArray();
                    if (subjects.Length != 1 || !HasStringSubject(context.SecurityToken))
                        context.Fail("An access token must identify one subject as a string.");
                    return Task.CompletedTask;
                },
                OnChallenge = context =>
                {
                    if (context.AuthenticateFailure is not null)
                        context.Error = "invalid_token";
                    return Task.CompletedTask;
                },
                OnForbidden = context =>
                {
                    context.Response.Headers.WWWAuthenticate = $"Bearer error=\"insufficient_scope\", scope=\"{Scope}\"";
                    return Task.CompletedTask;
                }
            };
        });
        services.AddAuthorizationBuilder().AddPolicy(Policy, policy => policy
            .RequireAuthenticatedUser()
            .RequireAssertion(context => Scopes(context.User).Contains(Scope, StringComparer.Ordinal)));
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
