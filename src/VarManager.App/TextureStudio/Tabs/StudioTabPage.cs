using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Globalization;
using VarManager.App.Mvvm;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio.Tabs;

/// <summary>
/// U3-2: what a Texture Studio tab puts on the U3-1 page: the source bar, the part strip, the picture, the bottom bar and the
/// results, kept in step with the tab's own state (run, problems, look). Presentation only: the tab view model still builds the
/// job and runs it; this reads its state and says it in the bar's words. A tab's page derives from it for its own cards, parts
/// and picture views (<see cref="BodySwapTabViewModel"/> and the others, in their Layout files).
/// </summary>
public abstract class StudioTabPage : ObservableObject
{
    private enum Outcome
    {
        None,
        Done,
        Failed,
        Cancelled,
    }

    private readonly Func<string> _runLabel;
    private readonly string _runTip;
    private readonly string _runId;
    private readonly string? _runAgainLabel;
    private readonly Stopwatch _clock = new();
    private Outcome _outcome;
    private string? _runSubject;
    private TimeSpan _took;
    private int _resultsVersion;
    private bool _wasActive;
    private bool _attached;

    /// <param name="runLabel">What the main button says now ("Swap the body"; Cleanup changes it).</param>
    /// <param name="runAgainLabel">The run as a plain button after a run ("Swap again"); null uses the run label.</param>
    /// <param name="runId">The main button's AutomationId.</param>
    protected StudioTabPage(StudioTabViewModel tab, TextureStudioSectionViewModel studio, Func<string> runLabel, string? runAgainLabel,
        string runTip, string runId, params StudioSourceCardViewModel[] cards)
    {
        Tab = tab;
        Studio = studio;
        _runLabel = runLabel;
        _runAgainLabel = runAgainLabel;
        _runTip = runTip;
        _runId = runId;
        Cards = cards;
        SourceBar = new StudioSourceBarViewModel(cards);
        Results = new StudioResultsViewModel(path => Studio.Runs.OpenFile(path));
        ActionBar = new StudioActionBarViewModel(RunAction(), tab.CancelCommand);
        DazNotice = new StudioNoticeViewModel { IsWarning = true };
        Sections = new StudioTabSections(tab);
    }

    /// <summary>The page's settings: the page itself, drawn by the tab's settings template (<c>Tabs/*SettingsView.xaml</c>).</summary>
    public StudioTabPage Settings => this;

    /// <summary>The closed sections under the settings.</summary>
    public StudioTabSections Sections { get; }

    public StudioTabViewModel Tab { get; }

    protected TextureStudioSectionViewModel Studio { get; }

    protected IReadOnlyList<StudioSourceCardViewModel> Cards { get; }

    public StudioSourceBarViewModel SourceBar { get; }

    public StudioActionBarViewModel ActionBar { get; }

    public StudioResultsViewModel Results { get; }

    /// <summary>Something the converter needs is missing from the DAZ files: shown at the top of the settings only then.</summary>
    public StudioNoticeViewModel DazNotice { get; }

    /// <summary>The part strip; null for a tab that has none (Brows works on the face only).</summary>
    public StudioPartStripViewModel? Parts { get; protected set; }

    public StudioPictureViewModel Picture { get; protected set; } = null!;

    /// <summary>What the bar says when everything is there ("Ready", or what the run will do).</summary>
    protected virtual (string Status, string? Detail) ReadyText() => ("Ready", null);

    /// <summary>What the bar says when the run can't start for want of a look: the tab's problems, or this when it has none.</summary>
    protected virtual string NothingChosenText => "Choose a look first.";

    /// <summary>What a run is for: the look (or folder) the tab works on. Body swap adds the body, since another body is another job.</summary>
    protected virtual string SubjectOf() => Tab.SubjectKey ?? "";

    /// <summary>Puts the part strip in step with the tab: which parts there are and what happens to each.</summary>
    protected virtual void UpdateParts()
    {
    }

