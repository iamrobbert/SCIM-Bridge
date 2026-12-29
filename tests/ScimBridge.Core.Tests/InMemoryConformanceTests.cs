using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ScimBridge.Connectors.InMemory;
using ScimBridge.TestKit;

namespace ScimBridge.Core.Tests;

// The reference connector must pass the same conformance suite every connector runs.

public class InMemoryUserConformanceTests : UserConnectorConformanceTests
{
    protected override ValueTask<IUserConnector> CreateUserConnectorAsync() =>
        ValueTask.FromResult<IUserConnector>(new InMemoryConnector());
}

public class InMemoryGroupConformanceTests : GroupConnectorConformanceTests
{
    protected override ValueTask<(IUserConnector Users, IGroupConnector Groups)> CreateConnectorsAsync()
    {
        var connector = new InMemoryConnector();
        return ValueTask.FromResult<(IUserConnector, IGroupConnector)>((connector, connector));
    }
}

public class InMemoryEntraConformanceTests : EntraProvisioningConformanceTests
{
    // Singleton only because this connector keeps its data in memory; real connectors are stateless.
    protected override void AddConnector(IScimBridgeBuilder builder, IConfiguration configuration) =>
        builder.AddConnector<InMemoryConnector>(ServiceLifetime.Singleton);
}
