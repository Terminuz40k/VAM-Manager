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
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return new SecurityReport { RulesVersion = rules.Version, Verdict = SecurityVerdict.Unchecked, Error = ex.Message };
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
        var lineRules = rules.PatternRules.Where(r => r.Applies(extension)).ToList();
        if (lineRules.Count == 0)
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

        var found = new List<SecurityFlag>();
        foreach (var rule in lineRules)
        {
            var lines = rule.CodeOnly ? code : text;
            var first = 0;
            string? excerpt = null;
            var others = new List<int>();
            var count = 0;
            for (var i = 0; i < lines.Count; i++)
            {
                if (!Matches(rule, lines[i]))
                    continue;
                count++;
                if (first == 0)
                {
                    first = i + 1;
                    excerpt = Excerpt(text[i]);
                }
                else if (others.Count < MaxListedLines)
                {
                    others.Add(i + 1);
                }
            }
            if (count > 0)
                found.Add(new SecurityFlag(path, first, rule.Id, rule.Reason, rule.Level, excerpt, others.Count == 0 ? null : others, count));
        }
        return found;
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

    private static bool Matches(SecurityRule rule, string line)
    {
        if (rule.Kind == SecurityRule.LineLengthKind)
            return line.TrimEnd().Length >= rule.MinLength;
        if (line.Length == 0 || rule.Pattern is null)
            return false;
        try
        {
            return rule.Pattern.IsMatch(line);
        }
        catch (RegexMatchTimeoutException)
        {
            // A line that takes this long to check is odd in itself: count it as a match.
            return true;
        }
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
