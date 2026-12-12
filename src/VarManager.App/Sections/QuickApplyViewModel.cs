using VarManager.App.Mvvm;
using VarManager.Core.Pending;

namespace VarManager.App.Sections;

/// <summary>
/// Apply from the notice that says "Staged … apply it on the Pending screen" (R1-17), so a quick
/// change doesn't need a trip to the Pending screen. It runs the Pending screen's own Apply: the
/// whole queue, the same VaM check, and the same rescan afterwards. One instance is shared by every
/// section that stages changes.
/// </summary>
public sealed class QuickApplyViewModel : ObservableObject
{
    private readonly PendingQueue _queue;
    private readonly PendingSectionViewModel _pending;

    public QuickApplyViewModel(PendingQueue queue, PendingSectionViewModel pending)
    {
        _queue = queue;
        _pending = pending;
        // The queue also changes from Apply's worker thread; these are plain property changes.
        _queue.Changed += (_, _) => Raise();
        _pending.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PendingSectionViewModel.IsRunning))
                Raise();
        };
    }

    /// <summary>Something is staged and no Apply is running.</summary>
    public bool CanApply => _queue.Count > 0 && !_pending.IsRunning;

    /// <summary>The button shows while anything is staged.</summary>
    public bool HasPending => _queue.Count > 0 || _pending.IsRunning;

    /// <summary>"Apply", "Apply 3", or "Applying…" while it runs.</summary>
    public string ButtonText => _pending.IsRunning ? "Applying…" : _queue.Count <= 1 ? "Apply" : $"Apply {_queue.Count:N0}";

    public string ToolTip => _queue.Count == 1
        ? "Apply the staged change now, as Apply on the Pending screen does"
        : $"Apply all {_queue.Count:N0} staged changes now, as Apply on the Pending screen does";

    /// <summary>
    /// U2-5: the last <see cref="ApplyAsync"/> was blocked, or something in it didn't run; its notice is shown as an
    /// error, so the toast stays until closed.
    /// </summary>
    public bool LastRunHadProblems { get; private set; }

    /// <summary>Applies the queue and says how it went, for the section's notice.</summary>
    public async Task<string> ApplyAsync()
    {
        LastRunHadProblems = false;
        if (!CanApply)
            return _pending.IsRunning ? "An Apply is already running." : "Nothing staged.";
        await _pending.RunAsync(dryRun: false, allowWhileVamRunning: false);
        if (_pending.LastRun is not { } run)
        {
            LastRunHadProblems = _pending.HasRunError;
            return _pending.RunError ?? "Nothing was applied.";
        }
        if (run.BlockedByVam)
        {
            LastRunHadProblems = true;
            return "VaM is running: close it and press Apply again, or apply anyway on the Pending screen.";
        }
        var text = $"{run.Title}: {run.Summary}";
        if (run.Results.Any(r => r.Result.Status != EntryRunStatus.Done))
        {
            LastRunHadProblems = true;
            text += " · see the Pending screen for what didn't run";
        }
        if (run.FollowUp is { } followUp)
            text += " · " + followUp;
        if (_pending.RunError is { } error)
        {
            LastRunHadProblems = true;
            text += " · " + error;
        }
        return text;
    }

    private void Raise()
    {
        OnPropertyChanged(nameof(CanApply));
        OnPropertyChanged(nameof(HasPending));
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(ToolTip));
    }
}
