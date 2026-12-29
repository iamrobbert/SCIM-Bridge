namespace ScimBridge;

/// <summary>Helpers for SCIM schema URNs and attribute URNs.</summary>
public static class ScimUrn
{
    /// <summary>
    /// True for an attribute URN such as <c>urn:ietf:params:scim:schemas:extension:acme:2.0:User:costCode</c>,
    /// false for a schema URN such as <c>urn:ietf:params:scim:schemas:extension:acme:2.0:User</c>.
    /// Schema URNs end in <c>:{version}:{Resource}</c>; attribute URNs have one more segment.
    /// </summary>
    public static bool IsAttributeUrn(string key)
    {
        if (!key.StartsWith("urn:", StringComparison.OrdinalIgnoreCase)) return false;
        var segments = key.Split(':');
        if (segments.Length >= 2 && IsVersion(segments[^2])) return false;
        if (segments.Length >= 3 && IsVersion(segments[^3])) return true;
        // No version segment: fall back to SCIM's naming habit of lowercase attributes and capitalised resources.
        var last = segments[^1];
        return last.Length > 0 && char.IsLower(last[0]);
    }

    /// <summary>Splits an attribute URN into its schema URN and attribute (which may be <c>attr.sub</c>).</summary>
    public static (string Schema, string Attribute) SplitAttributeUrn(string key)
    {
        var colon = key.LastIndexOf(':');
        return (key[..colon], key[(colon + 1)..]);
    }

    /// <summary>A display name for a schema URN: <c>urn:...:extension:acme:2.0:User</c> gives <c>acme User</c>.</summary>
    public static string ShortName(string urn)
    {
        var segments = urn.Split(':');
        return segments.Length >= 3 && IsVersion(segments[^2]) ? $"{segments[^3]} {segments[^1]}" : segments[^1];
    }

    /// <summary>True for the core User and Group schemas, whose attributes live at the top level of a resource.</summary>
    public static bool IsCoreSchema(string urn) =>
        urn.Equals(ScimSchemas.User, StringComparison.OrdinalIgnoreCase)
        || urn.Equals(ScimSchemas.Group, StringComparison.OrdinalIgnoreCase);

    private static bool IsVersion(string segment) => segment.Length > 0 && char.IsDigit(segment[0]);
}
