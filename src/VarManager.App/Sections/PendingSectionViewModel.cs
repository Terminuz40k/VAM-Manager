using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Files;
using VarManager.Core.Pending;

namespace VarManager.App.Sections;

/// <summary>
/// The Pending screen (docs/UI.md, "Pending changes queue"): the staged entries grouped by action,
/// with warnings and conflicts, remove and clear, Dry-run, and Apply with progress and Cancel.
/// After a run it lists a result per entry. The badge is the queue's count.
/// </summary>
public sealed class PendingSectionViewModel : SectionViewModel
{
    public const string SectionKey = "pending";

    private readonly PendingQueue _queue;
    private readonly Func<QueueRunReport, Task<string?>>? _applied;

    /// <summary>Requests from the VaM plugin waiting for confirmation (D13-2); set by the app.</summary>
    public PluginRequestsViewModel? PluginRequests { get; init; }

    public bool HasPluginRequests => PluginRequests is not null;

    /// <summary>
    /// Stages the undo of the Apply with this id (D18-1) and returns the notice; set by the app. Null
    /// hides "Undo this Apply".
    /// </summary>
    public Func<Guid, Task<string>>? UndoApply { get; init; }

    /// <summary>
    /// Runs before each Apply (D18-4: the backup of your own data); returns a warning to show, or null.
    /// It never stops the Apply. Set by the app; null skips it.
    /// </summary>
    public Func<Task<string?>>? BeforeApply { get; init; }

    private string? _backupWarning;

    /// <summary>Why no backup was made before the last Apply, or null.</summary>
    public string? BackupWarning
    {
        get => _backupWarning;
        private set
        {
            if (SetProperty(ref _backupWarning, value))
                OnPropertyChanged(nameof(HasBackupWarning));
        }
    }

    public bool HasBackupWarning => _backupWarning is not null;

    private string? _runError;

    /// <summary>What went wrong with the last Dry-run or Apply itself, or with noting what it did (D17-6); null when nothing did.</summary>
    public string? RunError
    {
        get => _runError;
        private set
        {
            if (SetProperty(ref _runError, value))
                OnPropertyChanged(nameof(HasRunError));
        }
    }

    public bool HasRunError => _runError is not null;

    private string? _undoNotice;
    private bool _isUndoing;
    private readonly Func<string, string> _shorten;
    private readonly RelayCommand _dryRunCommand;
    private readonly RelayCommand _applyCommand;
    private readonly RelayCommand _applyAnywayCommand;
    private readonly RelayCommand _cancelCommand;
    private readonly RelayCommand _clearCommand;
    private IReadOnlyList<PendingGroupViewModel> _groups = [];
    private PendingRunViewModel? _lastRun;
    private CancellationTokenSource? _cancellation;
    private bool _isRunning;
    private QueueProgress? _progress;

    /// <param name="applied">
    /// Called on the UI thread after an Apply that changed files: the app rescans, then returns a
    /// follow-up for the results (missing dependencies of newly imported packages), or null.
    /// </param>
    /// <param name="locations">The library folders, to show paths as "AddonPackages\..." and "Archive\...".</param>
    public PendingSectionViewModel(PendingQueue queue, Func<QueueRunReport, Task<string?>>? applied = null, Func<QueueLocations>? locations = null)
        : base(SectionKey, "Pending", "\uE823")
    {
        Description = "Every staged file change. Nothing touches the disk until you apply it here.";
        _queue = queue;
        _applied = applied;
        _shorten = path => ShortPath(path, locations?.Invoke());
        _dryRunCommand = new RelayCommand(() => _ = RunAsync(dryRun: true, allowWhileVamRunning: false), () => !IsRunning && _queue.Count > 0);
        _applyCommand = new RelayCommand(() => _ = RunAsync(dryRun: false, allowWhileVamRunning: false), () => !IsRunning && _queue.Count > 0);
        _applyAnywayCommand = new RelayCommand(() => _ = RunAsync(dryRun: false, allowWhileVamRunning: true), () => !IsRunning && _queue.Count > 0);
        _cancelCommand = new RelayCommand(() => _cancellation?.Cancel(), () => IsRunning);
        _clearCommand = new RelayCommand(_queue.Clear, () => !IsRunning && _queue.Count > 0);
        DismissResultsCommand = new RelayCommand(() => LastRun = null);
        DismissErrorCommand = new RelayCommand(() => RunError = null);
        UndoLastApplyCommand = new RelayCommand(() => _ = UndoLastApplyAsync(), () => CanUndoLastRun && !IsRunning && !_isUndoing);
        OpenMissingCommand = new RelayCommand(() => Navigate(MissingSectionViewModel.SectionKey));

        // Apply saves the queue from its worker thread; the screen is rebuilt once the run is over.
        _queue.Changed += (_, _) =>
        {
            if (!IsRunning)
                Rebuild();
        };
        Rebuild();
    }

