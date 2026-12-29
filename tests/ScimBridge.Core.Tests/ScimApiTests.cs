using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ScimBridge;
using ScimBridge.Connectors.InMemory;

namespace ScimBridge.Core.Tests;

/// <summary>Drives the core the way Entra's provisioning service does, against the in-memory connector.</summary>
public sealed class ScimApiTests : IAsyncLifetime
{
    private const string Token = "test-token";
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Scim:Auth:BearerTokens:0"] = Token });
        builder.Services.AddScimBridge(builder.Configuration).AddConnector<InMemoryConnector>(ServiceLifetime.Singleton);
        _app = builder.Build();
        _app.MapScim();
        await _app.StartAsync();
        _client = _app.GetTestClient();
        _client.BaseAddress = new Uri("http://localhost/scim/v2/");
        _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", Token);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    private static StringContent Scim(string json) => new(json, Encoding.UTF8, "application/scim+json");

    // Parse case-sensitively, as Entra does, so wrong casing in a response fails the test.
    private async Task<JsonObject> Json(HttpResponseMessage r) => JsonNode.Parse(await r.Content.ReadAsStringAsync())!.AsObject();

    private async Task<string> CreateUser(string userName, string externalId = "ext")
    {
        var r = await _client.PostAsync("Users", Scim($$"""
            {
              "schemas": ["urn:ietf:params:scim:schemas:core:2.0:User", "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User"],
              "externalId": "{{externalId}}",
              "userName": "{{userName}}",
              "active": true,
              "displayName": "Test User",
              "emails": [ { "primary": true, "type": "work", "value": "{{userName}}" } ],
              "name": { "formatted": "Test User", "familyName": "User", "givenName": "Test" },
              "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User": { "department": "IT" },
              "roles": [ { "primary": "True", "value": "User" } ]
            }
            """));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        return (await Json(r))["id"]!.GetValue<string>();
    }

