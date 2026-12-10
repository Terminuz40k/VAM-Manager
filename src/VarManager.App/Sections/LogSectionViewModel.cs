using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Undo;

namespace VarManager.App.Sections;

/// <summary>
/// The action log, newest first, filterable by action. Reloaded every time the section opens. Above
/// it, the earlier Applies, newest first: choosing one previews its undo (what can be undone, what
/// can't, what changed since), and Undo stages it in Pending (D18-1).
/// </summary>
public sealed class LogSectionViewModel : SectionViewModel
{
    public const string SectionKey = "log";

    private readonly Func<ActionLogReadResult> _read;
    private IReadOnlyList<LogRowViewModel> _all = [];
    private int _unreadable;
    private string? _loadError;
    private LogFilter _selectedFilter;
    private string _summary = "";
    private bool _isLoading;
    private readonly Func<AppliedRun, Task<UndoPlan>>? _planUndo;
    private readonly Func<UndoPlan, string>? _stageUndo;
    private readonly RelayCommand _undoCommand;
    private readonly RelayCommand _undoLastCommand;
    private IReadOnlyList<AppliedRunViewModel> _applies = [];
    private AppliedRunViewModel? _selectedApply;
    private UndoPreviewViewModel? _preview;
    private string? _undoNotice;
    private bool _isUndoing;
    private int _previewVersion;

    /// <param name="planUndo">Plans the undo of an Apply off the UI thread (reads and hashes files); null hides undo.</param>
    /// <param name="stageUndo">Stages a plan in the pending queue and returns the notice to show.</param>
    public LogSectionViewModel(Func<ActionLogReadResult> read, Func<AppliedRun, Task<UndoPlan>>? planUndo = null, Func<UndoPlan, string>? stageUndo = null)
        : base(SectionKey, "Log", "")
    {
        Description = "Every change Var Manager applied, newest first. Undo stages the reverse of a whole Apply.";
        _read = read;
        _planUndo = planUndo;
        _stageUndo = stageUndo;
        _undoCommand = new RelayCommand(() => _ = UndoAsync(SelectedApply), () => CanUndo && SelectedApply is not null && _preview?.Plan.CanUndo != false);
        _undoLastCommand = new RelayCommand(() => _ = UndoAsync(Applies.FirstOrDefault()), () => CanUndo && Applies.Count > 0);
        OpenPendingCommand = new RelayCommand(() => Navigate(PendingSectionViewModel.SectionKey));
        Filters =
        [
            new LogFilter("All actions", null),
            .. Enum.GetValues<FileOpKind>().Select(k => new LogFilter(LogRowViewModel.ActionName(k), k)),
        ];
        _selectedFilter = Filters[0];
        RefreshCommand = new RelayCommand(() => _ = ReloadAsync());
    }

    public IReadOnlyList<LogFilter> Filters { get; }

    public ObservableCollection<LogRowViewModel> Rows { get; } = [];

    public ICommand RefreshCommand { get; }

    /// <summary>Undo is available (the app passed the planner) and nothing is being staged right now.</summary>
    public bool CanUndo => HasUndo && !_isUndoing;

    public bool HasUndo => _planUndo is not null && _stageUndo is not null;

    /// <summary>Every earlier Apply that changed files, newest first.</summary>
    public IReadOnlyList<AppliedRunViewModel> Applies
    {
        get => _applies;
        private set
        {
            if (!SetProperty(ref _applies, value))
                return;
            OnPropertyChanged(nameof(HasApplies));
            OnPropertyChanged(nameof(ShowApplies));
        }
    }

    public bool HasApplies => _applies.Count > 0;

    /// <summary>The Applies panel shows when undo is available and there is an Apply to undo.</summary>
    public bool ShowApplies => HasUndo && HasApplies;

    /// <summary>The Apply whose undo is previewed; choosing one plans its undo.</summary>
    public AppliedRunViewModel? SelectedApply
    {
        get => _selectedApply;
        set
        {
            if (SetProperty(ref _selectedApply, value))
                _ = PreviewAsync(value);
        }
    }

