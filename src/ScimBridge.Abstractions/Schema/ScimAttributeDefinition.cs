namespace ScimBridge;

public enum ScimAttributeType { String, Boolean, Decimal, Integer, DateTime, Binary, Reference, Complex }

public enum ScimMutability { ReadWrite, ReadOnly, Immutable, WriteOnly }

public enum ScimReturned { Default, Always, Never, Request }

public enum ScimUniqueness { None, Server, Global }

/// <summary>One attribute of a SCIM schema (RFC 7643 section 7), as served by /Schemas.</summary>
public sealed record ScimAttributeDefinition(string Name, ScimAttributeType Type = ScimAttributeType.String)
{
    public string? Description { get; init; }
    public bool MultiValued { get; init; }
    public bool Required { get; init; }
    public bool CaseExact { get; init; }
    public ScimMutability Mutability { get; init; } = ScimMutability.ReadWrite;
    public ScimReturned Returned { get; init; } = ScimReturned.Default;
    public ScimUniqueness Uniqueness { get; init; } = ScimUniqueness.None;
    public IReadOnlyList<string>? CanonicalValues { get; init; }
    public IReadOnlyList<string>? ReferenceTypes { get; init; }
    public IReadOnlyList<ScimAttributeDefinition> SubAttributes { get; init; } = [];

    /// <summary>A single-valued string attribute, the usual shape of a custom extension attribute.</summary>
    public static ScimAttributeDefinition String(string name, string? description = null) =>
        new(name) { Description = description };

    public static ScimAttributeDefinition Boolean(string name, string? description = null) =>
        new(name, ScimAttributeType.Boolean) { Description = description };

    public static ScimAttributeDefinition Complex(string name, params ScimAttributeDefinition[] subAttributes) =>
        new(name, ScimAttributeType.Complex) { SubAttributes = subAttributes };

    /// <summary>The sub-attribute with this name (case-insensitive), or null.</summary>
    public ScimAttributeDefinition? SubAttribute(string name) =>
        SubAttributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
