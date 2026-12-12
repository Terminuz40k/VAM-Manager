using System.Text;
using System.Text.RegularExpressions;

namespace VarManager.Core.Builder;

/// <summary>
/// The reference version options of VaM's Package Builder (docs/SPEC.md section 12), as meta.json writes
/// them in "standardReferenceVersionOption" and "scriptReferenceVersionOption". Strings, not an enum.
/// </summary>
public static class ReferenceOptions
{
    public const string Latest = "Latest";
    public const string Minimum = "Minimum";
    public const string Exact = "Exact";

    public static readonly IReadOnlyList<string> All = [Latest, Minimum, Exact];

    /// <summary>The option in its stored spelling, or <paramref name="fallback"/> when it isn't one.</summary>
    public static string Normalize(string? value, string fallback) =>
        All.FirstOrDefault(o => string.Equals(o, value?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? fallback;
}

/// <summary>What a dependency of the package being built is, on this machine.</summary>
public static class DependencyStatus
{
    /// <summary>The version the reference asks for is installed.</summary>
    public const string Installed = "Installed";

    /// <summary>The package is installed, but not in a version the reference accepts.</summary>
    public const string OtherVersion = "OtherVersion";

    /// <summary>No version of the package is installed.</summary>
    public const string Missing = "Missing";
}

/// <summary>The kinds of <see cref="BuildIssue"/>.</summary>
public static class BuildIssueKinds
{
    /// <summary>A local file that exists but isn't in the package (VaM's FIXABLE): "Add it".</summary>
    public const string NotIncluded = "NotIncluded";

    /// <summary>A local file that is neither in the package nor on disk (VaM's BROKEN).</summary>
    public const string MissingFile = "MissingFile";

    /// <summary>A file outside the VaM folder ("C:/…"): VaM's BROKEN.</summary>
    public const string Outside = "Outside";

    /// <summary>A package that isn't installed: VaM's "BROKEN: Missing package that is referenced".</summary>
    public const string MissingPackage = "MissingPackage";

    /// <summary>A path whose case or slashes differ from the file on disk (decision 1): a warning with "Fix".</summary>
    public const string CaseMismatch = "CaseMismatch";

    /// <summary>An included JSON file that couldn't be read.</summary>
    public const string Unreadable = "Unreadable";
}

/// <summary>One installed version of a package, as the rewriter needs it.</summary>
/// <param name="HasScripts">The package has a Custom/Scripts folder, so the script option applies to it.</param>
/// <param name="License">Its meta.json licenseType; null when unknown.</param>
/// <param name="Dependencies">Its own meta.json dependency keys, for the nested dependencies a build writes (D17-4); null when unknown.</param>
public sealed record CatalogueVersion(int Version, bool HasScripts, string? License, IReadOnlyList<string>? Dependencies = null);

/// <summary>
/// The packages installed in AddonPackages, as VaM's Package Builder sees them: by "Creator.Package"
/// (case-insensitive), each version with whether it ships scripts and its licence (D17-3).
/// </summary>
public sealed class BuildCatalogue
{
    private readonly Dictionary<string, List<CatalogueVersion>> _byId = new(StringComparer.OrdinalIgnoreCase);

    public static BuildCatalogue Empty => new();

    public BuildCatalogue Add(string id, int version, bool hasScripts = false, string? license = null, IReadOnlyList<string>? dependencies = null)
    {
        if (!_byId.TryGetValue(id, out var list))
            _byId[id] = list = [];
        list.RemoveAll(v => v.Version == version);
        list.Add(new CatalogueVersion(version, hasScripts, license, dependencies));
        list.Sort((a, b) => a.Version.CompareTo(b.Version));
        return this;
    }

    /// <summary>The installed versions of "Creator.Package", oldest first; empty when none.</summary>
    public IReadOnlyList<CatalogueVersion> Versions(string id) =>
        _byId.TryGetValue(id, out var list) ? list : [];

    /// <summary>
    /// The readable packages in AddonPackages (VaM only knows what it has loaded). A package has scripts
    /// when the security scan listed code under Custom/Scripts; a record from before that scan has none.
    /// </summary>
    public static BuildCatalogue FromIndex(IEnumerable<Index.IndexRecord> records)
    {
        var catalogue = new BuildCatalogue();
        foreach (var record in records)
        {
            if (record.Location != Index.PackageLocation.AddonPackages || record.Unreadable || record.PackageId is not { } id || record.Version is not { } version)
                continue;
            var scripts = record.Security?.CodeFiles.Any(f => f.Replace('\\', '/').StartsWith("Custom/Scripts/", StringComparison.OrdinalIgnoreCase)) == true;
            catalogue.Add(id, version, scripts, record.LicenseType, record.Dependencies);
        }
        return catalogue;
    }
}

/// <summary>Looks files up in the VaM folder, as Windows does: case-insensitive, either slash.</summary>
public interface IVamFiles
{
    /// <summary>The file's path relative to the VaM folder in the case it has on disk; null when there is no such file.</summary>
    string? Find(string relative);

    /// <summary>The file isn't loose, but a cleanup kept its original in the archive (D17-6).</summary>
    bool IsArchived(string relative) => false;
}

/// <summary>A fixed set of files: for the diff test and unit tests.</summary>
public sealed class MemoryVamFiles : IVamFiles
{
    private readonly Dictionary<string, string> _files = new(StringComparer.OrdinalIgnoreCase);

    public MemoryVamFiles(IEnumerable<string> files)
    {
        foreach (var file in files)
            _files.TryAdd(ProjectFiles.Normalize(file), file);
    }

    public string? Find(string relative) => _files.GetValueOrDefault(ProjectFiles.Normalize(relative));
}

/// <summary>The VaM folder on disk. Each folder is listed once and cached; reads only.</summary>
public sealed class DiskVamFiles(string vamRoot) : IVamFiles
{
    private readonly Dictionary<string, Dictionary<string, (string Name, bool IsFolder)>?> _folders = new(StringComparer.OrdinalIgnoreCase);

    public string? Find(string relative)
    {
        var parts = ProjectFiles.Normalize(relative).Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
            return null;
        var current = "";
        for (var i = 0; i < parts.Length; i++)
        {
            if (List(current) is not { } entries || !entries.TryGetValue(parts[i], out var entry) || entry.IsFolder != (i < parts.Length - 1))
                return null;
            current = current.Length == 0 ? entry.Name : current + "/" + entry.Name;
        }
        return current;
    }

    private Dictionary<string, (string Name, bool IsFolder)>? List(string folder)
    {
        if (_folders.TryGetValue(folder, out var cached))
            return cached;
        Dictionary<string, (string, bool)>? entries = null;
        try
        {
            var full = folder.Length == 0 ? vamRoot : ProjectFiles.ToFull(vamRoot, folder);
            if (Directory.Exists(full))
            {
                entries = new(StringComparer.OrdinalIgnoreCase);
                var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = 0 };
                foreach (var entry in new DirectoryInfo(full).EnumerateFileSystemInfos("*", options))
                    entries.TryAdd(entry.Name, (entry.Name, entry is DirectoryInfo));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            entries = null;
        }
        _folders[folder] = entries;
        return entries;
    }
}

/// <summary>What the rewriter works from (D17-3). Nothing in it touches the disk except through <see cref="Disk"/> and <see cref="ReadText"/>.</summary>
public sealed class BuildInput
{
    /// <summary>The creator and package name being built; compared case-sensitively, as VaM does.</summary>
    public required string Creator { get; init; }

    public required string PackageName { get; init; }

    /// <summary>The included files, relative to the VaM folder with forward slashes, in the case they have on disk (<see cref="ProjectFiles.Resolve"/>).</summary>
    public required IReadOnlyList<string> Files { get; init; }

    /// <summary>A file's text without a BOM (<see cref="BuildText.Decode"/>); null when it can't be read.</summary>
    public required Func<string, string?> ReadText { get; init; }

    /// <summary>The files in the VaM folder, for "exists but not included" and case mismatches.</summary>
    public required IVamFiles Disk { get; init; }

    public BuildCatalogue Catalogue { get; init; } = BuildCatalogue.Empty;

    /// <summary>For packages without scripts; Latest by default.</summary>
    public string StandardOption { get; init; } = ReferenceOptions.Latest;

    /// <summary>For packages with a Custom/Scripts folder; Exact by default.</summary>
    public string ScriptOption { get; init; } = ReferenceOptions.Exact;

    /// <summary>The check list's case and slash fixes (<see cref="PackageProject.ReferenceFixes"/>).</summary>
    public IReadOnlyDictionary<string, string> Fixes { get; init; } = new Dictionary<string, string>();
}

/// <summary>An included JSON file as it goes into the package.</summary>
/// <param name="Text">Line by line with CRLF and a final CRLF, as VaM writes it (D17-4 encodes it as UTF-8 without a BOM).</param>
/// <param name="Changed">A reference on some line was rewritten (line endings aside).</param>
public sealed record RewrittenFile(string Path, string Text, bool Changed);

/// <summary>A package the built package depends on.</summary>
/// <param name="Key">The reference as written to the package and to meta.json's dependencies: "Bob.Hair.latest".</param>
/// <param name="Id">"Bob.Hair".</param>
/// <param name="VersionReference">"latest", "3" or "min3".</param>
/// <param name="Status">One of <see cref="DependencyStatus"/>.</param>
/// <param name="InstalledVersion">The installed version the reference resolves to, else the newest installed; null when none is.</param>
/// <param name="License">That version's licence, "MISSING" when the package isn't installed (meta.json's value).</param>
/// <param name="UsedBy">The included files that refer to it, in the order met.</param>
public sealed record BuildDependency(string Key, string Id, string VersionReference, string Status, int? InstalledVersion, string License, IReadOnlyList<string> UsedBy);

/// <summary>Something the check list reports (D17-3).</summary>
/// <param name="Kind">One of <see cref="BuildIssueKinds"/>.</param>
/// <param name="Reference">The value as written in the source file (without SELF:/ or a trigger prefix), or the dependency key for a missing package.</param>
/// <param name="Message">VaM's issue text ("FIXABLE: …", "BROKEN: …"), for meta.json; ours for a case mismatch.</param>
/// <param name="File">The file the reference resolves to, relative to the VaM folder; null when there is none.</param>
/// <param name="FixPath">For a case or slash mismatch: the file's real path, which "Fix" writes instead.</param>
/// <param name="CanAdd">The file exists under Custom or Saves and isn't included: "Add it" adds it.</param>
/// <param name="UsedBy">The included files that hold the reference, in the order met.</param>
public sealed record BuildIssue(string Kind, string Reference, string Message, string? File, string? FixPath, bool CanAdd, IReadOnlyList<string> UsedBy)
{
    /// <summary>
    /// A BROKEN issue in VaM's terms: the package would lack the file or package. FIXABLE issues, case
    /// mismatches (VaM would record those as FIXABLE) and unreadable files are not broken by this test.
    /// </summary>
    public bool IsBroken => Message.StartsWith("BROKEN", StringComparison.Ordinal);

    /// <summary>The file isn't loose but kept in the archive, and not in the project (D17-6).</summary>
    public bool IsArchived { get; init; }
}

/// <summary>What the check found: the rewritten files, the dependencies and the issues.</summary>
public sealed record BuildCheck(IReadOnlyList<RewrittenFile> Files, IReadOnlyList<BuildDependency> Dependencies, IReadOnlyList<BuildIssue> Issues);

/// <summary>Reading and writing the text of a rewritten file.</summary>
public static class BuildText
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>UTF-8 text without its BOM (VaM drops a BOM when it rewrites a file).</summary>
    public static string Decode(byte[] bytes)
    {
        var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        return Utf8NoBom.GetString(bytes, start, bytes.Length - start);
    }

    /// <summary>UTF-8 without a BOM, as VaM writes a rewritten file.</summary>
    public static byte[] Encode(string text) => Utf8NoBom.GetBytes(text);

    /// <summary>The lines as .NET's ReadAllLines gives them (VaM's reader): a final line break adds no empty line.</summary>
    public static List<string> Lines(string text)
    {
        var lines = new List<string>();
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
            lines.Add(line);
        return lines;
    }
}

/// <summary>
/// The reference rewrite of VaM's Package Builder (docs/SPEC.md section 12, D17-1's rules with the
/// "Decisions for D17-3"), as pure logic: given the included files, their text, the package being built,
/// the reference options and the installed packages, it gives the text each .json, .vap and .vaj goes into
/// the package with, the dependencies and the issues for the check list. It writes nothing (D17-4 builds).
/// <para>
/// Like VaM it works on the text line by line: the first <c>"key" : "value"</c> on a line whose value ends
/// in a listed extension is the reference. VaM's JSON writer puts one pair per line, so every file VaM saved
/// is fully covered. A minified or hand-edited file with several pairs on a line has only the first such
/// pair rewritten per line, exactly as VaM does; a value split across lines isn't seen.
/// </para>
/// </summary>
public static class BuildRewriter
{
    /// <summary>The extensions a value must end in to be a reference (any case).</summary>
    public static readonly IReadOnlyList<string> ReferenceExtensions =
        ["mp3", "ogg", "wav", "jpg", "jpeg", "png", "gif", "tif", "tiff", "avi", "mp4", "assetbundle", "scene", "json", "vmi", "vam", "vap", "cs", "cslist", "dll"];

