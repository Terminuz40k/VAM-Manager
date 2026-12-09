using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;

namespace VarManager.Core.Undo;

/// <summary>A line of the Apply and what undo does with it, in plain words.</summary>
public sealed record UndoLine(ActionLogEntry Line, string Text);

/// <summary>The undo of one pending entry of the Apply: the steps that reverse it, in the order they run.</summary>
public sealed record UndoEntry(string Title, IReadOnlyList<PendingStep> Steps, IReadOnlyList<UndoLine> Lines, IReadOnlyList<string> Warnings);

/// <summary>
/// What undoing one Apply would do (D18-1). <see cref="Entries"/> can be staged; <see cref="NotReversible"/>
/// lists the steps undo can't reverse (Recycle Bin, copies into the archive); <see cref="Skipped"/> the
/// ones whose file changed since the Apply, which are never forced.
/// </summary>
public sealed record UndoPlan(AppliedRun Run, IReadOnlyList<UndoEntry> Entries, IReadOnlyList<UndoLine> NotReversible, IReadOnlyList<UndoLine> Skipped)
{
    public bool CanUndo => Entries.Count > 0;

    /// <summary>The Pending group the undo is staged under: "Undo Apply of 2026-12-09 14:03".</summary>
    public string Group => UndoPlanner.GroupFor(Run);
}

/// <summary>
/// Plans the undo of an earlier Apply from the action log and the archive copies (D18-1). Nothing on
/// disk changes here: <see cref="Stage"/> adds the undo to the pending queue as one group, so it gets
/// a dry run and the same checks as any other change. The rules:
/// <list type="bullet">
/// <item>A move is moved back; out of the archive it is copied back instead (the archive is never changed), except a sort inside the archive (D16-1), which is moved back under the same rules.</item>
/// <item>A delete backed by the archive is reversed by copying the archive copy back.</item>
/// <item>A copy out of the archive (restore, keep) is reversed by deleting it against that archive copy.</item>
/// <item>A repack is reversed by putting its archive original back.</item>
/// <item>The Recycle Bin and copies into the archive can't be reversed.</item>
/// <item>Every file is checked against the log (size, modified time, SHA-256) and nothing is overwritten.</item>
/// </list>
/// Tags, notes, overrides and the rest of user.json are not touched.
/// </summary>
public sealed class UndoPlanner
{
    public const string Action = "Undo";

    private readonly Func<QueueLocations> _locations;
    private readonly Func<string, string> _hash;
    private readonly Func<string, string?>? _archiveOriginal;

    /// <param name="hash">SHA-256 of a file; the app passes one backed by the index's hashes.</param>
    /// <param name="archiveOriginal">
    /// For an older repack line that doesn't name its archive original: finds it for the package path, or null.
    /// </param>
    /// <param name="locations">AddonPackages, the archive, Keep and To be deleted, from settings.</param>
    public UndoPlanner(Func<QueueLocations> locations, Func<string, string>? hash = null, Func<string, string?>? archiveOriginal = null)
    {
        _locations = locations;
        _hash = hash ?? FileHash.Sha256;
        _archiveOriginal = archiveOriginal;
    }

    /// <summary>Unique per Apply, so two Applies in the same second can both be staged.</summary>
    public static string GroupFor(AppliedRun run) =>
        $"Undo Apply of {run.Started.ToLocalTime():yyyy-MM-dd HH:mm:ss} ({(run.ApplyId is { } id ? id.ToString("N")[..8] : "older log " + run.Started.ToLocalTime().ToString("HH:mm:ss.fff"))})";

    public const string MultiStepLegacy =
        "This older log line is part of a change of several steps (for example an inbox switch). Older logs don't say which steps belong together, so it isn't undone.";

