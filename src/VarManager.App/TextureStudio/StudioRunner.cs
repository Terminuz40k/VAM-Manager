using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Packages;
using VarManager.Core.Shared;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Runs the Texture Studio's jobs (T9-4) and keeps their history. A job runs in-process through the
/// same runner as <c>vmtex run</c> (<see cref="JobRunner"/>), after the output roots check (texture
/// rule 2), on the thread pool. One job runs at a time: they can use several GB at 4096 px.
/// </summary>
public sealed class StudioRunner
{
    private readonly TextureStudioPaths _paths;
    private readonly JobRegistry? _registry;
    private StudioHistory? _history;
    private bool _isBusy;

    public StudioRunner(TextureStudioPaths paths, JobRegistry? registry = null)
    {
        _paths = paths;
        _registry = registry;
    }

    /// <summary>The job types runs use; null for vmtex's own (<see cref="JobRegistry.CreateDefault"/>).</summary>
    internal JobRegistry? Registry => _registry;

    /// <summary>True while a tab's job runs; the other tabs' Run buttons wait.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        internal set
        {
            if (_isBusy == value)
                return;
            _isBusy = value;
            BusyChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal event EventHandler? BusyChanged;

    /// <summary>Opens a folder in Explorer; tests replace it.</summary>
    public Action<string> OpenFolder { get; set; } = ShowFolder;

    /// <summary>Opens a result file in the program its type belongs to (U3-2); tests replace it.</summary>
    public Action<string> OpenFile { get; set; } = ShowFile;

    /// <summary>The run history, loaded from <c>studiohistory.json</c> on first use.</summary>
    public StudioHistory History
    {
        get
        {
            if (_history is null)
            {
                _history = new StudioHistory(_paths.HistoryFile);
                _history.Load();
            }
            return _history;
        }
    }

    private CancellationTokenSource? _cancel;
    private Task? _current;

    /// <summary>Runs a job off the UI thread: the output roots check, then <see cref="JobRunner"/> with progress and cancel.</summary>
    internal Task<JobResult> RunAsync(JobFile job, IProgress<JobProgress> progress, CancellationTokenSource cancel)
    {
        var token = cancel.Token;
        var task = Task.Run(() => _paths.Roots.Run(job, _paths.Roots.Staging, _registry, progress, token), token);
        _cancel = cancel;
        _current = task;
        return task;
    }

    /// <summary>The run that <paramref name="cancel"/> belongs to has ended.</summary>
    internal void Finished(CancellationTokenSource cancel)
    {
        if (_cancel == cancel)
        {
            _cancel = null;
            _current = null;
        }
    }

    /// <summary>
    /// When the app closes (T9-4): cancels the running job, if any, and waits up to
    /// <paramref name="timeout"/> for it to stop and remove what it wrote. True when nothing is left running.
    /// </summary>
    public bool CancelAndWait(TimeSpan timeout)
    {
        var task = _current;
        if (task is null || task.IsCompleted)
            return true;
        try
        {
            _cancel?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }
        try
        {
            return task.Wait(timeout);
        }
        catch (AggregateException)
        {
            return true; // it stopped: cancelled or failed, and cleaned up after itself
        }
    }

    /// <summary>
    /// At start (T9-4): removes stray <c>*.tmp</c> files under the studio's staging folder, left by a
    /// run that was killed while writing a file. Touches nothing else. Returns how many were removed.
    /// </summary>
    public int SweepTempFiles()
    {
        var removed = 0;
        try
        {
            if (!Directory.Exists(_paths.StudioFolder))
                return 0;
            foreach (var file in Directory.EnumerateFiles(_paths.StudioFolder, "*.tmp", SearchOption.AllDirectories))
            {
                try
                {
                    File.Delete(file);
                    removed++;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return removed;
    }

    private static void ShowFile(string file)
    {
        try
        {
            // Opening a window, not a file action: the file is only read.
            Process.Start(new ProcessStartInfo(file) { UseShellExecute = true })?.Dispose();
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
        }
    }

    private static void ShowFolder(string folder)
    {
        try
        {
            // Opening a window, not a file action.
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
        }
    }
}

/// <summary>
/// Reports progress on the thread that made it (the UI thread in the app), or at once when that thread
/// has no synchronization context (tests). Unlike <see cref="Progress{T}"/> it never hops to the thread
/// pool, so a report can't arrive after the run has ended.
/// </summary>
internal sealed class UiProgress<T>(Action<T> handler) : IProgress<T>
{
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;

    public void Report(T value)
    {
        if (_context is null)
            handler(value);
        else
            _context.Post(_ => handler(value), null);
    }
}

/// <summary>One file a run wrote, as the results list shows it.</summary>
public sealed record StudioOutputRow(string Name, string Path);

/// <summary>
/// One run in a tab's history list (T9-4): when, what, how it ended, with Re-run (the same job.json),
/// Open outputs, and Re-run with a newer package when the library has a newer version of one of the
/// job's input packages.
/// </summary>
public sealed class StudioHistoryItem
{
    internal StudioHistoryItem(StudioRun run, StudioTabViewModel tab, IReadOnlyDictionary<string, (string Path, string FullName)> newer)
    {
        Run = run;
        var newerInputs = NewerInputs(run.Job, newer);
        NewerJob = newerInputs.Job;
        NewerText = newerInputs.Text;
        MissingText = MissingFiles(run.Job);
        RerunCommand = new RelayCommand(() => _ = tab.RerunAsync(this), () => MissingText is null && tab.CanRunNow);
        RerunNewerCommand = new RelayCommand(() => _ = tab.RerunAsync(this, newer: true), () => NewerJob is not null && MissingText is null && tab.CanRunNow);
        OpenOutputsCommand = new RelayCommand(() => tab.OpenOutputs(this), () => Directory.Exists(run.OutputFolder));
        // T13-2: a finished run's maps go to the Skin Builder tray.
        SendCommand = new RelayCommand(() => tab.SendRun(Run), () => CanSend);
    }

    /// <summary>The run finished and wrote at least one map (not only review sheets, masks or reports).</summary>
    public bool CanSend => Run.Result == StudioRunResults.Done && Run.Outputs.Any(VarManager.Core.SkinBuilder.SkinTrayGather.IsMap);

    /// <summary>Send to Skin Builder: this run's maps go to the tray as one group.</summary>
    public ICommand SendCommand { get; }

    public StudioRun Run { get; }

    public string When => Run.Started.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);

    public string What => Run.JobType;

    public string ResultText => Run.Result switch
    {
        StudioRunResults.Done => Run.Outputs.Count == 1 ? "Done, 1 file" : $"Done, {Run.Outputs.Count} files",
        StudioRunResults.Cancelled => "Cancelled, nothing kept",
        StudioRunResults.Failed => "Failed: " + Run.Message,
        _ => Run.Result,
    };

    public bool IsFailed => Run.Result == StudioRunResults.Failed;

    /// <summary>The job with its package inputs moved to the newest versions in the library, or null when none is newer.</summary>
    public JobFile? NewerJob { get; }

    /// <summary>"Newer package: Kestrel.Hana.2", or null.</summary>
    public string? NewerText { get; }

    public bool HasNewer => NewerJob is not null;

    /// <summary>
    /// "Can't re-run: C:\…aceD.png is gone (moved, renamed or deleted)." when a file the job reads
    /// outside a package (a loose map file, T9-6, or a DAZ file) isn't there any more; null otherwise.
    /// Re-run is off then: the recorded job names that file.
    /// </summary>
    public string? MissingText { get; }

    public bool HasMissing => MissingText is not null;

    public ICommand RerunCommand { get; }

    public ICommand RerunNewerCommand { get; }

    public ICommand OpenOutputsCommand { get; }

    private static string? MissingFiles(string jobText)
    {
        JobFile job;
        try
        {
            job = JobFile.Parse(jobText);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or JobException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
        var missing = new List<string>();
        foreach (var input in job.Inputs)
        {
            // Package entries are the library's business (a newer version, the archive); plain files are checked here.
            if (PackageEntryReader.TryParse(input, out _) || !Path.IsPathFullyQualified(input))
                continue;
            try
            {
                if (!File.Exists(input) && !Directory.Exists(input))
                    missing.Add(input);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
            {
                missing.Add(input);
            }
        }
        if (missing.Count == 0)
            return null;
        return missing.Count == 1
            ? $"Can't re-run: {missing[0]} is gone (moved, renamed or deleted). Pick the file again and run from the tab."
            : $"Can't re-run: {missing.Count} files it reads are gone (moved, renamed or deleted): {string.Join(", ", missing)}. Pick them again and run from the tab.";
    }

    /// <summary>
    /// Moves every input of the form <c>C:\…\Creator.Package.12.var:/entry</c> whose package has a newer
    /// version in <paramref name="newer"/> (package id → newest .var path) to that version, same entry.
    /// </summary>
    private static (JobFile? Job, string? Text) NewerInputs(string jobText, IReadOnlyDictionary<string, (string Path, string FullName)> newer)
    {
        if (newer.Count == 0)
            return (null, null);
        JobFile job;
        try
        {
            job = JobFile.Parse(jobText);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or JobException or NotSupportedException or InvalidOperationException)
        {
            return (null, null);
        }
        var names = new List<string>();
        var changed = false;
        for (var i = 0; i < job.Inputs.Count; i++)
        {
            if (!PackageEntryReader.TryParse(job.Inputs[i], out var parsed) || parsed!.VarPath is null
                || !PackageName.TryParseFileName(parsed.VarPath, out var name, out _)
                || !newer.TryGetValue(name.PackageId, out var latest)
                || !PackageName.TryParseFileName(latest.Path, out var latestName, out _)
                || latestName.Version <= name.Version)
                continue;
            job.Inputs[i] = (parsed with { VarPath = latest.Path }).ToString();
            changed = true;
            if (!names.Contains(latest.FullName, StringComparer.OrdinalIgnoreCase))
                names.Add(latest.FullName);
        }
        return changed ? (job, (names.Count == 1 ? "Newer package: " : "Newer packages: ") + string.Join(", ", names)) : (null, null);
    }
}
