using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace ScimBridge.Core.Filtering;

/// <summary>
/// Evaluates a filter against a SCIM resource in JSON form. The core uses this to apply the exact
/// filter semantics after a connector returns candidates, so connectors only have to narrow results
/// and never have to implement the filter grammar.
/// </summary>
public static class FilterEvaluator
{
    // Per RFC 7643 these are caseExact; every other string attribute the core serves is not.
    private static readonly HashSet<string> CaseExact = new(StringComparer.OrdinalIgnoreCase) { "id", "externalId", "$ref" };

    public static bool Matches(FilterNode filter, JsonObject resource) => filter switch
    {
        LogicalNode { Op: LogicalOp.And } l => Matches(l.Left, resource) && Matches(l.Right, resource),
        LogicalNode { Op: LogicalOp.Or } l => Matches(l.Left, resource) || Matches(l.Right, resource),
        NotNode n => !Matches(n.Inner, resource),
        ValuePathNode vp => MatchesValuePath(vp, resource),
        CompareNode c => MatchesCompare(c, resource),
        _ => false,
    };

    private static bool MatchesValuePath(ValuePathNode vp, JsonObject resource)
    {
        var container = JsonPath.Container(resource, vp.Path, create: false);
        var node = container is null ? null : JsonPath.Get(container, vp.Path.Attribute);
        return node switch
        {
            JsonArray arr => arr.OfType<JsonObject>().Any(e => Matches(vp.Filter, e)),
            JsonObject obj => Matches(vp.Filter, obj),
            _ => false,
        };
    }

    private static bool MatchesCompare(CompareNode c, JsonObject resource)
    {
        var values = Resolve(resource, c.Path).ToList();
        if (c.Op == CompareOp.Pr)
        {
            return values.Any(v => v is not null
                && !(v is JsonValue jv && jv.TryGetValue(out string? s) && s.Length == 0)
                && !(v is JsonArray a && a.Count == 0));
        }

        var attrName = c.Path.SubAttribute ?? c.Path.Attribute;
        return values.Any(v => Compare(v, c.Op, c.Value, CaseExact.Contains(attrName)));
    }

    /// <summary>Resolves an attribute path to its values, flattening multi-valued attributes.</summary>
    private static IEnumerable<JsonNode?> Resolve(JsonObject resource, AttributePath path)
    {
        var container = JsonPath.Container(resource, path, create: false);
        if (container is null) yield break;
        var node = JsonPath.Get(container, path.Attribute);

        if (path.SubAttribute is null)
        {
            if (node is JsonArray arr)
            {
                // A filter on a multi-valued attribute without sub-attribute compares the "value" sub-attribute.
                foreach (var e in arr)
                {
                    yield return e is JsonObject o ? JsonPath.Get(o, "value") : e;
                }
            }
            else
            {
                yield return node;
            }
            yield break;
        }

        var items = node switch
        {
            JsonArray arr => arr.OfType<JsonObject>(),
            JsonObject obj => [obj],
            _ => [],
        };
        foreach (var item in items)
        {
            yield return JsonPath.Get(item, path.SubAttribute);
        }
    }

    private static bool Compare(JsonNode? actual, CompareOp op, JsonNode? expected, bool caseExact)
    {
        if (actual is null || expected is null)
        {
            return op switch
            {
                CompareOp.Eq => actual is null && expected is null,
                CompareOp.Ne => !(actual is null && expected is null),
                _ => false,
            };
        }

        if (actual is not JsonValue av || expected is not JsonValue ev) return false;

        // Booleans
        if (av.GetValueKind() is JsonValueKind.True or JsonValueKind.False || ev.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
        {
            var a = Model.ScimJson.ParseBool(av);
            var e = Model.ScimJson.ParseBool(ev);
            if (a is null || e is null) return false;
            return op switch { CompareOp.Eq => a == e, CompareOp.Ne => a != e, _ => false };
        }

        // Numbers
        if (av.GetValueKind() == JsonValueKind.Number && ev.GetValueKind() == JsonValueKind.Number)
        {
            var a = av.GetValue<decimal>();
            var e = ev.GetValue<decimal>();
            return CompareOrdered(a.CompareTo(e), op);
        }

        var astr = av.GetValueKind() == JsonValueKind.String ? av.GetValue<string>() : av.ToJsonString();
        var estr = ev.GetValueKind() == JsonValueKind.String ? ev.GetValue<string>() : ev.ToJsonString();

        // Dates compare chronologically.
        if (op is CompareOp.Gt or CompareOp.Ge or CompareOp.Lt or CompareOp.Le
            && DateTimeOffset.TryParse(astr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var ad)
            && DateTimeOffset.TryParse(estr, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var ed))
        {
            return CompareOrdered(ad.CompareTo(ed), op);
        }

        var cmp = caseExact ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return op switch
        {
            CompareOp.Eq => string.Equals(astr, estr, cmp),
            CompareOp.Ne => !string.Equals(astr, estr, cmp),
            CompareOp.Co => astr.Contains(estr, cmp),
            CompareOp.Sw => astr.StartsWith(estr, cmp),
            CompareOp.Ew => astr.EndsWith(estr, cmp),
            _ => CompareOrdered(string.Compare(astr, estr, cmp), op),
        };
    }

    private static bool CompareOrdered(int c, CompareOp op) => op switch
    {
        CompareOp.Eq => c == 0,
        CompareOp.Ne => c != 0,
        CompareOp.Gt => c > 0,
        CompareOp.Ge => c >= 0,
        CompareOp.Lt => c < 0,
        CompareOp.Le => c <= 0,
        _ => false,
    };
}