    [Fact]
    public async Task RejectsMissingOrWrongToken()
    {
        using var anon = _app.GetTestClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/scim/v2/Users")).StatusCode);
        anon.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "wrong");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anon.GetAsync("/scim/v2/Users")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anon.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public async Task EntraUserLifecycle()
    {
        // 1. Entra checks whether the user exists.
        var r = await _client.GetAsync("Users?filter=" + Uri.EscapeDataString("userName eq \"alice@example.com\""));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal("application/scim+json", r.Content.Headers.ContentType!.MediaType);
        Assert.Equal(0, (await Json(r))["totalResults"]!.GetValue<int>());

        // 2. Creates it.
        var id = await CreateUser("alice@example.com", "entra-object-id");
        var created = await Json(await _client.GetAsync($"Users/{id}"));
        Assert.Equal("entra-object-id", created["externalId"]!.GetValue<string>());
        Assert.Equal("IT", created["urn:ietf:params:scim:schemas:extension:enterprise:2.0:User"]!["department"]!.GetValue<string>());
        Assert.Contains("urn:ietf:params:scim:schemas:extension:enterprise:2.0:User", created["schemas"]!.AsArray().Select(s => s!.GetValue<string>()));
        Assert.Null(created["password"]);
        Assert.EndsWith($"/scim/v2/Users/{id}", created["meta"]!["location"]!.GetValue<string>());

        // 3. A retried create conflicts instead of duplicating.
        var dup = await _client.PostAsync("Users", Scim("""{ "userName": "ALICE@example.com" }"""));
        Assert.Equal(HttpStatusCode.Conflict, dup.StatusCode);
        Assert.Equal("uniqueness", (await Json(dup))["scimType"]!.GetValue<string>());

        // 4. Finds it again by userName, case-insensitively, and by externalId.
        r = await _client.GetAsync("Users?filter=" + Uri.EscapeDataString("userName eq \"Alice@Example.com\""));
        Assert.Equal(1, (await Json(r))["totalResults"]!.GetValue<int>());
        r = await _client.GetAsync("Users?filter=" + Uri.EscapeDataString("externalId eq \"entra-object-id\""));
        Assert.Equal(1, (await Json(r))["totalResults"]!.GetValue<int>());

        // 5. Updates it the way Entra does.
        r = await _client.PatchAsync($"Users/{id}", Scim("""
            {
              "schemas": ["urn:ietf:params:scim:api:messages:2.0:PatchOp"],
              "Operations": [
                { "op": "Replace", "path": "displayName", "value": "Alice A." },
                { "op": "Replace", "path": "emails[type eq \"work\"].value", "value": "alice.a@example.com" },
                { "op": "Replace", "path": "name.familyName", "value": "Anderson" },
                { "op": "Replace", "path": "active", "value": "False" }
              ]
            }
            """));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var patched = await Json(r);
        Assert.Equal("Alice A.", patched["displayName"]!.GetValue<string>());
        Assert.Equal("alice.a@example.com", patched["emails"]![0]!["value"]!.GetValue<string>());
        Assert.Equal("Anderson", patched["name"]!["familyName"]!.GetValue<string>());
        Assert.False(patched["active"]!.GetValue<bool>());

        // 6. Deletes it, twice (retries must not fail).
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"Users/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"Users/{id}")).StatusCode);
        var gone = await _client.GetAsync($"Users/{id}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Equal("404", (await Json(gone))["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task AcceptsCustomExtensionAttributesEntraAdminsAdd()
    {
        const string acme = "urn:ietf:params:scim:schemas:extension:acme:2.0:User";

        // Nested under the extension URN, and flattened as an attribute URN: both end up in the extension object.
        var r = await _client.PostAsync("Users", Scim($$"""
            {
              "schemas": ["urn:ietf:params:scim:schemas:core:2.0:User", "{{acme}}"],
              "userName": "carol@example.com",
              "{{acme}}": { "CostCode": "CC-1" },
              "{{acme}}:Team": "Blue",
              "urn:ietf:params:scim:schemas:core:2.0:User:title": "Engineer"
            }
            """));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var created = await Json(r);
        Assert.Equal("CC-1", created[acme]!["CostCode"]!.GetValue<string>());
        Assert.Equal("Blue", created[acme]!["Team"]!.GetValue<string>());
        Assert.Equal("Engineer", created["title"]!.GetValue<string>());
        Assert.Contains(acme, created["schemas"]!.AsArray().Select(s => s!.GetValue<string>()));
        var id = created["id"]!.GetValue<string>();

        // Entra's PATCH for a custom attribute: a path ending in the (capitalised) attribute name.
        r = await _client.PatchAsync($"Users/{id}", Scim($$"""
            {
              "schemas": ["urn:ietf:params:scim:api:messages:2.0:PatchOp"],
              "Operations": [
                { "op": "Replace", "path": "{{acme}}:CostCode", "value": "CC-2" },
                { "op": "Add", "value": { "{{acme}}:Floor": "3", "{{acme}}": { "Desk": "3.14" } } }
              ]
            }
            """));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        var patched = await Json(r);
        Assert.Equal("CC-2", patched[acme]!["CostCode"]!.GetValue<string>());
        Assert.Equal("3", patched[acme]!["Floor"]!.GetValue<string>());
        Assert.Equal("3.14", patched[acme]!["Desk"]!.GetValue<string>());

        // Filterable like any other attribute.
        r = await _client.GetAsync("Users?filter=" + Uri.EscapeDataString($"{acme}:CostCode eq \"CC-2\""));
        Assert.Equal(1, (await Json(r))["totalResults"]!.GetValue<int>());
    }

    [Fact]
    public async Task EntraGroupLifecycle()
    {
        var u1 = await CreateUser("u1@example.com");
        var u2 = await CreateUser("u2@example.com");
        var u3 = await CreateUser("u3@example.com");

        var r = await _client.GetAsync("Groups?excludedAttributes=members&filter=" + Uri.EscapeDataString("displayName eq \"Sales\""));
        Assert.Equal(0, (await Json(r))["totalResults"]!.GetValue<int>());

        r = await _client.PostAsync("Groups", Scim($$"""
            { "schemas": ["urn:ietf:params:scim:schemas:core:2.0:Group"], "externalId": "g-ext", "displayName": "Sales",
              "members": [ { "value": "{{u1}}" } ] }
            """));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var gid = (await Json(r))["id"]!.GetValue<string>();

        // Entra's membership PATCHes: add two, remove one, add an existing member again.
        r = await _client.PatchAsync($"Groups/{gid}", Scim($$"""
            { "schemas": ["urn:ietf:params:scim:api:messages:2.0:PatchOp"], "Operations": [
              { "op": "Add", "path": "members", "value": [ { "value": "{{u2}}" }, { "value": "{{u3}}" } ] },
              { "op": "Remove", "path": "members", "value": [ { "value": "{{u1}}" } ] },
              { "op": "Add", "path": "members", "value": [ { "value": "{{u2}}" } ] },
              { "op": "Replace", "path": "displayName", "value": "Sales EMEA" } ] }
            """));
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);

        var group = await Json(await _client.GetAsync($"Groups/{gid}"));
        Assert.Equal("Sales EMEA", group["displayName"]!.GetValue<string>());
        var members = group["members"]!.AsArray().Select(m => m!["value"]!.GetValue<string>()).Order().ToList();
        Assert.Equal(new[] { u2, u3 }.Order(), members);

        // excludedAttributes=members leaves members out.
        var light = await Json(await _client.GetAsync($"Groups/{gid}?excludedAttributes=members"));
        Assert.Null(light["members"]);

        // Remove with a filter path, and the user's groups attribute reflects membership.
        r = await _client.PatchAsync($"Groups/{gid}", Scim($$"""
            { "Operations": [ { "op": "remove", "path": "members[value eq \"{{u3}}\"]" } ] }
            """));
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        var user2 = await Json(await _client.GetAsync($"Users/{u2}"));
        Assert.Equal(gid, user2["groups"]![0]!["value"]!.GetValue<string>());
        var user3 = await Json(await _client.GetAsync($"Users/{u3}"));
        Assert.Empty(user3["groups"]!.AsArray());

        // PUT replaces membership entirely.
        r = await _client.PutAsync($"Groups/{gid}", Scim($$"""{ "displayName": "Sales EMEA", "members": [ { "value": "{{u1}}" } ] }"""));
        Assert.Equal(HttpStatusCode.OK, r.StatusCode);
        Assert.Equal(u1, (await Json(r))["members"]![0]!["value"]!.GetValue<string>());

        Assert.Equal(HttpStatusCode.NoContent, (await _client.DeleteAsync($"Groups/{gid}")).StatusCode);
    }

    [Fact]
    public async Task GroupExternalId_CanBeReplacedAndCleared()
    {
        var r = await _client.PostAsync("Groups", Scim("""{ "externalId": "g-ext", "displayName": "Ops" }"""));
        Assert.Equal(HttpStatusCode.Created, r.StatusCode);
        var gid = (await Json(r))["id"]!.GetValue<string>();

        r = await _client.PatchAsync($"Groups/{gid}", Scim("""{ "Operations": [ { "op": "replace", "path": "externalId", "value": "g-new" } ] }"""));
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        Assert.Equal("g-new", (await Json(await _client.GetAsync($"Groups/{gid}")))["externalId"]!.GetValue<string>());

        r = await _client.PatchAsync($"Groups/{gid}", Scim("""{ "Operations": [ { "op": "remove", "path": "externalId" } ] }"""));
        Assert.Equal(HttpStatusCode.NoContent, r.StatusCode);
        Assert.Null((await Json(await _client.GetAsync($"Groups/{gid}")))["externalId"]);

        // PUT replaces the whole group: with an externalId it sets it, without one it clears it.
        r = await _client.PutAsync($"Groups/{gid}", Scim("""{ "externalId": "g-put", "displayName": "Ops" }"""));
        Assert.Equal("g-put", (await Json(r))["externalId"]!.GetValue<string>());
        r = await _client.PutAsync($"Groups/{gid}", Scim("""{ "displayName": "Ops" }"""));
        Assert.Null((await Json(r))["externalId"]);
    }

    [Fact]
    public async Task PagingAndAttributeProjection()
    {
        for (var i = 0; i < 5; i++) await CreateUser($"p{i}@example.com");

        var page = await Json(await _client.GetAsync("Users?startIndex=2&count=2&attributes=userName"));
        Assert.Equal(5, page["totalResults"]!.GetValue<int>());
        Assert.Equal(2, page["itemsPerPage"]!.GetValue<int>());
        Assert.Equal(2, page["startIndex"]!.GetValue<int>());
        var first = page["Resources"]![0]!.AsObject();
        Assert.Equal("p1@example.com", first["userName"]!.GetValue<string>());
        Assert.NotNull(first["id"]);
        Assert.Null(first["emails"]);

        var countOnly = await Json(await _client.GetAsync("Users?count=0"));
        Assert.Equal(5, countOnly["totalResults"]!.GetValue<int>());
        Assert.Empty(countOnly["Resources"]!.AsArray());
    }

    [Fact]
    public async Task BadRequestsGetScimErrors()
    {
        var r = await _client.GetAsync("Users?filter=" + Uri.EscapeDataString("userName eq"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("invalidFilter", (await Json(r))["scimType"]!.GetValue<string>());

        r = await _client.PostAsync("Users", Scim("""{ "displayName": "no username" }"""));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("invalidValue", (await Json(r))["scimType"]!.GetValue<string>());

        r = await _client.PostAsync("Users", Scim("{ not json"));
        Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
        Assert.Equal("invalidSyntax", (await Json(r))["scimType"]!.GetValue<string>());

        Assert.True(r.Headers.Contains("X-Correlation-Id"));
    }

    [Fact]
    public async Task DiscoveryEndpoints()
    {
        var spc = await Json(await _client.GetAsync("ServiceProviderConfig"));
        Assert.True(spc["patch"]!["supported"]!.GetValue<bool>());
        Assert.False(spc["bulk"]!["supported"]!.GetValue<bool>());

        var types = await Json(await _client.GetAsync("ResourceTypes"));
        Assert.Equal(2, types["totalResults"]!.GetValue<int>());

        var schemas = await Json(await _client.GetAsync("Schemas"));
        Assert.Equal(3, schemas["totalResults"]!.GetValue<int>());
        Assert.Equal(HttpStatusCode.OK, (await _client.GetAsync("Schemas/urn:ietf:params:scim:schemas:core:2.0:User")).StatusCode);
    }
}
