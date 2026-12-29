using System.Net;
using System.Net.Http.Headers;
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

/// <summary>Per-connector schema declarations and discovery.</summary>
public sealed class SchemaTests
{
    private const string Acme = "urn:ietf:params:scim:schemas:extension:acme:2.0:User";

    // ---------- Schema declarations ----------

    [Fact]
    public void OnlyKeepsListedAttributesAndSubAttributes()
    {
        var s = ScimStandardSchemas.User.Only("userName", "name.givenName", "emails");
        Assert.Equal(["userName", "name", "emails"], s.Attributes.Select(a => a.Name));
        Assert.Equal(["givenName"], s.Attribute("name")!.SubAttributes.Select(a => a.Name));
        Assert.Equal(4, s.Attribute("emails")!.SubAttributes.Count);
    }

    [Fact]
    public void OnlyRejectsTypos() =>
        Assert.Throws<ArgumentException>(() => ScimStandardSchemas.User.Only("username", "emial"));

    [Theory]
    [InlineData("urn:ietf:params:scim:schemas:extension:enterprise:2.0:User", false)]
    [InlineData("urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department", true)]
    [InlineData("urn:ietf:params:scim:schemas:extension:acme:2.0:User:CostCode", true)]
    [InlineData("urn:ietf:params:scim:schemas:core:2.0:User:userName", true)]
    [InlineData("urn:ietf:params:scim:schemas:core:2.0:User", false)]
    [InlineData("userName", false)]
    public void TellsAttributeUrnsFromSchemaUrns(string key, bool isAttribute) =>
        Assert.Equal(isAttribute, ScimUrn.IsAttributeUrn(key));

    // ---------- Discovery reflects the connector ----------

    /// <summary>A users-only connector that declares a narrow core schema and a custom extension.</summary>
    private sealed class DeclaringConnector : IUserConnector, IScimSchemaSource
    {
        private readonly InMemoryConnector _inner = new();

        public ScimConnectorSchema Schema => ScimConnectorSchema.Default with
        {
            User = new ScimResourceSchema(
                ScimStandardSchemas.User.Only("userName", "displayName", "active", "emails", "externalId"),
                ScimSchemaDefinition.Extension(Acme, ScimAttributeDefinition.String("CostCode", "Charged cost center"))),
        };

        public Task<ScimUser?> GetUserAsync(string id, ScimRequestContext context) => _inner.GetUserAsync(id, context);
        public Task<IReadOnlyList<ScimUser>> QueryUsersAsync(ResourceQuery query, ScimRequestContext context) => _inner.QueryUsersAsync(query, context);
        public Task<ScimUser> CreateUserAsync(ScimUser user, ScimRequestContext context) => _inner.CreateUserAsync(user, context);
        public Task<ScimUser> UpdateUserAsync(string id, ScimUser current, ScimUser desired, ScimRequestContext context) => _inner.UpdateUserAsync(id, current, desired, context);
        public Task DeleteUserAsync(string id, ScimRequestContext context) => _inner.DeleteUserAsync(id, context);
    }

    [Fact]
    public async Task DiscoveryServesWhatTheConnectorDeclares()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Scim:Auth:AllowAnonymous"] = "true" });
        builder.Services.AddScimBridge(builder.Configuration).AddConnector<DeclaringConnector>(ServiceLifetime.Singleton);
        await using var app = builder.Build();
        app.MapScim();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("http://localhost/scim/v2/");

        var schemas = JsonNode.Parse(await client.GetStringAsync("Schemas"))!;
        var ids = schemas["Resources"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()).ToList();
        Assert.Equal([ScimSchemas.User, Acme], ids); // no enterprise, no Group: not declared / no groups

        var user = JsonNode.Parse(await client.GetStringAsync("Schemas/" + ScimSchemas.User))!;
        Assert.Equal(["userName", "displayName", "active", "emails", "externalId"],
            user["attributes"]!.AsArray().Select(a => a!["name"]!.GetValue<string>()));
        var userName = user["attributes"]![0]!;
        Assert.Equal("server", userName["uniqueness"]!.GetValue<string>());
        Assert.True(userName["required"]!.GetValue<bool>());

        var acme = JsonNode.Parse(await client.GetStringAsync("Schemas/" + Acme))!;
        Assert.Equal("CostCode", acme["attributes"]![0]!["name"]!.GetValue<string>());
        Assert.Equal("readWrite", acme["attributes"]![0]!["mutability"]!.GetValue<string>());

        var type = JsonNode.Parse(await client.GetStringAsync("ResourceTypes/User"))!;
        Assert.Equal(Acme, type["schemaExtensions"]![0]!["schema"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("ResourceTypes/Group")).StatusCode);
    }

    [Fact]
    public async Task DiscoveryDefaultsToTheStandardSchemas()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Scim:Auth:AllowAnonymous"] = "true" });
        builder.Services.AddScimBridge(builder.Configuration).AddConnector<InMemoryConnector>(ServiceLifetime.Singleton);
        await using var app = builder.Build();
        app.MapScim();
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.BaseAddress = new Uri("http://localhost/scim/v2/");

        var schemas = JsonNode.Parse(await client.GetStringAsync("Schemas"))!;
        Assert.Equal([ScimSchemas.User, ScimSchemas.EnterpriseUser, ScimSchemas.Group],
            schemas["Resources"]!.AsArray().Select(s => s!["id"]!.GetValue<string>()));
        var user = schemas["Resources"]![0]!["attributes"]!.AsArray().Select(a => a!["name"]!.GetValue<string>()).ToList();
        Assert.Contains("addresses", user);
        Assert.Contains("roles", user);

        var type = JsonNode.Parse(await client.GetStringAsync("ResourceTypes/User"))!;
        Assert.Equal(ScimSchemas.EnterpriseUser, type["schemaExtensions"]![0]!["schema"]!.GetValue<string>());
    }
}
