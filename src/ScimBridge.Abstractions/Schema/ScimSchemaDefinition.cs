namespace ScimBridge;

/// <summary>
/// A SCIM schema (RFC 7643 section 7): its URN and attributes. Start from one of <see cref="ScimStandardSchemas"/>
/// and narrow it with <see cref="Only"/> or <see cref="Without"/>, or build a custom extension with <see cref="Extension"/>.
/// </summary>
public sealed record ScimSchemaDefinition(string Id, string Name, string? Description, IReadOnlyList<ScimAttributeDefinition> Attributes)
{
    /// <summary>A custom schema extension, for example one an Entra admin added attributes to.</summary>
    public static ScimSchemaDefinition Extension(string urn, params ScimAttributeDefinition[] attributes) =>
        new(urn, ScimUrn.ShortName(urn), null, attributes);

    /// <summary>The attribute with this name (case-insensitive), or null.</summary>
    public ScimAttributeDefinition? Attribute(string name) =>
        Attributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Keeps only the listed attributes, in this schema's order. <c>"name.givenName"</c> keeps <c>name</c> with only
    /// that sub-attribute; <c>"name"</c> keeps all of it. Throws for a name the schema does not have, to catch typos.
    /// </summary>
    public ScimSchemaDefinition Only(params string[] attributes)
    {
        var wanted = Group(attributes);
        var kept = new List<ScimAttributeDefinition>();
        foreach (var a in Attributes)
        {
            if (!wanted.Remove(a.Name, out var subs)) continue;
            kept.Add(subs.Count == 0 ? a : a with { SubAttributes = a.SubAttributes.Where(s => subs.Contains(s.Name)).ToList() });
            var unknown = subs.Where(s => a.SubAttribute(s) is null).ToList();
            if (unknown.Count > 0) throw new ArgumentException($"{Id}: {a.Name} has no sub-attribute {string.Join(", ", unknown)}");
        }
        if (wanted.Count > 0) throw new ArgumentException($"{Id} has no attribute {string.Join(", ", wanted.Keys)}");
        return this with { Attributes = kept };
    }

    /// <summary>Drops the listed attributes (or sub-attributes, as <c>"name.middleName"</c>).</summary>
    public ScimSchemaDefinition Without(params string[] attributes)
    {
        var unwanted = Group(attributes);
        var kept = new List<ScimAttributeDefinition>();
        foreach (var a in Attributes)
        {
            if (!unwanted.TryGetValue(a.Name, out var subs)) kept.Add(a);
            else if (subs.Count > 0) kept.Add(a with { SubAttributes = a.SubAttributes.Where(s => !subs.Contains(s.Name)).ToList() });
        }
        return this with { Attributes = kept };
    }

    /// <summary>Adds attributes, replacing any with the same name.</summary>
    public ScimSchemaDefinition With(params ScimAttributeDefinition[] attributes)
    {
        var names = new HashSet<string>(attributes.Select(a => a.Name), StringComparer.OrdinalIgnoreCase);
        return this with { Attributes = [.. Attributes.Where(a => !names.Contains(a.Name)), .. attributes] };
    }

    private static Dictionary<string, HashSet<string>> Group(IEnumerable<string> paths)
    {
        var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var dot = path.IndexOf('.');
            var attr = dot < 0 ? path : path[..dot];
            if (!result.TryGetValue(attr, out var subs))
            {
                result[attr] = subs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            }
            if (dot >= 0) subs.Add(path[(dot + 1)..]);
        }
        return result;
    }
}

/// <summary>A schema extension on a resource type, for example the enterprise extension on User.</summary>
public sealed record ScimSchemaExtension(ScimSchemaDefinition Schema, bool Required = false);

/// <summary>A resource type's core schema plus the extensions it supports.</summary>
public sealed record ScimResourceSchema(ScimSchemaDefinition Schema, IReadOnlyList<ScimSchemaExtension> Extensions)
{
    public ScimResourceSchema(ScimSchemaDefinition schema, params ScimSchemaDefinition[] extensions)
        : this(schema, extensions.Select(e => new ScimSchemaExtension(e)).ToList())
    {
    }

    /// <summary>All schemas of this resource type: the core one first, then the extensions.</summary>
    public IEnumerable<ScimSchemaDefinition> AllSchemas => Extensions.Select(e => e.Schema).Prepend(Schema);
}
