using System.Text.Json.Nodes;

namespace ScimBridge.Core.Patching;

public sealed class PatchRequest
{
    public IList<string> Schemas { get; set; } = [];
    public IList<PatchOperation> Operations { get; set; } = [];
}

public sealed class PatchOperation
{
    /// <summary>add, remove or replace. Entra capitalises these ("Add"), so compare case-insensitively.</summary>
    public string Op { get; set; } = "";
    public string? Path { get; set; }
    public JsonNode? Value { get; set; }

    internal PatchOpKind Kind => Op.ToLowerInvariant() switch
    {
        "add" => PatchOpKind.Add,
        "replace" => PatchOpKind.Replace,
        "remove" => PatchOpKind.Remove,
        _ => throw ScimException.InvalidSyntax($"Unknown PATCH op '{Op}'"),
    };
}

internal enum PatchOpKind { Add, Replace, Remove }
