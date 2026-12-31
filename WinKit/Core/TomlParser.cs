using System.Globalization;
using System.Text;

namespace WinKit.Core;

internal abstract record TomlValue;
internal sealed record TomlString(string Value) : TomlValue;
internal sealed record TomlInteger(long Value) : TomlValue;
internal sealed record TomlFloat(double Value) : TomlValue;
internal sealed record TomlBoolean(bool Value) : TomlValue;
internal sealed record TomlArray(List<TomlValue> Items) : TomlValue;
internal sealed record TomlTable(Dictionary<string, TomlValue> Entries) : TomlValue;

/// <summary>
/// Zero-dependency TOML v1.0 parser supporting tables, arrays of tables, dotted keys,
/// basic/literal/multiline strings, numbers, booleans, arrays, and inline tables.
/// </summary>
internal sealed class TomlParser
{
    private readonly string _src;
    private int _pos;
    private int _line = 1;

    private TomlParser(string src)
    {
        _src = src;
    }

    public static TomlTable Parse(string source)
    {
        var parser = new TomlParser(source);
        return parser.ParseDocument();
    }

    private TomlTable ParseDocument()
    {
        var root = new TomlTable(new Dictionary<string, TomlValue>(StringComparer.Ordinal));
        TomlTable current = root;

        while (true)
        {
            SkipWhitespaceAndCommentsAndNewlines();
            if (IsEof)
            {
                break;
            }

            if (Peek() == '[')
            {
                if (Peek(1) == '[')
                {
                    Advance(2);
                    var path = ParseKeyPath();
                    SkipInlineWhitespace();
                    Expect(']');
                    Expect(']');
                    ExpectLineEndOrEof();
                    current = NavigateArrayOfTables(root, path);
                }
                else
                {
                    Advance(1);
                    var path = ParseKeyPath();
                    SkipInlineWhitespace();
                    Expect(']');
                    ExpectLineEndOrEof();
                    current = NavigateTable(root, path);
                }
            }
            else
            {
                var path = ParseKeyPath();
                SkipInlineWhitespace();
                Expect('=');
                SkipInlineWhitespace();
                TomlValue value = ParseValue();
                ExpectLineEndOrEof();
                AssignDottedKey(current, path, value);
            }
        }

        return root;
    }

    private TomlTable NavigateTable(TomlTable root, List<string> path)
    {
        TomlTable cursor = root;
        for (int i = 0; i < path.Count; i++)
        {
            string key = path[i];
            if (!cursor.Entries.TryGetValue(key, out TomlValue? existing))
            {
                var created = new TomlTable(new Dictionary<string, TomlValue>(StringComparer.Ordinal));
                cursor.Entries[key] = created;
                cursor = created;
            }
            else if (existing is TomlTable tbl)
            {
                cursor = tbl;
            }
            else if (existing is TomlArray arr && arr.Items.Count > 0 && arr.Items[^1] is TomlTable lastTbl && i < path.Count - 1)
            {
                cursor = lastTbl;
            }
            else
            {
                throw Error($"key `{key}` cannot be reopened as a table");
            }
        }
        return cursor;
    }

    private TomlTable NavigateArrayOfTables(TomlTable root, List<string> path)
    {
        TomlTable cursor = root;
        for (int i = 0; i < path.Count - 1; i++)
        {
            string key = path[i];
            if (!cursor.Entries.TryGetValue(key, out TomlValue? existing))
            {
                var created = new TomlTable(new Dictionary<string, TomlValue>(StringComparer.Ordinal));
                cursor.Entries[key] = created;
                cursor = created;
            }
            else if (existing is TomlTable tbl)
            {
                cursor = tbl;
            }
            else if (existing is TomlArray arr && arr.Items.Count > 0 && arr.Items[^1] is TomlTable lastTbl)
            {
                cursor = lastTbl;
            }
            else
            {
                throw Error($"key `{key}` is not a table or array of tables");
            }
        }

        string leaf = path[^1];
        TomlArray targetArray;
        if (!cursor.Entries.TryGetValue(leaf, out TomlValue? leafVal))
        {
            targetArray = new TomlArray([]);
            cursor.Entries[leaf] = targetArray;
        }
        else if (leafVal is TomlArray existingArr)
        {
            targetArray = existingArr;
        }
        else
        {
            throw Error($"key `{leaf}` is already defined as a non-array");
        }

        var entry = new TomlTable(new Dictionary<string, TomlValue>(StringComparer.Ordinal));
        targetArray.Items.Add(entry);
        return entry;
    }