    public ICommand DryRunCommand => _dryRunCommand;

    public ICommand ApplyCommand => _applyCommand;

    /// <summary>Apply while VaM is running: the explicit override after Apply was blocked.</summary>
    public ICommand ApplyAnywayCommand => _applyAnywayCommand;

    public ICommand CancelCommand => _cancelCommand;

    public ICommand ClearCommand => _clearCommand;

    public ICommand DismissResultsCommand { get; }

    public ICommand DismissErrorCommand { get; }

    public ICommand OpenMissingCommand { get; }

    /// <summary>Stages the undo of the Apply whose results are shown (D18-1).</summary>
    public ICommand UndoLastApplyCommand { get; }

    /// <summary>The results shown are of an Apply that changed files, and the app can undo it.</summary>
    public bool CanUndoLastRun => UndoApply is not null && _lastRun is { DryRun: false } run && run.Report.Entries.Any(e => e.Status == EntryRunStatus.Done);

    /// <summary>What "Undo this Apply" staged, shown under the results.</summary>
    public string? UndoNotice
    {
        get => _undoNotice;
        private set
        {
            if (SetProperty(ref _undoNotice, value))
                OnPropertyChanged(nameof(HasUndoNotice));
        }
    }

    public bool HasUndoNotice => _undoNotice is not null;

