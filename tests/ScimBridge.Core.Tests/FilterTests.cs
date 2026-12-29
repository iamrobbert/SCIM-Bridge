using System.Text.Json.Nodes;
using ScimBridge.Core.Filtering;
using ScimBridge;

namespace ScimBridge.Core.Tests;

public class FilterTests
{
    private static readonly JsonObject User = JsonNode.Parse("""
        {
          "id": "2819c223",
          "externalId": "AbC",
          "userName": "Bjensen@example.com",
          "active": true,
          "name": { "familyName": "Jensen", "givenName": "Barbara" },
          "emails": [
            { "value": "bjensen@example.com", "type": "work", "primary": true },
            { "value": "babs@jensen.org", "type": "home" }
          ],
          "meta": { "lastModified": "2026-05-13T04:42:34Z" },
          "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User": { "department": "Tour Operations" }
        }
        """)!.AsObject();

    [Theory]
    [InlineData("userName eq \"bjensen@example.com\"", true)] // userName is case-insensitive
    [InlineData("externalId eq \"abc\"", false)]              // externalId is caseExact
    [InlineData("externalId eq \"AbC\"", true)]
    [InlineData("name.familyName co \"ens\"", true)]
    [InlineData("userName sw \"bj\" and active eq true", true)]
    [InlineData("userName sw \"x\" or name.givenName eq \"Barbara\"", true)]
    [InlineData("not (active eq true)", false)]
    [InlineData("emails[type eq \"work\" and value co \"@example.com\"]", true)]
    [InlineData("emails[type eq \"other\"]", false)]
    [InlineData("emails.value ew \".org\"", true)]
    [InlineData("emails co \"jensen.org\"", true)]
    [InlineData("title pr", false)]
    [InlineData("name pr", true)]
    [InlineData("meta.lastModified gt \"2026-01-01T00:00:00Z\"", true)]
    [InlineData("urn:ietf:params:scim:schemas:core:2.0:User:userName eq \"BJENSEN@example.com\"", true)]
    [InlineData("urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department eq \"Tour Operations\"", true)]
    [InlineData("active eq \"True\"", true)] // Entra-style string boolean
    public void Evaluates(string filter, bool expected) =>
        Assert.Equal(expected, FilterEvaluator.Matches(FilterParser.Parse(filter), User));

    [Theory]
    [InlineData("userName eq")]
    [InlineData("userName xx \"a\"")]
    [InlineData("(userName eq \"a\"")]
    [InlineData("userName eq unquoted")]
    [InlineData("userName eq \"open")]
    public void RejectsInvalidFilters(string filter)
    {
        var ex = Assert.Throws<ScimException>(() => FilterParser.Parse(filter));
        Assert.Equal(ScimErrorTypes.InvalidFilter, ex.ScimType);
    }

    [Fact]
    public void FindsRequiredEqualityForConnectors()
    {
        var f = FilterParser.Parse("userName eq \"a\\\"b\" and active eq true");
        Assert.True(f.TryGetRequiredEquality("userName", out var v));
        Assert.Equal("a\"b", v);

        // An "or" doesn't constrain every match, so a connector must not narrow on it.
        var or = FilterParser.Parse("userName eq \"a\" or userName eq \"b\"");
        Assert.False(or.TryGetRequiredEquality("userName", out _));
    }
}