    /// <summary>The text up to the end of its first sentence, with the full stop (U3-3): the bar says that, the tooltip has all of it.</summary>
    internal static string FirstSentence(string text)
    {
        text = text.Trim();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is '.' or '!' or '?' && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])))
                return text[..(i + 1)];
        }
        return text.Length > 0 && text[^1] is not ('.' or '!' or '?') ? text + "." : text;
    }

    /// <summary>The main button's name once the run has made something to send.</summary>
    protected virtual string SendLabel => "Send to Skin Builder";

    /// <summary>Plain buttons that stay beside the main button before and after a run ("Find again"). Keep the same instances while they hold: the bar is only changed when the list differs.</summary>
    protected virtual IReadOnlyList<StudioAction> ExtraActions => [];

    /// <summary>The run that just ended made maps (Done), as opposed to one that only found something out (Cleanup's Find spots).</summary>
    protected virtual bool RunMadeResults => Tab.HasRunOutputs;

    /// <summary>What a finished run is called in the bar: "4 files are ready."</summary>
    protected virtual string DoneText(int files) => $"{StudioNames.Count(files, "file")} {(files == 1 ? "is" : "are")} ready.";

    /// <summary>Whether the results are one heading per skin; false for very many skins with a map or two each.</summary>
    protected virtual bool ResultsBySkin => true;

    /// <summary>
    /// A choice of the tab in plain words: a copy of each of <paramref name="source"/> with the label <paramref name="words"/> gives, that
    /// stays in step with it both ways. The tab keeps its own names (they are in its tests and its job); the page says it kindly.
    /// </summary>
    /// <param name="words">The label and tooltip of a choice, by its id; null keeps the tab's.</param>
    protected static IReadOnlyList<StudioChoice> Plain(IReadOnlyList<StudioChoice> source, Func<string, (string Label, string? Tip)?> words)
    {
        var mirrors = new List<StudioChoice>();
        var syncing = false;
        foreach (var choice in source)
        {
            var (label, tip) = words(choice.Id) ?? (choice.Label, choice.ToolTip);
            var mirror = new StudioChoice(choice.Id, label, tip) { IsEnabled = choice.IsEnabled };
            mirror.IsSelected = choice.IsSelected;
            mirror.Selected += (_, _) =>
            {
                if (!syncing)
                    choice.IsSelected = true;
            };
            choice.PropertyChanged += (_, e) =>
            {
                syncing = true;
                try
                {
                    if (e.PropertyName == nameof(StudioChoice.IsSelected))
                        mirror.IsSelected = choice.IsSelected;
                    else if (e.PropertyName == nameof(StudioChoice.IsEnabled))
                        mirror.IsEnabled = choice.IsEnabled;
                }
                finally
                {
                    syncing = false;
                }
            };
            mirrors.Add(mirror);
        }
        return mirrors;
    }

    /// <summary>Starts following the tab. Call at the end of the derived constructor, once the parts and the picture exist.</summary>
    protected void Attach()
    {
        if (_attached)
            return;
        _attached = true;
        Tab.PropertyChanged += OnTabChanged;
        Tab.RunOutputs.CollectionChanged += OnOutputsChanged;
        Tab.RunSettled += (_, _) => Settled();
        Tab.DazFiles.PropertyChanged += (_, _) => SyncDaz();
        Studio.PropertyChanged += OnStudioChanged;
        Tab.Preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(StudioPreviewViewModel.HasTiles))
                UpdateParts();
        };
        SyncDaz();
        UpdateParts();
        Sync();
    }

    private StudioAction RunAction() => new(_runLabel(), Tab.RunCommand, _runTip, Id: _runId);

    private StudioAction SendAction() =>
        new(SendLabel, Tab.SendToSkinBuilderCommand, "Puts the maps this run made in the Skin Builder's tray, as one group. The files stay where they are; nothing goes into VaM.", Id: "SendToSkinBuilder");

    private void OnStudioChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(TextureStudioSectionViewModel.Look) or nameof(TextureStudioSectionViewModel.BodySet))
        {
            LookChanged();
            UpdateParts();
            Sync();
        }
        else if (e.PropertyName == nameof(TextureStudioSectionViewModel.IsLoading))
        {
            foreach (var card in Cards)
            {
                if (card.Picker is { } picker)
                    picker.IsLoading = Studio.IsLoading;
            }
        }
    }

    /// <summary>The look (or the folder) changed: the last run isn't about it any more, and the bar goes back to Ready.</summary>
    private void LookChanged()
    {
        if (_outcome == Outcome.None || Tab.IsRunActive || string.Equals(SubjectOf(), _runSubject ?? "", StringComparison.OrdinalIgnoreCase))
            return;
        _outcome = Outcome.None;
        _resultsVersion++;
        Results.Show([]);
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(StudioTabViewModel.IsRunActive):
                if (Tab.IsRunActive)
                {
                    _runSubject = SubjectOf();
                    _outcome = Outcome.None;
                    _clock.Restart();
                    _wasActive = true;
                }
                Sync();
                break;
            case nameof(StudioTabViewModel.JobJson):
                // A failed or stopped run is old news once the job changes; a finished one stays with its results.
                if (_outcome is Outcome.Failed or Outcome.Cancelled)
                    _outcome = Outcome.None;
                LookChanged();
                UpdateParts();
                Sync();
                break;
            case nameof(StudioTabViewModel.Problems) or nameof(StudioTabViewModel.IsRefreshing) or nameof(StudioTabViewModel.CanRunNow):
                UpdateParts();
                Sync();
                break;
            case nameof(StudioTabViewModel.IsRunning) or nameof(StudioTabViewModel.RunStatus) or nameof(StudioTabViewModel.RunFraction)
                or nameof(StudioTabViewModel.IsCancelling) or nameof(StudioTabViewModel.SendNotice) or nameof(StudioTabViewModel.RunFailed):
                Sync();
                break;
        }
    }

    private void OnOutputsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        // Filled one file at a time after the run: Settled looks at all of them once.
        if (!Tab.IsRunActive)
            Sync();
    }

    /// <summary>A whole run is over: say how it went and show what it made.</summary>
    private void Settled()
    {
        if (!_wasActive)
            return;
        _wasActive = false;
        _took = _clock.Elapsed;
        if (!string.Equals(SubjectOf(), _runSubject ?? "", StringComparison.OrdinalIgnoreCase))
            _outcome = Outcome.None;
        else if (Tab.RunFailed)
            _outcome = Outcome.Failed;
        else if (Tab.RunWasCancelled)
            _outcome = Outcome.Cancelled;
        else
            _outcome = RunMadeResults ? Outcome.Done : Outcome.None;
        _ = ShowResultsAsync();
        UpdateParts();
        Sync();
    }

    private async Task ShowResultsAsync()
    {
        var version = ++_resultsVersion;
        if (_outcome != Outcome.Done)
        {
            Results.Show([]);
            return;
        }
        var read = Tab.ResultFiles();
        IReadOnlyList<StudioResultFile> files;
        try
        {
            files = await Studio.Work.Run(read);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or System.Text.Json.JsonException or ArgumentException)
        {
            files = [];
        }
        if (version == _resultsVersion)
        {
            Results.Show(files, ResultsBySkin);
            Sync();
        }
    }

    private void SyncDaz()
    {
        var daz = Tab.DazFiles;
        DazNotice.IsShown = daz.IsChecking || daz.HasMissing;
        if (!DazNotice.IsShown)
            return;
        var open = new StudioAction("Open folder", daz.OpenFolderCommand, daz.DropRoot, Id: "DazFilesOpen");
        var again = new StudioAction("Check again", daz.CheckAgainCommand, "Look for the DAZ files again, after you have copied them in.", Id: "DazFilesCheckAgain");
        if (daz.IsChecking)
        {
            DazNotice.Title = "Looking for the DAZ files…";
            DazNotice.Text = "One moment.";
            DazNotice.Actions = [];
            return;
        }
        var missing = daz.Rows.Where(r => r.IsMissing).Select(r => r.Name).ToList();
        DazNotice.Title = daz.Heading;
        DazNotice.Text = $"{DazFilesViewModel.Why} Missing: {string.Join(", ", missing)}.";
        DazNotice.Actions = [open, again];
    }

    /// <summary>Puts the bar, the cards and the buttons in the state of the tab. Cheap: it is called as often as the tab changes.</summary>
    protected void Sync()
    {
        var bar = ActionBar;
        var label = _runLabel();
        if (bar.Run.Label != label)
            bar.Run = RunAction();
        var running = Tab.IsRunActive || Tab.IsRunning;
        foreach (var card in Cards)
            card.IsLocked = running;
        var send = Tab.CanSendToSkinBuilder && _outcome == Outcome.Done;
        if (send != (bar.Next is not null))
            bar.Next = send ? SendAction() : null;
        var runAgain = _runAgainLabel is null ? null : new StudioAction(_runAgainLabel, Tab.RunCommand, _runTip, Id: _runId);
        if (bar.RunAgain?.Label != runAgain?.Label)
            bar.RunAgain = runAgain;
        var extra = ExtraActions;
        if (!bar.Extra.SequenceEqual(extra))
            bar.Extra = extra;
        var folder = new StudioAction("Open folder", Tab.OpenFolderCommand, "Opens the folder the last run wrote to.", Id: "OpenRunFolder");
        if (bar.AfterRun.Count != 1)
            bar.AfterRun = [folder];

        if (running)
        {
            if (Tab.IsCancelling)
                bar.ShowCancelling();
            else
                bar.ShowRunning("Working…", Tab.RunFraction, StepText(Tab.RunStatus));
            return;
        }
        switch (_outcome)
        {
            case Outcome.Done:
                var count = Tab.RunOutputs.Count;
                var problem = Tab.RunStatus is { } s && (s.Contains("not built", StringComparison.OrdinalIgnoreCase) || s.Contains("failed", StringComparison.OrdinalIgnoreCase)) ? s : null;
                bar.ShowDone($"Done in {Seconds(_took)}. {DoneText(count)}", Tab.SendNotice ?? problem ?? (send ? "Nothing is in VaM yet. The Skin Builder turns the parts into a skin preset." : "This run made no maps to send. Your original files are unchanged."));
                return;
            case Outcome.Failed:
                var said = Tab.RunStatus ?? "The run failed.";
                var first = FirstSentence(said);
                bar.ShowFailed(first + " Your files are unchanged.", technical: first.Length < said.Trim().Length ? said : null);
                return;
            case Outcome.Cancelled:
                bar.ShowCancelled();
                return;
        }
        if (Tab.IsRefreshing || (Tab.Job is null && !Tab.HasProblems))
        {
            bar.ShowWaiting("Checking the maps. The button is back in a moment.", "Getting ready…");
            return;
        }
        if (Tab.HasProblems || Tab.Job is null)
        {
            bar.ShowBlocked(Tab.Problems.Count > 0 ? Tab.Problems : [NothingChosenText]);
            return;
        }
        if (!Tab.CanRunNow)
        {
            bar.ShowWaiting("Another Texture Studio job is running. This one can start when it is done.", "Waiting for the other job");
            return;
        }
        var (status, detail) = ReadyText();
        bar.ShowReady(status, detail);
    }

    private static string Seconds(TimeSpan time) =>
        time.TotalSeconds < 1 ? "under a second" : time.TotalSeconds < 100 ? string.Create(CultureInfo.InvariantCulture, $"{Math.Round(time.TotalSeconds)} s")
        : string.Create(CultureInfo.InvariantCulture, $"{Math.Round(time.TotalMinutes, 1)} min");

    /// <summary>"Running body-swap: Matching tone" is shown as the step alone.</summary>
    private static string? StepText(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return null;
        var at = status.IndexOf(": ", StringComparison.Ordinal);
        return status.StartsWith("Running", StringComparison.Ordinal) && at > 0 ? status[(at + 2)..] : status;
    }
}