    /// <summary>The files the rewrite runs on: VaM matches these lower-case extensions case-sensitively.</summary>
    public static readonly IReadOnlyList<string> RewrittenExtensions = [".json", ".vap", ".vaj"];

    /// <summary>Keys whose value is never rewritten.</summary>
    public static readonly IReadOnlyList<string> SkippedKeys = ["name", "displayName", "audioClip"];

    /// <summary>Trigger target prefixes kept in front of the reference (VaM 1.22).</summary>
    public static readonly IReadOnlyList<string> TriggerPrefixes = ["toggle:", "hair:", "clothing:"];

    public const string Self = "SELF:/";

    // VaM's issue texts (VaM 1.22's builder), as meta.json's referenceIssues hold them.
    public const string FixableLocal = "FIXABLE: References local file not included in package";
    public const string BrokenLocal = "BROKEN: References local file not included in package. File is missing";
    public const string FixableOlder = "FIXABLE: References older version of this package, but file not included in new one";
    public const string BrokenOlder = "BROKEN: References older version of same package, but file not included and file is missing";
    public const string BrokenOutside = "BROKEN: References file outside of install directory";
    public const string BrokenPackage = "BROKEN: Missing package that is referenced";

    public static string FixableRelative(string path) => $"FIXABLE: References local relative file {path} not included in package";

