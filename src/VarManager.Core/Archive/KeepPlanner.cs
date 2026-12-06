using VarManager.Core.Index;
using VarManager.Core.Pending;

namespace VarManager.Core.Archive;

/// <summary>What Keep or Move back does with one package (R1-14).</summary>
public sealed record KeepPlanItem(IndexRecord Record, IReadOnlyList<PendingStep> Steps, string? Destination, string? Skipped = null)
{
    public bool IsStaged => Skipped is null;
}

/// <summary>
/// Plans Keep and Move back (R1-14), the actions for the Keep folder (R1-13).
/// <list type="bullet">
/// <item>Keep on an installed package moves it to the Keep folder, under the same subfolder it had in
/// AddonPackages, so Move back can put it where it was. The archive gets an identical copy first
/// when it has none (as Archive does), so nothing is only in the Keep folder.</item>
/// <item>Keep on an archived package copies it from the archive to the top of the Keep folder.</item>
/// <item>Move back moves a kept package into AddonPackages, under its subfolder in the Keep folder.</item>
/// </list>
/// Nothing is overwritten: a file already at the destination, or already queued for it, is skipped.
/// </summary>
public sealed class KeepPlanner
{
    public const string Action = "Keep";
    public const string BackAction = "MoveBack";

    private readonly DisablePlanner _archive;

    /// <param name="archive">Works out the archive copy an installed package needs; the app passes its own.</param>
    public KeepPlanner(DisablePlanner? archive = null)
    {
        _archive = archive ?? new DisablePlanner();
    }

    /// <summary>Plans Keep for each package. Reads the disk; may hash to find an identical archive copy.</summary>
    public IReadOnlyList<KeepPlanItem> PlanKeep(IEnumerable<IndexRecord> records, string keepFolder, string addonPackages, string? archiveRoot, PackageIndex index, CancellationToken cancellationToken = default)
    {
        var keep = Path.GetFullPath(keepFolder);
        var addon = Path.GetFullPath(addonPackages);
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<KeepPlanItem>();
        foreach (var record in records.DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (record.Location == PackageLocation.Keep || (record.FullName is { } name && index.ByFullName(name).Any(r => r.Location == PackageLocation.Keep)))
            {
                items.Add(Skip(record, "already in the Keep folder"));
                continue;
            }
            if (record.Location is not (PackageLocation.AddonPackages or PackageLocation.Archive))
            {
                items.Add(Skip(record, "only installed or archived packages can be kept"));
                continue;
            }
            var destination = record.Location == PackageLocation.AddonPackages
                ? Path.Combine(keep, Relative(addon, record.Path))
                : Path.Combine(keep, Path.GetFileName(record.Path));
            if (File.Exists(destination) || !planned.Add(destination))
            {
                items.Add(Skip(record, "a file with that name is already in the Keep folder"));
                continue;
            }
            if (record.Location == PackageLocation.Archive)
            {
                items.Add(new KeepPlanItem(record, [PendingStep.Copy(record.Path, destination)], destination));
                continue;
            }
            if (string.IsNullOrEmpty(archiveRoot))
            {
                items.Add(Skip(record, "choose an archive folder in Settings first: Keep makes sure the archive has a copy"));
                continue;
            }
            var archived = _archive.Plan([record], archiveRoot, index, cancellationToken)[0];
            if (archived.Outcome != DisablePlanOutcome.Staged)
            {
                items.Add(Skip(record, archived.Reason ?? "it can't be archived"));
                continue;
            }
            var path = Path.GetFullPath(record.Path);
            List<PendingStep> steps = archived.NeedsCopy
                ? [PendingStep.Copy(path, archived.ArchiveCopy!), PendingStep.Move(path, destination)]
                : [PendingStep.Move(path, destination)];
            items.Add(new KeepPlanItem(record, steps, destination));
        }
        return items;
    }

