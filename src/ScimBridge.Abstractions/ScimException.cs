using System.Net;

namespace ScimBridge;

/// <summary>
/// Thrown by the core or by a connector to produce a SCIM error response (RFC 7644 section 3.12).
/// Connectors should throw this rather than leaking target-specific exceptions.
/// </summary>
public sealed class ScimException : Exception
{
    public ScimException(HttpStatusCode status, string detail, string? scimType = null, TimeSpan? retryAfter = null, Exception? inner = null)
        : base(detail, inner)
    {
        Status = status;
        ScimType = scimType;
        RetryAfter = retryAfter;
    }

    public HttpStatusCode Status { get; }

    /// <summary>One of the RFC 7644 scimType values, e.g. uniqueness, invalidFilter, invalidValue.</summary>
    public string? ScimType { get; }

    /// <summary>When set on a 429 or 503, becomes the Retry-After header so Entra backs off.</summary>
    public TimeSpan? RetryAfter { get; }

    public static ScimException NotFound(string resource, string id) =>
        new(HttpStatusCode.NotFound, $"{resource} {id} not found");

    public static ScimException Uniqueness(string detail) =>
        new(HttpStatusCode.Conflict, detail, ScimErrorTypes.Uniqueness);

    public static ScimException InvalidValue(string detail) =>
        new(HttpStatusCode.BadRequest, detail, ScimErrorTypes.InvalidValue);

    public static ScimException InvalidFilter(string detail) =>
        new(HttpStatusCode.BadRequest, detail, ScimErrorTypes.InvalidFilter);

    public static ScimException InvalidPath(string detail) =>
        new(HttpStatusCode.BadRequest, detail, ScimErrorTypes.InvalidPath);

    public static ScimException NoTarget(string detail) =>
        new(HttpStatusCode.BadRequest, detail, ScimErrorTypes.NoTarget);

    public static ScimException InvalidSyntax(string detail) =>
        new(HttpStatusCode.BadRequest, detail, ScimErrorTypes.InvalidSyntax);

    public static ScimException Mutability(string detail) =>
        new(HttpStatusCode.BadRequest, detail, ScimErrorTypes.Mutability);

    public static ScimException TooManyRequests(string detail, TimeSpan? retryAfter) =>
        new(HttpStatusCode.TooManyRequests, detail, retryAfter: retryAfter ?? TimeSpan.FromSeconds(30));

    public static ScimException NotImplemented(string detail) =>
        new(HttpStatusCode.NotImplemented, detail);
}

public static class ScimErrorTypes
{
    public const string InvalidFilter = "invalidFilter";
    public const string TooMany = "tooMany";
    public const string Uniqueness = "uniqueness";
    public const string Mutability = "mutability";
    public const string InvalidSyntax = "invalidSyntax";
    public const string InvalidPath = "invalidPath";
    public const string NoTarget = "noTarget";
    public const string InvalidValue = "invalidValue";
    public const string InvalidVers = "invalidVers";
    public const string Sensitive = "sensitive";
}