    public static string BrokenRelative(string path) => $"BROKEN: References local relative file {path} not included in package. File is missing";

    private static readonly Regex Pair = new("\"(?<key>[^\"\\r\\n]*)\"\\s*:\\s*\"(?<value>[^\"\\r\\n]*)\"", RegexOptions.CultureInvariant);

    private static readonly Regex Drive = new("^[A-Za-z]:[\\\\/]", RegexOptions.CultureInvariant);

    private static readonly Regex VamUid = new("\"uid\"\\s*:\\s*\"(?<value>[^\"\\r\\n]*)\"", RegexOptions.CultureInvariant);

    /// <summary>True for the files the rewrite runs on (<see cref="RewrittenExtensions"/>, case-sensitive like VaM).</summary>
    public static bool IsRewritten(string path) =>
        RewrittenExtensions.Any(e => path.EndsWith(e, StringComparison.Ordinal));

    /// <summary>True when the value ends in one of <see cref="ReferenceExtensions"/> (any case).</summary>
    public static bool HasReferenceExtension(string value)
    {
        var dot = value.LastIndexOf('.');
        if (dot < 0 || dot == value.Length - 1)
            return false;
        var ext = value[(dot + 1)..];
        return ReferenceExtensions.Any(e => string.Equals(e, ext, StringComparison.OrdinalIgnoreCase));
    }