    public async Task UndoLastApplyAsync()
    {
        if (!CanUndoLastRun || IsRunning || _isUndoing)
            return;
        _isUndoing = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            UndoNotice = await UndoApply!(_lastRun!.Report.ApplyId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            UndoNotice = $"The undo couldn't be planned: {ex.Message}";
        }
        finally
        {
            _isUndoing = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public IReadOnlyList<PendingGroupViewModel> Groups
    {
        get => _groups;
        private set => SetProperty(ref _groups, value);
    }

    public bool IsEmpty => _queue.Count == 0;

    /// <summary>"5 changes · 1.2 GB", or "Nothing staged".</summary>
    public string Summary => _queue.Count == 0
        ? "Nothing staged"
        : $"{Count(_queue.Count, "change", "changes")} · {Formatting.Bytes(_queue.Entries.Sum(e => e.Size))}";

    /// <summary>The results of the last Dry-run or Apply, until dismissed or the next run.</summary>
    public PendingRunViewModel? LastRun
    {
        get => _lastRun;
        private set
        {
            if (!SetProperty(ref _lastRun, value))
                return;
            OnPropertyChanged(nameof(HasLastRun));
            OnPropertyChanged(nameof(CanUndoLastRun));
            UndoNotice = null;
        }
    }

    public bool HasLastRun => _lastRun is not null;

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (!SetProperty(ref _isRunning, value))
                return;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public double ProgressFraction => _progress is { Total: > 0 } p ? (double)p.Done / p.Total : 0;

    /// <summary>"Applying 3 of 12: Archive Kestrel.Hana.3".</summary>
    public string ProgressText => _progress is { } p && p.Done < p.Total
        ? $"Applying {p.Done + 1:N0} of {p.Total:N0}: {p.Current}"
        : "Applying…";

    /// <summary>
    /// Runs Dry-run or Apply off the UI thread and shows the results. Never throws: an error is shown in
    /// <see cref="RunError"/>, and the app still notes what was applied and refreshes.
    /// </summary>
    public async Task RunAsync(bool dryRun, bool allowWhileVamRunning)
    {
        if (IsRunning || _queue.Count == 0)
            return;
        _cancellation = new CancellationTokenSource();
        _progress = null;
        RunError = null;
        IsRunning = true;
        try
        {
            QueueRunReport report;
            if (dryRun)
            {
                report = await Task.Run(_queue.DryRun);
            }
            else
            {
                // D18-4: back up your own data first; a failed or slow backup warns and Apply goes ahead.
                BackupWarning = BeforeApply is null ? null : await BeforeApply();
                var progress = new Progress<QueueProgress>(OnProgress);
                var token = _cancellation.Token;
                report = await Task.Run(() => _queue.Apply(allowWhileVamRunning, progress, token));
            }
            var run = LastRun = new PendingRunViewModel(report, _shorten);
            if (report.SaveError is { } unsaved)
                AddError($"The changes were made, but the list of pending changes couldn't be saved. If finished changes are listed here again after a restart, remove them. The reason: {unsaved}");
            if (!dryRun && report.Entries.Any(e => e.Status == EntryRunStatus.Done))
                run.FollowUp = await NoteAppliedAsync(report);
        }
        catch (Exception ex)
        {
            LastRun = null;
            if (dryRun)
            {
                AddError($"The dry-run stopped, nothing was changed: {ex.Message}");
            }
            else
            {
                AddError($"Apply stopped: {ex.Message} What was already done is on the Log screen; the changes still listed here can be applied again.");
                await NoteAppliedAsync(new QueueRunReport(false, [], new SpaceChange(0, 0, 0, 0))); // refresh: files may have moved
            }
        }
        finally
        {
            IsRunning = false;
            _cancellation.Dispose();
            _cancellation = null;
            Rebuild();
        }
    }

    private async Task<string?> NoteAppliedAsync(QueueRunReport report)
    {
        if (_applied is null)
            return null;
        try
        {
            return await _applied(report);
        }
        catch (Exception ex)
        {
            AddError($"Var Manager couldn't finish updating itself after the Apply: {ex.Message} The files are where the results say. Press Refresh.");
            return null;
        }
    }

    private void AddError(string text) => RunError = RunError is { } earlier ? earlier + "\n" + text : text;

    private void OnProgress(QueueProgress progress)
    {
        _progress = progress;
        OnPropertyChanged(nameof(ProgressFraction));
        OnPropertyChanged(nameof(ProgressText));
    }

    private void Rebuild()
    {
        Groups = _queue.Entries
            .GroupBy(e => e.GroupName)
            .Select(g => new PendingGroupViewModel(
                g.Key,
                g.Select(e => new PendingEntryViewModel(e, _queue.ConflictFor(e.Id), new RelayCommand(() => _queue.Remove(e.Id)), _shorten)).ToList(),
                new RelayCommand(() => _queue.RemoveGroup(g.Key))))
            .ToList();
        Badge = _queue.Count;
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Summary));
        RelayCommand.RaiseCanExecuteChanged();
    }

    internal static string Count(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";

    /// <summary>"AddonPackages\Kestrel\Kestrel.Hana.3.var" for a path inside a library folder; other paths unchanged.</summary>
    public static string ShortPath(string path, QueueLocations? locations)
    {
        if (locations is null)
            return path;
        foreach (var (folder, name) in new[] { (locations.AddonPackages, "AddonPackages"), (locations.ArchiveRoot, "Archive"), (locations.Inbox, "Inbox"), (locations.Keep, "Keep"), (locations.ToBeDeleted, "To be deleted") })
        {
            if (!string.IsNullOrEmpty(folder) && PathRules.IsSameOrInside(path, folder))
                return Path.Join(name, Path.GetRelativePath(folder, path));
        }
        return path;
    }
}

/// <summary>One file operation as a line on the Pending screen, with the full paths as its tooltip.</summary>
public sealed record PendingStepLine(string Text, string FullText)
{
    /// <summary>What a repack changed, one file or dependency per line, shown under the step (D14-6).</summary>
    public IReadOnlyList<string> Details { get; init; } = [];
}

/// <summary>One action on the Pending screen ("Archive", "Disable", ...) and its entries.</summary>
public sealed class PendingGroupViewModel
{
    public PendingGroupViewModel(string action, IReadOnlyList<PendingEntryViewModel> entries, ICommand removeAll)
    {
        Action = action;
        Entries = entries;
        RemoveAllCommand = removeAll;
    }

