using Microsoft.Extensions.DependencyInjection;

namespace ScimBridge;

/// <summary>Returned by <see cref="ScimBridgeServiceCollectionExtensions.AddScimBridge"/> to add a connector.</summary>
public interface IScimBridgeBuilder
{
    IServiceCollection Services { get; }
}

internal sealed class ScimBridgeBuilder(IServiceCollection services) : IScimBridgeBuilder
{
    public IServiceCollection Services { get; } = services;
}

/// <summary>What the registered connector supports; decides which endpoints <c>MapScim</c> serves.</summary>
internal sealed class ScimConnectorRegistration
{
    public Type? ConnectorType { get; set; }
    public bool SupportsUsers { get; set; }
    public bool SupportsGroups { get; set; }
    public bool SupportsImport { get; set; }

    /// <summary>Whether a SCIM authentication method is configured, or anonymous access is allowed.</summary>
    public bool HasAuthentication { get; set; }
}
