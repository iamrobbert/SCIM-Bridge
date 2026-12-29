using System.Text.Json.Nodes;
using ScimBridge.Core.Model;
using ScimBridge.Core.Patching;

namespace ScimBridge.Core.Tests;

public class PatchTests
{
    private static JsonObject Apply(string resource, string operations)
    {
        var json = JsonNode.Parse(resource)!.AsObject();
        var ops = ScimJson.FromNode<PatchRequest>(JsonNode.Parse($$"""{ "Operations": {{operations}} }""")!);
        PatchApplier.Apply(json, ops.Operations);
        return json;
    }

    [Fact]
    public void EntraReplaceWithStringBoolean()
    {
        var r = Apply("""{ "userName": "a", "active": true }""",
            """[ { "op": "Replace", "path": "active", "value": "False" } ]""");
        Assert.False(ScimJson.FromNode<ScimUser>(r).Active);
    }

    [Fact]
    public void EntraReplaceWorkEmailCreatesItWhenMissing()
    {
        var r = Apply("""{ "userName": "a" }""",
            """[ { "op": "Add", "path": "emails[type eq \"work\"].value", "value": "a@example.com" } ]""");
        var user = ScimJson.FromNode<ScimUser>(r);
        Assert.Equal("a@example.com", user.PrimaryEmail);
        Assert.Equal("work", user.Emails![0].Type);
    }

    [Fact]
    public void EntraReplaceWorkEmailUpdatesExisting()
    {
        var r = Apply("""{ "userName": "a", "emails": [ { "type": "work", "value": "old@x.com", "primary": true }, { "type": "home", "value": "h@x.com" } ] }""",
            """[ { "op": "Replace", "path": "emails[type eq \"work\"].value", "value": "new@x.com" } ]""");
        var emails = ScimJson.FromNode<ScimUser>(r).Emails!;
        Assert.Equal(2, emails.Count);
        Assert.Equal("new@x.com", emails.Single(e => e.Type == "work").Value);
    }

    [Fact]
    public void PathlessReplaceWithDottedKeys()
    {
        var r = Apply("""{ "userName": "a", "name": { "givenName": "Old", "familyName": "Keep" } }""",
            """[ { "op": "replace", "value": { "name.givenName": "New", "displayName": "New Keep", "active": false } } ]""");
        var user = ScimJson.FromNode<ScimUser>(r);
        Assert.Equal("New", user.Name!.GivenName);
        Assert.Equal("Keep", user.Name.FamilyName);
        Assert.Equal("New Keep", user.DisplayName);
        Assert.False(user.Active);
    }

    [Fact]
    public void ExtensionAttributeByUrnPath()
    {
        var r = Apply("""{ "userName": "a" }""",
            """[ { "op": "Add", "path": "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User:department", "value": "Sales" } ]""");
        Assert.Equal("Sales", r[ScimSchemas.EnterpriseUser]!["department"]!.GetValue<string>());
    }

    [Fact]
    public void ExtensionObjectWithoutPath()
    {
        var r = Apply("""{ "userName": "a" }""",
            """[ { "op": "add", "value": { "urn:ietf:params:scim:schemas:extension:enterprise:2.0:User": { "employeeNumber": "42" } } } ]""");
        Assert.Equal("42", r[ScimSchemas.EnterpriseUser]!["employeeNumber"]!.GetValue<string>());
    }

    [Fact]
    public void AddToMultiValuedDeduplicates()
    {
        var r = Apply("""{ "members": [ { "value": "1" } ] }""",
            """[ { "op": "add", "path": "members", "value": [ { "value": "1" }, { "value": "2" } ] } ]""");
        Assert.Equal(2, r["members"]!.AsArray().Count);
    }

    [Fact]
    public void RemoveByFilterAndByValue()
    {
        var r = Apply("""{ "members": [ { "value": "1" }, { "value": "2" }, { "value": "3" } ] }""",
            """
            [ { "op": "remove", "path": "members[value eq \"1\"]" },
              { "op": "remove", "path": "members", "value": [ { "value": "2" } ] } ]
            """);
        Assert.Equal("3", r["members"]![0]!["value"]!.GetValue<string>());
    }

    [Fact]
    public void RemovingMissingAttributeIsANoOp()
    {
        var r = Apply("""{ "userName": "a" }""", """[ { "op": "remove", "path": "title" } ]""");
        Assert.Equal("a", r["userName"]!.GetValue<string>());
    }

    [Fact]
    public void AttributeNamesAreCaseInsensitive()
    {
        var r = Apply("""{ "userName": "a", "displayName": "x" }""",
            """[ { "op": "replace", "path": "DISPLAYNAME", "value": "y" } ]""");
        Assert.Equal("y", r["displayName"]!.GetValue<string>());
        Assert.Equal(2, r.Count);
    }
}
