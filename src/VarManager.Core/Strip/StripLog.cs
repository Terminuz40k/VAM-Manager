using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.Debloat;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.Shared;
using VarManager.Core.User;

namespace VarManager.Core.Strip;

/// <summary>
/// A newer version of a stripped package that still has some of the stripped dependencies (D11-3),
/// or flagged plugin code again where the earlier strip removed flagged code (<paramref name="Code"/>, U1-5).
/// </summary>
public sealed record RedoOffer(IndexRecord Package, StripRecord From, IReadOnlyList<string> Dependencies, bool Code = false)
{
    /// <summary>"Gale.Bob.3, Moss.Skin.2", "its flagged plugin code", or both.</summary>
    public string What
    {
        get
        {
            var parts = new List<string>();
            if (Dependencies.Count > 0)
                parts.Add(string.Join(", ", Dependencies));
            if (Code)
                parts.Add("its flagged plugin code");
            return string.Join(" and ", parts);
        }
    }
}

/// <summary>
/// The strip log (D11-3): written after Apply, read for the Stripped archive status, the detail
/// pane, restoring the original and redoing a strip on a new version.
/// </summary>
public static class StripLog
{
    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// The package's archive status, with <see cref="ArchiveState.Stripped"/> for an installed
    /// version Var Manager stripped: its archive copy is the original, so it isn't a different file.
    /// </summary>
    public static ArchiveStatus Status(IndexRecord record, PackageIndex index, UserStore user)
    {
        var status = ArchiveStatusResolver.For(record, index);
        if (record.Location != PackageLocation.AddonPackages
            || status.State is not (ArchiveState.Differs or ArchiveState.Unverified)
            || user.ActiveStrip(record.FullName) is not { } strip)
            return status;
        return new ArchiveStatus(ArchiveState.Stripped, index.ByPath(strip.ArchiveCopy), Morphs.PreloadPlanner.IsPreloadOnly(strip));
    }

    /// <summary>
    /// After Apply: logs every strip that was done, with the exact meta.json blocks removed (read
    /// from the archive original) and both SHA-256s, and marks strips restored when their original
    /// was put back.
    /// </summary>
    /// <param name="hash">SHA-256 of a file; tests can pass a counter.</param>
    public static void Update(QueueRunReport report, UserStore user, Func<string, string>? hash = null)
    {
        if (report.DryRun)
            return;
        hash ??= FileHash.Sha256;
        var now = DateTimeOffset.Now;
        var restored = new List<string>();
        var disabled = new List<string>();
        foreach (var result in report.Entries.Where(e => e.Status == EntryRunStatus.Done))
        {
            var entry = result.Entry;
            restored.AddRange(entry.Steps.Where(s => s.Kind == PendingStepKind.RestoreOriginal).Select(s => Path.GetFileNameWithoutExtension(s.Source)));
            disabled.AddRange(entry.Steps.Where(s => s.Kind == PendingStepKind.Delete && s.Derived is not null).Select(s => Path.GetFileNameWithoutExtension(s.Source)));
            // Another change of a stripped package (de-bloat): the log follows its new SHA-256.
            foreach (var other in entry.Steps.Where(s => s.Kind == PendingStepKind.Repack && s.Repack?.ChangedFrom is not null
                         && entry.Action is not (StripPlanner.Action or CodeStripPlanner.Action) && File.Exists(s.Source)))
                user.UpdateStrippedHash(Path.GetFileNameWithoutExtension(other.Source), hash(other.Source));
            // Preload morphs turned off or on (D18-3): logged like a strip, so the package shows as changed by
            // Var Manager, the archive keeps its original, Restore original and Disable use that original, and a
            // second change starts from it. Putting the original back (a RestoreOriginal step) ends it as above.
            if (entry.Action == Morphs.PreloadPlanner.Action
                && entry.Steps.LastOrDefault(s => s.Kind == PendingStepKind.Repack) is { Repack.PreloadMorphs: { } preload, ArchiveCopy: { } preloadArchive } changed)
            {
                user.RecordStrip(new StripRecord
                {
                    FullName = Path.GetFileNameWithoutExtension(changed.Source),
                    StrippedAt = now,
                    PreloadMorphs = preload,
                    OriginalSha256 = hash(preloadArchive),
                    StrippedSha256 = File.Exists(changed.Source) ? hash(changed.Source) : null,
                    ArchiveCopy = preloadArchive,
                });
                continue;
            }
            // Strip flagged code (U1-5): logged like a dependency strip, with the removed files.
            if (entry.Action == CodeStripPlanner.Action
                && entry.Steps.LastOrDefault(s => s.Kind == PendingStepKind.Repack) is { Repack.RemoveEntries.Count: > 0, ArchiveCopy: { } codeArchive } code)
            {
                user.RecordStrip(new StripRecord
                {
                    FullName = Path.GetFileNameWithoutExtension(code.Source),
                    StrippedAt = now,
                    CodeFiles = [.. code.Repack!.RemoveEntries],
                    OriginalSha256 = hash(codeArchive),
                    StrippedSha256 = File.Exists(code.Source) ? hash(code.Source) : null,
                    ArchiveCopy = codeArchive,
                });
                continue;
            }
            if (entry.Action != StripPlanner.Action
                || entry.Steps.LastOrDefault(s => s.Kind == PendingStepKind.Repack) is not { Repack.RemoveDependencies.Count: > 0, ArchiveCopy: { } archive } repack)
                continue;
            user.RecordStrip(new StripRecord
            {
                FullName = Path.GetFileNameWithoutExtension(repack.Source),
                StrippedAt = now,
                Dependencies = Blocks(archive, repack.Repack!.RemoveDependencies),
                // A redo that strips dependencies and flagged code in one repack (U1-5).
                CodeFiles = repack.Repack.RemoveEntries.Count > 0 ? [.. repack.Repack.RemoveEntries] : null,
                OriginalSha256 = hash(archive),
                StrippedSha256 = File.Exists(repack.Source) ? hash(repack.Source) : null,
                ArchiveCopy = archive,
            });
        }
        if (restored.Count > 0)
            user.MarkStripsRestored(restored, now);
        if (disabled.Count > 0)
            user.MarkStripsRestored(disabled, now, byDisable: true);
    }

