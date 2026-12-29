using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;

namespace ScimBridge.Core.Filtering;

/// <summary>Recursive-descent parser for the full SCIM filter grammar.</summary>
public sealed class FilterParser
{
    private readonly List<Token> _tokens;
    private int _pos;

    private FilterParser(List<Token> tokens) => _tokens = tokens;

    public static FilterNode Parse(string filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            throw ScimException.InvalidFilter("Filter is empty");
        }

        var parser = new FilterParser(Tokenize(filter));
        var node = parser.ParseOr();
        if (parser.Peek().Kind != TokenKind.End)
        {
            throw ScimException.InvalidFilter($"Unexpected '{parser.Peek().Text}' in filter");
        }
        return node;
    }

    private FilterNode ParseOr()
    {
        var left = ParseAnd();
        while (PeekKeyword("or"))
        {
            _pos++;
            left = new LogicalNode(LogicalOp.Or, left, ParseAnd());
        }
        return left;
    }

    private FilterNode ParseAnd()
    {
        var left = ParseUnary();
        while (PeekKeyword("and"))
        {
            _pos++;
            left = new LogicalNode(LogicalOp.And, left, ParseUnary());
        }
        return left;
    }

    private FilterNode ParseUnary()
    {
        if (PeekKeyword("not"))
        {
            _pos++;
            Expect(TokenKind.OpenParen);
            var inner = ParseOr();
            Expect(TokenKind.CloseParen);
            return new NotNode(inner);
        }

        if (Peek().Kind == TokenKind.OpenParen)
        {
            _pos++;
            var inner = ParseOr();
            Expect(TokenKind.CloseParen);
            return inner;
        }

        return ParseAttributeExpression();
    }

    private FilterNode ParseAttributeExpression()
    {
        var attrToken = Expect(TokenKind.Word);
        var path = AttributePath.Parse(attrToken.Text);

        if (Peek().Kind == TokenKind.OpenBracket)
        {
            _pos++;
            var inner = ParseOr();
            Expect(TokenKind.CloseBracket);
            return new ValuePathNode(path, inner);
        }

        var opToken = Expect(TokenKind.Word);
        if (!TryParseOp(opToken.Text, out var op))
        {
            throw ScimException.InvalidFilter($"Unknown operator '{opToken.Text}'");
        }

        if (op == CompareOp.Pr)
        {
            return new CompareNode(path, op, null);
        }

        var valueToken = Next();
        var value = valueToken.Kind switch
        {
            TokenKind.String => JsonValue.Create(valueToken.Text),
            TokenKind.Word => ParseLiteral(valueToken.Text),
            _ => throw ScimException.InvalidFilter($"Expected a value after '{opToken.Text}'"),
        };
        return new CompareNode(path, op, value);
    }

    private static JsonNode? ParseLiteral(string text)
    {
        if (text.Equals("true", StringComparison.OrdinalIgnoreCase)) return JsonValue.Create(true);
        if (text.Equals("false", StringComparison.OrdinalIgnoreCase)) return JsonValue.Create(false);
        if (text.Equals("null", StringComparison.OrdinalIgnoreCase)) return null;
        if (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return JsonValue.Create(d);
        throw ScimException.InvalidFilter($"Invalid value '{text}'. Strings must be quoted.");
    }

    private static bool TryParseOp(string text, out CompareOp op) =>
        Enum.TryParse(text, ignoreCase: true, out op) && text.Length == 2;

    private bool PeekKeyword(string keyword) =>
        Peek().Kind == TokenKind.Word && Peek().Text.Equals(keyword, StringComparison.OrdinalIgnoreCase);

    private Token Peek() => _tokens[_pos];

    private Token Next() => _tokens[_pos++];

    private Token Expect(TokenKind kind)
    {
        var t = Next();
        if (t.Kind != kind)
        {
            throw ScimException.InvalidFilter($"Expected {kind} but found '{t.Text}'");
        }
        return t;
    }

    private static List<Token> Tokenize(string s)
    {
        var tokens = new List<Token>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            switch (c)
            {
                case '(': tokens.Add(new(TokenKind.OpenParen, "(")); i++; continue;
                case ')': tokens.Add(new(TokenKind.CloseParen, ")")); i++; continue;
                case '[': tokens.Add(new(TokenKind.OpenBracket, "[")); i++; continue;
                case ']': tokens.Add(new(TokenKind.CloseBracket, "]")); i++; continue;
                case '"':
                    tokens.Add(new(TokenKind.String, ReadString(s, ref i)));
                    continue;
            }

            var start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('(' or ')' or '[' or ']' or '"'))
            {
                i++;
            }
            tokens.Add(new(TokenKind.Word, s[start..i]));
        }
        tokens.Add(new(TokenKind.End, "<end>"));
        return tokens;
    }

    private static string ReadString(string s, ref int i)
    {
        var sb = new StringBuilder();
        i++; // opening quote
        while (i < s.Length)
        {
            var c = s[i++];
            if (c == '"') return sb.ToString();
            if (c != '\\') { sb.Append(c); continue; }
            if (i >= s.Length) break;
            var e = s[i++];
            switch (e)
            {
                case 'n': sb.Append('\n'); break;
                case 't': sb.Append('\t'); break;
                case 'r': sb.Append('\r'); break;
                case 'b': sb.Append('\b'); break;
                case 'f': sb.Append('\f'); break;
                case 'u' when i + 4 <= s.Length:
                    sb.Append((char)int.Parse(s.AsSpan(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    i += 4;
                    break;
                default: sb.Append(e); break;
            }
        }
        throw ScimException.InvalidFilter("Unterminated string in filter");
    }

    private enum TokenKind { Word, String, OpenParen, CloseParen, OpenBracket, CloseBracket, End }

    private readonly record struct Token(TokenKind Kind, string Text);
}