    private void AssignDottedKey(TomlTable table, List<string> path, TomlValue value)
    {
        TomlTable cursor = table;
        for (int i = 0; i < path.Count - 1; i++)
        {
            string key = path[i];
            if (!cursor.Entries.TryGetValue(key, out TomlValue? existing))
            {
                var next = new TomlTable(new Dictionary<string, TomlValue>(StringComparer.Ordinal));
                cursor.Entries[key] = next;
                cursor = next;
            }
            else if (existing is TomlTable nextTbl)
            {
                cursor = nextTbl;
            }
            else
            {
                throw Error($"key `{key}` is already defined as a non-table");
            }
        }

        string finalKey = path[^1];
        if (cursor.Entries.ContainsKey(finalKey))
        {
            throw Error($"duplicate key `{finalKey}`");
        }
        cursor.Entries[finalKey] = value;
    }

    private List<string> ParseKeyPath()
    {
        var keys = new List<string>();
        while (true)
        {
            SkipInlineWhitespace();
            keys.Add(ParseSingleKey());
            SkipInlineWhitespace();
            if (Peek() == '.')
            {
                Advance(1);
                continue;
            }
            break;
        }
        return keys;
    }

    private string ParseSingleKey()
    {
        if (IsEof)
        {
            throw Error("expected key");
        }
        char c = Peek();
        if (c == '"')
        {
            return ParseBasicString();
        }
        if (c == '\'')
        {
            return ParseLiteralString();
        }

        int start = _pos;
        while (!IsEof && IsBareKeyChar(Peek()))
        {
            Advance(1);
        }
        if (_pos == start)
        {
            throw Error($"unexpected character `{c}` while reading key");
        }
        return _src[start.._pos];
    }

    private TomlValue ParseValue()
    {
        if (IsEof)
        {
            throw Error("expected value");
        }
        char c = Peek();
        if (c == '"')
        {
            if (Peek(1) == '"' && Peek(2) == '"')
            {
                return new TomlString(ParseMultilineBasicString());
            }
            return new TomlString(ParseBasicString());
        }
        if (c == '\'')
        {
            if (Peek(1) == '\'' && Peek(2) == '\'')
            {
                return new TomlString(ParseMultilineLiteralString());
            }
            return new TomlString(ParseLiteralString());
        }
        if (c == '[')
        {
            return ParseArray();
        }
        if (c == '{')
        {
            return ParseInlineTable();
        }

        int start = _pos;
        while (!IsEof && !IsValueDelimiter(Peek()))
        {
            Advance(1);
        }
        string token = _src[start.._pos].Trim();
        if (token.Length == 0)
        {
            throw Error("empty value");
        }
        if (token == "true")
        {
            return new TomlBoolean(true);
        }
        if (token == "false")
        {
            return new TomlBoolean(false);
        }
        return ParseNumber(token);
    }

    private TomlValue ParseNumber(string token)
    {
        if (token.StartsWith("0x", StringComparison.Ordinal) || token.StartsWith("0X", StringComparison.Ordinal))
        {
            string digits = StripUnderscores(token[2..]);
            if (long.TryParse(digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long hex))
            {
                return new TomlInteger(hex);
            }
            throw Error($"invalid hex integer `{token}`");
        }
        if (token.StartsWith("0o", StringComparison.Ordinal) || token.StartsWith("0O", StringComparison.Ordinal))
        {
            string digits = StripUnderscores(token[2..]);
            try
            {
                return new TomlInteger(Convert.ToInt64(digits, 8));
            }
            catch
            {
                throw Error($"invalid octal integer `{token}`");
            }
        }
        if (token.StartsWith("0b", StringComparison.Ordinal) || token.StartsWith("0B", StringComparison.Ordinal))
        {
            string digits = StripUnderscores(token[2..]);
            try
            {
                return new TomlInteger(Convert.ToInt64(digits, 2));
            }
            catch
            {
                throw Error($"invalid binary integer `{token}`");
            }
        }

        string clean = StripUnderscores(token);
        if (clean.Contains('.') || clean.Contains('e') || clean.Contains('E'))
        {
            if (double.TryParse(clean, NumberStyles.Float, CultureInfo.InvariantCulture, out double dbl))
            {
                return new TomlFloat(dbl);
            }
            throw Error($"invalid float `{token}`");
        }

        if (long.TryParse(clean, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long integer))
        {
            return new TomlInteger(integer);
        }

        throw Error($"invalid value `{token}`");
    }

