using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Core.Packages;

namespace VarManager.Core.Pending;

/// <summary>Where things live, for the space summary and the VaM check.</summary>
/// <param name="VamRoot">The VaM folder (D17-4): taking away or changing a file in its Custom or Saves needs VaM closed. Null leaves them unchecked.</param>
public sealed record QueueLocations(string? AddonPackages, string? ArchiveRoot, string? Inbox, string? Keep = null, string? ToBeDeleted = null, string? VamRoot = null);

/// <summary>
/// The pending changes queue (CLAUDE.md hard rule 4, docs/UI.md). Features stage entries; nothing
/// touches the disk until Apply. Every change to the queue is saved to pending.json at once.
/// </summary>
public sealed class PendingQueue
{
    public const string FileName = "pending.json";
    public const string ChangedSinceStaging = "Changed since staging: the file was modified, moved or removed. Stage it again.";
    public const string ConflictPrefix = "Conflicts with";
    public const string ChangedSinceApply = "Changed since the Apply it undoes (SHA-256 differs), so it isn't undone.";

    private readonly string _path;
    private readonly IFileOps _fileOps;
    private readonly IVamProcessDetector _vam;
    private readonly Func<QueueLocations> _locations;
    private readonly Func<DateTimeOffset> _clock;
    /// <summary>
    /// Guards changing and saving the list, so an entry can be staged while an Apply runs on another thread. Held only
    /// for that: <see cref="Changed"/> is raised, and files are moved, outside it.
    /// </summary>
    private readonly object _gate = new();
    /// <summary>Never changed in place: each change sets a new list, so a reader keeps the one it started with.</summary>
    private volatile List<PendingEntry> _entries;
    private volatile Dictionary<Guid, string> _conflicts;
    /// <summary>Held by an Apply, and by work that reads the files an Apply moves (a Package Builder build, D17-6).</summary>
    private readonly SemaphoreSlim _work = new(1, 1);

    public PendingQueue(
        string dataDirectory,
        IFileOps fileOps,
        IVamProcessDetector vam,
        Func<QueueLocations> locations,
        Func<DateTimeOffset>? clock = null)
    {
        _path = Path.Combine(dataDirectory, FileName);
        _fileOps = fileOps;
        _vam = vam;
        _locations = locations;
        _clock = clock ?? (() => DateTimeOffset.Now);

        var loaded = DataFile.Load(_path, () => new PendingFile(), PendingFile.CurrentSchemaVersion);
        LoadStatus = loaded.Status;
        _entries = loaded.Value.Entries;
        _conflicts = FindConflicts(_entries);
    }

    /// <summary>Raised after every change to the queue, on the thread that made it.</summary>
    public event EventHandler? Changed;

    public DataFileLoadStatus LoadStatus { get; }

    /// <summary>The entries right now; a later change doesn't show in the list returned.</summary>
    public IReadOnlyList<PendingEntry> Entries => _entries;

    public int Count => _entries.Count;

    /// <summary>Why the entry conflicts with another one, or null.</summary>
    public string? ConflictFor(Guid entryId) => _conflicts.GetValueOrDefault(entryId);

    /// <summary>
    /// Adds an entry. Each step's source is snapshotted (size + modified time) so Apply can tell
    /// whether it changed. Conflicts with entries already queued are flagged, not rejected.
    /// </summary>
    public PendingEntry Stage(string action, string title, IEnumerable<PendingStep> steps, IEnumerable<string>? warnings = null, string? group = null)
    {
        var entry = NewEntry(new PendingStaging(action, title, steps.ToList(), warnings?.ToList(), group));
        Change(entries => entries.Add(entry));
        return entry;
    }

    /// <summary>
    /// Adds many entries at once, as <see cref="Stage"/> does for one, but recomputes conflicts,
    /// saves pending.json and raises <see cref="Changed"/> only once (a whole-library sort stages
    /// thousands). Nothing is added if any entry has no steps.
    /// </summary>
    public IReadOnlyList<PendingEntry> StageMany(IEnumerable<PendingStaging> stagings)
    {
        var added = stagings.Select(NewEntry).ToList();
        if (added.Count == 0)
            return added;
        Change(entries => entries.AddRange(added));
        return added;
    }

