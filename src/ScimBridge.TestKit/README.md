# ScimBridge.TestKit

Conformance tests for SCIM Bridge connectors, built on xUnit v3. They check what Entra ID's provisioning service relies on: matching by `userName` and `displayName`, `409` on duplicate creates, idempotent deletes and membership changes, and the full HTTP provisioning cycle through the real SCIM core.

```csharp
public class MyConnectorUserTests : UserConnectorConformanceTests
{
    protected override ValueTask<IUserConnector> CreateUserConnectorAsync() =>
        ValueTask.FromResult<IUserConnector>(new MyConnector(/* test settings */));
}

public class MyConnectorGroupTests : GroupConnectorConformanceTests
{
    protected override ValueTask<(IUserConnector, IGroupConnector)> CreateConnectorsAsync()
    {
        var c = new MyConnector(/* test settings */);
        return ValueTask.FromResult<(IUserConnector, IGroupConnector)>((c, c));
    }
}

public class MyConnectorEntraTests : EntraProvisioningConformanceTests
{
    protected override void AddConnector(IScimBridgeBuilder builder, IConfiguration configuration) =>
        builder.AddConnector<MyConnector>();
}
```

The tests create uniquely named `scimtest.*` users and `scimtest-*` groups and delete them afterwards, so they can run against a shared test instance of the target. Call `Assert.Skip(...)` in your factory method when the target isn't reachable (for example when its URL isn't set in CI).

Override `StoresExternalId`, `StoresName`, `StoresGroupExternalId` or `SupportsGroups` when the target can't hold that data.
