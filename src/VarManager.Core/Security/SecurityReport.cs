using System.Text.Json.Serialization;

namespace VarManager.Core.Security;

/// <summary>
/// How a package came out of the security scan (U1-4), lowest to highest. Stored in index.json in
/// camelCase ("noPlugins", "clean", "suspicious", "possibleMalware", "unchecked"); add values at the
/// end only, and never change what a stored value means.
/// </summary>
public enum SecurityVerdict
{
    /// <summary>No plugin code or program files.</summary>
    NoPlugins,

    /// <summary>Plugin code, and no rule matched. Not proof that it is safe.</summary>
    Clean,

    Suspicious,

    PossibleMalware,

    /// <summary>The package itself couldn't be opened (a damaged zip), so it wasn't checked.</summary>
    Unchecked,
}

/// <summary>
/// One rule that matched in one file (U1-4). Matches of the same rule in the same file are one flag:
/// <see cref="Line"/> is the first, <see cref="OtherLines"/> lists the next few, <see cref="Count"/> all.
/// </summary>
/// <param name="File">The entry inside the package, "Custom/Scripts/Creator/Plugin.cs".</param>
/// <param name="Line">1-based line of the first match; 0 for a rule about the whole file (a .dll).</param>
/// <param name="Rule">The rule's id in SecurityRules.json.</param>
/// <param name="Reason">The rule's reason in plain words, as it was when the package was checked.</param>
/// <param name="Level"><see cref="SecurityVerdict.Suspicious"/> or <see cref="SecurityVerdict.PossibleMalware"/>.</param>
/// <param name="Excerpt">The first matching line, trimmed and shortened; null for whole-file rules.</param>
public sealed record SecurityFlag(
    string File,
    int Line,
    string Rule,
    string Reason,
    SecurityVerdict Level,
    string? Excerpt = null,
    IReadOnlyList<int>? OtherLines = null,
    int Count = 1)
{
    /// <summary>"line 12", "lines 12, 40 and 3 more", or "the whole file".</summary>
    [JsonIgnore]
    public string Where
    {
        get
        {
            if (Line <= 0)
                return "the whole file";
            var others = OtherLines ?? [];
            if (others.Count == 0)
                return $"line {Line}";
            var listed = string.Join(", ", new[] { Line }.Concat(others));
            var more = Count - 1 - others.Count;
            return more > 0 ? $"lines {listed} and {more:N0} more" : $"lines {listed}";
        }
    }
}

/// <summary>
/// The security scan's result for one package, cached in its index.json record (U1-4). It is
/// computed when the package is read, and again only when the file changes (path, size, mtime) or
/// the rules' version changes.
/// </summary>
public sealed record SecurityReport
{
    /// <summary>The version of SecurityRules.json this was checked with.</summary>
    public int RulesVersion { get; init; }

    public SecurityVerdict Verdict { get; init; }

    /// <summary>Every plugin code or program file in the package, as entry paths (for stripping them later, U1-5).</summary>
    public IReadOnlyList<string> CodeFiles { get; init; } = [];

    public IReadOnlyList<SecurityFlag> Flags { get; init; } = [];

    /// <summary>Why the package couldn't be checked, for <see cref="SecurityVerdict.Unchecked"/>.</summary>
    public string? Error { get; init; }

    /// <summary>Suspicious or possible malware.</summary>
    [JsonIgnore]
    public bool IsFlagged => Verdict is SecurityVerdict.Suspicious or SecurityVerdict.PossibleMalware;

    /// <summary>The verdict as the app shows it.</summary>
    public static string Label(SecurityVerdict verdict) => verdict switch
    {
        SecurityVerdict.NoPlugins => "No plugins",
        SecurityVerdict.Clean => "Clean plugins",
        SecurityVerdict.Suspicious => "Suspicious",
        SecurityVerdict.PossibleMalware => "Possible malware",
        _ => "Not checked",
    };
}
