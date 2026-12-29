using System.Text.Json.Nodes;
using ScimBridge.Core.Filtering;

namespace ScimBridge.Core.Patching;

/// <summary>
/// Applies SCIM PATCH operations (RFC 7644 section 3.5.2) to a resource in JSON form.
/// The core applies PATCH itself and hands the connector the resulting desired state,
/// so connectors never parse PATCH documents.
/// </summary>
public static class PatchApplier
{
    private static readonly HashSet<string> ReadOnly = new(StringComparer.OrdinalIgnoreCase) { "id", "meta", "schemas", "groups" };

    public static void Apply(JsonObject resource, IEnumerable<PatchOperation> operations)
    {
        foreach (var op in operations)
        {
            Apply(resource, op);
        }
    }

    public static void Apply(JsonObject resource, PatchOperation op)
    {
        var kind = op.Kind;
        if (string.IsNullOrWhiteSpace(op.Path))
        {
            if (kind == PatchOpKind.Remove) throw ScimException.NoTarget("Remove requires a path");
            if (op.Value is not JsonObject obj) throw ScimException.InvalidValue("Without a path the value must be an object");
            foreach (var (key, value) in obj.ToList())
            {
                // Extension objects: { "urn:...:enterprise:2.0:User": { "department": "x" } }
                if (key.StartsWith("urn:", StringComparison.OrdinalIgnoreCase) && value is JsonObject ext && !ScimUrn.IsAttributeUrn(key))
                {
                    foreach (var (subKey, subValue) in ext.ToList())
                    {
                        ApplyPath(resource, kind, PatchPath.Parse($"{key}:{subKey}"), subValue?.DeepClone());
                    }
                    continue;
                }
                ApplyPath(resource, kind, PatchPath.Parse(key), value?.DeepClone());
            }
            return;
        }

        ApplyPath(resource, kind, PatchPath.Parse(op.Path), op.Value?.DeepClone());
    }

    private static void ApplyPath(JsonObject resource, PatchOpKind kind, PatchPath path, JsonNode? value)
    {
        var attr = path.Target.Attribute;
        if (path.Target.Extension is null && ReadOnly.Contains(attr))
        {
            // Entra never changes these; ignoring keeps retries and odd clients harmless.
            if (attr.Equals("id", StringComparison.OrdinalIgnoreCase))
                throw ScimException.Mutability("id is read-only");
            return;
        }

        var container = JsonPath.Container(resource, path.Target, create: kind != PatchOpKind.Remove);
        if (container is null) return;

        if (kind == PatchOpKind.Remove)
        {
            Remove(container, attr, path.ValueFilter, path.SubAttribute, value);
            if (path.Target.Extension is not null && container.Count == 0)
            {
                JsonPath.Remove(resource, path.Target.Extension);
            }
            return;
        }

        if (path.ValueFilter is null)
        {
            if (path.SubAttribute is null) SetAttribute(container, attr, value, kind);
            else SetSubAttribute(container, attr, path.SubAttribute, value);
            return;
        }

        SetFiltered(container, attr, path.ValueFilter, path.SubAttribute, value, kind);
    }

    private static void SetAttribute(JsonObject container, string attr, JsonNode? value, PatchOpKind kind)
    {
        var existing = JsonPath.Get(container, attr);

        if (existing is JsonArray arr)
        {
            var items = value is JsonArray va ? va.Select(v => v?.DeepClone()).ToList() : [value];
            if (kind == PatchOpKind.Replace)
            {
                JsonPath.Set(container, attr, new JsonArray(items.ToArray()));
                return;
            }
            foreach (var item in items)
            {
                if (!arr.Any(e => SameElement(e, item))) arr.Add(item);
            }
            return;
        }

        if (existing is JsonObject existingObj && value is JsonObject valueObj)
        {
            // Both add and replace merge sub-attributes into a complex attribute.
            foreach (var (k, v) in valueObj.ToList())
            {
                JsonPath.Set(existingObj, k, v?.DeepClone());
            }
            return;
        }

        JsonPath.Set(container, attr, value);
    }

    private static void SetSubAttribute(JsonObject container, string attr, string sub, JsonNode? value)
    {
        switch (JsonPath.Get(container, attr))
        {
            case JsonObject obj:
                JsonPath.Set(obj, sub, value);
                break;
            case JsonArray arr when arr.Count > 0:
                foreach (var e in arr.OfType<JsonObject>()) JsonPath.Set(e, sub, value?.DeepClone());
                break;
            default:
                JsonPath.Set(container, attr, new JsonObject { [sub] = value });
                break;
        }
    }