    public string Action { get; }

    public IReadOnlyList<PendingEntryViewModel> Entries { get; }

    /// <summary>"Archive · 3 · 720 MB".</summary>
    public string Header => $"{DisplayName(Action)} · {Entries.Count:N0} · {Formatting.Bytes(Entries.Sum(e => e.Entry.Size))}";

    /// <summary>
    /// The name shown for a stored action (R1-2): "Disable" reads "Archive", "Enable" reads
    /// "Restore", and the old copy-only "Archive" reads "Copy to archive". Stored names don't change.
    /// </summary>
    public static string DisplayName(string action) => action switch
    {
        "Disable" => "Archive",
        "Enable" => "Restore",
        "Archive" => "Copy to archive",
        _ => action,
    };

    public ICommand RemoveAllCommand { get; }
}

/// <summary>A staged entry: its title, what it does to which files, and its warnings.</summary>
public sealed class PendingEntryViewModel
{
    public PendingEntryViewModel(PendingEntry entry, string? conflict, ICommand remove, Func<string, string>? shorten = null)
    {
        Entry = entry;
        Conflict = conflict;
        RemoveCommand = remove;
        Steps = entry.Steps.Select(s => new PendingStepLine(StepText(s, shorten ?? (p => p)), StepText(s, p => p))).ToList();
    }

    public PendingEntry Entry { get; }

    public string Title => Entry.Title;

    public string SizeText => Formatting.Bytes(Entry.Size);

    /// <summary>"Copy AddonPackages\a.var → Archive\A\a.var", one per step.</summary>
    public IReadOnlyList<PendingStepLine> Steps { get; }

    public IReadOnlyList<string> Warnings => Entry.Warnings;

    public bool HasWarnings => Entry.Warnings.Count > 0;

    /// <summary>Why this entry conflicts with another one; it is skipped on Apply until one is removed.</summary>
    public string? Conflict { get; }

    public ICommand RemoveCommand { get; }

    internal static string StepText(PendingStep step, Func<string, string> path) => step.Kind switch
    {
        PendingStepKind.Copy => $"Copy {path(step.Source)} → {path(step.Destination!)}",
        PendingStepKind.Move => $"Move {path(step.Source)} → {path(step.Destination!)}",
        PendingStepKind.Delete => $"Delete {path(step.Source)} (identical copy: {path(step.ArchiveCopy!)})",
        PendingStepKind.Repack => $"Repack {path(step.Source)}: {step.Repack?.Describe()} (original kept in {path(step.ArchiveCopy!)})",
        PendingStepKind.RestoreOriginal => $"Restore {path(step.Source)} from {path(step.ArchiveCopy!)}",
        PendingStepKind.Extract => $"Extract {step.Entry} from {path(step.Source)} → {path(step.Destination!)}",
        _ => $"Recycle Bin {path(step.Source)}",
    };
}

/// <summary>The results of one Dry-run or Apply: a summary line and a row per entry.</summary>
public sealed class PendingRunViewModel : ObservableObject
{
    public PendingRunViewModel(QueueRunReport report, Func<string, string>? shorten = null)
    {
        Report = report;
        Results = report.Entries.Select(e => new PendingResultViewModel(e, shorten)).ToList();
    }

    public QueueRunReport Report { get; }

    private string? _followUp;

    /// <summary>Shown under the results once the rescan after Apply is done, e.g. what new imports miss.</summary>
    public string? FollowUp
    {
        get => _followUp;
        set
        {
            if (SetProperty(ref _followUp, value))
                OnPropertyChanged(nameof(HasFollowUp));
        }
    }

    public bool HasFollowUp => _followUp is not null;

    public bool DryRun => Report.DryRun;

    public IReadOnlyList<PendingResultViewModel> Results { get; }

    public bool BlockedByVam => Report.BlockedByVam;

