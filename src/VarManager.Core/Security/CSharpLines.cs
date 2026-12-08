namespace VarManager.Core.Security;

/// <summary>
/// Splits C# source into lines twice over for the security rules (U1-4): <see cref="Text"/> with
/// comments blanked (strings kept, so paths and encoded blobs in them can be found), and
/// <see cref="Code"/> with comments, string contents and preprocessor lines blanked (so an API name
/// only counts where it is code). Blanked characters become spaces, so offsets, columns and line
/// numbers stay the same in all three (source, Text, Code).
/// <para>
/// A small lexer over the whole file, not a parser. It knows // and /* */ comments; "…", @"…" (which
/// may span lines), $"…", $@"…" and @$"…" strings; '…' char literals; and escapes in each. In
/// interpolated strings the {…} holes are code again (with {{ and }} as escapes, and strings nested
/// inside holes). A preprocessor line (#region, #if …) never changes the lexer's state, so a quote or
/// comment opener in it can't hide the code that follows. In the code view, the verbatim-identifier
/// '@' (@Process, Process.@Start) is blanked so names match the rules.
/// </para>
/// </summary>
public sealed class CSharpLines
{
    private const int CodeFrame = 0;
    private const int StringFrame = 1;
    private const int BlockCommentFrame = 2;

    private sealed class Frame
    {
        public int Kind;

        /// <summary>Code: an interpolation hole rather than the top level.</summary>
        public bool IsHole;

        /// <summary>Hole: braces opened inside it and not yet closed.</summary>
        public int Depth;

        public bool Verbatim;

        public bool Interpolated;

        /// <summary>String: the closing quote, " or '.</summary>
        public char Quote;
    }

    private CSharpLines(IReadOnlyList<string> text, IReadOnlyList<string> code)
    {
        Text = text;
        Code = code;
    }

    public IReadOnlyList<string> Text { get; }

    public IReadOnlyList<string> Code { get; }

    public static CSharpLines Split(string source)
    {
        var n = source.Length;
        var text = source.ToCharArray();
        var code = source.ToCharArray();
        var stack = new Stack<Frame>();
        stack.Push(new Frame { Kind = CodeFrame });
        var lineStart = true;
        var i = 0;

        void BlankCode(int at, int count)
        {
            for (var k = at; k < at + count && k < n; k++)
            {
                if (code[k] is not ('\n' or '\r'))
                    code[k] = ' ';
            }
        }

        void BlankBoth(int at, int count)
        {
            BlankCode(at, count);
            for (var k = at; k < at + count && k < n; k++)
            {
                if (text[k] is not ('\n' or '\r'))
                    text[k] = ' ';
            }
        }

        while (i < n)
        {
            var ch = source[i];
            var next = i + 1 < n ? source[i + 1] : '\0';
            var frame = stack.Peek();

            if (frame.Kind == BlockCommentFrame)
            {
                if (ch == '*' && next == '/')
                {
                    BlankBoth(i, 2);
                    stack.Pop();
                    i += 2;
                }
                else
                {
                    BlankBoth(i, 1);
                    i++;
                }
                if (ch == '\n')
                    lineStart = true;
                continue;
            }

            if (frame.Kind == StringFrame)
            {
                if (ch == '\n' && !frame.Verbatim)
                {
                    // A regular string or char literal can't run past its line: the code goes on.
                    stack.Pop();
                    continue;
                }
                if (!frame.Verbatim && ch == '\\' && i + 1 < n && next != '\n')
                {
                    BlankCode(i, 2);
                    i += 2;
                    continue;
                }
                if (frame.Verbatim && ch == '"' && next == '"')
                {
                    BlankCode(i, 2);
                    i += 2;
                    continue;
                }
                if (ch == frame.Quote)
                {
                    stack.Pop();
                    i++;
                    continue;
                }
                if (frame.Interpolated && ch == '{')
                {
                    if (next == '{')
                    {
                        BlankCode(i, 2);
                        i += 2;
                        continue;
                    }
                    // A hole: code again until its own closing brace.
                    stack.Push(new Frame { Kind = CodeFrame, IsHole = true });
                    i++;
                    continue;
                }
                if (frame.Interpolated && ch == '}' && next == '}')
                {
                    BlankCode(i, 2);
                    i += 2;
                    continue;
                }
                if (ch == '\n')
                    lineStart = true;
                BlankCode(i, 1);
                i++;
                continue;
            }

            // Code: the top level, or a hole in an interpolated string.
            if (ch == '\n')
            {
                lineStart = true;
                i++;
                continue;
            }
            if (lineStart && char.IsWhiteSpace(ch))
            {
                i++;
                continue;
            }
            if (lineStart && ch == '#' && !frame.IsHole)
            {
                // A preprocessor line: kept in Text, blanked in Code, and no change of state.
                var end = source.IndexOf('\n', i);
                if (end < 0)
                    end = n;
                BlankCode(i, end - i);
                i = end;
                continue;
            }
            lineStart = false;

            if (ch == '/' && next == '/')
            {
                var end = source.IndexOf('\n', i);
                if (end < 0)
                    end = n;
                BlankBoth(i, end - i);
                i = end;
                continue;
            }
            if (ch == '/' && next == '*')
            {
                stack.Push(new Frame { Kind = BlockCommentFrame });
                BlankBoth(i, 2);
                i += 2;
                continue;
            }

            var third = i + 2 < n ? source[i + 2] : '\0';
            if (ch == '"')
            {
                stack.Push(new Frame { Kind = StringFrame, Quote = '"' });
                i++;
                continue;
            }
            if (ch == '\'')
            {
                stack.Push(new Frame { Kind = StringFrame, Quote = '\'' });
                i++;
                continue;
            }
            if (ch == '@' && next == '"')
            {
                stack.Push(new Frame { Kind = StringFrame, Quote = '"', Verbatim = true });
                i += 2;
                continue;
            }
            if (ch == '$' && next == '"')
            {
                stack.Push(new Frame { Kind = StringFrame, Quote = '"', Interpolated = true });
                i += 2;
                continue;
            }
            if (((ch == '$' && next == '@') || (ch == '@' && next == '$')) && third == '"')
            {
                stack.Push(new Frame { Kind = StringFrame, Quote = '"', Verbatim = true, Interpolated = true });
                i += 3;
                continue;
            }
            if (ch == '@' && (char.IsLetter(next) || next == '_'))
            {
                // A verbatim identifier (@Process): the name is the same without the @.
                BlankCode(i, 1);
                i++;
                continue;
            }
            if (frame.IsHole)
            {
                if (ch == '{')
                {
                    frame.Depth++;
                }
                else if (ch == '}')
                {
                    if (frame.Depth == 0)
                    {
                        stack.Pop();
                        i++;
                        continue;
                    }
                    frame.Depth--;
                }
            }
            i++;
        }

        return new CSharpLines(Lines(new string(text)), Lines(new string(code)));
    }

    private static List<string> Lines(string all) =>
        all.Split('\n').Select(l => l.EndsWith('\r') ? l[..^1] : l).ToList();
}
