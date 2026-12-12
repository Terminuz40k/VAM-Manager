using System.Collections.ObjectModel;
using System.IO;
using System.IO.Enumeration;
using System.Text.Json;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Running a tab's job (T9-4): Run and Cancel, progress, the results of the last run, and the history
/// of runs for the look (or Convert's source folder) with Re-run. Files reach VaM only through the
/// pending changes queue; no tab stages yet (none builds a generated look), so there is no Stage here.
/// </summary>
public abstract partial class StudioTabViewModel
{
    private RelayCommand? _runCommand;
    private RelayCommand? _cancelCommand;
    private RelayCommand? _openFolderCommand;
    private CancellationTokenSource? _cancel;
    private bool _isRunning;
    private bool _isCancelling;
    private string? _runStatus;
    private double? _runFraction;
    private string? _runFolder;
    private string? _historySubject;

    /// <summary>Runs the job on screen.</summary>
    public ICommand RunCommand => _runCommand ??= new RelayCommand(() => _ = RunAsync(), () => _job is not null && CanRunNow && !_isRefreshing);

    /// <summary>Stops the run; nothing it wrote is kept.</summary>
    public ICommand CancelCommand => _cancelCommand ??= new RelayCommand(Cancel, () => _isRunning && !_isCancelling);

    /// <summary>Opens the last run's output folder.</summary>
    public ICommand OpenFolderCommand => _openFolderCommand ??= new RelayCommand(
        () => { if (_runFolder is not null) Studio.Runs.OpenFolder(_runFolder); },
        () => _runFolder is not null && Directory.Exists(_runFolder));

    /// <summary>What the Run button says; Cleanup says what the next run does (find the spots, or clean).</summary>
    public virtual string RunLabel => "Run";

    /// <summary>No job is running in any tab.</summary>
    public bool CanRunNow => !Studio.Runs.IsBusy;

    /// <summary>True while this tab's job runs.</summary>
    public bool IsRunning
    {
        get => _isRunning;
        private set => SetProperty(ref _isRunning, value);
    }

    /// <summary>"Running tone-match: Writing torso_D_3fa91c.png", "Done in 12 s, 4 files", "Cancelled…", "Failed: …"; null before the first run.</summary>
    public string? RunStatus
    {
        get => _runStatus;
        private set
        {
            if (SetProperty(ref _runStatus, value))
                OnPropertyChanged(nameof(HasRunStatus));
        }
    }

    public bool HasRunStatus => _runStatus is not null;

    /// <summary>How far the run is, 0 to 1, when the job says; null shows a moving bar.</summary>
    public double? RunFraction
    {
        get => _runFraction;
        private set
        {
            if (SetProperty(ref _runFraction, value))
            {
                OnPropertyChanged(nameof(RunPercent));
                OnPropertyChanged(nameof(IsProgressIndeterminate));
            }
        }
    }

    public double RunPercent => (_runFraction ?? 0) * 100;

    public bool IsProgressIndeterminate => _runFraction is null;

    /// <summary>True when the last run failed (the status shows as a warning).</summary>
    public bool RunFailed { get; private set; }

    /// <summary>The files the last finished run wrote (or found identical), job copy last.</summary>
    public ObservableCollection<StudioOutputRow> RunOutputs { get; } = [];

    public bool HasRunOutputs => RunOutputs.Count > 0;

    /// <summary>The runs of this tab for the look (or source folder) on screen, newest first.</summary>
    public ObservableCollection<StudioHistoryItem> History { get; } = [];

    public bool HasHistory => History.Count > 0;

    /// <summary>What a run of this tab belongs to: the look's key and name; Convert overrides it with the source folder.</summary>
    protected virtual (string Key, string Label)? HistorySubject() =>
        Studio.Look is { } look ? (look.Key, look.Label) : null;

    /// <summary>
    /// Runs the job on screen; returns when it has finished, been cancelled or failed. A refresh still
    /// building the job (after an untick or another look) is waited for first, so the job that runs is
    /// the one the screen shows once it is done, never the one from before the change.
    /// </summary>
    public Task RunAsync() => Active(RunAsyncCore);

    /// <summary>
    /// U3-2: true from the moment a run starts until all of it is over: the job, its follow-up and the genitals tile. The bottom bar
    /// shows one run from start to end; <see cref="IsRunning"/> goes off between the jobs of it.
    /// </summary>
    public bool IsRunActive
    {
        get => _runActive;
        private set => SetProperty(ref _runActive, value);
    }

    private bool _runActive;

