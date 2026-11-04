using VarManager.Core.Archive;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Core.Pending;

namespace VarManager.Core.Debloat;

/// <summary>
/// What de-bloating one look would do (D12-4): its matched items, the repack, the archive original
/// that must exist first (copied there by the same entry when needed), and the space it frees.
/// </summary>
public sealed record DebloatPlan(
    IndexRecord Look,
    IReadOnlyList<ItemMatch> Matches,
    RepackSpec? Spec,
    string? ArchiveCopy,
    bool NeedsArchiveCopy,
    long BytesFreed,
    string? Problem)
{
    public int MatchedItems => Matches.Count(m => m.Status == MatchStatus.Matched);

    public int ModifiedItems => Matches.Count(m => m.Status == MatchStatus.Modified);

    public bool CanStage => Problem is null && Spec is not null;
}

/// <summary>
/// Plans and stages de-bloating looks (D12-4). Each look becomes one "De-bloat" entry: archive the
/// original first if the archive doesn't hold it (hard rule 7), then one repack (D11-1) that removes
/// the bundled files, repoints their SELF:/ references and adds the originals to meta.json. Apply
/// verifies before replacing and logs every step; "Restore original" puts the archive copy back.
/// </summary>
public sealed class DebloatPlanner
{
    public const string Action = "De-bloat";
    public const string RestoreAction = "Restore original";

    private readonly AssetMatcher _matcher;
    private readonly ArchivePlanner _archive;

    /// <param name="hash">SHA-256 of a file; the app passes one backed by the index's hashes.</param>
    public DebloatPlanner(AssetHashCache cache, Func<string, string>? hash = null)
    {
        _matcher = new AssetMatcher(cache);
        _archive = new ArchivePlanner(hash);
    }

    /// <param name="canBeTarget">Which packages may be pointed at; the app passes "not a look" (see <see cref="AssetMatcher"/>).</param>
    public DebloatPlan Plan(IndexRecord look, PackageIndex index, string? archiveRoot, Func<IndexRecord, bool>? canBeTarget = null, CancellationToken cancellationToken = default)
    {
        if (look.Location != PackageLocation.AddonPackages || look.Unreadable)
            return Problem(look, [], "Only readable, installed packages can be de-bloated.");
        IReadOnlyList<ItemMatch> matches;
        try
        {
            matches = _matcher.Match(look, index, canBeTarget, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Problem(look, [], $"The package couldn't be read: {ex.Message}");
        }
        if (!matches.Any(m => m.Status == MatchStatus.Matched))
            return Problem(look, matches, "Nothing it bundles is installed elsewhere as an identical original.");

        string? archiveCopy;
        bool needsCopy;
        if (ArchiveStatusResolver.For(look, index) is { State: ArchiveState.Archived, MatchedCopy: { } copy })
        {
            (archiveCopy, needsCopy) = (copy.Path, false);
        }
        else if (string.IsNullOrEmpty(archiveRoot))
        {
            return Problem(look, matches, "Choose an archive folder in Settings first: the original is archived before it is changed.");
        }
        else
        {
            var archived = _archive.Plan([look], archiveRoot)[0];
            if (archived.Outcome is not (ArchivePlanOutcome.Staged or ArchivePlanOutcome.AlreadyArchived))
                return Problem(look, matches, archived.Reason ?? "The original can't be archived first.");
            (archiveCopy, needsCopy) = (archived.Destination, archived.Outcome == ArchivePlanOutcome.Staged);
        }

        var spec = ReferenceRewriter.Spec(matches);
        // What leaves the disk is the compressed size of the removed entries.
        long freed;
        try
        {
            using var zip = System.IO.Compression.ZipFile.OpenRead(look.Path);
            var removed = spec.RemoveEntries.ToHashSet(StringComparer.OrdinalIgnoreCase);
            freed = zip.Entries.Where(e => removed.Contains(e.FullName.Replace('\\', '/'))).Sum(e => e.CompressedLength);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Problem(look, matches, $"The package couldn't be read: {ex.Message}");
        }
        return new DebloatPlan(look, matches, spec, archiveCopy, needsCopy, freed, null);
    }

    private static DebloatPlan Problem(IndexRecord look, IReadOnlyList<ItemMatch> matches, string problem) =>
        new(look, matches, null, null, false, 0, problem);

    /// <summary>Stages one entry per plan that can be staged and isn't queued already; returns how many.</summary>
    public static int Stage(PendingQueue queue, IEnumerable<DebloatPlan> plans)
    {
        var queued = queue.Entries.Where(e => e.Action == Action).SelectMany(e => e.Steps).Select(s => s.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var staged = 0;
        foreach (var plan in plans.Where(p => p.CanStage))
        {
            var path = Path.GetFullPath(plan.Look.Path);
            if (!queued.Add(path))
                continue;
            List<PendingStep> steps = plan.NeedsArchiveCopy
                ? [PendingStep.Copy(path, plan.ArchiveCopy!), PendingStep.RepackWith(path, plan.ArchiveCopy!, plan.Spec!)]
                : [PendingStep.RepackWith(path, plan.ArchiveCopy!, plan.Spec!)];
            var warnings = new List<string>();
            if (plan.ModifiedItems > 0)
                warnings.Add(plan.ModifiedItems == 1
                    ? "1 item differs from its original and stays bundled."
                    : $"{plan.ModifiedItems:N0} items differ from their originals and stay bundled.");
            queue.Stage(Action, $"De-bloat {plan.Look.FullName} · frees about {Bytes(plan.BytesFreed)}", steps, warnings);
            staged++;
        }
        return staged;
    }

    /// <summary>Stages putting the archive original back over a changed package.</summary>
    public static PendingEntry StageRestore(PendingQueue queue, IndexRecord installed, string archiveOriginal) =>
        queue.Stage(RestoreAction, $"Restore original {installed.FullName}", [PendingStep.RestoreOriginal(installed.Path, archiveOriginal)]);

    /// <summary>"Staged 2 looks to de-bloat · frees about 40 MB in total (Kestrel.Hana.1 30 MB, …) · 1 skipped: …".</summary>
    public static string Notice(IReadOnlyList<DebloatPlan> plans, int staged)
    {
        var stageable = plans.Where(p => p.CanStage).ToList();
        var parts = new List<string>();
        if (staged == 0)
            parts.Add("Nothing new to de-bloat");
        else
        {
            var each = string.Join(", ", stageable.OrderByDescending(p => p.BytesFreed).Take(5).Select(p => $"{p.Look.FullName} {Bytes(p.BytesFreed)}"));
            parts.Add($"Staged {staged:N0} {(staged == 1 ? "look" : "looks")} to de-bloat · frees about {Bytes(stageable.Sum(p => p.BytesFreed))} in total ({each})");
        }
        if (stageable.Count > staged)
            parts.Add($"{stageable.Count - staged:N0} already in the queue");
        var skipped = plans.Where(p => !p.CanStage).ToList();
        if (skipped.Count == 1)
            parts.Add($"{skipped[0].Look.FullName}: {skipped[0].Problem}");
        else if (skipped.Count > 1)
            parts.Add($"{skipped.Count:N0} with nothing to de-bloat");
        return string.Join(" · ", parts);
    }

    private static string Bytes(long bytes) =>
        bytes >= 1024L * 1024 * 1024 ? $"{bytes / 1024.0 / 1024 / 1024:0.#} GB"
        : bytes >= 1024 * 1024 ? $"{bytes / 1024.0 / 1024:0.#} MB"
        : bytes >= 1024 ? $"{bytes / 1024.0:0.#} KB"
        : $"{bytes} B";
}
