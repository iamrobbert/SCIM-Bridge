namespace ScimBridge;

public static class FilterExtensions
{
    /// <summary>
    /// Finds an equality condition on <paramref name="attribute"/> that every match must satisfy:
    /// either the whole filter, or one side of a top-level "and". Connectors use this to turn
    /// Entra's <c>userName eq "x"</c> into a direct lookup.
    /// </summary>
    public static bool TryGetRequiredEquality(this FilterNode? filter, string attribute, out string value, string? subAttribute = null)
    {
        switch (filter)
        {
            case CompareNode { Op: CompareOp.Eq } c when c.Path.Is(attribute, subAttribute) && c.StringValue is { } s:
                value = s;
                return true;
            case LogicalNode { Op: LogicalOp.And } l:
                return l.Left.TryGetRequiredEquality(attribute, out value, subAttribute)
                    || l.Right.TryGetRequiredEquality(attribute, out value, subAttribute);
            default:
                value = "";
                return false;
        }
    }
}
