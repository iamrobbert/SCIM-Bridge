using System.Text.Json.Nodes;
using ScimBridge.Core.Model;

namespace ScimBridge.Core.Inbound;

/// <summary>Builds the SCIM bulk request Entra's bulkUpload endpoint takes.</summary>
internal static class BulkRequest
{
    /// <summary>The most users Entra accepts in one request.</summary>
    public const int MaxOperations = 50;

    public static JsonObject Create(IEnumerable<ScimUser> users) => new()
    {
        ["schemas"] = new JsonArray(ScimSchemas.BulkRequest),
        // Always POST: Entra matches each user itself and decides between create, update, enable and disable.
        ["Operations"] = new JsonArray(users.Select(u => (JsonNode?)new JsonObject
        {
            ["method"] = "POST",
            ["bulkId"] = Guid.NewGuid().ToString(),
            ["path"] = "/Users",
            ["data"] = ToData(u),
        }).ToArray()),
        ["failOnErrors"] = null,
    };

    internal static JsonObject ToData(ScimUser user)
    {
        var data = ScimJson.ToNode(user);

        // On the SCIM side Id is the target's id and ExternalId is Entra's. Seen from Entra it is the other way round.
        data["externalId"] = user.Id;
        foreach (var name in (string[])["id", "groups", "meta", "password", "roles"]) data.Remove(name);
        if (string.IsNullOrWhiteSpace(user.UserName)) data.Remove("userName");

        var extensions = (user.AdditionalAttributes?.Keys ?? Enumerable.Empty<string>())
            .Where(k => k.StartsWith("urn:", StringComparison.OrdinalIgnoreCase));
        data["schemas"] = new JsonArray(new[] { ScimSchemas.User }.Concat(user.Schemas).Concat(extensions)
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(s => (JsonNode?)s).ToArray());
        return data;
    }
}
