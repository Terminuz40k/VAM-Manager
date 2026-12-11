using System.IO;
using System.Text.Json;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Index;
using VarManager.Core.Settings;
using VarManager.Core.Strip;
using VarManager.Core.User;

namespace VarManager.App.Sections;

/// <summary>
/// What stripping needs from the app: read a package, plan a strip, stage it, and the current
/// settings (D11-2); the strip log and redoing a strip on a new version (D11-3).
/// </summary>
public sealed record StripActions(
    Func<IndexRecord, Task<IReadOnlyList<StripCandidate>>> Analyze,
    Func<IndexRecord, IReadOnlyList<StripCandidate>, IReadOnlyList<string>, Task<StripPlan>> Plan,
    Func<StripPlan, string> Stage,
    Func<StripSettings> Settings)
{
    /// <summary>The strip in place on a version; null when it isn't stripped.</summary>
    public Func<IndexRecord, StripRecord?> Active { get; init; } = _ => null;

    /// <summary>The offer to redo an earlier version's strip on this one; null when there is none.</summary>
    public Func<IndexRecord, RedoOffer?> RedoFor { get; init; } = _ => null;

    /// <summary>Every installed version an earlier strip can be redone on.</summary>
    public Func<PackageIndex, IReadOnlyList<RedoOffer>> RedoOffers { get; init; } = _ => [];

    /// <summary>Stages redoing the offers; returns what happened.</summary>
    public Func<IReadOnlyList<RedoOffer>, Task<string>>? StageRedo { get; init; }
}

/// <summary>
/// The strip record in the detail pane (D11-3): what was stripped from this version and when (with
/// Restore original next to it), or the offer to strip a new version the way an earlier one was.
/// </summary>
public sealed class StripHistoryViewModel : ObservableObject
{
    private readonly RedoOffer? _redo;
    private readonly Func<IReadOnlyList<RedoOffer>, Task<string>>? _stageRedo;
    private string? _status;
    private bool _isStaging;

    public StripHistoryViewModel(StripRecord? active, RedoOffer? redo, Func<IReadOnlyList<RedoOffer>, Task<string>>? stageRedo)
    {
        Active = active;
        _redo = redo;
        _stageRedo = stageRedo;
        RedoCommand = new RelayCommand(() => _ = RedoAsync(), () => _redo is not null && _stageRedo is not null && !_isStaging);
    }

    public StripRecord? Active { get; }

    public bool IsStripped => Active is not null;

    /// <summary>The pane header: "Changed" for a preload morphs change only (D18-3), else "Stripped".</summary>
    public string HeaderText => Active is not null && Core.Morphs.PreloadPlanner.IsPreloadOnly(Active) ? "Changed" : "Stripped";

