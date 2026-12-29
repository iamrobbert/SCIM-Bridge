using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ScimBridge.Core.Hosting;
using ScimBridge.Core.Model;

namespace ScimBridge.Core.Endpoints;

/// <summary>ServiceProviderConfig, ResourceTypes and Schemas (RFC 7644 section 4).</summary>
internal static class DiscoveryEndpoints
{
    public static void Map(IEndpointRouteBuilder group)
    {
        group.MapGet("/ServiceProviderConfig", ServiceProviderConfig);
        group.MapGet("/ResourceTypes", ResourceTypes);
        group.MapGet("/ResourceTypes/{name}", ResourceType);
        group.MapGet("/Schemas", Schemas);
        group.MapGet("/Schemas/{id}", Schema);
    }

    private static IResult ServiceProviderConfig(HttpContext http, IOptions<ScimBridgeOptions> options) =>
        ScimResults.Json(new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.ServiceProviderConfig),
            ["patch"] = new JsonObject { ["supported"] = true },
            ["bulk"] = new JsonObject { ["supported"] = false, ["maxOperations"] = 0, ["maxPayloadSize"] = 0 },
            ["filter"] = new JsonObject { ["supported"] = true, ["maxResults"] = options.Value.MaxResults },
            ["changePassword"] = new JsonObject { ["supported"] = false },
            ["sort"] = new JsonObject { ["supported"] = false },
            ["etag"] = new JsonObject { ["supported"] = false },
            ["authenticationSchemes"] = new JsonArray(new JsonObject
            {
                ["type"] = "oauthbearertoken",
                ["name"] = "OAuth Bearer Token",
                ["description"] = "Bearer token: a shared secret or an Entra-issued JWT.",
                ["primary"] = true,
            }),
            ["meta"] = new JsonObject { ["resourceType"] = "ServiceProviderConfig", ["location"] = Base(http, options) + "/ServiceProviderConfig" },
        });

    private static IResult ResourceTypes(HttpContext http, IOptions<ScimBridgeOptions> options)
    {
        var types = AvailableTypes(http, options).ToList();
        return ScimResults.Json(new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.ListResponse),
            ["totalResults"] = types.Count,
            ["startIndex"] = 1,
            ["itemsPerPage"] = types.Count,
            ["Resources"] = new JsonArray(types.ToArray<JsonNode?>()),
        });
    }

    private static IResult ResourceType(string name, HttpContext http, IOptions<ScimBridgeOptions> options) =>
        ScimResults.Json(AvailableTypes(http, options).FirstOrDefault(t => string.Equals((string?)t["id"], name, StringComparison.OrdinalIgnoreCase))
            ?? throw ScimException.NotFound("ResourceType", name));

    private static IResult Schemas(HttpContext http, IOptions<ScimBridgeOptions> options)
    {
        var schemas = AvailableSchemas(http, options).ToList();
        return ScimResults.Json(new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.ListResponse),
            ["totalResults"] = schemas.Count,
            ["startIndex"] = 1,
            ["itemsPerPage"] = schemas.Count,
            ["Resources"] = new JsonArray(schemas.ToArray<JsonNode?>()),
        });
    }

    private static IResult Schema(string id, HttpContext http, IOptions<ScimBridgeOptions> options) =>
        ScimResults.Json(AvailableSchemas(http, options).FirstOrDefault(s => string.Equals((string?)s["id"], id, StringComparison.OrdinalIgnoreCase))
            ?? throw ScimException.NotFound("Schema", id));

    private static bool HasGroups(HttpContext http) => http.RequestServices.GetService<ScimConnectorRegistration>()?.SupportsGroups == true;

    /// <summary>What the connector declares through <see cref="IScimSchemaSource"/>, else the RFC 7643 defaults.</summary>
    internal static ScimConnectorSchema ConnectorSchema(HttpContext http) =>
        (http.RequestServices.GetService<IUserConnector>() as IScimSchemaSource)?.Schema ?? ScimConnectorSchema.Default;

    private static string Base(HttpContext http, IOptions<ScimBridgeOptions> options) =>
        $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}{options.Value.BasePath.TrimEnd('/')}";

    private static IEnumerable<JsonObject> AvailableTypes(HttpContext http, IOptions<ScimBridgeOptions> options)
    {
        var b = Base(http, options);
        var schema = ConnectorSchema(http);
        yield return ResourceTypeDoc(b, "User", "/Users", schema.User);
        if (HasGroups(http))
        {
            yield return ResourceTypeDoc(b, "Group", "/Groups", schema.Group);
        }
    }

    private static JsonObject ResourceTypeDoc(string baseUrl, string name, string endpoint, ScimResourceSchema resource)
    {
        var doc = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.ResourceType),
            ["id"] = name,
            ["name"] = name,
            ["endpoint"] = endpoint,
            ["schema"] = resource.Schema.Id,
        };
        if (resource.Extensions.Count > 0)
        {
            doc["schemaExtensions"] = new JsonArray(resource.Extensions
                .Select(e => (JsonNode?)new JsonObject { ["schema"] = e.Schema.Id, ["required"] = e.Required }).ToArray());
        }
        doc["meta"] = new JsonObject { ["resourceType"] = "ResourceType", ["location"] = $"{baseUrl}/ResourceTypes/{name}" };
        return doc;
    }

    private static IEnumerable<JsonObject> AvailableSchemas(HttpContext http, IOptions<ScimBridgeOptions> options)
    {
        var b = Base(http, options);
        var schema = ConnectorSchema(http);
        var all = schema.User.AllSchemas;
        if (HasGroups(http)) all = all.Concat(schema.Group.AllSchemas);
        return all.DistinctBy(s => s.Id, StringComparer.OrdinalIgnoreCase).Select(s => SchemaDoc(b, s));
    }

    private static JsonObject SchemaDoc(string baseUrl, ScimSchemaDefinition schema)
    {
        var doc = new JsonObject
        {
            ["schemas"] = new JsonArray(ScimSchemas.Schema),
            ["id"] = schema.Id,
            ["name"] = schema.Name,
        };
        if (schema.Description is not null) doc["description"] = schema.Description;
        doc["attributes"] = new JsonArray(schema.Attributes.Select(a => (JsonNode?)AttributeDoc(a)).ToArray());
        doc["meta"] = new JsonObject { ["resourceType"] = "Schema", ["location"] = $"{baseUrl}/Schemas/{schema.Id}" };
        return doc;
    }

    private static JsonObject AttributeDoc(ScimAttributeDefinition a)
    {
        var doc = new JsonObject
        {
            ["name"] = a.Name,
            ["type"] = Camel(a.Type.ToString()),
            ["multiValued"] = a.MultiValued,
        };
        if (a.Description is not null) doc["description"] = a.Description;
        doc["required"] = a.Required;
        if (a.Type is not (ScimAttributeType.Complex or ScimAttributeType.Boolean)) doc["caseExact"] = a.CaseExact;
        if (a.CanonicalValues is { Count: > 0 } cv) doc["canonicalValues"] = new JsonArray(cv.Select(v => (JsonNode?)v).ToArray());
        if (a.ReferenceTypes is { Count: > 0 } rt) doc["referenceTypes"] = new JsonArray(rt.Select(v => (JsonNode?)v).ToArray());
        doc["mutability"] = Camel(a.Mutability.ToString());
        doc["returned"] = Camel(a.Returned.ToString());
        if (a.Type is not (ScimAttributeType.Complex or ScimAttributeType.Boolean)) doc["uniqueness"] = Camel(a.Uniqueness.ToString());
        if (a.SubAttributes.Count > 0)
        {
            doc["subAttributes"] = new JsonArray(a.SubAttributes.Select(s => (JsonNode?)AttributeDoc(s)).ToArray());
        }
        return doc;
    }

    // RFC 7643 spells these dateTime, readWrite, writeOnly etc.
    private static string Camel(string s) => char.ToLowerInvariant(s[0]) + s[1..];
}
