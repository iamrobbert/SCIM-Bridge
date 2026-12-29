using System.Text.Json;
using Xunit;

namespace ScimBridge.TestKit;

/// <summary>
/// What an <see cref="IUserImporter"/> must return for Entra's API-driven inbound provisioning to work.
/// Derive from this class in your connector's test project and implement <see cref="CreateUserImporterAsync"/>.
/// The tests only read, but the target must hold at least one user.
/// </summary>
public abstract class UserImporterConformanceTests
{
    /// <summary>Create the connector under test. Call <c>Assert.Skip</c> here when its target isn't available.</summary>
    protected abstract ValueTask<IUserImporter> CreateUserImporterAsync();

    private async Task<List<ScimUser>> Import()
    {
        var importer = await CreateUserImporterAsync();
        var context = new ScimRequestContext("conformance-test", cancellationToken: TestContext.Current.CancellationToken);
        var users = new List<ScimUser>();
        await foreach (var user in importer.ImportUsersAsync(context)) users.Add(user);
        Assert.NotEmpty(users);
        return users;
    }

    [Fact]
    public async Task Import_EveryUserHasAnIdAndIsReturnedOnce()
    {
        var ids = (await Import()).Select(u => u.Id).ToList();
        Assert.All(ids, id => Assert.False(string.IsNullOrWhiteSpace(id)));
        // Entra compares without case.
        Assert.Equal(ids.Count, ids.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task Import_SaysWhetherEachUserIsActive()
    {
        Assert.All(await Import(), u => Assert.NotNull(u.Active));
    }

    [Fact]
    public async Task Import_EmailsAndPhoneNumbersAreOfTypeWork()
    {
        // Entra ignores every other type.
        Assert.All((await Import()).SelectMany(u => (u.Emails ?? []).Concat(u.PhoneNumbers ?? [])), v => Assert.Equal("work", v.Type));
    }

    [Fact]
    public async Task Import_ManagerIsAnObjectWithAValue()
    {
        foreach (var user in await Import())
        {
            if (user.AdditionalAttributes?.TryGetValue(ScimSchemas.EnterpriseUser, out var enterprise) == true
                && enterprise.TryGetProperty("manager", out var manager))
            {
                Assert.Equal(JsonValueKind.Object, manager.ValueKind);
                Assert.False(string.IsNullOrWhiteSpace(manager.GetProperty("value").GetString()));
            }
        }
    }

    [Fact]
    public async Task Import_CanRunAgainWithTheSameResult()
    {
        Assert.Equal((await Import()).Select(u => u.Id).Order(), (await Import()).Select(u => u.Id).Order());
    }
}
