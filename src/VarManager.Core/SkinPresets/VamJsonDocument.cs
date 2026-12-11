using System.Globalization;
using System.Text;

namespace VarManager.Core.SkinPresets;

/// <summary>A value in a <see cref="VamJsonDocument"/>, with the span of its text.</summary>
public abstract class VamJsonNode
{
    /// <summary>Where the value's text starts in <see cref="VamJsonDocument.Text"/>.</summary>
    public int Start { get; internal set; }

    /// <summary>Where the value's text ends (exclusive).</summary>
    public int End { get; internal set; }
}

/// <summary>A string, or a bare token (a number, true, false, null or anything else unquoted).</summary>
public sealed class VamJsonValue : VamJsonNode
{
    /// <summary>True for a quoted string; false for a bare token.</summary>
    public bool IsString { get; internal set; }

    /// <summary>The string's decoded text, or a bare token's text as written.</summary>
    public string Text { get; internal set; } = "";
}

/// <summary>One <c>"name" : value</c> pair of an object.</summary>
public sealed class VamJsonMember
{
    public string Name { get; internal set; } = "";

    /// <summary>Where the member's name (its opening quote) starts.</summary>
    public int NameStart { get; internal set; }

    public VamJsonNode Value { get; internal set; } = null!;
}

public sealed class VamJsonObject : VamJsonNode
{
    public List<VamJsonMember> Members { get; } = [];

    /// <summary>
    /// The member called <paramref name="name"/> (ordinal, as VaM's SimpleJSON matches). A repeated name
    /// gives the last one, which is the one VaM keeps.
    /// </summary>
    public VamJsonMember? Find(string name)
    {
        for (var i = Members.Count - 1; i >= 0; i--)
            if (string.Equals(Members[i].Name, name, StringComparison.Ordinal))
                return Members[i];
        return null;
    }

    /// <summary>The value of <paramref name="name"/> when it is a string or bare token, else null.</summary>
    public string? Text(string name) => Find(name)?.Value is VamJsonValue v ? v.Text : null;
}

public sealed class VamJsonArray : VamJsonNode
{
    public List<VamJsonNode> Items { get; } = [];
}

/// <summary>
/// A JSON document that keeps its text exactly as written (T13-1). Parsing records where every value
/// sits in the text; an edit replaces only that value's characters (or inserts one member) and the
/// rest of the text is left alone, so reading and writing an unchanged file gives the same bytes and
/// editing one field changes only that field.
/// </summary>
/// <remarks>
/// <para>Lenient, like VaM's SimpleJSON and Phase 1's readers: a UTF-8 byte order mark, <c>//</c> and
/// <c>/* */</c> comments, trailing commas, single-quoted strings and bare tokens are accepted. A BOM is
/// remembered and written back. Values are never converted: VaM writes numbers and booleans as strings
/// (<c>"0.65"</c>, <c>"true"</c>) and they stay strings; a bare token stays the token it was.</para>
/// <para>New text (a new member, a new storable) is written the way VaM writes JSON: three-space indents,
/// <c>"key" : value</c>, <c>", \n"</c> between members; see <see cref="Write"/>.</para>
/// <para>The document is immutable: an edit returns a new document parsed from the new text.</para>
/// </remarks>
public sealed class VamJsonDocument
{
    private const char Bom = '﻿';

    /// <summary>
    /// The deepest nesting read. VaM presets nest about five levels; deeper text is a format error
    /// rather than a stack overflow, which would end the app.
    /// </summary>
    public const int MaxDepth = 256;

    private VamJsonDocument(string text, bool hasBom, VamJsonNode root)
    {
        Text = text;
        HasBom = hasBom;
        Root = root;
    }

    /// <summary>The text without the byte order mark.</summary>
    public string Text { get; }

    /// <summary>Whether the text started with a byte order mark; it is written back.</summary>
    public bool HasBom { get; }

    public VamJsonNode Root { get; }