    public string Title => Report.BlockedByVam ? "Apply blocked: VaM is running"
        : Report.DryRun ? "Dry-run: nothing was changed"
        : Report.Cancelled ? "Apply cancelled"
        : "Apply finished";

    /// <summary>"2 done, 1 skipped · 3 copies, 1 to the Recycle Bin · AddonPackages −1.2 GB, archive +1.2 GB".</summary>
    public string Summary
    {
        get
        {
            if (Report.BlockedByVam)
                return "Close VaM and apply again, or apply anyway.";
            var parts = new List<string>();
            var counts = Report.Entries
                .GroupBy(e => e.Status)
                .OrderBy(g => g.Key)
                .Select(g => $"{g.Count():N0} {PendingResultViewModel.StatusText(g.Key).ToLowerInvariant()}");
            parts.Add(string.Join(", ", counts));

            var ops = new List<string>();
            if (Report.Copies > 0)
                ops.Add(PendingSectionViewModel.Count(Report.Copies, "copy or move", "copies or moves"));
            if (Report.DeletionsBackedByArchive > 0)
                ops.Add(PendingSectionViewModel.Count(Report.DeletionsBackedByArchive, "delete backed by the archive", "deletes backed by the archive"));
            if (Report.ToRecycleBin > 0)
                ops.Add($"{Report.ToRecycleBin:N0} to the Recycle Bin");
            if (ops.Count > 0)
                parts.Add(string.Join(", ", ops));

            var space = new List<string>();
            AddSpace(space, "AddonPackages", Report.Space.AddonPackages);
            AddSpace(space, "archive", Report.Space.Archive);
            AddSpace(space, "inbox", Report.Space.Inbox);
            AddSpace(space, "elsewhere", Report.Space.Other);
            if (space.Count > 0)
                parts.Add(string.Join(", ", space));
            return string.Join(" · ", parts);
        }
    }

    private static void AddSpace(List<string> parts, string where, long bytes)
    {
        if (bytes != 0)
            parts.Add($"{where} {(bytes > 0 ? "+" : "−")}{Formatting.Bytes(Math.Abs(bytes))}");
    }
}

/// <summary>One entry's result: done, would run, skipped, blocked, failed or not started, with the reason.</summary>
public sealed class PendingResultViewModel
{
    public PendingResultViewModel(EntryRunResult result, Func<string, string>? shorten = null)
    {
        Result = result;
        Steps = result.Steps.Select(s => s.Details is { Count: > 0 } details
            ? new PendingStepLine(StepText(s, shorten ?? (p => p)), StepText(s, p => p)) { Details = details }
            : new PendingStepLine(Line(s, shorten ?? (p => p)), Line(s, p => p))).ToList();
    }

    public EntryRunResult Result { get; }

    public string Title => Result.Entry.Title;

    public string Action => Result.Entry.Action;

    public string Status => StatusText(Result.Status);

    public string? Reason => Result.Reason;

    public bool IsProblem => Result.Status is EntryRunStatus.Skipped or EntryRunStatus.Blocked or EntryRunStatus.Failed;

    public IReadOnlyList<PendingStepLine> Steps { get; }

    internal static string StatusText(EntryRunStatus status) => status switch
    {
        EntryRunStatus.Done => "Done",
        EntryRunStatus.WouldRun => "Would run",
        EntryRunStatus.Skipped => "Skipped",
        EntryRunStatus.Blocked => "Blocked",
        EntryRunStatus.Failed => "Failed",
        _ => "Not started",
    };

    private static string Line(FileOpResult step, Func<string, string> path) =>
        step.Message is null ? StepText(step, path) : $"{StepText(step, path)}: {step.Message}";

    private static string StepText(FileOpResult step, Func<string, string> path)
    {
        var verb = step.Kind switch
        {
            FileOpKind.Copy => "Copy",
            FileOpKind.Move => "Move",
            FileOpKind.Delete => "Delete",
            FileOpKind.Recycle => "Recycle Bin",
            _ => "Replace",
        };
        var target = step.Kind is FileOpKind.Copy or FileOpKind.Move ? $"{path(step.Source)} → {path(step.Destination!)}" : path(step.Source);
        return $"{verb} {target}";
    }
}