    public static BuildCheck Check(BuildInput input, CancellationToken cancellationToken = default)
    {
        var run = new Run(input);
        var files = new List<RewrittenFile>();
        foreach (var file in input.Files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsRewritten(file))
                continue;
            var text = input.ReadText(file);
            if (text is null)
            {
                run.Issue(BuildIssueKinds.Unreadable, file, "The file couldn't be read, so its references weren't checked.", file, null, false, file);
                continue;
            }
            files.Add(run.Rewrite(file, text));
        }
        // Dependencies first: a missing package adds its issue.
        var dependencies = run.Dependencies();
        return new BuildCheck(files, dependencies, run.Issues());
    }

    /// <summary>One check: the lookups it builds once and what it collects.</summary>
    private sealed class Run
    {
        private readonly BuildInput _input;
        private readonly HashSet<string> _included;
        private readonly Dictionary<string, string> _uids = new(StringComparer.Ordinal);
        private readonly Dictionary<string, (string Id, string Version, List<string> UsedBy)> _dependencies = new(StringComparer.Ordinal);
        private readonly List<string> _dependencyOrder = [];
        private readonly Dictionary<(string Kind, string Reference, string Message), (BuildIssue Issue, List<string> UsedBy)> _issues = [];
        private readonly List<(string, string, string)> _issueOrder = [];

