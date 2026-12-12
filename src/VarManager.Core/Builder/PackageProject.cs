using System.Text.Json;
using System.Text.Json.Serialization;
using VarManager.Core.Data;
using VarManager.Core.Shared;

namespace VarManager.Core.Builder;

/// <summary>
/// One Package Builder project (D17-2), saved as <c>VarManagerData\PackageProjects\&lt;id&gt;.json</c>:
/// the package's names and meta.json text, and what goes into it. Paths are relative to the VaM folder,
/// with forward slashes ("Saves/scene/Me/Beach.json", "Custom/Atom/Person/Textures/Me"), so a project keeps
/// working when the VaM folder moves. A folder is stored as a folder: files added to it later are included
/// when the project is resolved (<see cref="ProjectFiles.Resolve"/>).
/// </summary>
public sealed class PackageProject : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>The file name without ".json"; never changes, so renaming the package keeps the project.</summary>
    public string Id { get; set; } = "";

    public string Creator { get; set; } = "";

    public string PackageName { get; set; } = "";

    /// <summary>One of <see cref="PackageLicenses.All"/>; meta.json's "licenseType".</summary>
    public string License { get; set; } = PackageLicenses.Default;

    public string Description { get; set; } = "";

    public string Credits { get; set; } = "";

    public string Instructions { get; set; } = "";

    public string PromotionalLink { get; set; } = "";

    /// <summary>Included folders: everything under them, now and later, except <see cref="Excluded"/>.</summary>
    public List<string> Folders { get; set; } = [];

    /// <summary>Included single files.</summary>
    public List<string> Files { get; set; } = [];

    /// <summary>Files or folders left out of an included folder.</summary>
    public List<string> Excluded { get; set; } = [];

    /// <summary>
    /// How references to packages without scripts are written (D17-3): one of <see cref="ReferenceOptions.All"/>,
    /// meta.json's "standardReferenceVersionOption". Latest, as in VaM, when an older project lacks it.
    /// </summary>
    public string StandardReferenceOption { get; set; } = ReferenceOptions.Latest;

    /// <summary>How references to packages with a Custom/Scripts folder are written (D17-3); Exact, as in VaM.</summary>
    public string ScriptReferenceOption { get; set; } = ReferenceOptions.Exact;

    /// <summary>
    /// The check list's "Fix" for a reference whose case or slashes differ from the file on disk (D17-3):
    /// the value as written in the project's files (without SELF:/ or a trigger prefix) to the file's real
    /// path. The build writes the real path; the source files are never changed.
    /// </summary>
    public Dictionary<string, string> ReferenceFixes { get; set; } = [];

    /// <summary>
    /// Files copied back out of the archive ("Put the files back", or the undo of a cleanup) and not cleaned up since
    /// (D17-6). When one of them is gone from Custom and Saves, the user removed or renamed it, so its archived copy
    /// isn't used without asking. Null, and left out of the file, when there are none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? PutBack { get; set; }

    /// <summary>The version the last build wrote (D17-4); null until the first build.</summary>
    public int? LastBuildVersion { get; set; }

    /// <summary>When the last build was made (D17-4); null until the first build.</summary>
    public DateTimeOffset? LastBuilt { get; set; }

    /// <summary>
    /// Every build of the project, oldest first (D17-4): its version, file, SHA-256, the meta.json written and
    /// each file it holds with the source's size, date and SHA-256. Empty in projects saved before D17-4.
    /// </summary>
    public List<PackageBuildRecord> Builds { get; set; } = [];

    /// <summary>How many of the newest builds keep their full file list; older ones keep version, date and SHA-256 only.</summary>
    public const int FullBuilds = 3;

    /// <summary>
    /// Trims every build but the newest <see cref="FullBuilds"/> (<see cref="PackageBuildRecord.Trim"/>). A trimmed
    /// build keeps the lines of files no newer build lists (D17-6): they are all that says which archived copy is
    /// the real one, so a file left out for a few versions can still come back.
    /// </summary>
    public void TrimBuilds()
    {
        var newer = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = Builds.Count - 1; i >= 0; i--)
        {
            if (i < Builds.Count - FullBuilds && (!Builds[i].Trimmed || Builds[i].Files.Count > 0))
                Builds[i].Trim(newer);
            newer.UnionWith(Builds[i].Files.Select(f => f.Path));
        }
    }

    /// <summary>
    /// Every file the project's builds held (D17-6), each as the newest build that holds it recorded it, and whether
    /// a newer build was made without it after asking (<see cref="PackageBuildRecord.LeftOut"/>). The answer counts
    /// once that build was applied: one discarded in Pending answered nothing.
    /// </summary>
    public IReadOnlyList<(BuiltFile File, bool LeftOut)> RecordedFiles()
    {
        var files = new List<(BuiltFile, bool)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var leftOut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = Builds.Count - 1; i >= 0; i--)
        {
            foreach (var file in Builds[i].Files)
                if (seen.Add(file.Path))
                    files.Add((file, leftOut.Contains(file.Path)));
            if (Builds[i].Applied)
                leftOut.UnionWith(Builds[i].LeftOut ?? []);
        }
        return files;
    }

    /// <summary>What the user agreed to leave out of an applied build newer than <paramref name="build"/> (of any applied build when null).</summary>
    public IReadOnlySet<string> LeftOutSince(PackageBuildRecord? build = null)
    {
        var leftOut = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = Builds.Count - 1; i >= 0 && !ReferenceEquals(Builds[i], build); i--)
            if (Builds[i].Applied)
                leftOut.UnionWith(Builds[i].LeftOut ?? []);
        return leftOut;
    }

    /// <summary>The newest build, or null before the first one.</summary>
    [JsonIgnore]
    public PackageBuildRecord? LastBuild => Builds.Count == 0 ? null : Builds[^1];

    public DateTimeOffset Created { get; set; }

    public DateTimeOffset Modified { get; set; }

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }

    /// <summary>"Creator.Package", or what there is of it so far.</summary>
    [JsonIgnore]
    public string DisplayName =>
        Creator.Length == 0 && PackageName.Length == 0 ? "New package" : $"{(Creator.Length > 0 ? Creator : "?")}.{(PackageName.Length > 0 ? PackageName : "?")}";

    /// <summary>"Last built as version 3", or "Not built yet".</summary>
    [JsonIgnore]
    public string LastBuildText => LastBuildVersion is { } v ? $"Last built as version {v}" : "Not built yet";

    public static PackageProject New(DateTimeOffset now) => new()
    {
        Id = Guid.NewGuid().ToString("N"),
        Created = now,
        Modified = now,
    };
}

