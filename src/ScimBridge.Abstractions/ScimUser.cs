using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScimBridge;

/// <summary>
/// The SCIM core User resource, as the core hands it to connectors. Connectors map this to and from
/// the target system and never deal with SCIM JSON, filters or PATCH documents themselves.
/// </summary>
public sealed class ScimUser
{
    public IList<string> Schemas { get; set; } = [ScimSchemas.User];

    /// <summary>The target system's own identifier. Using it as the SCIM id keeps the bridge stateless.</summary>
    public string? Id { get; set; }

    /// <summary>Entra's identifier for the user (by default its objectId).</summary>
    public string? ExternalId { get; set; }

    public string UserName { get; set; } = "";

    public ScimName? Name { get; set; }

    public string? DisplayName { get; set; }

    public string? NickName { get; set; }

    public string? Title { get; set; }

    public string? PreferredLanguage { get; set; }

    public string? Locale { get; set; }

    public string? TimeZone { get; set; }

    /// <summary>Null means "not specified" (for example a PUT that leaves it out), not false.</summary>
    public bool? Active { get; set; }

    /// <summary>Write-only. Never returned.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Password { get; set; }

    public IList<ScimMultiValued>? Emails { get; set; }

    public IList<ScimMultiValued>? PhoneNumbers { get; set; }

    public IList<ScimMultiValued>? Roles { get; set; }

    /// <summary>Read-only, filled by connectors that know group membership.</summary>
    public IList<ScimReference>? Groups { get; set; }

    public ScimMeta? Meta { get; set; }

    /// <summary>
    /// Schema extensions (for example the enterprise extension) and any attributes the core
    /// does not model. Connectors may read these if the target can store them.
    /// </summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalAttributes { get; set; }

    /// <summary>The primary email, or else the "work" email, or else the first one.</summary>
    [JsonIgnore]
    public string? PrimaryEmail =>
        Emails?.FirstOrDefault(e => e.Primary == true)?.Value
        ?? Emails?.FirstOrDefault(e => string.Equals(e.Type, "work", StringComparison.OrdinalIgnoreCase))?.Value
        ?? Emails?.FirstOrDefault()?.Value;

    /// <summary>The primary role value, or else the first one.</summary>
    [JsonIgnore]
    public string? PrimaryRole =>
        Roles?.FirstOrDefault(r => r.Primary == true)?.Value ?? Roles?.FirstOrDefault()?.Value;
}

public sealed class ScimName
{
    public string? Formatted { get; set; }
    public string? FamilyName { get; set; }
    public string? GivenName { get; set; }
    public string? MiddleName { get; set; }
    public string? HonorificPrefix { get; set; }
    public string? HonorificSuffix { get; set; }
}

public sealed class ScimMultiValued
{
    public string? Value { get; set; }
    public string? Display { get; set; }
    public string? Type { get; set; }
    public bool? Primary { get; set; }
}

public sealed class ScimReference
{
    public string? Value { get; set; }

    [JsonPropertyName("$ref")]
    public string? Ref { get; set; }

    public string? Display { get; set; }

    public string? Type { get; set; }
}

public sealed class ScimMeta
{
    public string? ResourceType { get; set; }
    public DateTimeOffset? Created { get; set; }
    public DateTimeOffset? LastModified { get; set; }
    public string? Location { get; set; }
    public string? Version { get; set; }
}
