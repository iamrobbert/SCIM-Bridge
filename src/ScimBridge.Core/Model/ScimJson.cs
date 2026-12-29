using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ScimBridge.Core.Model;

public static class ScimJson
{
    /// <summary>
    /// Serializer settings for SCIM payloads: camelCase, case-insensitive on read, nulls left out,
    /// and lenient booleans because Entra sends "True"/"False" as strings in some PATCH requests.
    /// </summary>
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var o = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNameCaseInsensitive = true,
        };
        o.Converters.Add(new LenientBooleanConverter());
        o.Converters.Add(new LenientNullableBooleanConverter());
        o.MakeReadOnly(populateMissingResolver: true);
        return o;
    }

    public static JsonObject ToNode<T>(T value) =>
        JsonSerializer.SerializeToNode(value, Options)!.AsObject();

    public static T FromNode<T>(JsonNode node)
    {
        try
        {
            return node.Deserialize<T>(Options)
                ?? throw ScimException.InvalidSyntax("Request body is empty");
        }
        catch (JsonException ex)
        {
            throw ScimException.InvalidSyntax($"Invalid {typeof(T).Name} body: {ex.Message}");
        }
    }

    internal static bool? ParseBool(JsonNode? node) => node switch
    {
        null => null,
        JsonValue v when v.TryGetValue(out bool b) => b,
        JsonValue v when v.TryGetValue(out string? s) && bool.TryParse(s, out var b) => b,
        _ => null,
    };

    private sealed class LenientBooleanConverter : JsonConverter<bool>
    {
        public override bool Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType switch
            {
                JsonTokenType.True => true,
                JsonTokenType.False => false,
                JsonTokenType.String when bool.TryParse(reader.GetString(), out var b) => b,
                _ => throw new JsonException($"Expected a boolean, got {reader.TokenType}"),
            };

        public override void Write(Utf8JsonWriter writer, bool value, JsonSerializerOptions options) =>
            writer.WriteBooleanValue(value);
    }

    private sealed class LenientNullableBooleanConverter : JsonConverter<bool?>
    {
        public override bool? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            reader.TokenType switch
            {
                JsonTokenType.Null => null,
                JsonTokenType.True => true,
                JsonTokenType.False => false,
                JsonTokenType.String when bool.TryParse(reader.GetString(), out var b) => b,
                _ => throw new JsonException($"Expected a boolean, got {reader.TokenType}"),
            };

        public override void Write(Utf8JsonWriter writer, bool? value, JsonSerializerOptions options)
        {
            if (value is null) writer.WriteNullValue();
            else writer.WriteBooleanValue(value.Value);
        }
    }

    internal static string FormatDate(DateTimeOffset d) => d.ToString("O", CultureInfo.InvariantCulture);
}