    private PendingEntry NewEntry(PendingStaging staging)
    {
        var snapshotted = staging.Steps.Select(Snapshot).ToList();
        if (snapshotted.Count == 0)
            throw new ArgumentException("An entry needs at least one step.", "steps");

        return new PendingEntry
        {
            Action = staging.Action,
            Title = staging.Title,
            StagedAt = _clock(),
            Steps = snapshotted,
            Warnings = staging.Warnings?.ToList() ?? [],
            Group = staging.Group,
        };
    }

    public bool Remove(Guid entryId) => Change(entries => entries.RemoveAll(e => e.Id == entryId));

    public void RemoveAction(string action) => Change(entries => entries.RemoveAll(e => e.Action == action));

    /// <summary>Removes every entry shown under a group on the Pending screen (<see cref="PendingEntry.GroupName"/>).</summary>
    public void RemoveGroup(string group) => Change(entries => entries.RemoveAll(e => e.GroupName == group));

    public void Clear() => Change(entries => entries.Clear());

    /// <summary>Runs every entry as a dry-run: the same checks as Apply, no changes on disk.</summary>
    public QueueRunReport DryRun() => Run(dryRun: true, allowWhileVamRunning: true, progress: null, CancellationToken.None);

    /// <summary>
    /// Applies the queue in order. Blocked as a whole while VaM is running and any entry touches
    /// AddonPackages, unless <paramref name="allowWhileVamRunning"/>. Applied entries leave the
    /// queue; skipped and failed ones stay, so they can be reviewed or removed.
    /// </summary>
    public QueueRunReport Apply(bool allowWhileVamRunning, IProgress<QueueProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var held = false;
        try
        {
            try
            {
                _work.Wait(cancellationToken);
                held = true;
            }
            catch (OperationCanceledException)
            {
                // Cancelled while waiting: the run reports every entry as not started.
            }
            return Run(dryRun: false, allowWhileVamRunning, progress, cancellationToken);
        }
        finally
        {
            if (held)
                _work.Release();
        }
    }

    /// <summary>
    /// Keeps an Apply waiting until the result is disposed, for work that reads the files an Apply moves (D17-6). Null
    /// when an Apply, or other such work, is running now.
    /// </summary>
    public IDisposable? TryHold() => _work.Wait(0) ? new Hold(_work) : null;

    private sealed class Hold(SemaphoreSlim work) : IDisposable
    {
        private SemaphoreSlim? _held = work;

        public void Dispose() => Interlocked.Exchange(ref _held, null)?.Release();
    }

    private QueueRunReport Run(bool dryRun, bool allowWhileVamRunning, IProgress<QueueProgress>? progress, CancellationToken cancellationToken)
    {
        var entries = _entries;
        var locations = _locations();

        if (!dryRun && !allowWhileVamRunning && NeedsVamClosed(entries, locations) && _vam.IsVamRunning())
        {
            var blocked = entries.Select(e => new EntryRunResult(e, EntryRunStatus.Blocked, "VaM is running. Close VaM before applying, or override.", [])).ToList();
            return new QueueRunReport(dryRun, blocked, new SpaceChange(0, 0, 0, 0), BlockedByVam: true);
        }

        var applyId = Guid.NewGuid();
        var options = new FileOpOptions(DryRun: dryRun, AllowWhileVamRunning: allowWhileVamRunning || dryRun);
        var results = new List<EntryRunResult>();
        var cancelled = false;

        for (var i = 0; i < entries.Count; i++)
        {
            var entry = entries[i];
            progress?.Report(new QueueProgress(i, entries.Count, entry.Title));

            // Cancel takes effect between entries, never halfway through one.
            if (cancellationToken.IsCancellationRequested)
            {
                cancelled = true;
                results.AddRange(entries.Skip(i).Select(e => new EntryRunResult(e, EntryRunStatus.NotStarted, "Apply was cancelled.", [])));
                break;
            }

            try
            {
                results.Add(RunEntry(entry, options with { Context = new ApplyContext(applyId, entry.Id, entry.Action, entry.Title) }));
            }
            catch (Exception ex)
            {
                // Nothing expected gets here; still, what the entries before it did must be reported.
                results.Add(new EntryRunResult(entry, EntryRunStatus.Failed, ex.Message, []));
            }
        }
        progress?.Report(new QueueProgress(results.Count(r => r.Status != EntryRunStatus.NotStarted), entries.Count, ""));

        string? saveError = null;
        if (!dryRun)
        {
            var done = results.Where(r => r.Status == EntryRunStatus.Done).Select(r => r.Entry.Id).ToHashSet();
            Change(entries => entries.RemoveAll(e => done.Contains(e.Id)), ex => saveError = ex.Message);
        }

        return new QueueRunReport(dryRun, results, SpaceFor(results, locations), Cancelled: cancelled) { ApplyId = applyId, SaveError = saveError };
    }

