using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace ScimBridge.Core.Hosting;

/// <summary>
/// Entra's Workload Identity Federation for SCIM provisioning. Entra posts a client_credentials request with a
/// signed Entra assertion (RFC 7523 client authentication) to the token endpoint; the bridge checks the assertion
/// against Entra's keys and the configured iss/aud/azp, and returns its own short-lived access token, which Entra
/// then sends as the Bearer token on SCIM calls.
/// </summary>
internal static class WorkloadIdentityFederation
{
    public const string SchemeName = "ScimWorkloadIdentity";
    public const string TokenIssuer = "scim-bridge";
    public const string TokenAudience = "scim-bridge";
    public const string ClientAssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";

    /// <summary>Checks the options at startup, so a typo fails the deployment rather than the first sync.</summary>
    public static void Validate(WorkloadIdentityFederationOptions o)
    {
        static void Require(string? value, string name)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException($"Scim__Auth__WorkloadIdentityFederation__{name} is required for Workload Identity Federation.");
        }
        Require(o.ClientId, nameof(o.ClientId));
        Require(o.Issuer, nameof(o.Issuer));
        Require(o.Audience, nameof(o.Audience));
        Require(o.AuthorizedParty, nameof(o.AuthorizedParty));
        if (!Uri.TryCreate(o.Issuer, UriKind.Absolute, out var issuer) || issuer.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Scim__Auth__WorkloadIdentityFederation__Issuer must be an https URL, e.g. https://login.microsoftonline.com/<tenant-id>/v2.0.");
        if (!string.IsNullOrWhiteSpace(o.JwksUri) && (!Uri.TryCreate(o.JwksUri, UriKind.Absolute, out var jwks) || jwks.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("Scim__Auth__WorkloadIdentityFederation__JwksUri must be an https URL.");
        if (!o.TokenPath.StartsWith('/'))
            throw new InvalidOperationException("Scim__Auth__WorkloadIdentityFederation__TokenPath must start with '/'.");
        if (o.AccessTokenLifetime < TimeSpan.FromMinutes(5) || o.AccessTokenLifetime > TimeSpan.FromHours(24))
            throw new InvalidOperationException("Scim__Auth__WorkloadIdentityFederation__AccessTokenLifetime must be between 00:05:00 and 24:00:00.");
    }

    /// <summary>Default retrieval of Entra's signing keys: the JWKS URL if set, else the issuer's OIDC metadata.</summary>
    public static IConfigurationManager<OpenIdConnectConfiguration> CreateKeySource(WorkloadIdentityFederationOptions o)
    {
        var retriever = new HttpDocumentRetriever { RequireHttps = true };
        return string.IsNullOrWhiteSpace(o.JwksUri)
            ? new ConfigurationManager<OpenIdConnectConfiguration>(
                o.Issuer!.TrimEnd('/') + "/.well-known/openid-configuration", new OpenIdConnectConfigurationRetriever(), retriever)
            : new ConfigurationManager<OpenIdConnectConfiguration>(o.JwksUri, new JwksRetriever(), retriever);
    }

    public static IEndpointConventionBuilder MapTokenEndpoint(IEndpointRouteBuilder app, string path) =>
        app.MapPost(path, (HttpContext context, WorkloadIdentityTokenService service) => service.HandleAsync(context))
            .AllowAnonymous()
            .DisableAntiforgery();

    /// <summary>Reads a bare JWKS document (no OIDC metadata around it).</summary>
    private sealed class JwksRetriever : IConfigurationRetriever<OpenIdConnectConfiguration>
    {
        public async Task<OpenIdConnectConfiguration> GetConfigurationAsync(string address, IDocumentRetriever retriever, CancellationToken cancel)
        {
            var json = await retriever.GetDocumentAsync(address, cancel);
            var config = new OpenIdConnectConfiguration { JwksUri = address, JsonWebKeySet = new JsonWebKeySet(json) };
            foreach (var key in config.JsonWebKeySet.GetSigningKeys()) config.SigningKeys.Add(key);
            return config;
        }
    }
}

/// <summary>The keys that sign and validate the bridge's own access tokens.</summary>
internal sealed class WorkloadIdentitySigningKeys
{
    public WorkloadIdentitySigningKeys(IReadOnlyList<string> configured)
    {
        var keys = new List<SymmetricSecurityKey>();
        foreach (var value in configured.Where(k => !string.IsNullOrWhiteSpace(k)))
        {
            byte[] bytes;
            try { bytes = Convert.FromBase64String(value.Trim()); }
            catch (FormatException) { throw new InvalidOperationException("Scim__Auth__WorkloadIdentityFederation__SigningKeys must be base64."); }
            if (bytes.Length < 32)
                throw new InvalidOperationException("Scim__Auth__WorkloadIdentityFederation__SigningKeys must be at least 32 bytes (44 base64 characters).");
            keys.Add(new SymmetricSecurityKey(bytes) { KeyId = Convert.ToHexString(SHA256.HashData(bytes))[..16] });
        }
        IsEphemeral = keys.Count == 0;
        if (IsEphemeral) keys.Add(new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)) { KeyId = "ephemeral" });
        Keys = keys;
    }

