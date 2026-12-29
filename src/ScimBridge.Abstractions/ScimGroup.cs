using System.Text.Json;
using System.Text.Json.Serialization;

namespace ScimBridge;

public sealed class ScimGroup
{
    public IList<string> Schemas { get; set; } = [ScimSchemas.Group];

    public string? Id { get; set; }

    public string? ExternalId { get; set; }

    public string DisplayName { get; set; } = "";

    /// <summary>Null when members were not requested or not loaded.</summary>
    public IList<ScimReference>? Members { get; set; }

    public ScimMeta? Meta { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? AdditionalAttributes { get; set; }
}