    private EntryRunResult RunEntry(PendingEntry entry, FileOpOptions options)
    {
        if (ConflictFor(entry.Id) is { } conflict)
            return new EntryRunResult(entry, EntryRunStatus.Skipped, conflict, []);
        if (entry.Steps.Any(HasChanged))
            return new EntryRunResult(entry, EntryRunStatus.Skipped, ChangedSinceStaging, []);
        if (entry.Steps.Any(HashDiffers))
            return new EntryRunResult(entry, EntryRunStatus.Skipped, ChangedSinceApply, []);

        var stepResults = new List<FileOpResult>();
        // In a dry-run nothing is created, so later steps that depend on an earlier step's output
        // (copy to the archive, then delete backed by that copy) are checked against these instead.
        var wouldCreate = new Dictionary<string, long?>(StringComparer.OrdinalIgnoreCase);
        // Likewise a file an earlier step removes (replacing an installed file) is gone for later steps.
        var wouldRemove = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in entry.Steps)
        {
            var stepOptions = options.Context is null ? options : options with { Context = options.Context with { ArchiveCopy = step.ArchiveCopy } };
            var r = options.DryRun ? DryRunStep(step, stepOptions, wouldCreate, wouldRemove) : Execute(step, stepOptions);
            stepResults.Add(r);
            if (r.Outcome == FileOpOutcome.Blocked)
                return new EntryRunResult(entry, EntryRunStatus.Blocked, r.Message, stepResults);
            if (r.Outcome == FileOpOutcome.Failed)
                return new EntryRunResult(entry, EntryRunStatus.Failed, r.Message, stepResults);
            if (step.Destination is not null)
                wouldCreate[step.Destination] = r.Size;
            if (step.RemovesSource)
                wouldRemove.Add(step.Source);
        }
        return new EntryRunResult(entry, options.DryRun ? EntryRunStatus.WouldRun : EntryRunStatus.Done, null, stepResults);
    }

    private FileOpResult DryRunStep(PendingStep step, FileOpOptions options, Dictionary<string, long?> wouldCreate, HashSet<string> wouldRemove)
    {
        // A copy onto a file an earlier step removes: check the source, the destination will be free.
        if (step.Kind is PendingStepKind.Copy or PendingStepKind.Move && step.Destination is not null && wouldRemove.Contains(step.Destination)
            && !wouldCreate.ContainsKey(step.Source))
        {
            var kind = step.Kind == PendingStepKind.Copy ? FileOpKind.Copy : FileOpKind.Move;
            var source = new FileInfo(step.Source);
            return source.Exists
                ? new FileOpResult(kind, step.Source, step.Destination, FileOpOutcome.WouldRun, Size: source.Length, DryRun: true)
                : new FileOpResult(kind, step.Source, step.Destination, FileOpOutcome.Failed, Message: "The source file doesn't exist.", DryRun: true);
        }

        // Source produced by an earlier step of this entry: nothing to check on disk yet.
        if (wouldCreate.TryGetValue(step.Source, out var size))
        {
            var kind = step.Kind switch
            {
                PendingStepKind.Copy => FileOpKind.Copy,
                PendingStepKind.Move => FileOpKind.Move,
                PendingStepKind.Delete => FileOpKind.Delete,
                _ => FileOpKind.Recycle,
            };
            return new FileOpResult(kind, step.Source, step.Destination ?? step.ArchiveCopy, FileOpOutcome.WouldRun, Size: size, DryRun: true);
        }

        // A repack whose archive original an earlier step would make: that copy will be verified
        // identical to the package, so the package itself stands in for it.
        if (step.Kind == PendingStepKind.Repack && step.ArchiveCopy is not null && wouldCreate.ContainsKey(step.ArchiveCopy))
            return RepackStep.Run(_fileOps, step, options, archiveCopy: step.Source);

        // Delete backed by an archive copy that an earlier step would make: check the delete itself
        // (exists, not in the archive, VaM) and trust the copy step, which verifies its hash on Apply.
        if (step.Kind == PendingStepKind.Delete && wouldCreate.ContainsKey(step.ArchiveCopy!))
        {
            var r = _fileOps.Delete(step.Source, null, options);
            return r with { Kind = FileOpKind.Delete, Destination = step.ArchiveCopy };
        }

        return Execute(step, options);
    }

    private FileOpResult Execute(PendingStep step, FileOpOptions options) => step.Kind switch
    {
        PendingStepKind.Copy => _fileOps.Copy(step.Source, step.Destination!, options),
        PendingStepKind.Move => _fileOps.Move(step.Source, step.Destination!, options),
        PendingStepKind.Delete => _fileOps.Delete(step.Source, step.ArchiveCopy!, options, step.Derived),
        PendingStepKind.Recycle => _fileOps.Delete(step.Source, null, options),
        PendingStepKind.Repack => RepackStep.Run(_fileOps, step, options),
        PendingStepKind.RestoreOriginal => RepackStep.Restore(_fileOps, step, options),
        PendingStepKind.Extract => _fileOps.Extract(step.Source, step.Entry!, step.Destination!, options),
        _ => throw new NotSupportedException($"Unknown step kind {step.Kind}."),
    };

    private static PendingStep Snapshot(PendingStep step)
    {
        var source = Path.GetFullPath(step.Source);
        var info = new FileInfo(source);
        return step with
        {
            Source = source,
            Destination = step.Destination is null ? null : Path.GetFullPath(step.Destination),
            ArchiveCopy = step.ArchiveCopy is null ? null : Path.GetFullPath(step.ArchiveCopy),
            SourceSize = info.Exists ? info.Length : null,
            SourceModifiedUtc = info.Exists ? info.LastWriteTimeUtc : null,
        };
    }

    private static bool HasChanged(PendingStep step)
    {
        var info = new FileInfo(step.Source);
        if (step.SourceSize is null)
            return true; // the source didn't exist when it was staged
        return !info.Exists || info.Length != step.SourceSize || info.LastWriteTimeUtc != step.SourceModifiedUtc;
    }

    private static bool HashDiffers(PendingStep step)
    {
        if (step.ExpectedSha256 is null)
            return false;
        try
        {
            return !string.Equals(FileHash.Sha256(step.Source), step.ExpectedSha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>
    /// Two entries conflict when one takes away a file the other reads, writes or also takes away,
    /// or when both write the same destination. Both get flagged; each entry's message names the
    /// first queued entry it conflicts with. Paths are indexed, so this is roughly linear in the
    /// number of steps (same results as comparing every pair).
    /// </summary>
    private static Dictionary<Guid, string> FindConflicts(List<PendingEntry> entries)
    {
        // Entry indices per path, ascending, each index at most once per list.
        var removes = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        var touches = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        var writes = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
        static void Add(Dictionary<string, List<int>> map, string path, int index)
        {
            if (!map.TryGetValue(path, out var list))
                map[path] = list = [];
            if (list.Count == 0 || list[^1] != index)
                list.Add(index);
        }
        for (var i = 0; i < entries.Count; i++)
        {
            foreach (var step in entries[i].Steps)
            {
                Add(touches, step.Source, i);
                if (step.Destination is not null)
                {
                    Add(touches, step.Destination, i);
                    Add(writes, step.Destination, i);
                }
                if (step.ArchiveCopy is not null)
                    Add(touches, step.ArchiveCopy, i);
                if (step.RemovesSource)
                    Add(removes, step.Source, i);
            }
        }

        // The first entry other than k in a list (lists are ascending), or int.MaxValue.
        static int FirstOther(Dictionary<string, List<int>> map, string path, int k)
        {
            if (!map.TryGetValue(path, out var list))
                return int.MaxValue;
            if (list[0] != k)
                return list[0];
            return list.Count > 1 ? list[1] : int.MaxValue;
        }

        var conflicts = new Dictionary<Guid, string>();
        for (var k = 0; k < entries.Count; k++)
        {
            var entry = entries[k];
            var partner = int.MaxValue;
            foreach (var path in Touched(entry))
                partner = Math.Min(partner, FirstOther(removes, path, k));
            foreach (var step in entry.Steps)
            {
                if (step.RemovesSource)
                    partner = Math.Min(partner, FirstOther(touches, step.Source, k));
                if (step.Destination is not null)
                    partner = Math.Min(partner, FirstOther(writes, step.Destination, k));
            }
            if (partner == int.MaxValue)
                continue;

            var other = entries[partner];
            var path2 = k < partner ? Overlap(entry, other) : Overlap(other, entry);
            conflicts[entry.Id] = $"{ConflictPrefix} \"{other.Title}\" ({other.Action}) over {Path.GetFileName(path2)}. Remove one of them.";
        }
        return conflicts;
    }

    private static string? Overlap(PendingEntry a, PendingEntry b)
    {
        var aTouches = Touched(a);
        var bTouches = Touched(b);

        var hit = a.Steps.Where(s => s.RemovesSource).Select(s => s.Source).FirstOrDefault(bTouches.Contains)
            ?? b.Steps.Where(s => s.RemovesSource).Select(s => s.Source).FirstOrDefault(aTouches.Contains);
        if (hit is not null)
            return hit;

        var aWrites = a.Steps.Select(s => s.Destination).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return b.Steps.Select(s => s.Destination).OfType<string>().FirstOrDefault(aWrites.Contains);
    }

    private static HashSet<string> Touched(PendingEntry entry)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in entry.Steps)
        {
            set.Add(step.Source);
            if (step.Destination is not null)
                set.Add(step.Destination);
            if (step.ArchiveCopy is not null)
                set.Add(step.ArchiveCopy);
        }
        return set;
    }

    /// <summary>
    /// Whether Apply needs VaM closed: a step in AddonPackages, or one that takes away or changes a loose file in
    /// the VaM folder's Custom or Saves (D17-4), or puts one back out of the archive (D17-6). Another copy, or a file
    /// written new there, doesn't.
    /// </summary>
    private static bool NeedsVamClosed(IEnumerable<PendingEntry> entries, QueueLocations locations) =>
        entries.SelectMany(e => e.Steps).Any(s => PathRules.NeedsVamClosed(
            new[] { s.Source, s.Destination }.OfType<string>(),
            s.Kind switch
            {
                PendingStepKind.Copy => PathRules.PutBack(s.Source, s.Destination, locations.ArchiveRoot),
                PendingStepKind.Extract => null,
                _ => s.Source,
            },
            locations.AddonPackages, locations.VamRoot));

    private static SpaceChange SpaceFor(IEnumerable<EntryRunResult> results, QueueLocations locations)
    {
        long addon = 0, archive = 0, inbox = 0, other = 0;
        void Add(string path, long bytes)
        {
            if (Inside(path, locations.AddonPackages)) addon += bytes;
            else if (Inside(path, locations.ArchiveRoot)) archive += bytes;
            else if (Inside(path, locations.Inbox)) inbox += bytes;
            else other += bytes;
        }

        foreach (var step in results.SelectMany(r => r.Steps).Where(s => s.Succeeded))
        {
            var size = step.Size ?? 0;
            switch (step.Kind)
            {
                case FileOpKind.Copy:
                case FileOpKind.Extract:
                    Add(step.Destination!, size);
                    break;
                case FileOpKind.Move:
                    Add(step.Source, -size);
                    Add(step.Destination!, size);
                    break;
                case FileOpKind.Delete:
                case FileOpKind.Recycle:
                    Add(step.Source, -size);
                    break;
                case FileOpKind.Replace:
                    Add(step.Source, -(step.Freed ?? 0));
                    break;
            }
        }
        return new SpaceChange(addon, archive, inbox, other);
    }

    private static bool Inside(string path, string? folder) =>
        !string.IsNullOrEmpty(folder) && PathRules.IsSameOrInside(path, folder);

    /// <summary>
    /// Changes the list, saves pending.json and raises <see cref="Changed"/>; false when nothing changed. When it can't
    /// be saved the queue stays as it was and the error is thrown, unless <paramref name="unsaved"/> takes it: then the
    /// change counts all the same (an Apply's entries are done, whatever happens to pending.json).
    /// </summary>
    private bool Change(Action<List<PendingEntry>> change, Action<Exception>? unsaved = null)
    {
        lock (_gate)
        {
            var entries = _entries.ToList();
            change(entries);
            if (entries.Count == _entries.Count)
                return false; // every change adds or removes entries
            try
            {
                DataFile.Save(_path, new PendingFile { Entries = entries });
            }
            catch (Exception ex) when (unsaved is not null && (ex is IOException or UnauthorizedAccessException))
            {
                unsaved(ex);
            }
            _conflicts = FindConflicts(entries);
            _entries = entries;
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }
}