    /// <summary>Works out the undo. Reads the disk and hashes the files it checks.</summary>
    public UndoPlan Plan(AppliedRun run)
    {
        var locations = _locations();
        var disk = new Disk();
        var entries = new List<UndoEntry>();
        var notReversible = new List<UndoLine>();
        var skipped = new List<UndoLine>();

        // The newest change first, so a later step's file is back in place before an earlier one needs it.
        var groups = run.Changes
            .Select((line, i) => (line, i))
            .GroupBy(x => x.line.EntryId?.ToString() ?? "line" + x.i)
            .Select(g => g.Select(x => x.line).ToList())
            .Reverse();
        var multiStep = run.Legacy ? RefilledPaths(run) : [];

        foreach (var lines in groups)
        {
            var steps = new List<PendingStep>();
            var undone = new List<UndoLine>();
            var problems = new List<UndoLine>();
            var warnings = new List<string>();
            var trial = disk.Fork();
            var blockers = new List<UndoLine>();
            foreach (var line in Enumerable.Reverse(lines))
            {
                var outcome = Touches(line, multiStep) ? Cannot(MultiStepLegacy, holdsEntry: true) : Reverse(line, locations, trial);
                switch (outcome)
                {
                    case { Step: { } step }:
                        steps.Add(step);
                        undone.Add(new UndoLine(line, outcome.Text));
                        if (outcome.Warning is { } warning)
                            warnings.Add(warning);
                        break;
                    case { Changed: true }:
                        problems.Add(new UndoLine(line, outcome.Text));
                        break;
                    case { HoldsEntry: true }:
                        blockers.Add(new UndoLine(line, outcome.Text));
                        break;
                    default:
                        notReversible.Add(new UndoLine(line, outcome.Text));
                        break;
                }
            }

            // An entry is undone whole or not at all: a step that must not be reversed holds back the rest of it,
            if (blockers.Count > 0)
            {
                notReversible.AddRange(blockers);
                skipped.AddRange(problems);
                notReversible.AddRange(undone.Select(u => u with { Text = $"Not undone: part of \"{Title(lines[0])}\" can't be undone, and a change is undone whole or not at all." }));
                continue;
            }
            // and so does one changed file.
            if (problems.Count > 0)
            {
                skipped.AddRange(problems);
                skipped.AddRange(undone.Select(u => u with { Text = $"Not undone: another file of \"{Title(lines[0])}\" changed since the Apply." }));
                continue;
            }
            if (steps.Count == 0)
                continue;
            disk.Commit(trial);
            entries.Add(new UndoEntry($"Undo {Title(lines[0])}", steps, undone, warnings));
        }
        return new UndoPlan(run, entries, notReversible, skipped);
    }

    /// <summary>
    /// Stages the plan as one Pending group. Returns how many entries were staged: 0 when there is
    /// nothing to undo or the undo of this Apply is queued already.
    /// </summary>
    public static int Stage(PendingQueue queue, UndoPlan plan)
    {
        if (!plan.CanUndo || queue.Entries.Any(e => e.Group == plan.Group))
            return 0;
        foreach (var entry in plan.Entries)
            queue.Stage(Action, entry.Title, entry.Steps, entry.Warnings, plan.Group);
        return plan.Entries.Count;
    }

    /// <summary>"Staged undo of 3 changes · 1 can't be undone · 1 changed since the Apply, skipped".</summary>
    public static string Notice(UndoPlan plan, int staged)
    {
        var parts = new List<string>();
        if (staged > 0)
            parts.Add($"Staged the undo of {Count(staged, "change", "changes")}: review it on the Pending screen, then apply it");
        else if (plan.CanUndo)
            parts.Add("The undo of this Apply is in the Pending queue already");
        else
            parts.Add("Nothing in this Apply can be undone");
        if (plan.NotReversible.Count > 0)
            parts.Add($"{Count(plan.NotReversible.Count, "step", "steps")} can't be undone");
        if (plan.Skipped.Count > 0)
            parts.Add($"{Count(plan.Skipped.Count, "step", "steps")} skipped: changed since the Apply");
        return string.Join(" · ", parts) + ".";
    }

    private static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";

    private static string Title(ActionLogEntry line) =>
        line.EntryTitle ?? $"{AppliedRun.ActionName(line.Action)} {Path.GetFileName(line.Action == FileOpKind.Extract ? line.Destination : line.Source)}";

    private sealed record Outcome(PendingStep? Step, string Text, bool Changed = false, string? Warning = null, bool HoldsEntry = false);

    /// <param name="holdsEntry">The rest of the entry must not be undone without this step either.</param>
    private static Outcome Cannot(string text, bool holdsEntry = false) => new(null, text, HoldsEntry: holdsEntry);

    /// <summary>
    /// In an older log (no entry ids): paths one line takes away and another fills again, the mark of a
    /// change of several steps (an inbox switch: archive and delete the installed file, move the new one in).
    /// </summary>
    private static HashSet<string> RefilledPaths(AppliedRun run)
    {
        var lines = run.Changes.ToList();
        var removed = lines.Where(l => l.Action is FileOpKind.Delete or FileOpKind.Move or FileOpKind.Recycle).Select(l => Path.GetFullPath(l.Source));
        var created = lines.Where(l => l.Action is FileOpKind.Move or FileOpKind.Copy && l.Destination is not null).Select(l => Path.GetFullPath(l.Destination!));
        var set = new HashSet<string>(removed, StringComparer.OrdinalIgnoreCase);
        set.IntersectWith(created);
        return set;
    }

