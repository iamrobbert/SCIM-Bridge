using ScimBridge.Connectors.InMemory;
using ScimBridge.TestKit;

namespace ScimBridge.Core.Tests;

public class InMemoryImporterConformanceTests : UserImporterConformanceTests
{
    private readonly InMemoryConnector _connector = new();

    protected override async ValueTask<IUserImporter> CreateUserImporterAsync()
    {
        if ((await _connector.QueryUsersAsync(new ResourceQuery(null), ScimRequestContext.None)).Count == 0)
        {
            await _connector.CreateUserAsync(new ScimUser { UserName = "a@example.com" }, ScimRequestContext.None);
            await _connector.CreateUserAsync(new ScimUser { UserName = "b@example.com", Active = false }, ScimRequestContext.None);
        }
        return _connector;
    }
}
