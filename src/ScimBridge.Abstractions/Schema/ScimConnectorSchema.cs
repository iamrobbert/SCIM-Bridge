namespace ScimBridge;

/// <summary>
/// Implement this on a connector to say which SCIM schemas and attributes it supports. The core serves it
/// from /Schemas and /ResourceTypes. A connector that does not implement it gets <see cref="ScimConnectorSchema.Default"/>.
///
/// This is discovery only: Entra does not read /Schemas, and the core still accepts attributes outside the
/// declared schema (for example custom extension attributes an Entra admin added) and hands them to the
/// connector in <see cref="ScimUser.AdditionalAttributes"/>. The connector decides what to store.
/// </summary>
public interface IScimSchemaSource
{
    ScimConnectorSchema Schema { get; }
}

/// <summary>What a connector supports: the User resource type and, if it has groups, the Group resource type.</summary>
public sealed record ScimConnectorSchema(ScimResourceSchema User, ScimResourceSchema Group)
{
    /// <summary>The full RFC 7643 schemas: core User with the enterprise extension, and core Group.</summary>
    public static ScimConnectorSchema Default { get; } = new(
        new ScimResourceSchema(ScimStandardSchemas.User, ScimStandardSchemas.EnterpriseUser),
        new ScimResourceSchema(ScimStandardSchemas.Group));
}