    /// <summary>True while a stop is being waited for.</summary>
    public bool IsCancelling => _isCancelling;

    /// <summary>The last run of the tab was stopped by the user (its own job, not a follow-up).</summary>
    public bool RunWasCancelled { get; private set; }

    /// <summary>Raised on the UI thread when a whole run (see <see cref="IsRunActive"/>) is over, with its results in place.</summary>
    internal event EventHandler? RunSettled;

    /// <summary>The key of the look (or Convert's folder) the tab works on now; what a run is for.</summary>
    internal string? SubjectKey => HistorySubject()?.Key;

    private async Task Active(Func<Task> run)
    {
        if (_runActive)
            return;
        IsRunActive = true;
        try
        {
            await run();
        }
        finally
        {
            IsRunActive = false;
            RunSettled?.Invoke(this, EventArgs.Empty);
        }
    }

    private async Task RunAsyncCore()
    {
        while (!Pending.IsCompleted)
        {
            try
            {
                await Pending;
            }
            catch (Exception)
            {
                // A failed refresh shows as a problem; the loop looks at the newest one.
            }
        }
        if (_job is null || _isRefreshing)
            return;
        var job = _job.Clone();
        var subject = HistorySubject();
        if (!await RunJobAsync(job, subject))
            return;
        var result = _lastResult;
        if (FollowUpJob(job) is { } next)
            await RunJobAsync(next, subject, followUp: true);
        // T11-8d: a run that made a torso makes its genitals tile again, from that torso.
        if (result is not null)
            await RunGenitalsAsync(result.Job, result.OutputFolder, result.Files.Select(f => f.Path).ToList(), subject);
    }

    /// <summary>The result of the last run of the tab's own job that finished for the look on screen (not a follow-up).</summary>
    private JobResult? _lastResult;

    /// <summary>
    /// A second job that Run starts when the tab's job has finished for the look on screen, or null (every
    /// tab but Brows). Brows draws the hair flow (<c>brow-flow</c>) after finding the brows (T9-7). It is
    /// a job of its own, with its own folder and history entry, as the tab would build it.
    /// </summary>
    protected virtual JobFile? FollowUpJob(JobFile ran) => null;

    /// <summary>
    /// How the status names a follow-up: what the first job achieved ("Brows found") and the follow-up
    /// ("hair flow"), giving "Brows found; hair flow: done". A follow-up that fails or is cancelled never
    /// marks the run as failed: the first job's results stand.
    /// </summary>
    protected virtual (string Done, string Name) FollowUpText => ("Done", "follow-up");

    /// <summary>Runs a history entry's job again: the same job.json, or with its packages moved to the newest versions.</summary>
    public Task RerunAsync(StudioHistoryItem item, bool newer = false) => Active(() => RerunAsyncCore(item, newer));

    private async Task RerunAsyncCore(StudioHistoryItem item, bool newer)
    {
        if (item.MissingText is { } missing)
        {
            // A file the job reads outside a package (a loose map, T9-6, or a DAZ file) is gone: nothing is
            // run or recorded; the status says which file, shown as a failure.
            RunFailed = true;
            OnPropertyChanged(nameof(RunFailed));
            RunStatus = missing;
            return;
        }
        JobFile job;
        if (newer)
        {
            if (item.NewerJob is null)
                return;
            job = item.NewerJob.Clone();
            // A new job (other inputs): its own output folder, named by its hash like the tab's jobs.
            job.Output = "";
            job.Output = Path.Combine(Studio.Paths.StudioFolder, item.Run.Tab.Length > 0 ? item.Run.Tab : Key, JobHash(job));
        }
        else
        {
            try
            {
                job = JobFile.Parse(item.Run.Job);
            }
            catch (Exception e) when (e is JsonException or JobException or NotSupportedException or InvalidOperationException)
            {
                RunFailed = true;
                OnPropertyChanged(nameof(RunFailed));
                RunStatus = $"The job in the history can't be read: {e.Message}";
                return;
            }
        }
        var subject = (item.Run.Subject, item.Run.SubjectLabel);
        // T11-8d: a torso made again makes its genitals tile again (a genitals-tile entry makes no torso).
        if (await RunJobAsync(job, subject) && _lastResult is { } result)
            await RunGenitalsAsync(result.Job, result.OutputFolder, result.Files.Select(f => f.Path).ToList(), subject);
    }

    internal void OpenOutputs(StudioHistoryItem item)
    {
        if (Directory.Exists(item.Run.OutputFolder))
            Studio.Runs.OpenFolder(item.Run.OutputFolder);
    }