    /// <summary>
    /// "Stripped 04-11-2026 22:10 · 2 dependencies removed from meta.json", or with flagged code
    /// (U1-5) "… · 3 plugin files removed", or with a preload change (D18-3) "… · preload morphs turned off in meta.json".
    /// </summary>
    public string? StrippedText
    {
        get
        {
            if (Active is null)
                return null;
            var parts = new List<string> { $"{HeaderText} {Active.StrippedAt.LocalDateTime:g}" };
            if (Active.Dependencies.Count > 0 || (RemovedCode.Count == 0 && Active.PreloadMorphs is null))
                parts.Add($"{(Active.Dependencies.Count == 1 ? "1 dependency" : $"{Active.Dependencies.Count:N0} dependencies")} removed from meta.json");
            if (RemovedCode.Count > 0)
                parts.Add($"{(RemovedCode.Count == 1 ? "1 plugin file" : $"{RemovedCode.Count:N0} plugin files")} removed (flagged code)");
            if (Active.PreloadMorphs is { } preload)
                parts.Add($"preload morphs turned {(string.Equals(preload, "true", StringComparison.OrdinalIgnoreCase) ? "on" : "off")} in meta.json");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Each removed dependency, with the meta.json block in its tooltip.</summary>
    public IReadOnlyList<StrippedDependency> Removed => Active?.Dependencies ?? [];

    /// <summary>The plugin files Strip flagged code removed (U1-5); empty for a dependency strip.</summary>
    public IReadOnlyList<string> RemovedCode => Active?.CodeFiles ?? [];

    public bool HasRemovedCode => RemovedCode.Count > 0;

    /// <summary>"The archive keeps the original: Archive\Kestrel\Kestrel.Hana.1.var".</summary>
    public string? OriginalText => Active is null ? null : $"The archive keeps the original: {Active.ArchiveCopy}";

    public bool HasRedo => _redo is not null;

    /// <summary>"Version 1 was stripped of Gale.Bob.3, Moss.Skin.2 on 04-11-2026. This version has them too."</summary>
    public string? RedoText => _redo switch
    {
        null => null,
        { From.EndedByDisable: true } when string.Equals(_redo.From.FullName, _redo.Package.FullName, StringComparison.OrdinalIgnoreCase) =>
            $"This version was stripped of {_redo.What} on {_redo.From.StrippedAt.LocalDateTime:d}, before it was disabled. Enabling it put the original back.",
        _ => $"Version {VersionOf(_redo.From.FullName)} was stripped of {_redo.What} on {_redo.From.StrippedAt.LocalDateTime:d}. This version has {(_redo.Dependencies.Count == 1 && !_redo.Code ? "it" : "them")} too.",
    };

    public ICommand RedoCommand { get; }

    public string? Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    private async Task RedoAsync()
    {
        if (_redo is null || _stageRedo is null)
            return;
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            Status = await _stageRedo([_redo]);
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    private static int VersionOf(string fullName) =>
        VarManager.Core.Shared.PackageName.TryParseFullName(fullName, out var name, out _) ? name.Version : 0;
}

/// <summary>
/// "Strip dependencies" in the detail pane (D11-2): every top-level dependency to tick, missing ones
/// ticked by default (plugin-only ones kept if Settings say so), what the package uses of each, the
/// new meta.json, the warnings, and staging the strip in the pending queue.
/// </summary>
public sealed class StripPanelViewModel : ObservableObject
{
    private readonly IndexRecord _record;
    private readonly StripActions _actions;
    private IReadOnlyList<StripRowViewModel> _rows = [];
    private IReadOnlyList<string> _warnings = [];
    private StripPlan? _plan;
    private string? _problem;
    private string? _status;
    private bool _isOpen;
    private bool _isLoading;
    private bool _isStaging;
    private int _planVersion;

    public StripPanelViewModel(IndexRecord record, StripActions actions)
    {
        _record = record;
        _actions = actions;
        OpenCommand = new RelayCommand(() => _ = OpenAsync(), () => !_isOpen);
        CloseCommand = new RelayCommand(() => IsOpen = false);
        StageCommand = new RelayCommand(Stage, () => !_isStaging && _plan is { CanStage: true });
    }

    public ICommand OpenCommand { get; }

    public ICommand CloseCommand { get; }

    public ICommand StageCommand { get; }

    public bool IsOpen
    {
        get => _isOpen;
        private set
        {
            if (SetProperty(ref _isOpen, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    public IReadOnlyList<StripRowViewModel> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    public IReadOnlyList<string> Warnings
    {
        get => _warnings;
        private set
        {
            if (SetProperty(ref _warnings, value))
                OnPropertyChanged(nameof(HasWarnings));
        }
    }

    public bool HasWarnings => _warnings.Count > 0;

    /// <summary>Why the strip can't be staged as ticked; null when it can.</summary>
    public string? Problem
    {
        get => _problem;
        private set => SetProperty(ref _problem, value);
    }

    /// <summary>meta.json as it will be after the strip.</summary>
    public string? NewMeta => _plan?.NewMeta;

    public bool HasNewMeta => NewMeta is not null;

    /// <summary>What staging did, or why the package couldn't be read.</summary>
    public string? Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>"Strip 2 dependencies".</summary>
    public string StageText
    {
        get
        {
            var ticked = _rows.Count(r => r.IsChecked);
            return ticked == 1 ? "Strip 1 dependency" : $"Strip {ticked:N0} dependencies";
        }
    }

    public async Task OpenAsync()
    {
        IsOpen = true;
        IsLoading = true;
        Status = null;
        try
        {
            var candidates = await _actions.Analyze(_record);
            var settings = _actions.Settings();
            Rows = candidates.Select(c => new StripRowViewModel(c, StripRules.TickedByDefault(c, settings), StripRules.KeptAsPlugin(c, settings), Ticked)).ToList();
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            Rows = [];
            Status = $"The package couldn't be read: {ex.Message}";
        }
        finally
        {
            IsLoading = false;
        }
        await PlanAsync();
    }

    private void Ticked()
    {
        OnPropertyChanged(nameof(StageText));
        _ = PlanAsync();
    }

    private async Task PlanAsync()
    {
        var version = ++_planVersion;
        var ticked = _rows.Where(r => r.IsChecked).Select(r => r.Name).ToList();
        var plan = _rows.Count == 0 ? null : await _actions.Plan(_record, _rows.Select(r => r.Candidate).ToList(), ticked);
        if (version != _planVersion)
            return;
        _plan = plan;
        Warnings = plan?.Warnings ?? [];
        Problem = plan?.Problem;
        OnPropertyChanged(nameof(NewMeta));
        OnPropertyChanged(nameof(HasNewMeta));
        OnPropertyChanged(nameof(StageText));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void Stage()
    {
        if (_plan is not { CanStage: true } plan)
            return;
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            Status = _actions.Stage(plan);
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }
}

/// <summary>One dependency in the strip panel: its tick and what is known about it.</summary>
public sealed class StripRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private bool _isChecked;

    public StripRowViewModel(StripCandidate candidate, bool isChecked, bool keptAsPlugin, Action changed)
    {
        Candidate = candidate;
        _isChecked = isChecked;
        KeptAsPlugin = keptAsPlugin;
        _changed = changed;
    }

    public StripCandidate Candidate { get; }

    public string Name => Candidate.Name;

    public bool IsMissing => Candidate.Missing;

    public bool KeptAsPlugin { get; }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
                _changed();
        }
    }

    /// <summary>"Missing · used by the character (2 files) · with 1 nested, 1 missing".</summary>
    public string Detail
    {
        get
        {
            var parts = new List<string> { Candidate.Missing ? "Missing" : "Installed" };
            var files = Candidate.Uses.Select(u => u.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var count = files == 1 ? "1 file" : $"{files:N0} files";
            if (!Candidate.Used)
                parts.Add("not used by the package");
            else if (Candidate.OnlyPlugins)
                parts.Add(KeptAsPlugin ? $"plugin ({count}), kept by Settings" : $"plugin ({count})");
            else if (Candidate.UsedByCharacter)
                parts.Add($"used by the character ({count})");
            else
                parts.Add($"used by the scene ({count})");
            if (Candidate.Nested.Count > 0)
                parts.Add(Candidate.MissingNested > 0 ? $"with {Candidate.Nested.Count:N0} nested, {Candidate.MissingNested:N0} missing" : $"with {Candidate.Nested.Count:N0} nested");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>Every file used from it, for the tooltip.</summary>
    public string? UsesToolTip => Candidate.Used
        ? string.Join("\n", Candidate.Uses.Select(u => $"{u.Path}  ({u.Entry})").Take(20)) + (Candidate.Uses.Count > 20 ? $"\n… and {Candidate.Uses.Count - 20:N0} more" : "")
        : null;
}
