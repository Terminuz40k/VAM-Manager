using System.IO.Compression;
using VarManager.Core.Debloat;
using VarManager.Core.Files;
using VarManager.Core.Pending;

namespace VarManager.Core.Packages;

/// <summary>A dependency a repack adds to meta.json, with the license to note next to it.</summary>
public sealed record RepackDependency(string FullName, string? License);

/// <summary>
/// The package is Var Manager's own earlier change of an archived original (a second strip, D11-3):
/// the archive copy must still have the original's SHA-256, and the file the one logged after that change.
/// </summary>
public sealed record RepackDerivation(string OriginalSha256, string ChangedSha256);

/// <summary>
/// What a queued repack does to a package, small enough for pending.json: entries to remove,
/// SELF:/ paths to repoint, dependencies to add or strip. The new contents are worked out from the package
/// when the step runs (the queue checks first that the package hasn't changed since staging).
/// </summary>
public sealed record RepackSpec
{
    public List<string> RemoveEntries { get; init; } = [];

    /// <summary>Entry path to the reference that replaces its SELF:/ form.</summary>
    public Dictionary<string, string> References { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public List<RepackDependency> AddDependencies { get; init; } = [];

    /// <summary>Top-level meta.json dependencies to remove, with their nested ones (D11-2).</summary>
    public List<string> RemoveDependencies { get; init; } = [];

    /// <summary>Set when the package was already changed by Var Manager; null for an untouched package.</summary>
    public RepackDerivation? ChangedFrom { get; init; }

    /// <summary>
    /// For a code strip (U1-5): removed entry to the scenes and presets that load it, so the dry-run
    /// names them. Null (and left out of pending.json) for every other repack.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, List<string>>? RemovedFileUses { get; init; }

    /// <summary>
    /// The value to set in meta.json's "customOptions" › "preloadMorphs", VaM style: "true" or "false"
    /// (D18-3). Null (and left out of pending.json) for every other repack.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PreloadMorphs { get; init; }

    /// <summary>"remove 4 files, repoint 4 paths, add dependency Gale.Bob.3".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (RemoveEntries.Count > 0)
            parts.Add(RemoveEntries.Count == 1 ? "remove 1 file" : $"remove {RemoveEntries.Count:N0} files");
        if (References.Count > 0)
            parts.Add(References.Count == 1 ? "repoint 1 path" : $"repoint {References.Count:N0} paths");
        if (AddDependencies.Count > 0)
            parts.Add((AddDependencies.Count == 1 ? "add dependency " : "add dependencies ") + string.Join(", ", AddDependencies.Select(d => d.FullName)));
        if (RemoveDependencies.Count > 0)
            parts.Add((RemoveDependencies.Count == 1 ? "strip dependency " : "strip dependencies ") + string.Join(", ", RemoveDependencies));
        if (PreloadMorphs is not null)
            parts.Add($"turn preload morphs {RepackChanges.OnOff(PreloadMorphs)}");
        return string.Join(", ", parts);
    }

    /// <summary>The entry contents the spec produces for an open package.</summary>
    public RepackChanges Changes(ZipArchive zip) => ReferenceRewriter.Apply(zip, this);
}