    /// <summary>The meta.json blocks of <paramref name="names"/> in a package, as spelled there; just the names if it can't be read.</summary>
    public static List<StrippedDependency> Blocks(string varPath, IEnumerable<string> names)
    {
        var wanted = names.ToList();
        try
        {
            using var zip = ZipFile.OpenRead(varPath);
            var meta = zip.GetEntry(VarRepacker.MetaEntry) ?? throw new InvalidDataException("The package has no meta.json.");
            var deps = (StripAnalyzer.Parse(ReferenceRewriter.ReadText(meta).Text) as JsonObject)?["dependencies"] as JsonObject;
            return wanted.Select(name =>
            {
                var found = deps?.FirstOrDefault(d => string.Equals(d.Key, name, StringComparison.OrdinalIgnoreCase));
                return found is { Key: { } key } pair
                    ? new StrippedDependency { Name = key, Json = pair.Value?.ToJsonString(Indented) ?? "null" }
                    : new StrippedDependency { Name = name };
            }).ToList();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return wanted.Select(n => new StrippedDependency { Name = n }).ToList();
        }
    }

    /// <summary>
    /// The redo offer for an installed version that isn't stripped and still has some of the stripped
    /// dependencies: an earlier version was stripped (and not restored), or this very version was
    /// stripped before it was disabled and enabled again.
    /// </summary>
    public static RedoOffer? RedoFor(IndexRecord record, UserStore user)
    {
        if (record.Location != PackageLocation.AddonPackages || record.Unreadable || record.Version is not { } version || user.ActiveStrip(record.FullName) is { } active && !Morphs.PreloadPlanner.IsPreloadOnly(active))
            return null;
        // A preload change only (D18-3) has nothing to redo, and mustn't hide an earlier real strip.
        var earlier = user.Strips(record.PackageId)
            .Where(s => !Morphs.PreloadPlanner.IsPreloadOnly(s))
            .Where(s => (s.IsActive && VersionOf(s.FullName) < version) || (s.EndedByDisable && VersionOf(s.FullName) == version))
            .OrderBy(s => VersionOf(s.FullName))
            .ThenBy(s => s.StrippedAt)
            .LastOrDefault();
        if (earlier is null)
            return null;
        var names = earlier.Dependencies.Select(d => d.Name)
            .Where(n => record.Dependencies.Contains(n, StringComparer.OrdinalIgnoreCase))
            .ToList();
        // U1-5: the earlier strip removed flagged code, and this version's code is flagged again.
        var code = earlier.CodeFiles is { Count: > 0 } && record.Security?.IsFlagged == true;
        return names.Count == 0 && !code ? null : new RedoOffer(record, earlier, names, code);
    }

    /// <summary>
    /// The warning for enabling an archived version whose strip of flagged code ended when it was
    /// disabled (U1-5): the original comes back with the flagged code. Null for anything else.
    /// </summary>
    public static string? EnableWarning(IndexRecord record, UserStore user)
    {
        var strip = user.Strips(record.PackageId)
            .Where(s => s.EndedByDisable && s.CodeFiles is { Count: > 0 } && string.Equals(s.FullName, record.FullName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.StrippedAt)
            .LastOrDefault();
        return strip is null
            ? null
            : $"Var Manager stripped flagged plugin code from {record.FullName} on {strip.StrippedAt.LocalDateTime:d}. Enabling puts the original back, flagged code included. After the next Refresh the Library offers to strip it again.";
    }

    /// <summary>Every installed version that can have an earlier strip redone.</summary>
    public static IReadOnlyList<RedoOffer> RedoOffers(PackageIndex index, UserStore user) =>
        index.Records
            .Where(r => r.Location == PackageLocation.AddonPackages && user.Strips(r.PackageId).Count > 0)
            .Select(r => RedoFor(r, user))
            .OfType<RedoOffer>()
            .ToList();

    private static int VersionOf(string fullName) =>
        PackageName.TryParseFullName(fullName, out var name, out _) ? name.Version : 0;
}
