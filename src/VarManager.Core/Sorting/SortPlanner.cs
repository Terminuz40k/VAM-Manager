using VarManager.Core.Index;
using VarManager.Core.Pending;

namespace VarManager.Core.Sorting;

/// <summary>A package's type for sorting (D16-1): what the rule detects, the user's choice, and the one that counts.</summary>
/// <param name="Detected">The type the rule in PackageTypes.json gives.</param>
/// <param name="Chosen">The type the user chose (reclassify), or null; an id this version doesn't know counts as none.</param>
public sealed record PackageTypeInfo(PackageType Detected, PackageType? Chosen)
{
    /// <summary>The type a sort uses: the user's choice, else the detected one.</summary>
    public PackageType Type => Chosen ?? Detected;

    public bool IsChosen => Chosen is not null;

    /// <summary>The type of a record, given its Looks verdict and the user's stored choice (a type id or null).</summary>
    public static PackageTypeInfo Of(IndexRecord record, bool isLook, string? chosenId, PackageTypes? types = null)
    {
        types ??= PackageTypes.Current;
        return new PackageTypeInfo(types.Detect(PackageFacts.Of(record, isLook)), types.Find(chosenId));
    }
}

public enum SortOutcome
{
    /// <summary>Staged as a move.</summary>
    Move,
    /// <summary>Already where a sort puts it.</summary>
    InPlace,
    /// <summary>A file with the same name is at the destination (or another package in this sort goes there); never overwritten.</summary>
    Conflict,
    /// <summary>Not sorted, for <see cref="SortPlanItem.Reason"/>.</summary>
    Skipped,
}

/// <summary>What a sort does with one package.</summary>
public sealed record SortPlanItem(IndexRecord Record, PackageType? Type, SortOutcome Outcome, string? Destination, string? Reason = null)
{
    public string Name => Record.FullName ?? Path.GetFileName(Record.Path);
}

/// <summary>Where a sort would put one package, for the detail pane.</summary>
/// <param name="Folder">"AddonPackages\Hair\Kestrel", or null when it isn't sorted.</param>
/// <param name="InPlace">It is there already.</param>
/// <param name="Reason">Why it isn't sorted, or the conflict at the destination.</param>
public sealed record SortPreview(string? Folder, bool InPlace, string? Reason);

/// <summary>
/// Plans Sort into folders (D16-1), started only by the user. Installed packages go to
/// <c>AddonPackages\&lt;Type&gt;\&lt;Creator&gt;\</c>; archived ones to <c>&lt;archive&gt;\&lt;Creator&gt;\</c> (the D4-2 rule).
/// Type and creator folders that exist already are used whatever their case. Nothing is overwritten:
/// a same-named file at the destination is a conflict. Archived re-uploads stay where they are, as do
/// archive copies a strip log points at (a stripped package is deleted against that path, D11-3), and
/// packages in the inbox or the Keep folder.
/// </summary>
public sealed class SortPlanner
{
    public const string Action = "Sort";

    private readonly Func<IndexRecord, PackageTypeInfo> _type;
    private readonly Func<string, bool> _pinned;

    /// <param name="type">The package's type, with the user's choice.</param>
    /// <param name="pinned">Archive paths a log points at; they are left where they are.</param>
    public SortPlanner(Func<IndexRecord, PackageTypeInfo> type, Func<string, bool>? pinned = null)
    {
        _type = type;
        _pinned = pinned ?? (_ => false);
    }

