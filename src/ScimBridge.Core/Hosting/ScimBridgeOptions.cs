namespace ScimBridge;

public sealed class ScimBridgeOptions
{
    public const string SectionName = "Scim";

    /// <summary>Path the SCIM endpoints live under. Entra's Tenant URL is https://host + this.</summary>
    public string BasePath { get; set; } = "/scim/v2";

    /// <summary>Largest page the bridge returns, whatever count the client asks for.</summary>
    public int MaxResults { get; set; } = 200;

    public ScimAuthOptions Auth { get; set; } = new();
}

public sealed class ScimAuthOptions
{
    /// <summary>
    /// Long-lived shared secrets. Paste one into Entra's "Secret Token" field.
    /// Several are allowed so a token can be rotated without downtime.
    /// </summary>
    public List<string> BearerTokens { get; set; } = [];

    /// <summary>Validate Entra-issued JWTs instead of (or as well as) shared secrets.</summary>
    public JwtOptions? Jwt { get; set; }

    /// <summary>
    /// Entra's "Workload Identity Federation" provisioning auth: Entra posts a signed assertion to the bridge's
    /// token endpoint and calls SCIM with the short-lived access token the bridge returns. No shared secret.
    /// </summary>
    public WorkloadIdentityFederationOptions? WorkloadIdentityFederation { get; set; }

    /// <summary>Development only: serve SCIM without authentication.</summary>
    public bool AllowAnonymous { get; set; }
}

public sealed class JwtOptions
{
    /// <summary>
    /// For Entra provisioning with a blank Secret Token: https://sts.windows.net/{tenant-id}/
    /// </summary>
    public string? Authority { get; set; }

    /// <summary>For Entra provisioning: 8adf8e6e-67b2-4cf2-a259-e3dc5476c621.</summary>
    public List<string> Audiences { get; set; } = [];

    /// <summary>Optional extra issuers to accept, for example the v2 endpoint issuer.</summary>
    public List<string> ValidIssuers { get; set; } = [];
}

/// <summary>
/// Settings for Entra's Workload Identity Federation. Copy Issuer, Audience and Authorized Party from Entra's
/// provisioning Connectivity page; pick a Client ID here and paste it, with the Token URL, back into Entra.
/// </summary>
public sealed class WorkloadIdentityFederationOptions
{
    /// <summary>
    /// The client_id Entra must send to the token endpoint. Choose any value (a GUID is fine) and paste it into
    /// Entra's Client ID field. It is an identifier, not a secret: the signed assertion is what authenticates.
    /// </summary>
    public string? ClientId { get; set; }

    /// <summary>Entra's Issuer (iss): <c>https://login.microsoftonline.com/{tenant-id}/v2.0</c>.</summary>
    public string? Issuer { get; set; }

    /// <summary>Entra's Audience (aud), exactly as Entra shows it, for example <c>api://{workload-identity-app-id}</c>.</summary>
    public string? Audience { get; set; }

    /// <summary>Entra's Authorized Party (azp): the app id of Entra's provisioning client.</summary>
    public string? AuthorizedParty { get; set; }

    /// <summary>Optional: also require this subject (sub) in the assertion.</summary>
    public string? Subject { get; set; }

    /// <summary>
    /// Optional: Entra's JWKS URL, <c>https://login.microsoftonline.com/{tenant-id}/discovery/v2.0/keys</c>.
    /// When empty the keys come from the issuer's <c>/.well-known/openid-configuration</c>.
    /// </summary>
    public string? JwksUri { get; set; }

    /// <summary>Path of the token endpoint. Entra's Token URL is https://host + this.</summary>
    public string TokenPath { get; set; } = "/oauth2/token";

    /// <summary>How long an access token the bridge issues is valid. Entra fetches a new one when it expires.</summary>
    public TimeSpan AccessTokenLifetime { get; set; } = TimeSpan.FromHours(1);

    /// <summary>
    /// Base64 keys (32 bytes or more) that sign the bridge's access tokens. The first signs; all validate, so add
    /// a new key in front to rotate. Every replica needs the same keys. When empty, each process makes a random
    /// key at startup, which only works for a single replica (tokens fail on the others, and after a restart).
    /// </summary>
    public List<string> SigningKeys { get; set; } = [];
}
