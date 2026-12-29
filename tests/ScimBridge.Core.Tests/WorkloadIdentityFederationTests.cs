using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using ScimBridge.Connectors.InMemory;

namespace ScimBridge.Core.Tests;

/// <summary>
/// Plays Entra's provisioning service with Workload Identity Federation: sign an assertion with a stand-in for
/// Entra's key, trade it at the token endpoint, and call SCIM with the access token the bridge returns.
/// </summary>
public sealed class WorkloadIdentityFederationTests : IAsyncDisposable
{
    private const string Tenant = "ce5f061f-abe6-4e40-9615-301f87bcb7f0";
    private const string Issuer = $"https://login.microsoftonline.com/{Tenant}/v2.0";
    private const string Audience = "api://b5ba7a93-4452-4522-aeb4-a2b5da870c16";
    private const string Azp = "cb1d50fe-8ed0-4944-9e7d-5981aad3bc4b";
    private const string ClientId = "7d1c2a3e-scim-bridge-client";
    private const string StaticToken = "static-token";
    private static readonly string SharedSigningKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    private readonly RsaSecurityKey _entraKey = NewRsaKey("entra-key-1");
    private readonly MutableKeySource _keySource;
    private readonly List<WebApplication> _apps = [];

    public WorkloadIdentityFederationTests() => _keySource = new MutableKeySource(_entraKey);

    public async ValueTask DisposeAsync()
    {
        foreach (var app in _apps) await app.DisposeAsync();
    }

    private static RsaSecurityKey NewRsaKey(string kid) => new(RSA.Create(2048)) { KeyId = kid };