/// <summary>The entries a spec changes in one package, and what that amounts to.</summary>
public sealed record RepackChanges(
    IReadOnlyDictionary<string, byte[]?> Changes,
    IReadOnlyList<string> RemovedFiles,
    IReadOnlyList<string> RewrittenEntries,
    IReadOnlyList<string> AddedDependencies,
    int ReferencesRewritten,
    long BytesRemoved,
    IReadOnlyList<string>? StrippedDependencies = null,
    IReadOnlyDictionary<string, List<string>>? FileUses = null,
    string? PreloadMorphs = null)
{
    /// <summary>"on" for "true", else "off".</summary>
    internal static string OnOff(string value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ? "on" : "off";

    /// <summary>Nothing but meta.json changes (no files removed, nothing stripped): the "remove 0 files" line is left out.</summary>
    private bool MetaOnly => (StrippedDependencies?.Count ?? 0) > 0 || PreloadMorphs is not null;

    // BytesRemoved: the removed entries' compressed size, which is what leaves the disk.
    /// <summary>
    /// Exactly what changes, every file and entry by name: "Would remove 4 files (44 KB): …; would
    /// repoint 2 references in …; would add Gale.Bob.3 to meta.json" (or "Removed …" when done).
    /// </summary>
    public string Summary(bool dryRun)
    {
        string Verb(string would, string did) => dryRun ? would : did;
        var stripped = StrippedDependencies ?? [];
        var parts = new List<string>();
        if (RemovedFiles.Count > 0 || !MetaOnly)
            parts.Add($"{Verb("would remove", "removed")} {RemovedFiles.Count:N0} files ({Format(BytesRemoved)}): {string.Join(", ", RemovedFiles)}");
        if (RewrittenEntries.Count > 0)
            parts.Add($"{Verb("would repoint", "repointed")} {ReferencesRewritten:N0} references in {string.Join(", ", RewrittenEntries)}");
        if (AddedDependencies.Count > 0)
            parts.Add($"{Verb("would add", "added")} {string.Join(", ", AddedDependencies)} to meta.json");
        if (stripped.Count > 0)
            parts.Add($"{Verb("would strip", "stripped")} {string.Join(", ", stripped)} from meta.json's dependencies");
        if (PreloadMorphs is not null)
            parts.Add($"{Verb("would turn", "turned")} preload morphs {OnOff(PreloadMorphs)} in meta.json (customOptions › preloadMorphs = \"{PreloadMorphs}\")");
        var text = string.Join("; ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    /// <summary>
    /// The same as <see cref="Summary"/>, one line per file, entry and dependency, each under its
    /// heading: "Would remove 4 files (44 KB):", "• Custom/Hair/…/Bob.vam", … (D14-6).
    /// </summary>
    public IReadOnlyList<string> Details(bool dryRun)
    {
        string Verb(string would, string did) => dryRun ? would : did;
        var stripped = StrippedDependencies ?? [];
        var lines = new List<string>();
        void Section(string heading, IEnumerable<string> items)
        {
            lines.Add(heading);
            lines.AddRange(items.Select(i => "• " + i));
        }
        if (RemovedFiles.Count > 0 || !MetaOnly)
            Section($"{Verb("Would remove", "Removed")} {RemovedFiles.Count:N0} files ({Format(BytesRemoved)}):", RemovedFiles.Select(WithUses));
        if (RewrittenEntries.Count > 0)
            Section($"{Verb("Would repoint", "Repointed")} {ReferencesRewritten:N0} references in:", RewrittenEntries);
        if (AddedDependencies.Count > 0)
            Section($"{Verb("Would add to", "Added to")} meta.json's dependencies:", AddedDependencies);
        if (stripped.Count > 0)
            Section($"{Verb("Would strip from", "Stripped from")} meta.json's dependencies:", stripped);
        if (PreloadMorphs is not null)
            Section($"{Verb("Would set in", "Set in")} meta.json:", [$"customOptions › preloadMorphs = \"{PreloadMorphs}\" (preload morphs {OnOff(PreloadMorphs)})"]);
        return lines;
    }

    /// <summary>"Custom/Scripts/…/Plugin.cslist · used by Saves/scene/Demo.json, …" for a removed file something loads (U1-5).</summary>
    private string WithUses(string file) =>
        FileUses is not null && (FileUses.TryGetValue(file, out var uses) || FileUses.TryGetValue(file.Replace('\\', '/'), out uses)) && uses.Count > 0
            ? $"{file} · used by {string.Join(", ", uses)}"
            : file;

    private static string Format(long bytes) =>
        bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024.0:0.#} MB" : bytes >= 1024 ? $"{bytes / 1024.0:0.#} KB" : $"{bytes} B";
}

/// <summary>Runs the queue's repack and restore steps (D12-4) through <see cref="IFileOps"/>.</summary>
public static class RepackStep
{
    /// <param name="archiveCopy">The archive original; in a dry run whose earlier step makes it, the source itself stands in.</param>
    public static FileOpResult Run(IFileOps ops, PendingStep step, FileOpOptions options, string? archiveCopy = null)
    {
        var path = step.Source;
        RepackChanges changes;
        try
        {
            using var zip = ZipFile.OpenRead(path);
            changes = step.Repack!.Changes(zip);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return new FileOpResult(FileOpKind.Replace, path, path, FileOpOutcome.Failed, Message: $"The package couldn't be read: {ex.Message}", DryRun: options.DryRun);
        }
        var before = new FileInfo(path).Length;
        var result = VarRepacker.Repack(ops, path, changes.Changes, archiveCopy ?? step.ArchiveCopy, options, derivation: step.Repack.ChangedFrom);
        if (!result.Succeeded)
            return result;
        var freed = result.Outcome == FileOpOutcome.Done && result.Size is { } after ? before - after : changes.BytesRemoved;
        return result with { Message = changes.Summary(options.DryRun), Details = changes.Details(options.DryRun), Freed = freed };
    }

    /// <summary>Puts the archive original back over the changed package, atomically and verified.</summary>
    public static FileOpResult Restore(IFileOps ops, PendingStep step, FileOpOptions options)
    {
        var archive = step.ArchiveCopy;
        if (string.IsNullOrEmpty(archive) || !File.Exists(archive))
            return new FileOpResult(FileOpKind.Replace, step.Source, step.Source, FileOpOutcome.Failed, Message: "The archive original is missing.", DryRun: options.DryRun);
        var expected = FileHash.Sha256(archive);
        var result = ops.Replace(
            step.Source,
            temp => File.Copy(archive, temp, overwrite: true),
            temp => string.Equals(FileHash.Sha256(temp), expected, StringComparison.OrdinalIgnoreCase) ? null : "The copy doesn't match the archive original.",
            options);
        return result.Succeeded ? result with { Message = $"{(options.DryRun ? "would put" : "put")} back the archive original {archive}" } : result;
    }
}