        public Run(BuildInput input)
        {
            _input = input;
            _included = new HashSet<string>(input.Files, StringComparer.Ordinal);
            // Hair and clothing by uid: an included .vam's uid ("Alice:Short Hair") names it.
            foreach (var vam in input.Files.Where(f => f.EndsWith(".vam", StringComparison.OrdinalIgnoreCase)))
            {
                if (input.ReadText(vam) is { } text && VamUid.Match(text) is { Success: true } m && m.Groups["value"].Value.Length > 0)
                    _uids.TryAdd(m.Groups["value"].Value, vam);
            }
        }

        public RewrittenFile Rewrite(string file, string text)
        {
            if (text.Length > 0 && text[0] == '\uFEFF')
                text = text[1..];
            var builder = new StringBuilder(text.Length + text.Length / 40);
            var changed = false;
            foreach (var line in BuildText.Lines(text))
            {
                var written = RewriteLine(file, line);
                changed |= !ReferenceEquals(written, line) && written != line;
                builder.Append(written).Append("\r\n");
            }
            return new RewrittenFile(file, builder.ToString(), changed);
        }

        private string RewriteLine(string file, string line)
        {
            if (line.IndexOf('"') < 0)
                return line;
            Match? first = null;
            for (var m = Pair.Match(line); m.Success; m = m.NextMatch())
            {
                first ??= m;
                var value = m.Groups["value"];
                if (!HasReferenceExtension(value.Value))
                    continue;
                var key = m.Groups["key"].Value;
                if (SkippedKeys.Contains(key, StringComparer.Ordinal))
                    return line;
                return Replace(line, value, RewriteValue(file, key, value.Value));
            }
            if (first is null)
                return line;

            // No reference on the line: hair and clothing by uid, then presets by name.
            var firstKey = first.Groups["key"].Value;
            var firstValue = first.Groups["value"];
            if (firstKey == "id" && _uids.TryGetValue(firstValue.Value, out var vam))
                return Replace(line, firstValue, Self + vam);
            if (firstKey == "presetName")
                return Replace(line, firstValue, RewritePreset(file, firstValue.Value));
            return line;
        }

        private static string Replace(string line, Group value, string written) =>
            written == value.Value ? line : string.Concat(line.AsSpan(0, value.Index), written, line.AsSpan(value.Index + value.Length));

