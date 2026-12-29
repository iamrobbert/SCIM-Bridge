using Microsoft.Extensions.Options;
using ScimBridge.Connectors.Csv;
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

/// <summary>Runs on the sample file, so that keeps matching the connector.</summary>
public class CsvImporterConformanceTests : UserImporterConformanceTests
{
    protected override ValueTask<IUserImporter> CreateUserImporterAsync() => ValueTask.FromResult<IUserImporter>(
        new CsvConnector(Options.Create(new CsvOptions { Path = Path.Combine(AppContext.BaseDirectory, "users.csv") })));
}
