using ScimBridge.Core.Filtering;
using Xunit;

namespace ScimBridge.TestKit;

/// <summary>
/// The behaviour every <see cref="IGroupConnector"/> must have for Entra provisioning to work.
/// Everything the tests create is deleted afterwards.
/// </summary>
public abstract class GroupConnectorConformanceTests : IAsyncLifetime
{
    private readonly List<string> _users = [];
    private readonly List<string> _groups = [];
    private (IUserConnector Users, IGroupConnector Groups)? _connectors;

    /// <summary>Create the connector under test (usually one object implementing both). Call <c>Assert.Skip</c> when unavailable.</summary>
    protected abstract ValueTask<(IUserConnector Users, IGroupConnector Groups)> CreateConnectorsAsync();

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The context for connector calls: the test's cancellation token and a fixed correlation id.</summary>
    protected static ScimRequestContext Ctx => new("conformance-test", cancellationToken: Ct);

    protected async ValueTask<IGroupConnector> Groups() => (_connectors ??= await CreateConnectorsAsync()).Groups;

    protected async ValueTask<IUserConnector> Users() => (_connectors ??= await CreateConnectorsAsync()).Users;

    public virtual ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public virtual async ValueTask DisposeAsync()
    {
        if (_connectors is not { } c) return;
        foreach (var id in _groups)
        {
            try { await c.Groups.DeleteGroupAsync(id, ScimRequestContext.None); } catch { /* best effort */ }
        }
        foreach (var id in _users)
        {
            try { await c.Users.DeleteUserAsync(id, ScimRequestContext.None); } catch { /* best effort */ }
        }
        GC.SuppressFinalize(this);
    }

    protected async Task<string> CreateUser()
    {
        var name = TestNames.UserName();
        var user = await (await Users()).CreateUserAsync(new ScimUser
        {
            UserName = name,
            DisplayName = "Conformance Member",
            Emails = [new ScimMultiValued { Value = name, Type = "work", Primary = true }],
            Active = true,
        }, Ctx);
        _users.Add(user.Id!);
        return user.Id!;
    }

    protected async Task<ScimGroup> CreateGroup(params string[] memberIds)
    {
        var group = await (await Groups()).CreateGroupAsync(new ScimGroup
        {
            DisplayName = TestNames.GroupName(),
            ExternalId = Guid.NewGuid().ToString(),
            Members = memberIds.Select(m => new ScimReference { Value = m }).ToList(),
        }, Ctx);
        Assert.False(string.IsNullOrEmpty(group.Id), "CreateGroupAsync must return the target's id");
        _groups.Add(group.Id!);
        return group;
    }

    protected async Task<HashSet<string>> MembersOf(string groupId)
    {
        var group = await (await Groups()).GetGroupAsync(groupId, includeMembers: true, Ctx);
        Assert.NotNull(group);
        Assert.NotNull(group.Members);
        return group.Members.Select(m => m.Value).OfType<string>().ToHashSet();
    }

    [Fact]
    public async Task Create_WithMembers_StoresThem()
    {
        var u1 = await CreateUser();
        var u2 = await CreateUser();
        var group = await CreateGroup(u1, u2);

        Assert.Equal(new[] { u1, u2 }.Order(), (await MembersOf(group.Id!)).Order());
    }

    [Fact]
    public async Task Get_UnknownId_ReturnsNull()
    {
        Assert.Null(await (await Groups()).GetGroupAsync(Guid.NewGuid().ToString(), includeMembers: false, Ctx));
    }

    [Fact]
    public async Task Query_ByDisplayName_FindsTheGroup()
    {
        // Entra: GET /Groups?filter=displayName eq "..."&excludedAttributes=members
        var group = await CreateGroup();
        var found = await (await Groups()).QueryGroupsAsync(
            new ResourceQuery(FilterParser.Parse($"displayName eq \"{group.DisplayName}\""), IncludeMembers: false), Ctx);
        Assert.Contains(found, g => g.Id == group.Id);
    }

    [Fact]
    public async Task AddMembers_IsIdempotent()
    {
        var u1 = await CreateUser();
        var group = await CreateGroup();

        for (var i = 0; i < 2; i++)
        {
            var change = new GroupChange();
            change.AddMembers.Add(u1);
            await (await Groups()).UpdateGroupAsync(group.Id!, change, Ctx);
        }

        Assert.Equal([u1], await MembersOf(group.Id!));
    }

    [Fact]
    public async Task RemoveMembers_IsIdempotent()
    {
        var u1 = await CreateUser();
        var u2 = await CreateUser();
        var group = await CreateGroup(u1, u2);

        for (var i = 0; i < 2; i++)
        {
            var change = new GroupChange();
            change.RemoveMembers.Add(u1);
            await (await Groups()).UpdateGroupAsync(group.Id!, change, Ctx);
        }

        Assert.Equal([u2], await MembersOf(group.Id!));
    }

    [Fact]
    public async Task ReplaceMembers_SetsExactlyThoseMembers()
    {
        var u1 = await CreateUser();
        var u2 = await CreateUser();
        var u3 = await CreateUser();
        var group = await CreateGroup(u1, u2);

        await (await Groups()).UpdateGroupAsync(group.Id!, new GroupChange { ReplaceMembers = [u2, u3] }, Ctx);

        Assert.Equal(new[] { u2, u3 }.Order(), (await MembersOf(group.Id!)).Order());
    }

    [Fact]
    public async Task Rename_ChangesDisplayName()
    {
        var group = await CreateGroup();
        var newName = TestNames.GroupName();

        await (await Groups()).UpdateGroupAsync(group.Id!, new GroupChange { DisplayName = newName }, Ctx);

        var renamed = await (await Groups()).GetGroupAsync(group.Id!, includeMembers: false, Ctx);
        Assert.Equal(newName, renamed!.DisplayName);
    }

    /// <summary>Override to return false if the target cannot store a group's externalId.</summary>
    protected virtual bool StoresGroupExternalId => true;

    [Fact]
    public async Task ExternalId_CanBeChangedAndCleared()
    {
        if (!StoresGroupExternalId) Assert.Skip("The connector does not store a group's externalId.");
        var group = await CreateGroup();
        var groups = await Groups();

        var newExternalId = Guid.NewGuid().ToString();
        await groups.UpdateGroupAsync(group.Id!, new GroupChange { ExternalId = newExternalId }, Ctx);
        Assert.Equal(newExternalId, (await groups.GetGroupAsync(group.Id!, includeMembers: false, Ctx))!.ExternalId);

        await groups.UpdateGroupAsync(group.Id!, new GroupChange { DisplayName = TestNames.GroupName() }, Ctx);
        Assert.Equal(newExternalId, (await groups.GetGroupAsync(group.Id!, includeMembers: false, Ctx))!.ExternalId);

        await groups.UpdateGroupAsync(group.Id!, new GroupChange { ExternalId = null }, Ctx);
        Assert.Null((await groups.GetGroupAsync(group.Id!, includeMembers: false, Ctx))!.ExternalId);
    }

    [Fact]
    public async Task Delete_RemovesTheGroup_AndIsIdempotent()
    {
        var group = await CreateGroup();

        await (await Groups()).DeleteGroupAsync(group.Id!, Ctx);
        await (await Groups()).DeleteGroupAsync(group.Id!, Ctx);

        Assert.Null(await (await Groups()).GetGroupAsync(group.Id!, includeMembers: false, Ctx));
    }
}
