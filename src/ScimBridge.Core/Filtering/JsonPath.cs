using System.Text.Json.Nodes;

namespace ScimBridge.Core.Filtering;

/// <summary>Case-insensitive attribute access on SCIM JSON, as SCIM attribute names are case-insensitive.</summary>
internal static class JsonPath
{
    public static string? FindKey(JsonObject obj, string name)
    {
        foreach (var kv in obj)
        {
            if (kv.Key.Equals(name, StringComparison.OrdinalIgnoreCase)) return kv.Key;
        }
        return null;
    }

    public static JsonNode? Get(JsonObject obj, string name) =>
        FindKey(obj, name) is { } key ? obj[key] : null;

    public static void Set(JsonObject obj, string name, JsonNode? value)
    {
        var key = FindKey(obj, name) ?? name;
        obj[key] = value;
    }

    public static bool Remove(JsonObject obj, string name) =>
        FindKey(obj, name) is { } key && obj.Remove(key);

    /// <summary>The object that holds <paramref name="path"/>: the resource itself or its extension object.</summary>
    public static JsonObject? Container(JsonObject resource, AttributePath path, bool create)
    {
        if (path.Extension is null) return resource;
        if (Get(resource, path.Extension) is JsonObject ext) return ext;
        if (!create) return null;
        var created = new JsonObject();
        Set(resource, path.Extension, created);
        return created;
    }
}