    public IReadOnlyList<SymmetricSecurityKey> Keys { get; }
    public bool IsEphemeral { get; }
    public SigningCredentials Signing => new(Keys[0], SecurityAlgorithms.HmacSha256);
}

internal sealed class WorkloadIdentityTokenService(
    WorkloadIdentityFederationOptions options,
    WorkloadIdentitySigningKeys signingKeys,
    IConfigurationManager<OpenIdConnectConfiguration> entraKeys,
    IMemoryCache replayCache,
    TimeProvider time,
    ILogger<WorkloadIdentityTokenService> logger)
{
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(2);
    private readonly JsonWebTokenHandler _handler = new() { MapInboundClaims = false };

    public async Task<IResult> HandleAsync(HttpContext context)
    {
        if (!context.Request.HasFormContentType)
            return Error(StatusCodes.Status400BadRequest, "invalid_request", "Expected application/x-www-form-urlencoded.");
        var form = await context.Request.ReadFormAsync(context.RequestAborted);

        if (form["grant_type"] != "client_credentials")
            return Error(StatusCodes.Status400BadRequest, "unsupported_grant_type", "Only client_credentials is supported.");
        if (form["client_assertion_type"] != WorkloadIdentityFederation.ClientAssertionType)
            return Error(StatusCodes.Status400BadRequest, "invalid_request", "client_assertion_type must be " + WorkloadIdentityFederation.ClientAssertionType + ".");
        string assertion = form["client_assertion"].ToString();
        if (string.IsNullOrEmpty(assertion))
            return Error(StatusCodes.Status400BadRequest, "invalid_request", "client_assertion is required.");

        // client_id is optional in RFC 7523, but Entra sends it; when present it must be ours.
        var clientId = form["client_id"].ToString();
        if (clientId.Length > 0 && !FixedTimeEquals(clientId, options.ClientId!))
        {
            logger.LogWarning("Token request rejected: unknown client_id");
            return Error(StatusCodes.Status401Unauthorized, "invalid_client", "Unknown client.");
        }

        var (ok, reason, token) = await ValidateAssertionAsync(assertion, context.RequestAborted);
        if (!ok)
        {
            logger.LogWarning("Token request rejected: {Reason}", reason);
            return Error(StatusCodes.Status401Unauthorized, "invalid_client", "Client assertion rejected.");
        }

        var now = time.GetUtcNow();
        var lifetime = options.AccessTokenLifetime;
        var accessToken = _handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = WorkloadIdentityFederation.TokenIssuer,
            Audience = WorkloadIdentityFederation.TokenAudience,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.Add(lifetime).UtcDateTime,
            SigningCredentials = signingKeys.Signing,
            Claims = new Dictionary<string, object>
            {
                ["sub"] = options.ClientId!,
                ["client_id"] = options.ClientId!,
                ["tid"] = token!.TryGetClaim("tid", out var tid) ? tid.Value : "",
                ["azp"] = options.AuthorizedParty!,
                ["jti"] = Guid.NewGuid().ToString("N"),
            },
        });
        logger.LogInformation("Issued SCIM access token to {ClientId} for tenant {TenantId}", options.ClientId,
            token.TryGetClaim("tid", out var t) ? t.Value : "?");

        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.Pragma = "no-cache";
        return Results.Json(new JsonObject
        {
            ["access_token"] = accessToken,
            ["token_type"] = "Bearer",
            ["expires_in"] = (int)lifetime.TotalSeconds,
        });
    }

    internal async Task<(bool Ok, string? Reason, JsonWebToken? Token)> ValidateAssertionAsync(string assertion, CancellationToken cancel)
    {
        var result = await ValidateSignatureAndClaimsAsync(assertion, cancel);
        if (!result.IsValid && result.Exception is SecurityTokenSignatureKeyNotFoundException)
        {
            // Entra rotated its keys: refetch (rate-limited by the configuration manager) and try once more.
            entraKeys.RequestRefresh();
            result = await ValidateSignatureAndClaimsAsync(assertion, cancel);
        }
        if (!result.IsValid)
            return (false, result.Exception?.GetType().Name + ": " + result.Exception?.Message, null);

        var token = (JsonWebToken)result.SecurityToken;
        if (!token.TryGetClaim("azp", out var azp) || !string.Equals(azp.Value, options.AuthorizedParty, StringComparison.OrdinalIgnoreCase))
            return (false, "azp does not match AuthorizedParty", null);
        if (!string.IsNullOrWhiteSpace(options.Subject) && !string.Equals(token.Subject, options.Subject, StringComparison.OrdinalIgnoreCase))
            return (false, "sub does not match Subject", null);
        var now = time.GetUtcNow().UtcDateTime;
        if (token.IssuedAt != DateTime.MinValue && token.IssuedAt > now + ClockSkew)
            return (false, "iat is in the future", null);

        // Each assertion is accepted once. uti is Entra's unique token id; jti is the standard name.
        var id = token.TryGetClaim("uti", out var uti) ? uti.Value : token.Id;
        if (string.IsNullOrEmpty(id))
            return (false, "assertion has no uti or jti", null);
        var replayKey = "wif-assertion:" + id;
        if (replayCache.TryGetValue(replayKey, out _))
            return (false, "assertion was already used", null);
        replayCache.Set(replayKey, true, new DateTimeOffset(token.ValidTo, TimeSpan.Zero) + ClockSkew);

        return (true, null, token);
    }

    private async Task<TokenValidationResult> ValidateSignatureAndClaimsAsync(string assertion, CancellationToken cancel)
    {
        OpenIdConnectConfiguration config;
        try
        {
            config = await entraKeys.GetConfigurationAsync(cancel);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The configuration manager keeps serving cached keys when Entra is unreachable; this is only
            // reached when it has never fetched them.
            return new TokenValidationResult { IsValid = false, Exception = new SecurityTokenException("Cannot fetch Entra's signing keys: " + ex.Message, ex) };
        }

        return await _handler.ValidateTokenAsync(assertion, new TokenValidationParameters
        {
            ValidIssuer = options.Issuer,
            ValidAudience = options.Audience,
            IssuerSigningKeys = config.SigningKeys,
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            RequireSignedTokens = true,
            RequireExpirationTime = true,
            ValidAlgorithms = [SecurityAlgorithms.RsaSha256],
            ClockSkew = ClockSkew,
            LifetimeValidator = (nbf, exp, _, _) =>
            {
                var now = time.GetUtcNow().UtcDateTime;
                return exp is { } e && now <= e + ClockSkew && (nbf is not { } n || now >= n - ClockSkew);
            },
        });
    }

    private static bool FixedTimeEquals(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static IResult Error(int status, string error, string description)
    {
        var body = new JsonObject { ["error"] = error, ["error_description"] = description };
        return new OAuthErrorResult(status, body);
    }

    private sealed class OAuthErrorResult(int status, JsonObject body) : IResult
    {
        public async Task ExecuteAsync(HttpContext context)
        {
            context.Response.StatusCode = status;
            context.Response.Headers.CacheControl = "no-store";
            if (status == StatusCodes.Status401Unauthorized)
                context.Response.Headers.WWWAuthenticate = "Bearer error=\"invalid_client\"";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(body.ToJsonString());
        }
    }
}