        private string RewriteValue(string file, string key, string value)
        {
            var prefix = "";
            if (key == "receiverTargetName")
            {
                foreach (var p in TriggerPrefixes)
                {
                    if (value.StartsWith(p, StringComparison.Ordinal))
                    {
                        prefix = p;
                        value = value[p.Length..];
                        break;
                    }
                }
            }
            var trigger = prefix.Length > 0;

            // SELF:/ comes off first, so a file copied from a package (or a package rebuilt) reads as local.
            // Only the value checked loses it (VaM strips it from the whole line, which would also break a
            // SELF:/ value without a listed extension; Var Manager leaves such a value alone).
            value = value.Replace(Self, "", StringComparison.Ordinal);
            if (_input.Fixes.TryGetValue(value, out var fixedPath) && !string.IsNullOrEmpty(fixedPath))
                value = fixedPath;

            var separator = value.IndexOf(":/", StringComparison.Ordinal);
            if (separator >= 0)
            {
                var head = value[..separator];
                var path = value[(separator + 2)..];
                if (!PackageRef.TryParse(head, out var reference))
                {
                    Issue(BuildIssueKinds.Outside, value, BrokenOutside, null, null, false, file);
                    return prefix + value;
                }
                if (IsSelf(reference))
                {
                    if (_included.Contains(path))
                        return prefix + Self + path;
                    var real = _input.Disk.Find(path);
                    if (real is null)
                        Issue(BuildIssueKinds.MissingFile, value, BrokenOlder, path, null, false, file);
                    else if (real != path)
                        Issue(BuildIssueKinds.CaseMismatch, value, Mismatch(value, real), real, real, false, file);
                    else
                        Issue(BuildIssueKinds.NotIncluded, value, FixableOlder, real, null, CanAdd(real), file);
                    return prefix + value;
                }
                var written = trigger ? reference.Version : ApplyOption(reference);
                var dependencyKey = Record(reference, written, file);
                return prefix + dependencyKey + ":/" + path;
            }

            if (Drive.IsMatch(value))
            {
                Issue(BuildIssueKinds.Outside, value, BrokenOutside, null, null, false, file);
                return prefix + value;
            }

            if (_included.Contains(value))
                return prefix + Self + value;

            var relative = !value.Contains('/') || value.StartsWith("./", StringComparison.Ordinal) || value.StartsWith("../", StringComparison.Ordinal);
            if (relative)
            {
                // A path with backslashes has no "/", so VaM reads it relative to the file's folder.
                // When it names a file from the VaM folder instead, that is a slash mismatch.
                if (value.Contains('\\') && _input.Disk.Find(value) is { } named && named != value)
                {
                    Issue(BuildIssueKinds.CaseMismatch, value, Mismatch(value, named), named, named, false, file);
                    return prefix + value;
                }
                var folder = file.LastIndexOf('/') is var slash and > 0 ? file[..slash] : "";
                var resolved = ProjectFiles.Normalize(folder + "/" + value);
                if (_included.Contains(resolved))
                    return prefix + value;
                var real = _input.Disk.Find(resolved);
                if (real is null)
                    Issue(BuildIssueKinds.MissingFile, value, BrokenRelative(resolved), resolved, null, false, file);
                else if (real != resolved)
                    Issue(BuildIssueKinds.CaseMismatch, value, Mismatch(value, real), real, real, false, file);
                else
                    Issue(BuildIssueKinds.NotIncluded, value, FixableRelative(resolved), real, null, CanAdd(real), file);
                return prefix + value;
            }

            var found = _input.Disk.Find(value);
            if (found is null)
                Issue(BuildIssueKinds.MissingFile, value, BrokenLocal, value, null, false, file);
            else if (found != value)
                Issue(BuildIssueKinds.CaseMismatch, value, Mismatch(value, found), found, found, false, file);
            else
                Issue(BuildIssueKinds.NotIncluded, value, FixableLocal, found, null, CanAdd(found), file);
            return prefix + value;
        }

        /// <summary>"presetName" : "&lt;package&gt;:&lt;name&gt;": the package being built becomes SELF, another follows the option.</summary>
        private string RewritePreset(string file, string value)
        {
            var colon = value.IndexOf(':');
            if (colon <= 0 || !PackageRef.TryParse(value[..colon], out var reference))
                return value;
            var name = value[(colon + 1)..];
            if (IsSelf(reference))
                return "SELF:" + name;
            return Record(reference, ApplyOption(reference), file) + ":" + name;
        }

        private bool IsSelf(PackageRef reference) =>
            string.Equals(reference.Creator, _input.Creator, StringComparison.Ordinal)
            && string.Equals(reference.Package, _input.PackageName, StringComparison.Ordinal);

        /// <summary>"Add it" only for a file under Custom or Saves that isn't in the package already.</summary>
        private bool CanAdd(string? path) => path is not null && ProjectFiles.IsAllowed(path) && !_included.Contains(path);

        private static string Mismatch(string written, string real) =>
            $"Written as {written}, but the file is {real}: the case or slashes differ, so VaM wouldn't match it to the package's files.";

        /// <summary>
        /// The version part written for a reference to another package (SPEC 12's grid, with decision 2:
        /// under Minimum a ".latest" source becomes ".min&lt;newest installed&gt;" and ".minN" stays).
        /// </summary>
        private string ApplyOption(PackageRef reference)
        {
            var versions = _input.Catalogue.Versions(reference.Id);
            var newest = versions.Count > 0 ? versions[^1] : null;
            var exact = reference.Exact is { } n ? versions.FirstOrDefault(v => v.Version == n) : null;
            // The script option when the package has scripts: that exact version if installed, else the
            // newest. A package that isn't installed gets the standard option.
            var subject = exact ?? newest;
            var option = subject?.HasScripts == true ? _input.ScriptOption : _input.StandardOption;
            switch (option)
            {
                case ReferenceOptions.Latest:
                    return "latest";
                case ReferenceOptions.Minimum:
                    if (reference.Exact is { } version)
                        return "min" + (exact?.Version ?? newest?.Version ?? version);
                    if (reference.IsLatest)
                        return newest is null ? reference.Version : "min" + newest.Version;
                    return reference.Version;
                default:
                    return reference.Version;
            }
        }