    /// <summary>Plans the sort of each record. Reads folder names from disk; never hashes.</summary>
    public IReadOnlyList<SortPlanItem> Plan(IEnumerable<IndexRecord> records, string? addonPackages, string? archiveRoot, CancellationToken cancellationToken = default)
    {
        var folders = new FolderNames();
        var planned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<SortPlanItem>();
        foreach (var record in records.DistinctBy(r => Path.GetFullPath(r.Path), StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = PlanOne(record, addonPackages, archiveRoot, folders);
            if (item.Outcome == SortOutcome.Move && !planned.Add(item.Destination!))
                item = item with { Outcome = SortOutcome.Conflict, Reason = "another package in this sort goes to the same file name there" };
            items.Add(item);
        }
        return items;
    }

    /// <summary>Where a sort would put one record now; for the detail pane.</summary>
    public SortPreview Preview(IndexRecord record, string? addonPackages, string? archiveRoot)
    {
        var item = PlanOne(record, addonPackages, archiveRoot, new FolderNames());
        if (item.Destination is null)
            return new SortPreview(null, false, item.Reason);
        var root = record.Location == PackageLocation.AddonPackages ? addonPackages! : archiveRoot!;
        var label = record.Location == PackageLocation.AddonPackages ? "AddonPackages" : "Archive";
        var relative = Path.GetRelativePath(Path.GetFullPath(root), Path.GetDirectoryName(item.Destination)!);
        var folder = relative == "." ? label : Path.Combine(label, relative);
        return new SortPreview(folder, item.Outcome == SortOutcome.InPlace, item.Outcome == SortOutcome.Conflict ? item.Reason : null);
    }

    private SortPlanItem PlanOne(IndexRecord record, string? addonPackages, string? archiveRoot, FolderNames folders)
    {
        if (record.Creator is null || record.FullName is null)
            return Skip(record, null, "the file name isn't Creator.Package.Version.var, so there is no creator folder for it");
        string destination;
        PackageType? type = null;
        switch (record.Location)
        {
            case PackageLocation.AddonPackages:
                if (string.IsNullOrEmpty(addonPackages))
                    return Skip(record, null, "choose your VaM folder in Settings first");
                type = _type(record).Type;
                var typeFolder = folders.Child(Path.GetFullPath(addonPackages), type.Folder);
                destination = Path.Combine(folders.Child(typeFolder, record.Creator), Path.GetFileName(record.Path));
                break;
            case PackageLocation.Archive:
                if (string.IsNullOrEmpty(archiveRoot))
                    return Skip(record, null, "choose an archive folder in Settings first");
                if (record.IsReupload)
                    return Skip(record, null, "re-uploads stay in _reuploads");
                if (_pinned(Path.GetFullPath(record.Path)))
                    return Skip(record, null, "the strip log points at this archive copy, so it stays where it is");
                destination = Path.Combine(folders.Child(Path.GetFullPath(archiveRoot), record.Creator), Path.GetFileName(record.Path));
                break;
            default:
                return Skip(record, null, "only installed and archived packages are sorted");
        }
        var source = Path.GetFullPath(record.Path);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            return new SortPlanItem(record, type, SortOutcome.InPlace, destination);
        if (File.Exists(destination))
            return new SortPlanItem(record, type, SortOutcome.Conflict, destination, $"a file named {Path.GetFileName(destination)} is already in that folder; it is never overwritten");
        return new SortPlanItem(record, type, SortOutcome.Move, destination);
    }

    /// <summary>
    /// Stages one Sort entry per move, skipping packages already queued to be sorted, under one
    /// Pending group; returns how many were staged.
    /// </summary>
    public static int Stage(PendingQueue queue, IEnumerable<SortPlanItem> plan, string group)
    {
        var queued = queue.Entries
            .Where(e => e.Action == Action)
            .SelectMany(e => e.Steps)
            .Select(s => s.Source)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var batch = new List<PendingStaging>();
        foreach (var item in plan.Where(i => i.Outcome == SortOutcome.Move))
        {
            var source = Path.GetFullPath(item.Record.Path);
            if (!queued.Add(source))
                continue;
            var creatorFolder = Path.GetDirectoryName(item.Destination)!;
            var where = item.Record.Location == PackageLocation.AddonPackages
                ? $"AddonPackages\\{Path.GetFileName(Path.GetDirectoryName(creatorFolder))}\\{Path.GetFileName(creatorFolder)}"
                : $"Archive\\{Path.GetFileName(creatorFolder)}";
            batch.Add(new PendingStaging(Action, $"Sort {item.Name} into {where}", [PendingStep.Move(source, item.Destination!)], Group: group));
        }
        // One save, one conflict check and one Changed for the whole sort.
        return queue.StageMany(batch).Count;
    }

    /// <summary>"Staged 12 moves: apply them on the Pending screen · 30 already sorted · 2 conflicts: …".</summary>
    public static string Notice(IReadOnlyList<SortPlanItem> plan, int staged)
    {
        var moves = plan.Count(i => i.Outcome == SortOutcome.Move);
        var parts = new List<string>
        {
            staged switch
            {
                0 when moves == 0 => "Nothing to sort",
                0 => "Nothing new to sort",
                1 => "Staged 1 move: check it with a dry run and apply it on the Pending screen",
                _ => $"Staged {staged:N0} moves: check them with a dry run and apply them on the Pending screen",
            },
        };
        if (moves > staged)
            parts.Add($"{moves - staged:N0} already in the queue");
        var inPlace = plan.Count(i => i.Outcome == SortOutcome.InPlace);
        if (inPlace > 0)
            parts.Add($"{inPlace:N0} already sorted");
        parts.AddRange(Problems(plan.Where(i => i.Outcome == SortOutcome.Conflict).ToList(), "conflict", "conflicts"));
        parts.AddRange(Problems(plan.Where(i => i.Outcome == SortOutcome.Skipped).ToList(), "skipped", "skipped"));
        return string.Join(" · ", parts);
    }

    private static IEnumerable<string> Problems(IReadOnlyList<SortPlanItem> items, string one, string many)
    {
        if (items.Count == 1)
            yield return $"{one}: {items[0].Name}, {items[0].Reason}";
        else if (items.Count > 1)
            yield return $"{items.Count:N0} {many} ({string.Join(", ", items.GroupBy(i => i.Reason).Select(g => $"{g.Count():N0} {g.Key}"))})";
    }

    private static SortPlanItem Skip(IndexRecord record, PackageType? type, string reason) => new(record, type, SortOutcome.Skipped, null, reason);

    /// <summary>
    /// Subfolder names, matched case-insensitively against what is on disk (and what this plan already
    /// chose), so "kestrel" goes into an existing "Kestrel".
    /// </summary>
    private sealed class FolderNames
    {
        private readonly Dictionary<string, Dictionary<string, string>> _children = new(StringComparer.OrdinalIgnoreCase);

        public string Child(string parent, string name)
        {
            if (!_children.TryGetValue(parent, out var children))
            {
                children = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try
                {
                    if (Directory.Exists(parent))
                        foreach (var dir in Directory.EnumerateDirectories(parent))
                            children.TryAdd(Path.GetFileName(dir), dir);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An unreadable folder: new names are used as they are.
                }
                _children[parent] = children;
            }
            if (!children.TryGetValue(name, out var path))
                children[name] = path = Path.Combine(parent, name);
            return path;
        }
    }
}
