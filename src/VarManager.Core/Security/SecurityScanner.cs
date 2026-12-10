using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace VarManager.Core.Security;

/// <summary>
/// The security scan of one package (U1-4): finds its plugin code and program files (.cs, .cslist,
/// .dll and the others SecurityRules.json lists) and checks them against the static rules. Only those
/// files are read; a package without any costs one look at the zip's file list, which the scan has
/// open already. Static rules can only point at what code might do: a clean result is not proof that
/// a package is safe.
/// </summary>
public static class SecurityScanner
{
    /// <summary>Lines listed per flag after the first; the rest are counted.</summary>
    public const int MaxListedLines = 9;

    /// <summary>Longest excerpt kept from a matching line.</summary>
    public const int MaxExcerpt = 160;

    /// <summary>Checks a package on disk: for records read before the scan existed, and when the rules change.</summary>
    public static SecurityReport ScanFile(string path, SecurityRules? rules = null)
    {
        rules ??= SecurityRules.Current;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return Scan(zip, rules);
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or ArgumentException)
        {
            // A damaged zip stays damaged: not checked again until the file changes.
            return new SecurityReport { RulesVersion = rules.Version, Verdict = SecurityVerdict.Unchecked, Error = ex.Message };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Locked, or no access right now: no rules version, so the next Refresh tries again.
            return new SecurityReport { RulesVersion = 0, Verdict = SecurityVerdict.Unchecked, Error = ex.Message };
        }
    }

    /// <summary>Checks an open package. Never throws for a damaged entry: it is flagged as unreadable.</summary>
    public static SecurityReport Scan(ZipArchive zip, SecurityRules? rules = null)
    {
        rules ??= SecurityRules.Current;
        var code = zip.Entries
            .Where(e => !e.FullName.EndsWith('/') && rules.IsCode(e.FullName))
            .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (code.Count == 0)
            return new SecurityReport { RulesVersion = rules.Version, Verdict = SecurityVerdict.NoPlugins };

        var flags = new List<SecurityFlag>();
        foreach (var entry in code)
            flags.AddRange(ScanEntry(entry, rules));

        var verdict = flags.Count == 0 ? SecurityVerdict.Clean
            : flags.Any(f => f.Level == SecurityVerdict.PossibleMalware) ? SecurityVerdict.PossibleMalware
            : SecurityVerdict.Suspicious;
        return new SecurityReport
        {
            RulesVersion = rules.Version,
            Verdict = verdict,
            CodeFiles = code.Select(e => e.FullName.Replace('\\', '/')).ToList(),
            Flags = flags,
        };
    }

    /// <summary>Checks one file's text, as if it were the entry <paramref name="path"/> (tests and the scan share this).</summary>
    public static IReadOnlyList<SecurityFlag> ScanText(string path, string source, SecurityRules? rules = null)
    {
        rules ??= SecurityRules.Current;
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var fileRules = rules.PatternRules.Where(r => r.Applies(extension)).ToList();
        if (fileRules.Count == 0)
            return [];

        IReadOnlyList<string> text, code;
        if (extension == ".cs")
        {
            var split = CSharpLines.Split(source);
            text = split.Text;
            code = split.Code;
        }
        else
        {
            text = code = source.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
        }

        // Patterns run over the whole file, not line by line, so a call split over several lines
        // ("Process" on one, ".Start(" on the next) still matches; a match counts on the line it starts.
        var joinedText = string.Join('\n', text);
        var joinedCode = ReferenceEquals(text, code) ? joinedText : string.Join('\n', code);
        // U1-6: for rules marked ignoreImports, the code view without lines that only import a namespace
        // ("using Microsoft.Win32;" does nothing by itself; IDEs add them unasked). An alias
        // ("using R = Microsoft.Win32.Registry;") or "using static" is kept.
        var joinedCodeNoImports = extension == ".cs" && fileRules.Any(r => r.IgnoreImports)
            ? string.Join('\n', code.Select(l => NamespaceImport.IsMatch(l) ? new string(' ', l.Length) : l))
            : joinedCode;
        var lineStarts = LineStarts(joinedText);
        var budget = Stopwatch.StartNew();
        var found = new List<SecurityFlag>();
        foreach (var rule in fileRules)
        {
            var lines = new SortedSet<int>();
            if (rule.Kind == SecurityRule.LineLengthKind)
            {
                for (var i = 0; i < text.Count; i++)
                {
                    if (text[i].TrimEnd().Length >= rule.MinLength)
                        lines.Add(i);
                }
            }
            else if (rule.Pattern is not null)
            {
                try
                {
                    var match = rule.Pattern.Match(!rule.CodeOnly ? joinedText : rule.IgnoreImports ? joinedCodeNoImports : joinedCode);
                    while (match.Success)
                    {
                        lines.Add(LineOf(lineStarts, match.Index));
                        if (budget.Elapsed > rules.TimeBudget)
                            break;
                        match = match.NextMatch();
                    }
                }
                catch (RegexMatchTimeoutException)
                {
                    found.Add(TooComplex(path, rules));
                    break;
                }
            }
            if (lines.Count > 0)
            {
                var first = lines.Min;
                var others = lines.Skip(1).Take(MaxListedLines).Select(l => l + 1).ToList();
                found.Add(new SecurityFlag(path, first + 1, rule.Id, rule.Reason, rule.Level, Excerpt(text[first]),
                    others.Count == 0 ? null : others, lines.Count));
            }
            if (budget.Elapsed > rules.TimeBudget)
            {
                // Code that takes this long to check is odd in itself; the rest of the rules are skipped.
                found.Add(TooComplex(path, rules));
                break;
            }
        }
        return found;
    }

    private static SecurityFlag TooComplex(string path, SecurityRules rules) =>
        new(path, 0, rules.TooComplex.Id, rules.TooComplex.Reason, rules.TooComplex.Level);

    private static int[] LineStarts(string all)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < all.Length; i++)
        {
            if (all[i] == '\n')
                starts.Add(i + 1);
        }
        return starts.ToArray();
    }

    /// <summary>The 0-based line an offset falls on.</summary>
    private static int LineOf(int[] starts, int offset)
    {
        var at = Array.BinarySearch(starts, offset);
        return at >= 0 ? at : ~at - 1;
    }

    private static IEnumerable<SecurityFlag> ScanEntry(ZipArchiveEntry entry, SecurityRules rules)
    {
        var path = entry.FullName.Replace('\\', '/');
        var extension = Path.GetExtension(path).ToLowerInvariant();
        var flags = new List<SecurityFlag>();
        foreach (var rule in rules.Rules.Where(r => r.Kind == SecurityRule.FileKind && r.Applies(extension)))
            flags.Add(new SecurityFlag(path, 0, rule.Id, rule.Reason, rule.Level));
        if (!rules.PatternRules.Any(r => r.Applies(extension)))
            return flags;

        string source;
        try
        {
            using var stream = entry.Open();
            source = ReadText(stream, rules.TooLarge.MaxBytes, out var truncated);
            if (truncated || entry.Length > rules.TooLarge.MaxBytes)
                flags.Add(new SecurityFlag(path, 0, rules.TooLarge.Id, rules.TooLarge.Reason, rules.TooLarge.Level));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or NotSupportedException or UnauthorizedAccessException)
        {
            flags.Add(new SecurityFlag(path, 0, rules.Unreadable.Id, rules.Unreadable.Reason, rules.Unreadable.Level, Excerpt(ex.Message)));
            return flags;
        }

        flags.AddRange(ScanText(path, source, rules));
        return flags;
    }

    /// <summary>Reads up to <paramref name="maxBytes"/> as UTF-8 (a BOM picks the encoding).</summary>
    private static string ReadText(Stream stream, long maxBytes, out bool truncated)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            var room = maxBytes - buffer.Length;
            if (read > room)
            {
                buffer.Write(chunk, 0, (int)room);
                truncated = true;
                return Decode(buffer);
            }
            buffer.Write(chunk, 0, read);
        }
        truncated = false;
        return Decode(buffer);
    }

    /// <summary>U1-6: a line that only imports a namespace: "using A.B;" or "global using A.B;".</summary>
    private static readonly Regex NamespaceImport = new(@"^\s*(global\s+)?using\s+[A-Za-z_]\w*(\s*\.\s*[A-Za-z_]\w*)*\s*;\s*$", RegexOptions.CultureInvariant);

    private static string Decode(MemoryStream buffer)
    {
        buffer.Position = 0;
        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    private static string Excerpt(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length <= MaxExcerpt ? trimmed : trimmed[..(MaxExcerpt - 1)] + "…";
    }
}