    private void Cancel()
    {
        if (!_isRunning || _cancel is null)
            return;
        _isCancelling = true;
        OnPropertyChanged(nameof(IsCancelling));
        RunStatus = "Cancelling: the job stops at its next step, and nothing it wrote is kept…";
        _cancel.Cancel();
        RelayCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Runs a job; true when it finished for the look on screen and no cancel was asked for.</summary>
    /// <param name="followUp">
    /// A follow-up job (<see cref="FollowUpJob"/>): the first job's results and folder stay, its files are
    /// added, and its status reads as a part of the first run's (<see cref="FollowUpText"/>).
    /// </param>
    /// <param name="text">How the status names a follow-up, in place of <see cref="FollowUpText"/>: what came before (empty: nothing) and its name.</param>
    /// <param name="sideJob">
    /// A job beside the tab's own (the genitals tile, T11-8d): the tab's review sheet, preview and
    /// <see cref="RunFinished"/> are left as they are; its sheet shows on its own card.
    /// </param>
    private async Task<bool> RunJobAsync(JobFile job, (string Key, string Label)? subject, bool followUp = false,
        (string Done, string Name)? text = null, bool sideJob = false)
    {
        if (Studio.Runs.IsBusy)
            return false;
        var jobText = job.ToJson();
        using var cancel = new CancellationTokenSource();
        _cancel = cancel;
        _isCancelling = false;
        Studio.Runs.IsBusy = true;
        IsRunning = true;
        var (doneText, followName) = text ?? FollowUpText;
        var lead = doneText.Length == 0 ? char.ToUpperInvariant(followName[0]) + followName[1..] : $"{doneText}; {followName}";
        if (!followUp)
        {
            _lastResult = null;
            RunWasCancelled = false;
            OnPropertyChanged(nameof(RunWasCancelled));
            RunFailed = false;
            OnPropertyChanged(nameof(RunFailed));
            RunOutputs.Clear();
            OnPropertyChanged(nameof(HasRunOutputs));
            _runFolder = job.Output;
            ClearSendNotice();
        }
        RunFraction = null;
        RunStatus = followUp ? $"{lead}: running…" : $"Running {job.Type}…";
        RelayCommand.RaiseCanExecuteChanged();

        var progress = new UiProgress<JobProgress>(p =>
        {
            if (!_isRunning || _isCancelling)
                return;
            RunStatus = followUp ? $"{lead}: {p.Step}" : $"Running {job.Type}: {p.Step}";
            RunFraction = p.Fraction;
        });
        var run = new StudioRun
        {
            Id = Guid.NewGuid().ToString("N"),
            Tab = Key,
            Subject = subject?.Key ?? "",
            SubjectLabel = subject?.Label ?? "",
            Job = jobText,
            JobType = job.Type,
            OutputFolder = job.Output,
            Started = DateTimeOffset.Now,
        };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        JobResult? result = null;
        var cancelAsked = false;
        try
        {
            result = await Studio.Runs.RunAsync(job, progress, cancel);
            run.Result = StudioRunResults.Done;
            run.Outputs = result.Files.Select(f => f.Path).ToList();
            RunStatus = followUp
                ? $"{lead}: done."
                : $"Done in {Seconds(clock.Elapsed)}, {Files(result.Files.Count)} in {result.OutputFolder}";
        }
        catch (OperationCanceledException)
        {
            run.Result = StudioRunResults.Cancelled;
            if (!followUp)
            {
                RunWasCancelled = true;
                OnPropertyChanged(nameof(RunWasCancelled));
            }
            RunStatus = followUp ? $"{lead}: cancelled." : "Cancelled. Nothing the run wrote was kept.";
        }
        catch (Exception e)
        {
            // A job that fails (a missing input, a refused output, a bug in a handler) never takes the app down.
            run.Result = StudioRunResults.Failed;
            run.Message = e is JobException or IOException or UnauthorizedAccessException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            if (followUp)
            {
                // The first job's results stand; only the follow-up's part failed.
                RunStatus = $"{lead} failed: {run.Message}";
            }
            else
            {
                RunFailed = true;
                OnPropertyChanged(nameof(RunFailed));
                RunStatus = $"Failed: {run.Message} Nothing the run wrote was kept.";
            }
        }
        finally
        {
            cancelAsked = cancel.IsCancellationRequested;
            run.Finished = DateTimeOffset.Now;
            _cancel = null;
            _isCancelling = false;
            OnPropertyChanged(nameof(IsCancelling));
            IsRunning = false;
            Studio.Runs.Finished(cancel);
            Studio.Runs.IsBusy = false;
        }

        // The pickers are locked while a job runs, but if the look (or Convert's folder) changed anyway,
        // the run's files don't replace what the tab shows now; they are in the run's history.
        var sameSubject = string.Equals(HistorySubject()?.Key ?? "", run.Subject, StringComparison.OrdinalIgnoreCase);
        if (!sameSubject)
        {
            RunStatus += $" This run was for {(run.SubjectLabel.Length > 0 ? run.SubjectLabel : "another look")}; it is in that look's history.";
        }
        else if (result is not null)
        {
            foreach (var file in result.Files)
                RunOutputs.Add(new StudioOutputRow(Path.GetFileName(file.Path), file.Path));
            OnPropertyChanged(nameof(HasRunOutputs));
            if (!sideJob && RunSheet(result) is { } sheet)
                ReviewSheetPath = sheet;
            if (!followUp)
                _lastResult = result;
        }
        try
        {
            Studio.Runs.History.Record(run);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            RunStatus += $" (The history couldn't be saved: {e.Message})";
        }
        LoadHistory(force: true);
        UpdateGenitals();
        if (sameSubject && result is not null && !sideJob)
        {
            RunFinished(result);
            UpdatePreview();
        }
        RelayCommand.RaiseCanExecuteChanged();
        // Cancel pressed as the job finished: its files are kept, but nothing more is started.
        return sameSubject && result is not null && !cancelAsked;
    }

    /// <summary>A run of the look on screen finished (on the UI thread, after the history was recorded).</summary>
    protected virtual void RunFinished(JobResult result)
    {
    }

    /// <summary>The run's review sheet: the first of its files matching the tab's sheet patterns, best pattern first.</summary>
    private string? RunSheet(JobResult result)
    {
        foreach (var pattern in ReviewSheetPatterns)
        {
            var match = result.Files.FirstOrDefault(f => FileSystemName.MatchesSimpleExpression(pattern, Path.GetFileName(f.Path)));
            if (match is not null)
                return match.Path;
        }
        return null;
    }

    /// <summary>Fills <see cref="History"/> for the subject on screen; skipped when the subject hasn't changed unless forced.</summary>
    internal void LoadHistory(bool force = false)
    {
        var subject = HistorySubject();
        var key = subject?.Key;
        if (!force && string.Equals(key, _historySubject, StringComparison.OrdinalIgnoreCase) && key is not null)
            return;
        if (!string.Equals(key, _historySubject, StringComparison.OrdinalIgnoreCase) && !_isRunning)
        {
            // Another look: the last run's results belong to the previous one.
            RunOutputs.Clear();
            OnPropertyChanged(nameof(HasRunOutputs));
            RunStatus = null;
            RunFailed = false;
            OnPropertyChanged(nameof(RunFailed));
            _runFolder = null;
            ClearSendNotice();
        }
        _historySubject = key;
        History.Clear();
        if (key is not null)
        {
            var newer = NewestPackages();
            foreach (var run in Studio.Runs.History.For(key).Where(r => string.Equals(r.Tab, Key, StringComparison.OrdinalIgnoreCase)))
                History.Add(new StudioHistoryItem(run, this, newer));
        }
        OnPropertyChanged(nameof(HasHistory));
    }

    /// <summary>Package id → the newest version the library's texture sets know (its .var path and full name).</summary>
    private Dictionary<string, (string Path, string FullName)> NewestPackages()
    {
        var newest = new Dictionary<string, (string Path, string FullName, int Version)>(StringComparer.OrdinalIgnoreCase);
        foreach (var set in Studio.Sets)
        {
            foreach (var record in set.Maps.Select(m => m.Package).Append(set.Package))
            {
                if (record?.PackageId is not { } id || record.Version is not { } version || record.FullName is null)
                    continue;
                if (!newest.TryGetValue(id, out var known) || version > known.Version)
                    newest[id] = (record.Path, record.FullName, version);
            }
        }
        return newest.ToDictionary(kv => kv.Key, kv => (kv.Value.Path, kv.Value.FullName), StringComparer.OrdinalIgnoreCase);
    }

    private static string Seconds(TimeSpan time) =>
        time.TotalSeconds < 60 ? $"{Math.Max(1, (int)Math.Round(time.TotalSeconds))} s" : $"{(int)time.TotalMinutes} min {time.Seconds} s";

    private static string Files(int count) => count == 1 ? "1 file" : $"{count} files";
}
