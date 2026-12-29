using ScimBridge.Core.Filtering;

namespace ScimBridge.Core.Patching;

/// <summary>A PATCH path: <c>attr</c>, <c>attr.sub</c>, <c>attr[filter]</c> or <c>attr[filter].sub</c>, optionally URN-prefixed.</summary>
public sealed record PatchPath(AttributePath Target, FilterNode? ValueFilter, string? SubAttribute)
{
    public static PatchPath Parse(string raw)
    {
        var path = raw.Trim();
        if (path.Length == 0) throw ScimException.InvalidPath("Empty path");

        var open = path.IndexOf('[');
        if (open < 0)
        {
            var attrPath = AttributePath.Parse(path);
            return new PatchPath(attrPath with { SubAttribute = null }, null, attrPath.SubAttribute);
        }

        var close = path.LastIndexOf(']');
        if (close < open) throw ScimException.InvalidPath($"Unbalanced brackets in path '{raw}'");

        var attr = AttributePath.Parse(path[..open]);
        if (attr.SubAttribute is not null) throw ScimException.InvalidPath($"Invalid path '{raw}'");

        var filter = FilterParser.Parse(path[(open + 1)..close]);
        var rest = path[(close + 1)..];
        string? sub = null;
        if (rest.Length > 0)
        {
            if (rest[0] != '.' || rest.Length == 1) throw ScimException.InvalidPath($"Invalid path '{raw}'");
            sub = rest[1..];
        }
        return new PatchPath(attr, filter, sub);
    }
}
