using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace ScimBridge.TestKit;

/// <summary>
/// Runs your connector inside the real SCIM Bridge core and replays the HTTP calls Entra's provisioning
/// service makes: match, create, update, disable, group membership changes and delete.
/// Implement <see cref="AddConnector"/> with the same call your host's Program.cs makes.
/// </summary>
public abstract class EntraProvisioningConformanceTests : IAsyncLifetime
{
    private const string Token = "conformance-test-token";
    private readonly List<string> _users = [];
    private readonly List<string> _groups = [];
    private WebApplication? _app;
    private HttpClient? _client;

    /// <summary>Register the connector, e.g. <c>builder.AddConnector&lt;MyConnector&gt;()</c>.</summary>
    protected abstract void AddConnector(IScimBridgeBuilder builder, IConfiguration configuration);

    /// <summary>Called first in every test. Call <c>Assert.Skip</c> when the target isn't available.</summary>
    protected virtual void SkipIfUnavailable() { }

    /// <summary>Extra configuration for the host (the connector's settings). Environment variables are also read.</summary>
    protected virtual IDictionary<string, string?> Configuration => new Dictionary<string, string?>();

    /// <summary>False if the connector serves no groups.</summary>
    protected virtual bool SupportsGroups => true;

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    public virtual ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public virtual async ValueTask DisposeAsync()
    {
        if (_client is not null)
        {
            foreach (var id in _groups) await _client.DeleteAsync($"Groups/{id}", CancellationToken.None);
            foreach (var id in _users) await _client.DeleteAsync($"Users/{id}", CancellationToken.None);
            _client.Dispose();
        }
        if (_app is not null) await _app.DisposeAsync();
        GC.SuppressFinalize(this);
    }

    /// <summary>An authenticated client for the bridge's SCIM base path.</summary>
    protected async Task<HttpClient> Client()
    {
        SkipIfUnavailable();
        if (_client is not null) return _client;

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var settings = new Dictionary<string, string?>(Configuration) { ["Scim:Auth:BearerTokens:0"] = Token };
        builder.Configuration.AddInMemoryCollection(settings);
        AddConnector(builder.Services.AddScimBridge(builder.Configuration), builder.Configuration);

        _app = builder.Build();
        _app.MapScim();
        await _app.StartAsync(Ct);

        _client = _app.GetTestClient();
        _client.BaseAddress = new Uri("http://localhost/scim/v2/");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
        return _client;
    }

    protected static StringContent Scim(string json) => new(json, Encoding.UTF8, "application/scim+json");

    protected static async Task<JsonObject> Json(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        return JsonNode.Parse(body)?.AsObject() ?? throw new InvalidOperationException("Empty response");
    }

    protected static string Filter(string filter) => Uri.EscapeDataString(filter);

    protected async Task<string> CreateUser(string userName)
    {
        var client = await Client();
        var r = await client.PostAsync("Users", Scim($$"""
            {
              "schemas": ["urn:ietf:params:scim:schemas:core:2.0:User"],
              "externalId": "{{Guid.NewGuid()}}",
              "userName": "{{userName}}",
              "active": true,
              "displayName": "Entra Conformance",
              "emails": [ { "primary": true, "type": "work", "value": "{{userName}}" } ],
              "name": { "familyName": "Conformance", "givenName": "Entra" },
              "roles": [ { "primary": "True", "type": "WindowsAzureActiveDirectoryRole", "value": "User" } ]
            }
            """), Ct);
        await ExpectStatus(r, HttpStatusCode.Created);
        var id = (await Json(r))["id"]!.GetValue<string>();
        _users.Add(id);
        return id;
    }

    protected static async Task ExpectStatus(HttpResponseMessage r, HttpStatusCode expected)
    {
        if (r.StatusCode != expected)
        {
            var body = await r.Content.ReadAsStringAsync(Ct);
            Assert.Fail($"Expected {(int)expected} from {r.RequestMessage?.Method} {r.RequestMessage?.RequestUri}, got {(int)r.StatusCode}: {body}");
        }
    }

    [Fact]
    public async Task User_ProvisioningCycle()
    {
        var client = await Client();
        var userName = TestNames.UserName();

        // Match: not there yet.
        var r = await client.GetAsync($"Users?filter={Filter($"userName eq \"{userName}\"")}", Ct);
        await ExpectStatus(r, HttpStatusCode.OK);
        Assert.Equal(0, (await Json(r))["totalResults"]!.GetValue<int>());

        // Create.
        var id = await CreateUser(userName);

        // A retried create conflicts rather than duplicating.
        r = await client.PostAsync("Users", Scim($$"""{ "userName": "{{userName}}", "displayName": "dup", "active": true }"""), Ct);
        await ExpectStatus(r, HttpStatusCode.Conflict);

