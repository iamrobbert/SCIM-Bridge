namespace ScimBridge.TestKit;

/// <summary>Unique, valid-looking names so the tests can run against a shared, live target system.</summary>
public static class TestNames
{
    public static string UserName() => $"scimtest.{Short()}@example.com";

    public static string GroupName() => $"scimtest-{Short()}";

    public static string Short() => Guid.NewGuid().ToString("N")[..10];
}