        private string Record(PackageRef reference, string version, string file)
        {
            var key = reference.Id + "." + version;
            if (!_dependencies.TryGetValue(key, out var entry))
            {
                _dependencies[key] = entry = (reference.Id, version, []);
                _dependencyOrder.Add(key);
            }
            if (!entry.UsedBy.Contains(file))
                entry.UsedBy.Add(file);
            return key;
        }

        public void Issue(string kind, string reference, string message, string? path, string? fixPath, bool canAdd, string file)
        {
            var key = (kind, reference, message);
            if (!_issues.TryGetValue(key, out var entry))
            {
                _issues[key] = entry = (new BuildIssue(kind, reference, message, path, fixPath, canAdd, []) { IsArchived = path is not null && _input.Disk.IsArchived(path) }, []);
                _issueOrder.Add(key);
            }
            if (!entry.UsedBy.Contains(file))
                entry.UsedBy.Add(file);
        }

        public IReadOnlyList<BuildDependency> Dependencies()
        {
            var list = new List<BuildDependency>();
            foreach (var key in _dependencyOrder)
            {
                var (id, version, usedBy) = _dependencies[key];
                var versions = _input.Catalogue.Versions(id);
                if (versions.Count == 0)
                {
                    list.Add(new BuildDependency(key, id, version, DependencyStatus.Missing, null, "MISSING", usedBy));
                    foreach (var user in usedBy)
                        Issue(BuildIssueKinds.MissingPackage, key, BrokenPackage, null, null, false, user);
                    continue;
                }
                var newest = versions[^1];
                CatalogueVersion? match = null;
                if (PackageRef.TryParseVersion(version, out var exact, out var min, out var latest))
                {
                    if (latest)
                        match = newest;
                    else if (exact is { } n)
                        match = versions.FirstOrDefault(v => v.Version == n);
                    else if (min is { } m)
                        match = versions.LastOrDefault(v => v.Version >= m);
                }
                var resolved = match ?? newest;
                list.Add(new BuildDependency(key, id, version, match is null ? DependencyStatus.OtherVersion : DependencyStatus.Installed,
                    resolved.Version, resolved.License ?? newest.License ?? "", usedBy));
            }
            return list;
        }

        public IReadOnlyList<BuildIssue> Issues() =>
            _issueOrder.Select(k => _issues[k]).Select(e => e.Issue with { UsedBy = e.UsedBy }).ToList();
    }
}

/// <summary>"Creator.Package.Version" before a ":/" or ":" in a reference.</summary>
internal readonly record struct PackageRef(string Creator, string Package, string Version)
{
    public string Id => Creator + "." + Package;

    public int? Exact => PackageRef.TryParseVersion(Version, out var exact, out _, out _) ? exact : null;

    public bool IsLatest => Version == "latest";

    /// <summary>
    /// Three or more dot-separated parts (VaM's test; fewer, as in "C:", is outside the install folder).
    /// The first is the creator, the last the version, the rest the package name.
    /// </summary>
    public static bool TryParse(string text, out PackageRef reference)
    {
        reference = default;
        var parts = text.Split('.');
        if (parts.Length < 3 || parts.Any(p => p.Length == 0))
            return false;
        reference = new PackageRef(parts[0], string.Join('.', parts[1..^1]), parts[^1]);
        return true;
    }

    /// <summary>"12", "latest" or "min12"; false for anything else.</summary>
    public static bool TryParseVersion(string version, out int? exact, out int? min, out bool latest)
    {
        exact = null;
        min = null;
        latest = version == "latest";
        if (latest)
            return true;
        if (int.TryParse(version, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n))
        {
            exact = n;
            return true;
        }
        if (version.StartsWith("min", StringComparison.Ordinal)
            && int.TryParse(version.AsSpan(3), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var m))
        {
            min = m;
            return true;
        }
        return false;
    }
}