        // Match again: found.
        r = await client.GetAsync($"Users?filter={Filter($"userName eq \"{userName}\"")}", Ct);
        var list = await Json(r);
        Assert.Equal(1, list["totalResults"]!.GetValue<int>());
        Assert.Equal(id, list["Resources"]![0]!["id"]!.GetValue<string>());

        // Update the way Entra does, with string booleans and filtered paths.
        r = await client.PatchAsync($"Users/{id}", Scim("""
            {
              "schemas": ["urn:ietf:params:scim:api:messages:2.0:PatchOp"],
              "Operations": [
                { "op": "Replace", "path": "displayName", "value": "Entra Conformance Updated" },
                { "op": "Replace", "path": "name.familyName", "value": "Updated" },
                { "op": "Replace", "path": "active", "value": "False" }
              ]
            }
            """), Ct);
        await ExpectStatus(r, HttpStatusCode.OK);

        r = await client.GetAsync($"Users/{id}", Ct);
        var user = await Json(r);
        Assert.Equal("Entra Conformance Updated", user["displayName"]!.GetValue<string>());
        Assert.False(user["active"]!.GetValue<bool>());

        // Re-enable.
        r = await client.PatchAsync($"Users/{id}", Scim("""
            { "schemas": ["urn:ietf:params:scim:api:messages:2.0:PatchOp"],
              "Operations": [ { "op": "Replace", "path": "active", "value": "True" } ] }
            """), Ct);
        await ExpectStatus(r, HttpStatusCode.OK);
        Assert.True((await Json(r))["active"]!.GetValue<bool>());

        // Delete, twice.
        await ExpectStatus(await client.DeleteAsync($"Users/{id}", Ct), HttpStatusCode.NoContent);
        await ExpectStatus(await client.DeleteAsync($"Users/{id}", Ct), HttpStatusCode.NoContent);
        await ExpectStatus(await client.GetAsync($"Users/{id}", Ct), HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Group_ProvisioningCycle()
    {
        if (!SupportsGroups) Assert.Skip("The connector does not support groups.");
        var client = await Client();
        var u1 = await CreateUser(TestNames.UserName());
        var u2 = await CreateUser(TestNames.UserName());
        var u3 = await CreateUser(TestNames.UserName());
        var name = TestNames.GroupName();

        var r = await client.GetAsync($"Groups?excludedAttributes=members&filter={Filter($"displayName eq \"{name}\"")}", Ct);
        await ExpectStatus(r, HttpStatusCode.OK);
        Assert.Equal(0, (await Json(r))["totalResults"]!.GetValue<int>());

        r = await client.PostAsync("Groups", Scim($$"""
            { "schemas": ["urn:ietf:params:scim:schemas:core:2.0:Group"], "externalId": "{{Guid.NewGuid()}}",
              "displayName": "{{name}}", "members": [ { "value": "{{u1}}" } ] }
            """), Ct);
        await ExpectStatus(r, HttpStatusCode.Created);
        var gid = (await Json(r))["id"]!.GetValue<string>();
        _groups.Add(gid);

        r = await client.GetAsync($"Groups?excludedAttributes=members&filter={Filter($"displayName eq \"{name}\"")}", Ct);
        var found = await Json(r);
        Assert.Equal(1, found["totalResults"]!.GetValue<int>());
        Assert.Null(found["Resources"]![0]!["members"]);

        // Entra's membership changes, including a repeated add.
        r = await client.PatchAsync($"Groups/{gid}", Scim($$"""
            { "schemas": ["urn:ietf:params:scim:api:messages:2.0:PatchOp"], "Operations": [
              { "op": "Add", "path": "members", "value": [ { "value": "{{u2}}" }, { "value": "{{u3}}" } ] },
              { "op": "Remove", "path": "members", "value": [ { "value": "{{u1}}" } ] } ] }
            """), Ct);
        await ExpectStatus(r, HttpStatusCode.NoContent);
        r = await client.PatchAsync($"Groups/{gid}", Scim($$"""
            { "schemas": ["urn:ietf:params:scim:api:messages:2.0:PatchOp"], "Operations": [
              { "op": "Add", "path": "members", "value": [ { "value": "{{u2}}" } ] } ] }
            """), Ct);
        await ExpectStatus(r, HttpStatusCode.NoContent);

        var members = await Members(client, gid);
        Assert.Equal(new[] { u2, u3 }.Order(), members.Order());

        // Rename and remove by filter path.
        var renamed = TestNames.GroupName();
        r = await client.PatchAsync($"Groups/{gid}", Scim($$"""
            { "schemas": ["urn:ietf:params:scim:api:messages:2.0:PatchOp"], "Operations": [
              { "op": "Replace", "path": "displayName", "value": "{{renamed}}" },
              { "op": "Remove", "path": "members[value eq \"{{u3}}\"]" } ] }
            """), Ct);
        await ExpectStatus(r, HttpStatusCode.NoContent);

        var group = await Json(await client.GetAsync($"Groups/{gid}", Ct));
        Assert.Equal(renamed, group["displayName"]!.GetValue<string>());
        Assert.Equal([u2], await Members(client, gid));

        await ExpectStatus(await client.DeleteAsync($"Groups/{gid}", Ct), HttpStatusCode.NoContent);
        await ExpectStatus(await client.DeleteAsync($"Groups/{gid}", Ct), HttpStatusCode.NoContent);
        await ExpectStatus(await client.GetAsync($"Groups/{gid}", Ct), HttpStatusCode.NotFound);
    }

    private static async Task<List<string>> Members(HttpClient client, string gid)
    {
        var group = await Json(await client.GetAsync($"Groups/{gid}", Ct));
        return (group["members"]?.AsArray() ?? []).Select(m => m!["value"]!.GetValue<string>()).ToList();
    }
}
