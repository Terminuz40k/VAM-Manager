using System.Text;

namespace VarManager.Core.Security;

/// <summary>
/// Splits C# source into lines twice over for the security rules (U1-4): <see cref="Text"/> with
/// comments blanked (strings kept, so paths and encoded blobs in them can be found), and
/// <see cref="Code"/> with comments and string contents blanked (so an API name only counts where it
/// is code, not in a comment or a message). Blanked characters become spaces, so columns and line
/// numbers stay the same. A small lexer, not a parser: it knows //, /* */, "…", @"…" (which may span
/// lines), $"…" and '…', which is all old C# (what VaM compiles) has.
/// </summary>
public sealed class CSharpLines
{
    private CSharpLines(IReadOnlyList<string> text, IReadOnlyList<string> code)
    {
        Text = text;
        Code = code;
    }

    public IReadOnlyList<string> Text { get; }

    public IReadOnlyList<string> Code { get; }

    public static CSharpLines Split(string source)
    {
        var lines = source.Split('\n');
        var text = new List<string>(lines.Length);
        var code = new List<string>(lines.Length);
        var inBlockComment = false;
        var inVerbatim = false;
        foreach (var raw in lines)
        {
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            var t = new StringBuilder(line.Length);
            var c = new StringBuilder(line.Length);
            var i = 0;
            while (i < line.Length)
            {
                var ch = line[i];
                var next = i + 1 < line.Length ? line[i + 1] : '\0';
                if (inBlockComment)
                {
                    if (ch == '*' && next == '/')
                    {
                        inBlockComment = false;
                        Blank(t, c, 2);
                        i += 2;
                    }
                    else
                    {
                        Blank(t, c, 1);
                        i++;
                    }
                    continue;
                }
                if (inVerbatim)
                {
                    if (ch == '"' && next == '"')
                    {
                        Keep(t, c, "\"\"", blankCode: true);
                        i += 2;
                    }
                    else if (ch == '"')
                    {
                        inVerbatim = false;
                        Keep(t, c, "\"", blankCode: false);
                        i++;
                    }
                    else
                    {
                        Keep(t, c, ch, blankCode: true);
                        i++;
                    }
                    continue;
                }
                if (ch == '/' && next == '/')
                {
                    Blank(t, c, line.Length - i);
                    break;
                }
                if (ch == '/' && next == '*')
                {
                    inBlockComment = true;
                    Blank(t, c, 2);
                    i += 2;
                    continue;
                }
                // @"…", $@"…" and @$"…": verbatim, may run over several lines.
                if ((ch == '@' && next == '"') || ((ch == '$' && next == '@') || (ch == '@' && next == '$')) && i + 2 < line.Length && line[i + 2] == '"')
                {
                    var prefix = ch == '@' && next == '"' ? 2 : 3;
                    Keep(t, c, line.Substring(i, prefix), blankCode: false);
                    i += prefix;
                    inVerbatim = true;
                    continue;
                }
                if (ch == '"' || ch == '\'')
                {
                    // A regular string or char literal ends on the same line.
                    Keep(t, c, ch, blankCode: false);
                    i++;
                    while (i < line.Length)
                    {
                        var s = line[i];
                        if (s == '\\' && i + 1 < line.Length)
                        {
                            Keep(t, c, line.Substring(i, 2), blankCode: true);
                            i += 2;
                            continue;
                        }
                        if (s == ch)
                        {
                            Keep(t, c, s, blankCode: false);
                            i++;
                            break;
                        }
                        Keep(t, c, s, blankCode: true);
                        i++;
                    }
                    continue;
                }
                Keep(t, c, ch, blankCode: false);
                i++;
            }
            text.Add(t.ToString());
            code.Add(c.ToString());
        }
        return new CSharpLines(text, code);
    }

    private static void Blank(StringBuilder text, StringBuilder code, int count)
    {
        text.Append(' ', count);
        code.Append(' ', count);
    }

    private static void Keep(StringBuilder text, StringBuilder code, char part, bool blankCode)
    {
        text.Append(part);
        code.Append(blankCode ? ' ' : part);
    }

    private static void Keep(StringBuilder text, StringBuilder code, string part, bool blankCode)
    {
        text.Append(part);
        if (blankCode)
            code.Append(' ', part.Length);
        else
            code.Append(part);
    }
}