    private static void SetFiltered(JsonObject container, string attr, FilterNode filter, string? sub, JsonNode? value, PatchOpKind kind)
    {
        if (JsonPath.Get(container, attr) is not JsonArray arr)
        {
            arr = [];
            JsonPath.Set(container, attr, arr);
        }

        var matches = arr.OfType<JsonObject>().Where(e => FilterEvaluator.Matches(filter, e)).ToList();
        if (matches.Count == 0)
        {
            // Entra sends e.g. replace emails[type eq "work"].value on a user with no work email yet:
            // create the element from the filter's equality conditions.
            var created = new JsonObject();
            foreach (var (k, v) in EqualityConditions(filter)) created[k] = v?.DeepClone();
            if (sub is not null) created[sub] = value;
            else if (value is JsonObject vo) foreach (var (k, v) in vo.ToList()) JsonPath.Set(created, k, v?.DeepClone());
            arr.Add(created);
            return;
        }

        foreach (var m in matches)
        {
            if (sub is not null)
            {
                JsonPath.Set(m, sub, value?.DeepClone());
            }
            else if (value is JsonObject vo)
            {
                if (kind == PatchOpKind.Replace)
                {
                    var keep = EqualityConditions(filter).ToList();
                    m.Clear();
                    foreach (var (k, v) in keep) m[k] = v?.DeepClone();
                }
                foreach (var (k, v) in vo.ToList()) JsonPath.Set(m, k, v?.DeepClone());
            }
            else
            {
                throw ScimException.InvalidValue($"Value for {attr}[...] must be an object");
            }
        }
    }

    private static void Remove(JsonObject container, string attr, FilterNode? filter, string? sub, JsonNode? value)
    {
        var existing = JsonPath.Get(container, attr);
        if (existing is null) return; // removing what isn't there is a no-op, which keeps retries idempotent

        if (filter is null && sub is null)
        {
            if (existing is JsonArray arr && value is not null)
            {
                // Entra: { op: remove, path: members, value: [ { value: id } ] }
                var toRemove = value is JsonArray va ? va.ToList() : [value];
                foreach (var e in arr.Where(e => toRemove.Any(r => SameElement(e, r))).ToList()) arr.Remove(e);
                if (arr.Count == 0) JsonPath.Remove(container, attr);
                return;
            }
            JsonPath.Remove(container, attr);
            return;
        }

        if (filter is null)
        {
            switch (existing)
            {
                case JsonObject obj: JsonPath.Remove(obj, sub!); break;
                case JsonArray arr: foreach (var e in arr.OfType<JsonObject>()) JsonPath.Remove(e, sub!); break;
            }
            return;
        }

        if (existing is not JsonArray list) return;
        var matched = list.OfType<JsonObject>().Where(e => FilterEvaluator.Matches(filter, e)).ToList();
        if (sub is null)
        {
            foreach (var m in matched) list.Remove(m);
            if (list.Count == 0) JsonPath.Remove(container, attr);
        }
        else
        {
            foreach (var m in matched) JsonPath.Remove(m, sub);
        }
    }

    /// <summary>Two multi-valued elements are the same if their "value" sub-attributes match, else if their JSON matches.</summary>
    private static bool SameElement(JsonNode? a, JsonNode? b)
    {
        if (a is JsonObject ao && b is JsonObject bo)
        {
            var av = JsonPath.Get(ao, "value");
            var bv = JsonPath.Get(bo, "value");
            if (av is not null || bv is not null)
            {
                return av is not null && bv is not null && av.ToJsonString() == bv.ToJsonString();
            }
        }
        return JsonNode.DeepEquals(a, b);
    }

    private static IEnumerable<(string, JsonNode?)> EqualityConditions(FilterNode filter)
    {
        switch (filter)
        {
            case CompareNode { Op: CompareOp.Eq } c when c.Path.SubAttribute is null:
                yield return (c.Path.Attribute, c.Value);
                break;
            case LogicalNode { Op: LogicalOp.And } l:
                foreach (var x in EqualityConditions(l.Left)) yield return x;
                foreach (var x in EqualityConditions(l.Right)) yield return x;
                break;
        }
    }
}