    private async Task<HttpClient> StartBridge(Dictionary<string, string?>? extra = null)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        var config = new Dictionary<string, string?>
        {
            ["Scim:Auth:BearerTokens:0"] = StaticToken,
            ["Scim:Auth:WorkloadIdentityFederation:ClientId"] = ClientId,
            ["Scim:Auth:WorkloadIdentityFederation:Issuer"] = Issuer,
            ["Scim:Auth:WorkloadIdentityFederation:Audience"] = Audience,
            ["Scim:Auth:WorkloadIdentityFederation:AuthorizedParty"] = Azp,
            ["Scim:Auth:WorkloadIdentityFederation:SigningKeys:0"] = SharedSigningKey,
        };
        foreach (var (k, v) in extra ?? []) config[k] = v;
        builder.Configuration.AddInMemoryCollection(config);
        builder.Services.AddScimBridge(builder.Configuration).AddConnector<InMemoryConnector>(ServiceLifetime.Singleton);
        builder.Services.AddSingleton<IConfigurationManager<OpenIdConnectConfiguration>>(_keySource);
        var app = builder.Build();
        app.MapScim();
        await app.StartAsync();
        _apps.Add(app);
        return app.GetTestClient();
    }

    private string Assertion(
        SecurityKey? key = null, string iss = Issuer, string aud = Audience, string azp = Azp,
        DateTime? expires = null, string? uti = null)
    {
        var now = DateTime.UtcNow;
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = iss,
            Audience = aud,
            IssuedAt = now.AddMinutes(-1),
            NotBefore = now.AddMinutes(-1),
            Expires = expires ?? now.AddHours(1),
            SigningCredentials = new SigningCredentials(key ?? _entraKey, SecurityAlgorithms.RsaSha256),
            Claims = new Dictionary<string, object>
            {
                ["sub"] = "d2f8ee76-c549-45b8-a143-f5b640669704",
                ["oid"] = "d2f8ee76-c549-45b8-a143-f5b640669704",
                ["azp"] = azp,
                ["tid"] = Tenant,
                ["uti"] = uti ?? Guid.NewGuid().ToString("N"),
                ["ver"] = "2.0",
            },
        });
    }

    private static Task<HttpResponseMessage> RequestToken(HttpClient client, string assertion, string clientId = ClientId, string grantType = "client_credentials") =>
        client.PostAsync("/oauth2/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = grantType,
            ["client_id"] = clientId,
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = assertion,
        }));

    private static async Task<string> AccessToken(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject();
        Assert.Equal("Bearer", body["token_type"]!.GetValue<string>());
        Assert.Equal(3600, body["expires_in"]!.GetValue<int>());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        return body["access_token"]!.GetValue<string>();
    }

    private static async Task<HttpStatusCode> GetUsers(HttpClient client, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/scim/v2/Users");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return (await client.SendAsync(request)).StatusCode;
    }

    [Fact]
    public async Task EntraAssertionIsTradedForAnAccessTokenThatOpensScim()
    {
        var client = await StartBridge();
        var token = await AccessToken(await RequestToken(client, Assertion()));

        Assert.Equal(HttpStatusCode.OK, await GetUsers(client, token));
        // The static token keeps working alongside, so a tenant can migrate without downtime.
        Assert.Equal(HttpStatusCode.OK, await GetUsers(client, StaticToken));
    }

    [Fact]
    public async Task EntrasAssertionIsNotItselfAnAccessToken()
    {
        var client = await StartBridge();
        Assert.Equal(HttpStatusCode.Unauthorized, await GetUsers(client, Assertion()));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetUsers(client, "garbage"));
    }

    [Fact]
    public async Task AccessTokenWorksOnEveryReplicaWithTheSameSigningKey()
    {
        var first = await StartBridge();
        var second = await StartBridge();
        var token = await AccessToken(await RequestToken(first, Assertion()));
        Assert.Equal(HttpStatusCode.OK, await GetUsers(second, token));
    }

    [Fact]
    public async Task AccessTokenFromAnotherSigningKeyIsRejected()
    {
        var first = await StartBridge();
        var other = await StartBridge(new()
        {
            ["Scim:Auth:WorkloadIdentityFederation:SigningKeys:0"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        });
        var token = await AccessToken(await RequestToken(first, Assertion()));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetUsers(other, token));
    }

    [Fact]
    public async Task AssertionCanBeUsedOnlyOnce()
    {
        var client = await StartBridge();
        var assertion = Assertion();
        await AccessToken(await RequestToken(client, assertion));
        Assert.Equal(HttpStatusCode.Unauthorized, (await RequestToken(client, assertion)).StatusCode);
    }

    public static TheoryData<string> BadAssertions => ["wrong-issuer", "v1-issuer", "wrong-audience", "wrong-azp", "expired", "foreign-key", "unsigned"];

    [Theory]
    [MemberData(nameof(BadAssertions))]
    public async Task RejectsAssertionsEntraDidNotIssueForThisBridge(string kind)
    {
        var client = await StartBridge();
        var assertion = kind switch
        {
            "wrong-issuer" => Assertion(iss: "https://login.microsoftonline.com/00000000-0000-0000-0000-000000000000/v2.0"),
            "v1-issuer" => Assertion(iss: $"https://sts.windows.net/{Tenant}/"),
            "wrong-audience" => Assertion(aud: "api://someone-else"),
            "wrong-azp" => Assertion(azp: "00000000-0000-0000-0000-000000000001"),
            "expired" => Assertion(expires: DateTime.UtcNow.AddMinutes(-10)),
            "foreign-key" => Assertion(key: NewRsaKey("entra-key-1")), // same kid, different key
            "unsigned" => new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = Issuer, Audience = Audience, Expires = DateTime.UtcNow.AddHours(1),
                Claims = new Dictionary<string, object> { ["azp"] = Azp, ["uti"] = "x" },
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };

        var response = await RequestToken(client, assertion);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        Assert.Equal("invalid_client", body["error"]!.GetValue<string>());
    }

    [Fact]
    public async Task RejectsWrongClientIdAndGrantType()
    {
        var client = await StartBridge();
        Assert.Equal(HttpStatusCode.Unauthorized, (await RequestToken(client, Assertion(), clientId: "someone-else")).StatusCode);

        var response = await RequestToken(client, Assertion(), grantType: "password");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("unsupported_grant_type", JsonNode.Parse(await response.Content.ReadAsStringAsync())!["error"]!.GetValue<string>());

        var json = await client.PostAsJsonAsync("/oauth2/token", new { grant_type = "client_credentials" });
        Assert.Equal(HttpStatusCode.BadRequest, json.StatusCode);
    }

    [Fact]
    public async Task RequiresSubjectWhenConfigured()
    {
        var client = await StartBridge(new() { ["Scim:Auth:WorkloadIdentityFederation:Subject"] = "another-subject" });
        Assert.Equal(HttpStatusCode.Unauthorized, (await RequestToken(client, Assertion())).StatusCode);
    }

    [Fact]
    public async Task RefetchesEntraKeysWhenAnUnknownKeyIdAppears()
    {
        var client = await StartBridge();
        var rotated = NewRsaKey("entra-key-2");
        _keySource.NextKeys = [_entraKey, rotated];

        var token = await AccessToken(await RequestToken(client, Assertion(key: rotated)));
        Assert.Equal(1, _keySource.Refreshes);
        Assert.Equal(HttpStatusCode.OK, await GetUsers(client, token));
    }

    [Fact]
    public async Task ServesTokenEndpointAtConfiguredPath()
    {
        var client = await StartBridge(new() { ["Scim:Auth:WorkloadIdentityFederation:TokenPath"] = "/scim/token" });
        Assert.Equal(HttpStatusCode.NotFound, (await RequestToken(client, Assertion())).StatusCode);
        var response = await client.PostAsync("/scim/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = ClientId,
            ["client_assertion_type"] = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer",
            ["client_assertion"] = Assertion(),
        }));
        await AccessToken(response);
    }

    [Theory]
    [InlineData("AuthorizedParty", "", "AuthorizedParty is required")]
    [InlineData("Issuer", "http://login.microsoftonline.com/x/v2.0", "https")]
    [InlineData("SigningKeys:0", "c2hvcnQ=", "32 bytes")]
    public async Task RefusesToStartWithIncompleteSettings(string key, string value, string message)
    {
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            StartBridge(new() { ["Scim:Auth:WorkloadIdentityFederation:" + key] = value }));
        Assert.Contains(message, ex.Message);
    }

    [Fact]
    public async Task WorksWithoutStaticTokensAndWithAnEphemeralKey()
    {
        var client = await StartBridge(new()
        {
            ["Scim:Auth:BearerTokens:0"] = "",
            ["Scim:Auth:WorkloadIdentityFederation:SigningKeys:0"] = "",
        });
        var token = await AccessToken(await RequestToken(client, Assertion()));
        Assert.Equal(HttpStatusCode.OK, await GetUsers(client, token));
        Assert.Equal(HttpStatusCode.Unauthorized, await GetUsers(client, StaticToken));
    }

    /// <summary>Stands in for Entra's JWKS endpoint; the next refresh serves <see cref="NextKeys"/>.</summary>
    private sealed class MutableKeySource(SecurityKey key) : IConfigurationManager<OpenIdConnectConfiguration>
    {
        private OpenIdConnectConfiguration _current = Config([key]);
        public SecurityKey[]? NextKeys { get; set; }
        public int Refreshes { get; private set; }

        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(CancellationToken cancel) => Task.FromResult(_current);

        public void RequestRefresh()
        {
            Refreshes++;
            if (NextKeys is { } keys) _current = Config(keys);
        }

        private static OpenIdConnectConfiguration Config(IEnumerable<SecurityKey> keys)
        {
            var config = new OpenIdConnectConfiguration();
            foreach (var k in keys) config.SigningKeys.Add(k);
            return config;
        }
    }
}