    /// <summary>Plans Move back for each kept package: into AddonPackages, under its subfolder in the Keep folder.</summary>
    public static IReadOnlyList<KeepPlanItem> PlanMoveBack(IEnumerable<IndexRecord> records, string keepFolder, string addonPackages, PackageIndex index)
    {
        var keep = Path.GetFullPath(keepFolder);
        var addon = Path.GetFullPath(addonPackages);
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<KeepPlanItem>();
        foreach (var record in records.DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase))
        {
            if (record.Location != PackageLocation.Keep)
            {
                items.Add(Skip(record, "not in the Keep folder"));
                continue;
            }
            if (record.FullName is { } name && index.ByFullName(name).Any(r => r.Location == PackageLocation.AddonPackages))
            {
                items.Add(Skip(record, "already installed"));
                continue;
            }
            var destination = Path.Combine(addon, Relative(keep, record.Path));
            if (File.Exists(destination) || !planned.Add(destination))
            {
                items.Add(Skip(record, "a file with that name is already in AddonPackages"));
                continue;
            }
            items.Add(new KeepPlanItem(record, [PendingStep.Move(Path.GetFullPath(record.Path), destination)], destination));
        }
        return items;
    }

    /// <summary>
    /// Stages one entry per planned item whose package isn't queued for Keep or Move back already;
    /// returns how many. <paramref name="group"/> shows them together on the Pending screen.
    /// </summary>
    public static int Stage(PendingQueue queue, IEnumerable<KeepPlanItem> plan, string action, string? group = null)
    {
        var queued = queue.Entries
            .Where(e => e.Action is Action or BackAction)
            .SelectMany(e => e.Steps)
            .Where(s => s.Kind == PendingStepKind.Move)
            .Select(s => s.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var copies = queue.Entries
            .Where(e => e.Action == Action)
            .SelectMany(e => e.Steps)
            .Select(s => s.Destination)
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var staged = 0;
        foreach (var item in plan.Where(i => i.IsStaged))
        {
            var path = Path.GetFullPath(item.Record.Path);
            if (queued.Contains(path) || copies.Contains(item.Destination!))
                continue;
            queued.Add(path);
            copies.Add(item.Destination!);
            var name = item.Record.FullName ?? Path.GetFileNameWithoutExtension(path);
            var description = action == BackAction ? $"Move {name} back to AddonPackages" : $"Keep {name}";
            queue.Stage(action, description, [.. item.Steps], group: group);
            staged++;
        }
        return staged;
    }

    /// <summary>"Staged 3 to keep · 1 already in the queue · 1 skipped: …".</summary>
    public static string Notice(IReadOnlyList<KeepPlanItem> plan, int staged, string action)
    {
        var verb = action == BackAction ? "move back" : "keep";
        var parts = new List<string>
        {
            staged == 0 ? $"Nothing new to {verb}" : $"Staged {staged:N0} to {verb}: apply it on the Pending screen",
        };
        var queuedBefore = plan.Count(i => i.IsStaged) - staged;
        if (queuedBefore > 0)
            parts.Add($"{queuedBefore:N0} already in the queue");
        var skipped = plan.Where(i => !i.IsStaged).ToList();
        if (skipped.Count == 1)
            parts.Add($"skipped {skipped[0].Record.FullName ?? Path.GetFileName(skipped[0].Record.Path)}: {skipped[0].Skipped}");
        else if (skipped.Count > 1)
            parts.Add($"{skipped.Count:N0} skipped ({string.Join(", ", skipped.GroupBy(s => s.Skipped).Select(g => $"{g.Count():N0} {g.Key}"))})");
        return string.Join(" · ", parts);
    }

    /// <summary>The path below <paramref name="root"/>; just the file name when it isn't below it.</summary>
    private static string Relative(string root, string path)
    {
        var relative = Path.GetRelativePath(root, Path.GetFullPath(path));
        return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? Path.GetFileName(path) : relative;
    }

    private static KeepPlanItem Skip(IndexRecord record, string reason) => new(record, [], null, reason);
}