/// <summary>
/// The licences VaM's own Package Builder offers (VaM 1.20, read from its UI strings), in its order.
/// Strings, not an enum, so a value an older or newer VaM writes still reads.
/// </summary>
public static class PackageLicenses
{
    public const string Default = "FC";

    public static readonly IReadOnlyList<string> All =
        ["FC", "CC BY", "CC BY-SA", "CC BY-ND", "CC BY-NC", "CC BY-NC-SA", "CC BY-NC-ND", "PC", "PC EA", "Questionable"];

    /// <summary>A short line on what each licence allows, for the dropdown's tooltip.</summary>
    public static string Describe(string license) => license switch
    {
        "FC" => "Free content: anyone may use, change and share it.",
        "CC BY" => "Share and change, also commercially. Credit the creator.",
        "CC BY-SA" => "Share and change, also commercially, under the same licence. Credit the creator.",
        "CC BY-ND" => "Share unchanged, also commercially. Credit the creator.",
        "CC BY-NC" => "Share and change, not commercially. Credit the creator.",
        "CC BY-NC-SA" => "Share and change, not commercially, under the same licence. Credit the creator.",
        "CC BY-NC-ND" => "Share unchanged, not commercially. Credit the creator.",
        "PC" => "Paid content: not to be shared or changed.",
        "PC EA" => "Paid content, early access: not to be shared or changed.",
        "Questionable" => "Uses content whose licence is unclear: not to be shared.",
        _ => "",
    };
}

/// <summary>The rules for a new package's creator and package name (D17-2).</summary>
public static class PackageNameRules
{
    private static readonly char[] FileNameChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    /// <summary>
    /// Null when <paramref name="value"/> can be the creator or package part of a package file name,
    /// else a reason a person can read. VaM's rules (<see cref="PackageName"/>): not empty, no dots,
    /// no leading or trailing space, none of / \ : or control characters; and as it becomes a file
    /// name, none of the characters Windows refuses there.
    /// </summary>
    /// <param name="what">"creator" or "package name", for the message.</param>
    public static string? Check(string? value, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
            return $"The {what} is empty.";
        if (value.Contains('.'))
            return $"The {what} can't contain dots: VaM uses them to separate creator, package and version.";
        if (value.IndexOfAny(FileNameChars) >= 0)
            return $"The {what} can't contain any of < > : \" / \\ | ? *";
        // The same check VaM's names get everywhere else in the app.
        if (!Shared.PackageName.TryParseFullName(what == "creator" ? $"{value}.Package.1" : $"Creator.{value}.1", out _, out var error))
            return error;
        return null;
    }
}
