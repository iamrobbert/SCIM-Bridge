using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using ScimBridge.Core.Filtering;
using ScimBridge.Core.Hosting;
using ScimBridge.Core.Model;

namespace ScimBridge.Core.Endpoints;

/// <summary>Query-string handling shared by the resource endpoints.</summary>
internal sealed class ScimRequest
{
    private static readonly HashSet<string> AlwaysReturned = new(StringComparer.OrdinalIgnoreCase) { "id", "schemas", "meta" };

    private ScimRequest(HttpContext http, string basePath)
    {
        Http = http;
        var q = http.Request.Query;
        Attributes = SplitList(q["attributes"]);
        ExcludedAttributes = SplitList(q["excludedAttributes"]);
        var filter = q["filter"].ToString();
        Filter = string.IsNullOrWhiteSpace(filter) ? null : FilterParser.Parse(filter);
        StartIndex = ParseInt(q["startIndex"], 1, "startIndex");
        Count = q.ContainsKey("count") ? ParseInt(q["count"], 0, "count") : null;
        BaseUrl = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}{basePath.TrimEnd('/')}";
    }

    public HttpContext Http { get; }
    public HashSet<string> Attributes { get; }
    public HashSet<string> ExcludedAttributes { get; }
    public FilterNode? Filter { get; }
    public int StartIndex { get; }
    public int? Count { get; }
    public string BaseUrl { get; }

    public static ScimRequest From(HttpContext http, ScimBridgeOptions options) => new(http, options.BasePath);

    /// <summary>Whether the client wants an attribute, given attributes/excludedAttributes.</summary>
    public bool Wants(string attribute) =>
        Attributes.Count > 0
            ? Attributes.Any(a => a.Equals(attribute, StringComparison.OrdinalIgnoreCase) || a.StartsWith(attribute + ".", StringComparison.OrdinalIgnoreCase))
            : !ExcludedAttributes.Contains(attribute);

    public JsonObject Project(JsonObject resource)
    {
        if (Attributes.Count > 0)
        {
            var keepTop = Attributes.Select(a => AttributePath.Parse(a)).ToList();
            foreach (var key in resource.Select(kv => kv.Key).ToList())
            {
                if (AlwaysReturned.Contains(key)) continue;
                if (!keepTop.Any(p => p.Extension is null ? p.Attribute.Equals(key, StringComparison.OrdinalIgnoreCase) : p.Extension.Equals(key, StringComparison.OrdinalIgnoreCase)))
                {
                    resource.Remove(key);
                }
            }
        }
        foreach (var excluded in ExcludedAttributes)
        {
            if (AlwaysReturned.Contains(excluded)) continue;
            var p = AttributePath.Parse(excluded);
            var container = p.Extension is null ? resource : JsonPath.Get(resource, p.Extension) as JsonObject;
            if (container is null) continue;
            if (p.SubAttribute is null) JsonPath.Remove(container, p.Attribute);
            else if (JsonPath.Get(container, p.Attribute) is JsonObject sub) JsonPath.Remove(sub, p.SubAttribute);
        }
        return resource;
    }

    public ListResponse Page(IEnumerable<JsonObject> matches, int maxResults)
    {
        var all = matches.ToList();
        var count = Math.Clamp(Count ?? maxResults, 0, maxResults);
        var start = Math.Max(StartIndex, 1);
        var page = all.Skip(start - 1).Take(count).Select(r => (JsonNode)Project(r)).ToList();
        return new ListResponse { TotalResults = all.Count, StartIndex = start, ItemsPerPage = page.Count, Resources = page };
    }

    public static async Task<JsonObject> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        try
        {
            var node = await JsonNode.ParseAsync(request.Body, cancellationToken: ct);
            return node as JsonObject ?? throw ScimException.InvalidSyntax("Request body must be a JSON object");
        }
        catch (JsonException ex)
        {
            throw ScimException.InvalidSyntax("Malformed JSON: " + ex.Message);
        }
    }

    /// <summary>
    /// Reads a User or Group body. Attributes some clients send flattened as attribute URNs
    /// (<c>"urn:...:extension:acme:2.0:User:costCode": "x"</c>) are moved into their schema's object
    /// (or to the top level for the core schemas), so connectors see one shape.
    /// </summary>
    public static async Task<JsonObject> ReadResourceAsync(HttpRequest request, CancellationToken ct)
    {
        var body = await ReadBodyAsync(request, ct);
        foreach (var (key, value) in body.ToList())
        {
            if (!ScimUrn.IsAttributeUrn(key)) continue;
            var (schema, attribute) = ScimUrn.SplitAttributeUrn(key);
            body.Remove(key);
            var target = body;
            if (!ScimUrn.IsCoreSchema(schema))
            {
                if (JsonPath.Get(body, schema) is not JsonObject ext)
                {
                    ext = new JsonObject();
                    JsonPath.Set(body, schema, ext);
                }
                target = ext;
            }

            var dot = attribute.IndexOf('.');
            if (dot < 0)
            {
                JsonPath.Set(target, attribute, value);
                continue;
            }
            if (JsonPath.Get(target, attribute[..dot]) is not JsonObject complex)
            {
                complex = new JsonObject();
                JsonPath.Set(target, attribute[..dot], complex);
            }
            JsonPath.Set(complex, attribute[(dot + 1)..], value);
        }
        return body;
    }

    private static HashSet<string> SplitList(string? value) =>
        new((value ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);

    private static int ParseInt(string? value, int fallback, string name)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)
            ? n
            : throw ScimException.InvalidValue($"{name} must be an integer");
    }
}
