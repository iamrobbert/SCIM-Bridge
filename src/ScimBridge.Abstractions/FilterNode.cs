using System.Text.Json.Nodes;

namespace ScimBridge;

/// <summary>A parsed SCIM filter expression (RFC 7644 section 3.4.2.2).</summary>
public abstract record FilterNode;

public enum CompareOp { Eq, Ne, Co, Sw, Ew, Gt, Ge, Lt, Le, Pr }

public enum LogicalOp { And, Or }

/// <summary><c>attrPath op value</c>, or <c>attrPath pr</c> when <see cref="Op"/> is Pr.</summary>
public sealed record CompareNode(AttributePath Path, CompareOp Op, JsonNode? Value) : FilterNode
{
    /// <summary>The comparison value as a string, for connectors that only support string equality.</summary>
    public string? StringValue => Value switch
    {
        null => null,
        JsonValue v when v.TryGetValue(out string? s) => s,
        _ => Value.ToJsonString(),
    };
}

public sealed record LogicalNode(LogicalOp Op, FilterNode Left, FilterNode Right) : FilterNode;

public sealed record NotNode(FilterNode Inner) : FilterNode;

/// <summary><c>attr[valFilter]</c>: true if any element of the multi-valued attribute matches.</summary>
public sealed record ValuePathNode(AttributePath Path, FilterNode Filter) : FilterNode;

/// <summary>
/// An attribute path with any schema URN prefix removed. <see cref="Extension"/> holds the extension
/// URN when the path points into a schema extension (for example the enterprise User extension).
/// </summary>
public sealed record AttributePath(string Attribute, string? SubAttribute = null, string? Extension = null)
{
    public static AttributePath Parse(string raw)
    {
        var path = raw.Trim();
        string? extension = null;
        if (path.StartsWith("urn:", StringComparison.OrdinalIgnoreCase))
        {
            // urn:...:User:attr.sub -> the attribute follows the last ':'.
            var lastColon = path.LastIndexOf(':');
            var urn = path[..lastColon];
            path = path[(lastColon + 1)..];
            if (!IsCoreSchema(urn))
            {
                extension = urn;
            }
        }

        var dot = path.IndexOf('.');
        return dot < 0
            ? new AttributePath(path, null, extension)
            : new AttributePath(path[..dot], path[(dot + 1)..], extension);
    }

    private static bool IsCoreSchema(string urn) => ScimUrn.IsCoreSchema(urn);

    public bool Is(string attribute, string? subAttribute = null) =>
        Extension is null
        && Attribute.Equals(attribute, StringComparison.OrdinalIgnoreCase)
        && string.Equals(SubAttribute, subAttribute, StringComparison.OrdinalIgnoreCase);

    public override string ToString()
    {
        var p = SubAttribute is null ? Attribute : $"{Attribute}.{SubAttribute}";
        return Extension is null ? p : $"{Extension}:{p}";
    }
}