    /// <summary>The line break new text uses: CRLF when the file already uses it, else LF as VaM writes.</summary>
    private string NewLine => Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";

    /// <summary>The text as it would be written, with the BOM if the source had one.</summary>
    public string ToJson() => HasBom ? Bom + Text : Text;

    /// <summary>The document as UTF-8 bytes, with a BOM only when the source had one.</summary>
    public byte[] ToBytes() => new UTF8Encoding(HasBom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(Text)).ToArray();

    /// <summary>Parses <paramref name="text"/>. Throws <see cref="FormatException"/>, with the position, when it isn't JSON.</summary>
    public static VamJsonDocument Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var hasBom = text.Length > 0 && text[0] == Bom;
        if (hasBom)
            text = text[1..];
        var parser = new Parser(text);
        var root = parser.ReadDocument();
        return new VamJsonDocument(text, hasBom, root);
    }

    /// <summary>Decodes UTF-8 bytes (BOM remembered) and parses them.</summary>
    public static VamJsonDocument Parse(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new UTF8Encoding(false).GetString(bytes, hasBom ? 3 : 0, bytes.Length - (hasBom ? 3 : 0));
        return Parse(hasBom ? Bom + text : text);
    }

    // ---- Edits ---------------------------------------------------------------------------------

    /// <summary>
    /// Sets <paramref name="name"/> in <paramref name="target"/> to <paramref name="value"/> (anything
    /// <see cref="Write"/> takes). An existing member keeps its place and only its value's text changes;
    /// a new one is added after the last member, indented like it.
    /// </summary>
    public VamJsonDocument Set(VamJsonObject target, string name, object value)
    {
        var existing = target.Find(name);
        if (existing is not null)
        {
            var depth = DepthOf(existing.NameStart);
            return Replace(existing.Value.Start, existing.Value.End, Write(value, depth, NewLine));
        }
        return Insert(target, name, value);
    }

    /// <summary>Removes every member called <paramref name="name"/> from <paramref name="target"/>, with its separator.</summary>
    public VamJsonDocument Remove(VamJsonObject target, string name)
    {
        var doc = this;
        while (true)
        {
            var obj = doc.Locate(target);
            var index = obj.Members.FindLastIndex(m => string.Equals(m.Name, name, StringComparison.Ordinal));
            if (index < 0)
                return doc;
            int start, end;
            if (index > 0)
            {
                // ", \n   "name" : value" after the previous member.
                start = obj.Members[index - 1].Value.End;
                end = obj.Members[index].Value.End;
            }
            else if (obj.Members.Count > 1)
            {
                start = obj.Members[0].NameStart;
                end = obj.Members[1].NameStart;
            }
            else
            {
                // The only member: "{ }", as VaM writes an empty object.
                start = obj.Start + 1;
                end = obj.End - 1;
                doc = doc.Replace(start, end, " ");
                continue;
            }
            doc = doc.Replace(start, end, "");
        }
    }

    /// <summary>Adds <paramref name="value"/> as the last item of <paramref name="target"/>.</summary>
    public VamJsonDocument Append(VamJsonArray target, object value)
    {
        if (target.Items.Count == 0)
        {
            var depth = DepthOf(target.Start);
            var nl = NewLine;
            return Replace(target.Start, target.End, "[ " + nl + Indent(depth + 1) + Write(value, depth + 1, nl) + nl + Indent(depth) + "]");
        }
        var last = target.Items[^1];
        var itemDepth = DepthOf(last.Start);
        return Replace(last.End, last.End, ", " + NewLine + Indent(itemDepth) + Write(value, itemDepth, NewLine));
    }

    /// <summary>The text with [<paramref name="start"/>, <paramref name="end"/>) replaced, parsed again.</summary>
    public VamJsonDocument Replace(int start, int end, string replacement)
    {
        if (start < 0 || end < start || end > Text.Length)
            throw new ArgumentOutOfRangeException(nameof(start));
        var text = string.Concat(Text.AsSpan(0, start), replacement, Text.AsSpan(end));
        var root = new Parser(text).ReadDocument();
        return new VamJsonDocument(text, HasBom, root);
    }

    /// <summary>The object in this document at the same place as <paramref name="node"/> (from this or an earlier parse of the same text).</summary>
    private VamJsonObject Locate(VamJsonObject node) =>
        Find(Root, node.Start) as VamJsonObject ?? throw new InvalidOperationException("The object isn't in this document.");

    private static VamJsonNode? Find(VamJsonNode node, int start)
    {
        if (node.Start == start)
            return node;
        if (start < node.Start || start >= node.End)
            return null;
        IEnumerable<VamJsonNode> children = node switch
        {
            VamJsonObject o => o.Members.Select(m => m.Value),
            VamJsonArray a => a.Items,
            _ => [],
        };
        foreach (var child in children)
            if (Find(child, start) is { } found)
                return found;
        return null;
    }

    private VamJsonDocument Insert(VamJsonObject target, string name, object value)
    {
        if (target.Members.Count == 0)
        {
            var depth = DepthOf(target.Start);
            var nl = NewLine;
            return Replace(target.Start, target.End,
                "{ " + nl + Indent(depth + 1) + Write(name, 0) + " : " + Write(value, depth + 1, nl) + nl + Indent(depth) + "}");
        }
        var last = target.Members[^1];
        var memberDepth = DepthOf(last.NameStart);
        return Replace(last.Value.End, last.Value.End,
            ", " + NewLine + Indent(memberDepth) + Write(name, 0) + " : " + Write(value, memberDepth, NewLine));
    }

    /// <summary>
    /// The indent level of the line <paramref name="position"/> is on, in VaM's three-space steps: the
    /// line's leading spaces (a tab counts as one step) divided by three.
    /// </summary>
    private int DepthOf(int position)
    {
        var lineStart = position;
        while (lineStart > 0 && Text[lineStart - 1] != '\n')
            lineStart--;
        var spaces = 0;
        for (var i = lineStart; i < Text.Length && (Text[i] == ' ' || Text[i] == '\t'); i++)
            spaces += Text[i] == '\t' ? 3 : 1;
        return spaces / 3;
    }

    private static string Indent(int depth) => new(' ', depth * 3);

    // ---- Writing -------------------------------------------------------------------------------

    /// <summary>
    /// Writes a value the way VaM does, starting at indent level <paramref name="depth"/> (the first line
    /// isn't indented: it follows a key or an indent already written). Takes a string (written quoted),
    /// a parsed node (strings re-escaped, bare tokens as written), an ordered list of key-value pairs
    /// (an object) or a list (an array).
    /// </summary>
    public static string Write(object? value, int depth) => Write(value, depth, "\n");

    /// <summary>
    /// <see cref="Write(object?, int)"/> with <paramref name="newLine"/> as the line break (strings escape
    /// their own line breaks, so only the layout's breaks change).
    /// </summary>
    public static string Write(object? value, int depth, string newLine)
    {
        var text = new StringBuilder();
        WriteValue(text, value, depth);
        return newLine == "\n" ? text.ToString() : text.Replace("\n", newLine).ToString();
    }

    /// <summary>The whole tree written fresh in VaM's format (no BOM). For checking that a parse kept everything.</summary>
    public string Rewrite() => Write(Root, 0);

    private static void WriteValue(StringBuilder text, object? value, int depth)
    {
        switch (value)
        {
            case null:
                text.Append("null");
                break;
            case string s:
                WriteString(text, s);
                break;
            case VamJsonValue v:
                if (v.IsString)
                    WriteString(text, v.Text);
                else
                    text.Append(v.Text);
                break;
            case VamJsonObject o:
                WriteObject(text, o.Members.Select(m => new KeyValuePair<string, object?>(m.Name, m.Value)).ToList(), depth);
                break;
            case VamJsonArray a:
                WriteArray(text, a.Items.Cast<object?>().ToList(), depth);
                break;
            case IEnumerable<KeyValuePair<string, object?>> pairs:
                WriteObject(text, pairs.ToList(), depth);
                break;
            case IEnumerable<KeyValuePair<string, string>> stringPairs:
                WriteObject(text, stringPairs.Select(p => new KeyValuePair<string, object?>(p.Key, p.Value)).ToList(), depth);
                break;
            case bool b:
                WriteString(text, b ? "true" : "false");
                break;
            case IFormattable number:
                WriteString(text, number.ToString(null, CultureInfo.InvariantCulture));
                break;
            case System.Collections.IEnumerable list:
                WriteArray(text, list.Cast<object?>().ToList(), depth);
                break;
            default:
                WriteString(text, value.ToString() ?? "");
                break;
        }
    }

    private static void WriteObject(StringBuilder text, List<KeyValuePair<string, object?>> members, int depth)
    {
        if (members.Count == 0)
        {
            text.Append("{ }");
            return;
        }
        text.Append("{ \n");
        for (var i = 0; i < members.Count; i++)
        {
            if (i > 0)
                text.Append(", \n");
            text.Append(' ', (depth + 1) * 3);
            WriteString(text, members[i].Key);
            text.Append(" : ");
            WriteValue(text, members[i].Value, depth + 1);
        }
        text.Append('\n').Append(' ', depth * 3).Append('}');
    }

    private static void WriteArray(StringBuilder text, List<object?> items, int depth)
    {
        if (items.Count == 0)
        {
            text.Append("[ ]");
            return;
        }
        text.Append("[ \n");
        for (var i = 0; i < items.Count; i++)
        {
            if (i > 0)
                text.Append(", \n");
            text.Append(' ', (depth + 1) * 3);
            WriteValue(text, items[i], depth + 1);
        }
        text.Append('\n').Append(' ', depth * 3).Append(']');
    }

    /// <summary>Escapes the way VaM's SimpleJSON does; other control characters as <c>\u</c> escapes.</summary>
    private static void WriteString(StringBuilder text, string value)
    {
        text.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '"': text.Append("\\\""); break;
                case '\\': text.Append("\\\\"); break;
                case '\n': text.Append("\\n"); break;
                case '\r': text.Append("\\r"); break;
                case '\t': text.Append("\\t"); break;
                case '\b': text.Append("\\b"); break;
                case '\f': text.Append("\\f"); break;
                default:
                    if (c < ' ')
                        text.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        text.Append(c);
                    break;
            }
        }
        text.Append('"');
    }

    // ---- Parsing -------------------------------------------------------------------------------

    private sealed class Parser(string text)
    {
        private int _at;
        private int _depth;

        public VamJsonNode ReadDocument()
        {
            var root = ReadValue();
            SkipSpace();
            if (_at < text.Length)
                throw Error("Unexpected text after the end of the JSON");
            return root;
        }

        private VamJsonNode ReadValue()
        {
            SkipSpace();
            if (_at >= text.Length)
                throw Error("The JSON ends too early");
            if (text[_at] is '{' or '[')
            {
                if (++_depth > MaxDepth)
                    throw Error($"The JSON nests deeper than {MaxDepth} levels");
                VamJsonNode container = text[_at] == '{' ? ReadObject() : ReadArray();
                _depth--;
                return container;
            }
            return text[_at] is '"' or '\'' ? ReadString() : ReadToken();
        }

        private VamJsonObject ReadObject()
        {
            var obj = new VamJsonObject { Start = _at };
            _at++;
            while (true)
            {
                SkipSpace();
                if (_at >= text.Length)
                    throw Error("An object isn't closed");
                if (text[_at] == '}')
                {
                    _at++;
                    obj.End = _at;
                    return obj;
                }
                if (text[_at] == ',')
                {
                    // A trailing or doubled comma.
                    _at++;
                    continue;
                }
                var nameStart = _at;
                var name = text[_at] is '"' or '\'' ? ReadString().Text : ReadToken().Text;
                SkipSpace();
                if (_at >= text.Length || text[_at] != ':')
                    throw Error($"Expected ':' after \"{name}\"");
                _at++;
                var value = ReadValue();
                obj.Members.Add(new VamJsonMember { Name = name, NameStart = nameStart, Value = value });
                SkipSpace();
                if (_at < text.Length && text[_at] == ',')
                    _at++;
                else if (_at < text.Length && text[_at] != '}')
                    throw Error("Expected ',' or '}'");
            }
        }

        private VamJsonArray ReadArray()
        {
            var array = new VamJsonArray { Start = _at };
            _at++;
            while (true)
            {
                SkipSpace();
                if (_at >= text.Length)
                    throw Error("An array isn't closed");
                if (text[_at] == ']')
                {
                    _at++;
                    array.End = _at;
                    return array;
                }
                if (text[_at] == ',')
                {
                    _at++;
                    continue;
                }
                array.Items.Add(ReadValue());
                SkipSpace();
                if (_at < text.Length && text[_at] == ',')
                    _at++;
                else if (_at < text.Length && text[_at] != ']')
                    throw Error("Expected ',' or ']'");
            }
        }

        private VamJsonValue ReadString()
        {
            var start = _at;
            var quote = text[_at++];
            var value = new StringBuilder();
            while (true)
            {
                if (_at >= text.Length)
                    throw Error("A string isn't closed");
                var c = text[_at++];
                if (c == quote)
                    break;
                if (c != '\\')
                {
                    value.Append(c);
                    continue;
                }
                if (_at >= text.Length)
                    throw Error("A string isn't closed");
                var e = text[_at++];
                switch (e)
                {
                    case 'n': value.Append('\n'); break;
                    case 'r': value.Append('\r'); break;
                    case 't': value.Append('\t'); break;
                    case 'b': value.Append('\b'); break;
                    case 'f': value.Append('\f'); break;
                    case 'u':
                        if (_at + 4 > text.Length || !int.TryParse(text.AsSpan(_at, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                            throw Error("A \\u escape needs four hex digits");
                        value.Append((char)code);
                        _at += 4;
                        break;
                    default: value.Append(e); break;
                }
            }
            return new VamJsonValue { Start = start, End = _at, IsString = true, Text = value.ToString() };
        }

        private VamJsonValue ReadToken()
        {
            var start = _at;
            while (_at < text.Length && !char.IsWhiteSpace(text[_at]) && text[_at] is not (',' or ':' or '}' or ']' or '{' or '[' or '"' or '\'')
                   && !(text[_at] == '/' && _at + 1 < text.Length && text[_at + 1] is '/' or '*'))
                _at++;
            if (_at == start)
                throw Error($"Unexpected character '{text[_at]}'");
            return new VamJsonValue { Start = start, End = _at, IsString = false, Text = text[start.._at] };
        }

        private void SkipSpace()
        {
            while (_at < text.Length)
            {
                var c = text[_at];
                if (char.IsWhiteSpace(c))
                {
                    _at++;
                }
                else if (c == '/' && _at + 1 < text.Length && text[_at + 1] == '/')
                {
                    while (_at < text.Length && text[_at] != '\n')
                        _at++;
                }
                else if (c == '/' && _at + 1 < text.Length && text[_at + 1] == '*')
                {
                    var close = text.IndexOf("*/", _at + 2, StringComparison.Ordinal);
                    _at = close < 0 ? text.Length : close + 2;
                }
                else
                {
                    return;
                }
            }
        }

        private FormatException Error(string message)
        {
            var line = 1;
            for (var i = 0; i < Math.Min(_at, text.Length); i++)
                if (text[i] == '\n')
                    line++;
            return new FormatException($"{message} (line {line}, character {_at}).");
        }
    }
}
