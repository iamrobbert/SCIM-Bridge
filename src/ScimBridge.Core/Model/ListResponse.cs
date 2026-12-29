using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ScimBridge.Core.Model;

public sealed class ListResponse
{
    public IList<string> Schemas { get; set; } = [ScimSchemas.ListResponse];
    public int TotalResults { get; set; }
    public int StartIndex { get; set; }
    public int ItemsPerPage { get; set; }
    // RFC 7644 spells it with a capital R; the camelCase policy would otherwise emit "resources".
    [JsonPropertyName("Resources")]
    public IList<JsonNode> Resources { get; set; } = [];
}
