using System.Globalization;
using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Health;
using VarManager.Core.Index;
using VarManager.Core.User;

namespace VarManager.App.Sections;

/// <summary>
/// Tools › Health check (D18-5): one on-demand run that gathers what the app's features already find
/// into one to-do list, grouped by problem type, with a summary and the date of the last run on top.
/// A line's Fix button stages that feature's own fix in Pending; Ignore hides a line on later runs too
/// (stored in user.json). Changes nothing on disk itself.
/// </summary>
public sealed class HealthCheckSectionViewModel : SectionViewModel
{
    public const string SectionKey = "health-check";

    private readonly Func<IProgress<string>, CancellationToken, Task<HealthReport>> _run;
    private readonly UserStore _user;
    private readonly Action<IndexRecord> _openInLibrary;
    private readonly Func<IReadOnlyList<HealthProblem>, Task<HealthFixResult>>? _fix;
    /// <summary>Raised by every library change; a run that started before one finishes out of date.</summary>
    private int _generation;
    private readonly HashSet<string> _staged = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);
    private HealthReport? _report;
    private CancellationTokenSource? _cancel;
    private IReadOnlyList<HealthGroupViewModel> _groups = [];
    private bool _isRunning;
    private bool _isStaging;
    private bool _isStale;
    private bool _showIgnored;
    private bool _wasCancelled;
    private string? _error;
    private string _progressText = "";

    /// <param name="run">Runs the check off the UI thread (the morph check reports progress); cancellable.</param>
    /// <param name="user">user.json: the ignore list and the date of the last run.</param>
    /// <param name="openInLibrary">Shows a package in the Library; the section switches there first.</param>
    /// <param name="fix">Stages the fixes of these problems through their own features; says what happened and which were staged. Null hides Fix.</param>
    public HealthCheckSectionViewModel(
        Func<IProgress<string>, CancellationToken, Task<HealthReport>> run,
        UserStore user,
        Action<IndexRecord> openInLibrary,
        Func<IReadOnlyList<HealthProblem>, Task<HealthFixResult>>? fix = null)
        : base(SectionKey, "Health check", "")
    {
        Description = "What the other screens find, in one to-do list, each with that screen's own fix.";
        _run = run;
        _user = user;
        _openInLibrary = openInLibrary;
        _fix = fix;
        RunCommand = new RelayCommand(() => _ = RunAsync(), () => !_isRunning);
        CancelCommand = new RelayCommand(Cancel, () => _isRunning);
    }

    public HealthReport? Report => _report;

    public ICommand RunCommand { get; }

    public ICommand CancelCommand { get; }

    /// <summary>"Run health check" before the first run in this session, then "Run again".</summary>
    public string RunText => _report is null ? "Run health check" : "Run again";

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetProperty(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(ShowResults));
                OnPropertyChanged(nameof(ShowIntro));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ProgressText
    {
        get => _progressText;
        private set => SetProperty(ref _progressText, value);
    }

    public bool ShowResults => !_isRunning && _report is not null;

    /// <summary>Nothing to show yet: the screen explains the check and offers Run.</summary>
    public bool ShowIntro => !_isRunning && _report is null;

    /// <summary>"Last run 10 Dec 2026 14:02", or "Not run yet".</summary>
    public string LastRunText => _user.HealthLastRun() is { } when
        ? "Last run " + when.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture)
        : "Not run yet";

    /// <summary>"23 problems in 5 groups · 9 can be fixed here · 4 ignored".</summary>
    public string Summary
    {
        get
        {
            if (_report is not { } r)
                return _wasCancelled ? "Check cancelled. Run it again to finish it." : _error ?? "Run the check to see what needs attention in your library.";
            var parts = new List<string>
            {
                r.Total == 0 ? "No problems found" : $"{Plural(r.Total, "problem", "problems")} in {Plural(r.GroupsWithProblems, "group", "groups")}",
            };
            var fixable = r.Groups.Sum(g => g.Shown.Count(p => p.CanFix && !_staged.Contains(p.Key)));
            if (_fix is not null && fixable > 0)
                parts.Add($"{fixable:N0} can be fixed here");
            if (r.IgnoredTotal > 0)
                parts.Add($"{r.IgnoredTotal:N0} ignored");
            if (r.Groups.Any(g => !g.WasChecked && g.Type is HealthProblemTypes.DuplicateMorph or HealthProblemTypes.PreloadMorphs))
                parts.Add("morphs not checked");
            if (r.Group(HealthProblemTypes.Bloat) is { WasChecked: false })
                parts.Add("de-bloat check not finished yet");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>The index changed since the run: the list may be out of date, and Fix waits for a new run.</summary>
    public bool IsStale
    {
        get => _isStale;
        private set
        {
            if (SetProperty(ref _isStale, value))
                Rebuild();
        }
    }

    /// <summary>Lists ignored problems too, each with Stop ignoring.</summary>
    public bool ShowIgnored
    {
        get => _showIgnored;
        set
        {
            if (SetProperty(ref _showIgnored, value))
                Rebuild();
        }
    }

    public bool HasIgnored => _report?.IgnoredTotal > 0;

    public IReadOnlyList<HealthGroupViewModel> Groups
    {
        get => _groups;
        private set => SetProperty(ref _groups, value);
    }

    public bool HasFix => _fix is not null;

    /// <summary>The line shown in the detail pane: the problem, its packages and its fix.</summary>
    public HealthRowViewModel? SelectedRow
    {
        get => _selectedRow;
        set
        {
            var old = _selectedRow;
            if (!SetProperty(ref _selectedRow, value))
                return;
            if (old is not null)
                old.IsSelected = false;
            if (value is not null)
                value.IsSelected = true;
            Detail = value is null ? null : new HealthDetailViewModel(this, value);
        }
    }

    private HealthRowViewModel? _selectedRow;

    /// <summary>The library changed (a Refresh or an Apply): the list is marked out of date until run again.</summary>
    public void Invalidate()
    {
        _generation++;
        if (_report is not null)
            IsStale = true;
    }

    public async Task RunAsync()
    {
        _cancel?.Cancel();
        var cancel = _cancel = new CancellationTokenSource();
        _wasCancelled = false;
        _error = null;
        var generation = _generation;
        IsRunning = true;
        ProgressText = "Gathering problems…";
        var progress = new Progress<string>(text =>
        {
            if (cancel == _cancel)
                ProgressText = text;
        });
        try
        {
            var report = await _run(progress, cancel.Token);
            if (cancel != _cancel)
                return;
            try
            {
                _user.SetHealthLastRun(report.RanAt);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The date of the run stays unsaved; the list itself is still shown.
            }
            _staged.Clear();
            // A Refresh or Apply while it ran: the list may already be out of date.
            _isStale = generation != _generation;
            OnPropertyChanged(nameof(IsStale));
            SetReport(report);
        }
        catch (Exception ex)
        {
            if (cancel != _cancel)
                return;
            var cause = ex is AggregateException aggregate ? aggregate.Flatten().InnerExceptions.FirstOrDefault() ?? ex : ex;
            if (cause is OperationCanceledException)
                _wasCancelled = true;
            else
                _error = $"The check stopped: {cause.Message}";
            OnPropertyChanged(nameof(Summary));
        }
        finally
        {
            if (cancel == _cancel)
                IsRunning = false;
        }
    }

    private void Cancel() => _cancel?.Cancel();

    private void SetReport(HealthReport report)
    {
        _report = report.WithIgnored(_user.HealthIgnored());
        OnPropertyChanged(nameof(Report));
        OnPropertyChanged(nameof(RunText));
        OnPropertyChanged(nameof(LastRunText));
        OnPropertyChanged(nameof(ShowResults));
        OnPropertyChanged(nameof(ShowIntro));
        Rebuild();
    }

    private void Rebuild()
    {
        if (_report is null)
        {
            Groups = [];
            SelectedRow = null;
            return;
        }
        var selected = _selectedRow?.Problem.Key;
        Groups = _report.Groups.Select(g => new HealthGroupViewModel(this, g)).ToList();
        SelectedRow = selected is null ? null : _groups.SelectMany(g => g.Rows).FirstOrDefault(r => r.Problem.Key == selected);
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(HasIgnored));
    }

    /// <summary>Marks problems "ignore" (or shows them again); saved in user.json at once.</summary>
    public void SetIgnored(IReadOnlyList<HealthProblem> problems, bool ignored)
    {
        if (problems.Count == 0)
            return;
        try
        {
            if (ignored)
                _user.SetHealthIgnored(problems.Select(p => p.Key), true);
            else
                StopIgnoring(problems);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice($"user.json couldn't be saved: {ex.Message}", isError: true);
            return;
        }
        if (_report is not null)
            _report = _report.WithIgnored(_user.HealthIgnored());
        Rebuild();
    }

    /// <summary>
    /// Shows these problems again. One hidden by an older key that covers several (a morph name without its
    /// size) takes that key away, and the others it hid get their own key, so only these come back.
    /// </summary>
    private void StopIgnoring(IReadOnlyList<HealthProblem> problems)
    {
        var stored = _user.HealthIgnored();
        var shown = problems.Select(p => p.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var older = problems.Select(p => p.OlderKey).OfType<string>().Where(stored.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stillHidden = _report?.Groups.SelectMany(g => g.All)
            .Where(p => p.OlderKey is { } key && older.Contains(key) && !shown.Contains(p.Key))
            .Select(p => p.Key) ?? [];
        _user.ChangeHealthIgnored(stillHidden, shown.Concat(older));
    }

    /// <summary>Stages the fixes of these problems through their own features and shows what happened.</summary>
    public async Task FixAsync(IReadOnlyList<HealthProblem> problems)
    {
        var todo = problems.Where(p => p.CanFix && !_staged.Contains(p.Key)).ToList();
        if (_fix is null || _isStaging || _isStale || todo.Count == 0)
            return;
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            var result = await _fix(todo);
            Notice = result.Notice;
            foreach (var key in result.StagedKeys)
                _staged.Add(key);
            Rebuild();
        }
        catch (Exception ex)
        {
            ShowNotice($"The fix couldn't be staged: {ex.Message}", isError: true);
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    internal bool IsStaged(HealthProblem problem) => _staged.Contains(problem.Key);

    internal bool CanStage => _fix is not null && !_isStaging && !_isStale;

    internal bool IsCollapsed(string type) => _collapsed.Contains(type);

    internal void SetCollapsed(string type, bool collapsed)
    {
        if (collapsed)
            _collapsed.Add(type);
        else
            _collapsed.Remove(type);
    }

    internal void Open(IndexRecord record)
    {
        Navigate(LibrarySectionViewModel.SectionKey);
        _openInLibrary(record);
    }

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n:N0} {many}";
}

/// <summary>One problem type on the Health check screen, with its lines.</summary>
public sealed class HealthGroupViewModel : ObservableObject
{
    private readonly HealthCheckSectionViewModel _owner;

    public HealthGroupViewModel(HealthCheckSectionViewModel owner, HealthGroup group)
    {
        _owner = owner;
        Group = group;
        var shown = owner.ShowIgnored ? group.All : group.Shown;
        Rows = shown.Select(p => new HealthRowViewModel(owner, p)).ToList();
        var fixable = group.Shown.Where(p => p.CanFix && !owner.IsStaged(p)).ToList();
        FixAllCount = fixable.Count;
        FixAllCommand = new RelayCommand(() => _ = owner.FixAsync(fixable), () => owner.CanStage && FixAllCount > 0);
        IgnoreAllCommand = new RelayCommand(() => owner.SetIgnored(group.Shown, true), () => group.Count > 0);
    }

    public HealthGroup Group { get; }

    public string Title => Group.Title;

    public string Description => Group.Description;

    /// <summary>"12", "12 · 3.4 GB", "None", or "Not checked".</summary>
    public string CountText
    {
        get
        {
            if (!Group.WasChecked)
                return Group.Type == HealthProblemTypes.Bloat ? "Not checked yet" : "Not checked";
            if (Group.Count == 0)
                return Group.IgnoredCount > 0 ? $"None · {Group.IgnoredCount:N0} ignored" : "None";
            var text = Group.TotalSize is { } size and > 0 ? $"{Group.Count:N0} · {Formatting.Bytes(size)}" : $"{Group.Count:N0}";
            return Group.IgnoredCount > 0 ? $"{text} · {Group.IgnoredCount:N0} ignored" : text;
        }
    }

    public int Count => Group.Count;

    public bool HasProblems => Group.Count > 0;

    /// <summary>A group with problems starts open; you can close it while the app runs.</summary>
    public bool IsExpanded
    {
        get => Rows.Count > 0 && !_owner.IsCollapsed(Group.Type);
        set
        {
            _owner.SetCollapsed(Group.Type, !value);
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<HealthRowViewModel> Rows { get; }

    public bool HasRows => Rows.Count > 0;

    public int FixAllCount { get; }

    /// <summary>Fix all is offered when more than one line of the group has a fix not staged yet.</summary>
    public bool HasFixAll => _owner.HasFix && FixAllCount > 1;

    public string FixAllText => $"Fix all {FixAllCount:N0}";

    public ICommand FixAllCommand { get; }

    public ICommand IgnoreAllCommand { get; }

    public bool CanIgnoreAll => Group.Count > 1;
}

/// <summary>One line: the problem, its fix if one exists, Ignore, and Open in Library.</summary>
public sealed class HealthRowViewModel : ObservableObject
{
    private bool _isSelected;

    public HealthRowViewModel(HealthCheckSectionViewModel owner, HealthProblem problem)
    {
        Problem = problem;
        IsStaged = owner.IsStaged(problem);
        HasFix = owner.HasFix && problem.CanFix && !problem.IsIgnored;
        FixCommand = new RelayCommand(() => _ = owner.FixAsync([problem]), () => owner.CanStage && !IsStaged);
        IgnoreCommand = new RelayCommand(() => owner.SetIgnored([problem], !problem.IsIgnored));
        var first = problem.Packages.FirstOrDefault();
        OpenCommand = new RelayCommand(() => owner.Open(first!), () => first is not null);
        SelectCommand = new RelayCommand(() => owner.SelectedRow = this);
    }

    /// <summary>Shown in the detail pane.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public ICommand SelectCommand { get; }

    public HealthProblem Problem { get; }

    public string Title => Problem.Title;

    public string Detail => Problem.Detail;

    public string SizeText => Problem.Size is { } size ? Formatting.Bytes(size) : "";

    public bool HasFix { get; }

    public bool IsStaged { get; }

    /// <summary>"Restore from archive", "Archive", "De-bloat 3 packages"; "Staged" once staged.</summary>
    public string FixText => IsStaged ? "Staged" : HealthFixKinds.Label(Problem.FixKind, Problem.FixTargets.Count);

    /// <summary>What the fix does, or why there is none.</summary>
    public string FixNote => Problem.FixNote;

    public bool IsIgnored => Problem.IsIgnored;

    public string IgnoreText => Problem.IsIgnored ? "Stop ignoring" : "Ignore";

    public ICommand FixCommand { get; }

    public ICommand IgnoreCommand { get; }

    public ICommand OpenCommand { get; }

    public bool CanOpen => Problem.Packages.Count > 0;
}

/// <summary>The detail pane for one line: what is wrong, which packages, and the fix.</summary>
public sealed class HealthDetailViewModel
{
    public HealthDetailViewModel(HealthCheckSectionViewModel owner, HealthRowViewModel row)
    {
        Row = row;
        Packages = row.Problem.Packages
            .Select(r => new PackageLinkViewModel(r.FullName ?? Path.GetFileName(r.Path), PackageRowViewModel.LocationName(r.Location),
                r.Location == PackageLocation.AddonPackages ? PackageLinkState.Installed : PackageLinkState.Elsewhere,
                new RelayCommand(() => owner.Open(r))))
            .ToList();
    }

    public HealthRowViewModel Row { get; }

    public string Title => Row.Title;

    /// <summary>The problem type: "Old versions", "Security warnings"…</summary>
    public string Subtitle => HealthProblemTypes.Title(Row.Problem.Type) + (Row.IsIgnored ? " · ignored" : "");

    public string Detail => Row.Detail;

    public string FixNote => Row.FixNote;

    public bool HasFixNote => !string.IsNullOrEmpty(Row.FixNote);

    public IReadOnlyList<PackageLinkViewModel> Packages { get; }

    public string PackagesHeader => Packages.Count == 1 ? "Package" : $"Packages · {Packages.Count:N0}";

    public bool HasPackages => Packages.Count > 0;
}