    private static bool Touches(ActionLogEntry line, HashSet<string> paths)
    {
        if (paths.Count == 0)
            return false;
        try
        {
            return paths.Contains(Path.GetFullPath(line.Source)) || line.Destination is not null && paths.Contains(Path.GetFullPath(line.Destination));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static Outcome Changed(string text) => new(null, text, Changed: true);

    private Outcome Reverse(ActionLogEntry line, QueueLocations locations, Disk disk)
    {
        try
        {
            return line.Action switch
            {
                FileOpKind.Move => ReverseMove(line, locations, disk),
                FileOpKind.Copy => ReverseCopy(line, locations, disk),
                FileOpKind.Delete => ReverseDelete(line, disk),
                FileOpKind.Replace => ReverseReplace(line, disk),
                FileOpKind.Extract => ReverseExtract(line, locations, disk),
                FileOpKind.Recycle => Cannot($"{Name(line.Source)} went to the Recycle Bin. Var Manager can't take it back out; restore it from the Windows Recycle Bin."),
                _ => Cannot($"{Name(line.Source)}: this kind of change can't be undone."),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Changed($"{Name(line.Source)} couldn't be checked: {ex.Message}");
        }
    }

    private Outcome ReverseMove(ActionLogEntry line, QueueLocations locations, Disk disk)
    {
        var moved = line.Destination!;
        // Hard rule 2: a package leaves AddonPackages only for the archive, To be deleted or Keep. A move
        // inside AddonPackages (Sort into folders, D16-1) moves back inside it.
        if (InAddonPackages(moved, locations) && !InAddonPackages(line.Source, locations)
            && !InFolder(line.Source, locations.ToBeDeleted) && !InFolder(line.Source, locations.Keep))
            return Cannot($"Moving {Name(moved)} back would take a package out of AddonPackages. Archive it or move it to To be deleted instead.", holdsEntry: true);
        if (Unchanged(line, moved, disk) is { } changed)
            return changed;
        if (disk.Exists(line.Source))
            return Changed($"A file is at {line.Source} again, so {Name(moved)} isn't moved back over it. Files are never overwritten.");

        if (PathRules.IsArchiveSortMove(moved, line.Source, locations.ArchiveRoot))
        {
            // Sort into folders inside the archive (D16-1) is undone the same way: the file is renamed
            // back, so the archive keeps exactly one copy.
            disk.Create(line.Source);
            disk.Remove(moved);
            return new(Expect(PendingStep.Move(moved, line.Source), line), $"Move {Name(moved)} back to {Folder(line.Source)} in the archive");
        }
        if (InArchive(moved, locations) && InArchive(line.Source, locations))
            return Cannot($"{Name(moved)} was moved inside the archive in a way that can't be moved back. Archive copies stay: the archive is append-only.", holdsEntry: true);

        disk.Create(line.Source);
        if (InArchive(moved, locations))
        {
            // The archive is never changed: the file stays there, and a copy goes back.
            return new(Expect(PendingStep.Copy(moved, line.Source), line), $"Copy {Name(moved)} back from the archive to {Folder(line.Source)} (the archive keeps its copy)");
        }
        disk.Remove(moved);
        return new(Expect(PendingStep.Move(moved, line.Source), line), $"Move {Name(moved)} back to {Folder(line.Source)}");
    }

    private Outcome ReverseCopy(ActionLogEntry line, QueueLocations locations, Disk disk)
    {
        var copy = line.Destination!;
        if (InArchive(copy, locations))
            return Cannot($"{Name(copy)} was copied into the archive. Archive copies stay: the archive is append-only.");
        if (Unchanged(line, copy, disk) is { } changed)
            return changed;

        if (InArchive(line.Source, locations))
        {
            if (!disk.Exists(line.Source) || !SameHash(line.Source, line.Sha256))
                return Changed($"The archive copy {line.Source} isn't the file that was copied, so {Name(copy)} isn't removed.");
            disk.Remove(copy);
            return new(Expect(PendingStep.Delete(copy, line.Source), line), $"Remove {Name(copy)} from {Folder(copy)} (an identical copy stays in the archive)");
        }
        if (InAddonPackages(copy, locations))
            return Cannot($"{Name(copy)} was copied into AddonPackages from outside the archive. Files are never deleted from AddonPackages without an archive copy.");
        disk.Remove(copy);
        return new(Expect(PendingStep.Recycle(copy), line), $"Send the copy {Name(copy)} to the Recycle Bin (the source {line.Source} stays)");
    }

    private Outcome ReverseDelete(ActionLogEntry line, Disk disk)
    {
        var archive = line.Destination;
        if (string.IsNullOrEmpty(archive))
            return Cannot($"{Name(line.Source)}: the log doesn't name its archive copy.");
        if (disk.Exists(line.Source))
            return Changed($"A file is at {line.Source} again, so the archive copy isn't put back over it. Files are never overwritten.");
        if (!disk.Exists(archive))
            return Changed($"The archive copy {archive} is gone, so {Name(line.Source)} can't be put back.");
        if (line.Size is { } size && new FileInfo(archive).Length != size || !SameHash(archive, line.Sha256))
            return Cannot($"{Name(line.Source)} was Var Manager's changed (stripped) version, and the archive holds its original. Put the original back with Restore instead.");
        disk.Create(line.Source);
        return new(PendingStep.Copy(archive, line.Source) with { ExpectedSha256 = line.Sha256 }, $"Copy {Name(archive)} back from the archive to {Folder(line.Source)}");
    }

    private Outcome ReverseReplace(ActionLogEntry line, Disk disk)
    {
        var path = line.Source;
        var archive = line.ArchiveCopy ?? _archiveOriginal?.Invoke(path);
        if (string.IsNullOrEmpty(archive))
            return Cannot($"{Name(path)} was repacked, but the log doesn't name its archive original and no single one can be found. Put it back with Restore original in the Library.");
        if (Unchanged(line, path, disk) is { } changed)
            return changed;
        if (!File.Exists(archive))
            return Changed($"The archive original {archive} is gone, so {Name(path)} can't be put back.");
        if (SameHash(archive, line.Sha256))
            return Cannot($"{Name(path)} is the archive original already: this step put the original back, and its change can't be made again from the log.");
        return new(
            Expect(PendingStep.RestoreOriginal(path, archive), line),
            $"Put back the archive original of {Name(path)}",
            Warning: $"{Name(path)} gets its archive original back: any earlier strip or de-bloat of it is undone too.");
    }

    private Outcome ReverseExtract(ActionLogEntry line, QueueLocations locations, Disk disk)
    {
        var file = line.Destination!;
        if (InAddonPackages(file, locations) || InArchive(file, locations))
            return Cannot($"{Name(file)} isn't removed: it is in AddonPackages or the archive.");
        if (Unchanged(line, file, disk) is { } changed)
            return changed;
        disk.Remove(file);
        return new(Expect(PendingStep.Recycle(file), line), $"Send the extracted {Name(file)} to the Recycle Bin");
    }

    /// <summary>Null when the file is still exactly what the Apply left: size, modified time (when logged) and SHA-256.</summary>
    private Outcome? Unchanged(ActionLogEntry line, string path, Disk disk)
    {
        if (!disk.Exists(path) || !File.Exists(path))
            return Changed($"{Name(path)} is no longer at {Folder(path)}, so it isn't undone.");
        var info = new FileInfo(path);
        if (line.Size is { } size && info.Length != size
            || line.ModifiedUtc is { } modified && info.LastWriteTimeUtc != modified
            || !SameHash(path, line.Sha256))
            return Changed($"{Name(path)} changed since the Apply (size, date or SHA-256 differs), so it isn't undone.");
        return null;
    }

    private bool SameHash(string path, string? expected) =>
        expected is null || string.Equals(_hash(path), expected, StringComparison.OrdinalIgnoreCase);

    private static PendingStep Expect(PendingStep step, ActionLogEntry line) => step with { ExpectedSha256 = line.Sha256 };

    private static bool InArchive(string path, QueueLocations locations) =>
        !string.IsNullOrEmpty(locations.ArchiveRoot) && PathRules.IsSameOrInside(path, locations.ArchiveRoot);

    private static bool InFolder(string path, string? folder) =>
        !string.IsNullOrEmpty(folder) && PathRules.IsSameOrInside(path, folder);

    private static bool InAddonPackages(string path, QueueLocations locations) =>
        !string.IsNullOrEmpty(locations.AddonPackages) && PathRules.IsSameOrInside(path, locations.AddonPackages);

    private static string Name(string? path) => Path.GetFileName(path) ?? "";

    private static string Folder(string path) => Path.GetDirectoryName(path) ?? path;

    /// <summary>The disk as the undo steps planned so far would leave it.</summary>
    private sealed class Disk
    {
        private readonly HashSet<string> _created = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _removed = new(StringComparer.OrdinalIgnoreCase);

        public bool Exists(string path)
        {
            var full = Path.GetFullPath(path);
            return _created.Contains(full) || !_removed.Contains(full) && File.Exists(full);
        }

        public void Create(string path)
        {
            var full = Path.GetFullPath(path);
            _removed.Remove(full);
            _created.Add(full);
        }

        public void Remove(string path)
        {
            var full = Path.GetFullPath(path);
            _created.Remove(full);
            _removed.Add(full);
        }

        public Disk Fork()
        {
            var copy = new Disk();
            copy._created.UnionWith(_created);
            copy._removed.UnionWith(_removed);
            return copy;
        }

        public void Commit(Disk trial)
        {
            _created.Clear();
            _created.UnionWith(trial._created);
            _removed.Clear();
            _removed.UnionWith(trial._removed);
        }
    }
}