    private static string StripUnderscores(string s) => s.Replace("_", string.Empty, StringComparison.Ordinal);

    private TomlArray ParseArray()
    {
        Expect('[');
        var items = new List<TomlValue>();
        while (true)
        {
            SkipWhitespaceAndCommentsAndNewlines();
            if (IsEof)
            {
                throw Error("unterminated array");
            }
            if (Peek() == ']')
            {
                Advance(1);
                return new TomlArray(items);
            }
            items.Add(ParseValue());
            SkipWhitespaceAndCommentsAndNewlines();
            if (Peek() == ',')
            {
                Advance(1);
                continue;
            }
            if (Peek() == ']')
            {
                Advance(1);
                return new TomlArray(items);
            }
            throw Error($"expected `,` or `]` in array, got `{Peek()}`");
        }
    }

    private TomlTable ParseInlineTable()
    {
        Expect('{');
        var table = new TomlTable(new Dictionary<string, TomlValue>(StringComparer.Ordinal));
        SkipInlineWhitespace();
        if (Peek() == '}')
        {
            Advance(1);
            return table;
        }

        while (true)
        {
            SkipInlineWhitespace();
            var path = ParseKeyPath();
            SkipInlineWhitespace();
            Expect('=');
            SkipInlineWhitespace();
            TomlValue value = ParseValue();
            AssignDottedKey(table, path, value);
            SkipInlineWhitespace();
            if (Peek() == ',')
            {
                Advance(1);
                continue;
            }
            if (Peek() == '}')
            {
                Advance(1);
                return table;
            }
            throw Error($"expected `,` or `}}` in inline table, got `{Peek()}`");
        }
    }

    private string ParseBasicString()
    {
        Expect('"');
        var sb = new StringBuilder();
        while (!IsEof)
        {
            char c = Peek();
            if (c == '"')
            {
                Advance(1);
                return sb.ToString();
            }
            if (c is '\n' or '\r')
            {
                throw Error("unterminated basic string");
            }
            if (c == '\\')
            {
                Advance(1);
                sb.Append(ParseEscape());
            }
            else
            {
                sb.Append(c);
                Advance(1);
            }
        }
        throw Error("unterminated basic string");
    }

    private string ParseMultilineBasicString()
    {
        Advance(3); // """
        if (Peek() == '\r' && Peek(1) == '\n')
        {
            Advance(2);
            _line++;
        }
        else if (Peek() == '\n')
        {
            Advance(1);
            _line++;
        }

        var sb = new StringBuilder();
        while (!IsEof)
        {
            if (Peek() == '"' && Peek(1) == '"' && Peek(2) == '"')
            {
                Advance(3);
                while (Peek() == '"')
                {
                    sb.Append('"');
                    Advance(1);
                }
                return sb.ToString();
            }
            char c = Peek();
            if (c == '\\')
            {
                Advance(1);
                if (Peek() is ' ' or '\t' or '\r' or '\n')
                {
                    // Line-ending backslash trims whitespace and newlines.
                    while (!IsEof && Peek() is ' ' or '\t' or '\r' or '\n')
                    {
                        if (Peek() == '\n')
                        {
                            _line++;
                        }
                        Advance(1);
                    }
                }
                else
                {
                    sb.Append(ParseEscape());
                }
            }
            else
            {
                if (c == '\n')
                {
                    _line++;
                }
                sb.Append(c);
                Advance(1);
            }
        }
        throw Error("unterminated multiline basic string");
    }

