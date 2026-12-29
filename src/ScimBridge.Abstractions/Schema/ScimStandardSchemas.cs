namespace ScimBridge;

/// <summary>The RFC 7643 schemas: core User, core Group and the enterprise User extension.</summary>
public static class ScimStandardSchemas
{
    public static ScimSchemaDefinition User { get; } = new(ScimSchemas.User, "User", "User Account",
    [
        new("userName") { Required = true, Uniqueness = ScimUniqueness.Server, Description = "Unique identifier for the user, typically used to sign in." },
        Complex("name", "The components of the user's real name.",
            Str("formatted"), Str("familyName"), Str("givenName"), Str("middleName"), Str("honorificPrefix"), Str("honorificSuffix")),
        Str("displayName"),
        Str("nickName"),
        new("profileUrl", ScimAttributeType.Reference) { ReferenceTypes = ["external"] },
        Str("title"),
        Str("userType"),
        Str("preferredLanguage"),
        Str("locale"),
        Str("timezone"),
        new("active", ScimAttributeType.Boolean),
        new("password") { Mutability = ScimMutability.WriteOnly, Returned = ScimReturned.Never },
        MultiValued("emails", ["work", "home", "other"]),
        MultiValued("phoneNumbers", ["work", "home", "mobile", "fax", "pager", "other"]),
        MultiValued("ims", ["aim", "gtalk", "icq", "xmpp", "msn", "skype", "qq", "yahoo"]),
        MultiValued("photos", ["photo", "thumbnail"], ScimAttributeType.Reference),
        new("addresses", ScimAttributeType.Complex)
        {
            MultiValued = true,
            SubAttributes =
            [
                Str("formatted"), Str("streetAddress"), Str("locality"), Str("region"), Str("postalCode"), Str("country"),
                new("type") { CanonicalValues = ["work", "home", "other"] },
                new("primary", ScimAttributeType.Boolean),
            ],
        },
        MultiValued("groups", ["direct", "indirect"], mutability: ScimMutability.ReadOnly),
        MultiValued("entitlements", null),
        MultiValued("roles", null),
        MultiValued("x509Certificates", null, ScimAttributeType.Binary),
        new("externalId") { CaseExact = true },
    ]);

    public static ScimSchemaDefinition EnterpriseUser { get; } = new(ScimSchemas.EnterpriseUser, "EnterpriseUser", "Enterprise User",
    [
        Str("employeeNumber"),
        Str("costCenter"),
        Str("organization"),
        Str("division"),
        Str("department"),
        Complex("manager", "The user's manager.",
            new("value") { Description = "The id of the manager's SCIM User." },
            new("$ref", ScimAttributeType.Reference) { ReferenceTypes = ["User"] },
            new("displayName") { Mutability = ScimMutability.ReadOnly }),
    ]);

    public static ScimSchemaDefinition Group { get; } = new(ScimSchemas.Group, "Group", "Group",
    [
        new("displayName") { Required = true },
        new("members", ScimAttributeType.Complex)
        {
            MultiValued = true,
            SubAttributes =
            [
                new("value") { Mutability = ScimMutability.Immutable },
                new("$ref", ScimAttributeType.Reference) { Mutability = ScimMutability.Immutable, ReferenceTypes = ["User", "Group"] },
                new("display") { Mutability = ScimMutability.Immutable },
                new("type") { Mutability = ScimMutability.Immutable, CanonicalValues = ["User", "Group"] },
            ],
        },
        new("externalId") { CaseExact = true },
    ]);

    /// <summary>The standard definition of a schema by URN, or null for a custom one.</summary>
    public static ScimSchemaDefinition? Find(string urn) =>
        new[] { User, EnterpriseUser, Group }.FirstOrDefault(s => s.Id.Equals(urn, StringComparison.OrdinalIgnoreCase));

    private static ScimAttributeDefinition Str(string name) => new(name);

    private static ScimAttributeDefinition Complex(string name, string description, params ScimAttributeDefinition[] sub) =>
        new(name, ScimAttributeType.Complex) { Description = description, SubAttributes = sub };

    private static ScimAttributeDefinition MultiValued(string name, string[]? types, ScimAttributeType valueType = ScimAttributeType.String,
        ScimMutability mutability = ScimMutability.ReadWrite) => new(name, ScimAttributeType.Complex)
    {
        MultiValued = true,
        Mutability = mutability,
        SubAttributes =
        [
            new("value", valueType) { Mutability = mutability },
            new("display") { Mutability = mutability },
            new("type") { Mutability = mutability, CanonicalValues = types },
            new("primary", ScimAttributeType.Boolean) { Mutability = mutability },
        ],
    };
}
