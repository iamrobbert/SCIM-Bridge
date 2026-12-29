using System.Net;
using ScimBridge.Core.Filtering;
using Xunit;

namespace ScimBridge.TestKit;

/// <summary>
/// The behaviour every <see cref="IUserConnector"/> must have for Entra provisioning to work.
/// Derive from this class in your connector's test project and implement <see cref="CreateUserConnectorAsync"/>.
/// Everything the tests create is deleted afterwards, so they can run against a real test instance.
/// </summary>
public abstract class UserConnectorConformanceTests : IAsyncLifetime
{
    private readonly List<string> _created = [];
    private IUserConnector? _connector;

    /// <summary>Create the connector under test. Call <c>Assert.Skip</c> here when its target isn't available.</summary>
    protected abstract ValueTask<IUserConnector> CreateUserConnectorAsync();

    /// <summary>False if the target has nowhere to keep Entra's externalId.</summary>
    protected virtual bool StoresExternalId => true;

    /// <summary>False if the target has no given name and family name.</summary>
    protected virtual bool StoresName => true;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The context for connector calls: the test's cancellation token and a fixed correlation id.</summary>
    protected static ScimRequestContext Ctx => new("conformance-test", cancellationToken: Ct);

    protected async ValueTask<IUserConnector> Users() => _connector ??= await CreateUserConnectorAsync();

    public virtual ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public virtual async ValueTask DisposeAsync()
    {
        if (_connector is null) return;
        foreach (var id in _created)
        {
            try { await _connector.DeleteUserAsync(id, ScimRequestContext.None); }
            catch { /* best effort cleanup */ }
        }
        GC.SuppressFinalize(this);
    }

    protected static ScimUser NewUser(string? userName = null, bool active = true)
    {
        var name = userName ?? TestNames.UserName();
        return new ScimUser
        {
            UserName = name,
            ExternalId = Guid.NewGuid().ToString(),
            DisplayName = "Conformance Test",
            Name = new ScimName { GivenName = "Conformance", FamilyName = "Test" },
            Emails = [new ScimMultiValued { Value = name, Type = "work", Primary = true }],
            Active = active,
        };
    }

    protected async Task<ScimUser> Create(ScimUser? user = null)
    {
        var created = await (await Users()).CreateUserAsync(user ?? NewUser(), Ctx);
        Assert.False(string.IsNullOrEmpty(created.Id), "CreateUserAsync must return the target's id");
        _created.Add(created.Id!);
        return created;
    }

    private static ResourceQuery Query(string filter) => new(FilterParser.Parse(filter), IncludeMembers: false);

    [Fact]
    public async Task Create_ReturnsTargetIdAndUserName()
    {
        var input = NewUser();
        var created = await Create(input);
        Assert.Equal(input.UserName, created.UserName, ignoreCase: true);
    }

    [Fact]
    public async Task Get_ReturnsTheCreatedUser()
    {
        var input = NewUser();
        var created = await Create(input);

        var user = await (await Users()).GetUserAsync(created.Id!, Ctx);

        Assert.NotNull(user);
        Assert.Equal(created.Id, user.Id);
        Assert.Equal(input.UserName, user.UserName, ignoreCase: true);
        Assert.Equal(input.DisplayName, user.DisplayName);
        Assert.Equal(input.PrimaryEmail, user.PrimaryEmail, ignoreCase: true);
        Assert.NotEqual(false, user.Active);
        if (StoresExternalId) Assert.Equal(input.ExternalId, user.ExternalId);
        if (StoresName)
        {
            Assert.Equal("Conformance", user.Name?.GivenName);
            Assert.Equal("Test", user.Name?.FamilyName);
        }
    }

    [Fact]
    public async Task Get_UnknownId_ReturnsNull()
    {
        var user = await (await Users()).GetUserAsync(Guid.NewGuid().ToString(), Ctx);
        Assert.Null(user);
    }

    [Fact]
    public async Task Query_ByUserName_FindsTheUser()
    {
        // Entra's first call for every user: GET /Users?filter=userName eq "..."
        var created = await Create();
        var found = await (await Users()).QueryUsersAsync(Query($"userName eq \"{created.UserName}\""), Ctx);
        Assert.Contains(found, u => u.Id == created.Id);
    }

    [Fact]
    public async Task Query_ByUnknownUserName_FindsNoMatch()
    {
        var userName = TestNames.UserName();
        var found = await (await Users()).QueryUsersAsync(Query($"userName eq \"{userName}\""), Ctx);
        Assert.DoesNotContain(found, u => string.Equals(u.UserName, userName, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Create_ExistingUserName_ThrowsUniqueness()
    {
        // Entra retries creates; a duplicate must be a 409 so Entra switches to matching and updating.
        var created = await Create();
        var ex = await Assert.ThrowsAsync<ScimException>(() => Create(NewUser(created.UserName)));
        Assert.Equal(HttpStatusCode.Conflict, ex.Status);
    }

    [Fact]
    public async Task Create_InactiveUser_IsInactive()
    {
        var created = await Create(NewUser(active: false));
        var user = await (await Users()).GetUserAsync(created.Id!, Ctx);
        Assert.False(user!.Active);
    }

    [Fact]
    public async Task Update_AppliesChanges()
    {
        var connector = await Users();
        var created = await Create();
        var current = (await connector.GetUserAsync(created.Id!, Ctx))!;

        var desired = (await connector.GetUserAsync(created.Id!, Ctx))!;
        desired.DisplayName = "Conformance Renamed";
        desired.Active = false;
        await connector.UpdateUserAsync(created.Id!, current, desired, Ctx);

        var user = (await connector.GetUserAsync(created.Id!, Ctx))!;
        Assert.Equal("Conformance Renamed", user.DisplayName);
        Assert.False(user.Active);

        // And back: Entra re-enables users.
        var again = (await connector.GetUserAsync(created.Id!, Ctx))!;
        again.Active = true;
        await connector.UpdateUserAsync(created.Id!, user, again, Ctx);
        Assert.NotEqual(false, (await connector.GetUserAsync(created.Id!, Ctx))!.Active);
    }

    [Fact]
    public async Task Update_WithoutChanges_KeepsTheUser()
    {
        var connector = await Users();
        var created = await Create();
        var current = (await connector.GetUserAsync(created.Id!, Ctx))!;
        var same = (await connector.GetUserAsync(created.Id!, Ctx))!;

        var result = await connector.UpdateUserAsync(created.Id!, current, same, Ctx);

        Assert.Equal(current.UserName, result.UserName);
        Assert.Equal(current.DisplayName, result.DisplayName);
    }

    [Fact]
    public async Task Delete_RemovesTheUser_AndIsIdempotent()
    {
        var connector = await Users();
        var created = await Create();

        await connector.DeleteUserAsync(created.Id!, Ctx);
        await connector.DeleteUserAsync(created.Id!, Ctx); // Entra retries deletes

        Assert.Null(await connector.GetUserAsync(created.Id!, Ctx));
    }
}