    /// <summary>What undoing the selected Apply would do; null while it is planned or nothing is selected.</summary>
    public UndoPreviewViewModel? Preview
    {
        get => _preview;
        private set
        {
            if (!SetProperty(ref _preview, value))
                return;
            OnPropertyChanged(nameof(HasPreview));
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public bool HasPreview => _preview is not null;

    /// <summary>"Staged the undo of 3 changes: \u2026", after Undo; with Open Pending next to it.</summary>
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

    /// <summary>Stages the undo of the selected Apply.</summary>
    public ICommand UndoCommand => _undoCommand;

    /// <summary>Stages the undo of the newest Apply.</summary>
    public ICommand UndoLastCommand => _undoLastCommand;

    public ICommand OpenPendingCommand { get; }

    /// <summary>Plans the undo of <paramref name="apply"/> again (the disk may have changed since the preview) and stages it.</summary>
    public async Task UndoAsync(AppliedRunViewModel? apply)
    {
        if (apply is null || !CanUndo)
            return;
        _isUndoing = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            var plan = await _planUndo!(apply.Run);
            UndoNotice = _stageUndo!(plan);
            if (ReferenceEquals(apply, SelectedApply))
                Preview = new UndoPreviewViewModel(plan);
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

    private async Task PreviewAsync(AppliedRunViewModel? apply)
    {
        var version = ++_previewVersion;
        Preview = null;
        if (apply is null || _planUndo is null)
            return;
        UndoPreviewViewModel preview;
        try
        {
            preview = new UndoPreviewViewModel(await _planUndo(apply.Run));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            preview = UndoPreviewViewModel.Failed(apply.Run, ex.Message);
        }
        // A later choice wins over a slower earlier one.
        if (version == _previewVersion)
            Preview = preview;
    }

    public LogFilter SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            if (SetProperty(ref _selectedFilter, value ?? Filters[0]))
                ApplyFilter();
        }
    }

    public string Summary
    {
        get => _summary;
        private set => SetProperty(ref _summary, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public override void OnActivated() => _ = ReloadAsync();

    /// <summary>Reads the log off the UI thread, then shows it newest first.</summary>
    public async Task ReloadAsync()
    {
        IsLoading = true;
        try
        {
            var (result, history) = await Task.Run(() =>
            {
                var read = _read();
                return (read, ApplyHistory.From(read.Entries));
            });
            _all = result.Entries
                .OrderByDescending(e => e.Timestamp)
                .Select(e => new LogRowViewModel(e))
                .ToList();
            _unreadable = result.UnreadableLines;
            _loadError = null;
            var selected = SelectedApply?.Run.Key;
            Applies = history.Select(r => new AppliedRunViewModel(r)).ToList();
            SelectedApply = Applies.FirstOrDefault(a => a.Run.Key == selected);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _loadError = $"The action log couldn't be read: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        var kind = SelectedFilter.Kind;
        Rows.Clear();
        foreach (var row in _all)
        {
            if (kind is null || row.Kind == kind)
                Rows.Add(row);
        }

        if (_loadError is not null)
        {
            Summary = _loadError;
            return;
        }

        var summary = _all.Count == 0
            ? "Nothing has been logged yet. File actions are listed here once they run."
            : kind is null
                ? Count(_all.Count, "entry", "entries")
                : $"{Count(Rows.Count, "entry", "entries")} of {_all.Count.ToString("N0", CultureInfo.CurrentCulture)}";
        if (_unreadable > 0)
            summary += $" · {Count(_unreadable, "damaged line", "damaged lines")} skipped (kept in the file)";
        Summary = summary;
    }

    private static string Count(int n, string one, string many) =>
        $"{n.ToString("N0", CultureInfo.CurrentCulture)} {(n == 1 ? one : many)}";
}

/// <summary>One earlier Apply in the list above the log.</summary>
public sealed class AppliedRunViewModel
{
    public AppliedRunViewModel(AppliedRun run)
    {
        Run = run;
    }

    public AppliedRun Run { get; }

    public string Time => Run.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);

    /// <summary>"Disable \u00d73, Delete \u00b7 4 changes".</summary>
    public string Summary => $"{Run.Describe()} \u00b7 {PendingSectionViewModel.Count(Run.EntryCount, "change", "changes")}";

    /// <summary>For lines written before Applies had an id: grouped by time, best effort.</summary>
    public string? Note => Run.Legacy ? LegacyNote : null;

    public const string LegacyNote = "Older log: grouped by time; this may include more than one Apply. Remove entries on Pending if needed.";

    public override string ToString() => $"{Time} {Summary}";
}

/// <summary>The undo of one Apply as the Log screen previews it: what is undone, what can't be, what is skipped.</summary>
public sealed class UndoPreviewViewModel
{
    public UndoPreviewViewModel(UndoPlan plan, string? error = null)
    {
        Plan = plan;
        Error = error;
        Undone = plan.Entries.SelectMany(e => e.Lines).Select(l => l.Text).ToList();
        NotReversible = plan.NotReversible.Select(l => l.Text).ToList();
        Skipped = plan.Skipped.Select(l => l.Text).ToList();
    }

    public static UndoPreviewViewModel Failed(AppliedRun run, string message) =>
        new(new UndoPlan(run, [], [], []), $"The undo couldn't be planned: {message}");

    public UndoPlan Plan { get; }

    public string? Error { get; }

    public IReadOnlyList<string> Undone { get; }

    public IReadOnlyList<string> NotReversible { get; }

    public IReadOnlyList<string> Skipped { get; }

    /// <summary>For an Apply from an older log, grouped by time: it may include more than one Apply.</summary>
    public string? Note => Plan.Run.Legacy ? AppliedRunViewModel.LegacyNote : null;

    public bool HasUndone => Undone.Count > 0;

    public bool HasNotReversible => NotReversible.Count > 0;

    public bool HasSkipped => Skipped.Count > 0;

    /// <summary>"3 steps can be undone \u00b7 1 can't be \u00b7 1 changed since the Apply, skipped".</summary>
    public string Summary
    {
        get
        {
            if (Error is not null)
                return Error;
            var parts = new List<string> { Undone.Count > 0 ? $"{PendingSectionViewModel.Count(Undone.Count, "step", "steps")} can be undone" : "Nothing can be undone" };
            if (NotReversible.Count > 0)
                parts.Add($"{NotReversible.Count:N0} can't be");
            if (Skipped.Count > 0)
                parts.Add($"{Skipped.Count:N0} changed since the Apply, skipped");
            return string.Join(" \u00b7 ", parts);
        }
    }
}

public sealed record LogFilter(string Name, FileOpKind? Kind)
{
    public override string ToString() => Name;
}

/// <summary>One action log entry as the table shows it.</summary>
public sealed class LogRowViewModel
{
    public LogRowViewModel(ActionLogEntry entry)
    {
        Entry = entry;
    }

    public ActionLogEntry Entry { get; }

    public FileOpKind Kind => Entry.Action;

    public string Time => Entry.Timestamp.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);

    public string Action => ActionName(Entry.Action);

    public string Result => Entry.DryRun ? $"{ResultName(Entry.Result)} (dry-run)" : ResultName(Entry.Result);

    public bool IsProblem => Entry.Result is FileOpOutcome.Blocked or FileOpOutcome.Failed;

    public string Source => Entry.Source;

    public string Destination => Entry.Destination ?? "";

    public string FileName => Path.GetFileName(Entry.Source);

    public string FromFolder => Path.GetDirectoryName(Entry.Source) ?? "";

    /// <summary>The destination folder, or for a verified delete the folder holding the archive copy.</summary>
    public string ToFolder => Entry.Destination is null ? "" : Path.GetDirectoryName(Entry.Destination) ?? "";

    public string Size => Formatting.Bytes(Entry.Size);

    public string Hash => Formatting.ShortHash(Entry.Sha256);

    public string FullHash => Entry.Sha256 ?? "";

    public string Message => Entry.Message ?? "";

    public static string ActionName(FileOpKind kind) => kind switch
    {
        FileOpKind.Copy => "Copy",
        FileOpKind.Move => "Move",
        FileOpKind.Delete => "Delete",
        FileOpKind.Recycle => "Recycle Bin",
        FileOpKind.Replace => "Repack",
        FileOpKind.Extract => "Extract",
        _ => kind.ToString(),
    };

    private static string ResultName(FileOpOutcome outcome) => outcome switch
    {
        FileOpOutcome.Done => "Done",
        FileOpOutcome.WouldRun => "Would run",
        FileOpOutcome.Blocked => "Blocked",
        FileOpOutcome.Failed => "Failed",
        _ => outcome.ToString(),
    };
}