    private string ParseLiteralString()
    {
        Expect('\'');
        int start = _pos;
        while (!IsEof)
        {
            char c = Peek();
            if (c == '\'')
            {
                string result = _src[start.._pos];
                Advance(1);
                return result;
            }
            if (c is '\n' or '\r')
            {
                throw Error("unterminated literal string");
            }
            Advance(1);
        }
        throw Error("unterminated literal string");
    }

    private string ParseMultilineLiteralString()
    {
        Advance(3); // '''
        if (Peek() == '\r' && Peek(1) == '\n')
        {
            Advance(2);
            _line++;
        }
        else if (Peek() == '\n')
        {
            Advance(1);
            _line++;
        }

        var sb = new StringBuilder();
        while (!IsEof)
        {
            if (Peek() == '\'' && Peek(1) == '\'' && Peek(2) == '\'')
            {
                Advance(3);
                while (Peek() == '\'')
                {
                    sb.Append('\'');
                    Advance(1);
                }
                return sb.ToString();
            }
            char c = Peek();
            if (c == '\n')
            {
                _line++;
            }
            sb.Append(c);
            Advance(1);
        }
        throw Error("unterminated multiline literal string");
    }

    private string ParseEscape()
    {
        if (IsEof)
        {
            throw Error("incomplete escape sequence");
        }
        char esc = Peek();
        Advance(1);
        return esc switch
        {
            'b' => "\b",
            't' => "\t",
            'n' => "\n",
            'f' => "\f",
            'r' => "\r",
            '"' => "\"",
            '\\' => "\\",
            'u' => ParseUnicodeEscape(4),
            'U' => ParseUnicodeEscape(8),
            _ => throw Error($"invalid escape sequence `\\{esc}`"),
        };
    }

    private string ParseUnicodeEscape(int hexDigits)
    {
        if (_pos + hexDigits > _src.Length)
        {
            throw Error("truncated unicode escape");
        }
        string slice = _src[_pos..(_pos + hexDigits)];
        Advance(hexDigits);
        if (!int.TryParse(slice, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int cp))
        {
            throw Error($"invalid unicode escape `{slice}`");
        }
        try
        {
            return char.ConvertFromUtf32(cp);
        }
        catch
        {
            throw Error($"invalid unicode scalar value `0x{slice}`");
        }
    }

    private void ExpectLineEndOrEof()
    {
        SkipInlineWhitespace();
        if (IsEof)
        {
            return;
        }
        if (Peek() == '#')
        {
            SkipComment();
        }
        if (IsEof)
        {
            return;
        }
        if (Peek() == '\r')
        {
            Advance(1);
            if (Peek() == '\n')
            {
                Advance(1);
            }
            _line++;
            return;
        }
        if (Peek() == '\n')
        {
            Advance(1);
            _line++;
            return;
        }
        throw Error($"unexpected trailing character `{Peek()}`");
    }

    private void SkipInlineWhitespace()
    {
        while (!IsEof && Peek() is ' ' or '\t')
        {
            Advance(1);
        }
    }

    private void SkipComment()
    {
        while (!IsEof && Peek() is not '\n' and not '\r')
        {
            Advance(1);
        }
    }

    private void SkipWhitespaceAndCommentsAndNewlines()
    {
        while (!IsEof)
        {
            char c = Peek();
            if (c is ' ' or '\t' or '\r')
            {
                Advance(1);
            }
            else if (c == '\n')
            {
                Advance(1);
                _line++;
            }
            else if (c == '#')
            {
                SkipComment();
            }
            else
            {
                break;
            }
        }
    }

    private static bool IsBareKeyChar(char c)
        => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-';

    private static bool IsValueDelimiter(char c)
        => c is ' ' or '\t' or '\r' or '\n' or '#' or ',' or ']' or '}';

    private bool IsEof => _pos >= _src.Length;

    private char Peek(int offset = 0) => _pos + offset < _src.Length ? _src[_pos + offset] : '\0';

    private void Advance(int count) => _pos += count;

    private void Expect(char expected)
    {
        if (IsEof || Peek() != expected)
        {
            throw Error($"expected `{expected}`");
        }
        Advance(1);
    }

    private WinException Error(string message) => WinException.Io($"toml line {_line}: {message}");
}
