using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Builder;
using VarManager.Core.Index;

namespace VarManager.App.Sections;

/// <summary>
/// The Package Builder's build (D17-4): the Build button, the confirmation when the check finds problems,
/// where the last build is (in Pending, in AddonPackages, gone), which included files changed since it, and
/// the cleanup of the loose originals once the package is installed. Every file change goes through Pending.
/// </summary>
public sealed partial class PackageProjectEditorViewModel
{
    /// <summary>The tabs of the files card: Files, Check before building, Build.</summary>
    public const int BuildTab = 2;

    private readonly PackageBuildService? _builds;
    private readonly Func<IEnumerable<IndexRecord>> _records;
    private bool _isBuilding;
    private bool _confirmingBuild;
    private string _buildMessage = "";
    private bool _buildMessageIsError;
    private int? _nextVersion;
    private BuildStatus? _buildStatus;
    private bool _isLookingForChanges;
    private string _changesSummary = "";
    private bool _isPlanningCleanup;
    private LooseCleanupViewModel? _cleanup;
    private int _selectedTab;
    private int _infoRun;
    private int _statusRun;
    private int _changesRun;
    /// <summary>The message says a build waits in Pending; cleared once it doesn't.</summary>
    private bool _messageIsStagedBuild;

    /// <summary>Builds the next version and stages it into AddonPackages through Pending.</summary>
    public ICommand BuildCommand { get; private set; } = null!;

    /// <summary>Builds although the check found problems; they are written to meta.json, as VaM does.</summary>
    public ICommand BuildAnywayCommand { get; private set; } = null!;

    public ICommand CancelBuildCommand { get; private set; } = null!;

    /// <summary>Compares the included files with the last build again.</summary>
    public ICommand LookForChangesCommand { get; private set; } = null!;

    /// <summary>Works out which loose originals the installed package holds, for the cleanup card.</summary>
    public ICommand CleanUpCommand { get; private set; } = null!;

    /// <summary>The files card's tab; Build switches to <see cref="BuildTab"/> to show what happened.</summary>
    public int SelectedTab
    {
        get => _selectedTab;
        set => SetProperty(ref _selectedTab, value);
    }

    public bool HasBuilder => _builds is not null;

    public bool IsBuilding
    {
        get => _isBuilding;
        private set
        {
            if (SetProperty(ref _isBuilding, value))
                BuildStateChanged();
        }
    }

    /// <summary>
    /// Whether Build can run: a builder, a VaM folder, valid names, something included, a licence the builder
    /// can write, and no build running.
    /// </summary>
    public bool CanBuild => BuildHint is null && !_isBuilding;

    /// <summary>Why Build can't run now; null when it can.</summary>
    public string? BuildHint =>
        _builds is null ? "Building isn't available here."
        : VamRoot is null ? "Set the VaM folder in Settings to build."
        : !NamesAreValid ? "Fill in a valid creator and package name to build."
        : _project.Folders.Count == 0 && _project.Files.Count == 0 ? "Tick the files to build first."
        : _project.License == "PC EA" ? "PC EA needs an end date and a following licence, which the builder doesn't offer yet. Choose another licence to build."
        : null;

    public string BuildToolTip => BuildHint ?? $"Build {_project.Creator}.{_project.PackageName}.{NextVersion}.var and put it in Pending. Apply there puts it in AddonPackages; nothing is overwritten.";

    /// <summary>The check found problems: the card asks "Build anyway?".</summary>
    public bool ConfirmingBuild
    {
        get => _confirmingBuild;
        private set
        {
            if (SetProperty(ref _confirmingBuild, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The problems the confirmation lists, in VaM's words with the reference.</summary>
    public ObservableCollection<string> BuildProblems { get; } = [];

    public string ConfirmBuildText => BuildProblems.Count == 1
        ? "The check found 1 problem. Build anyway? It is written to the package's meta.json, as VaM does."
        : $"The check found {BuildProblems.Count:N0} problems. Build anyway? They are written to the package's meta.json, as VaM does.";

    /// <summary>What the last Build, cleanup or plan did, or why it couldn't.</summary>
    public string BuildMessage
    {
        get => _buildMessage;
        private set
        {
            if (SetProperty(ref _buildMessage, value))
                OnPropertyChanged(nameof(HasBuildMessage));
        }
    }

    public bool HasBuildMessage => _buildMessage.Length > 0;

    public bool BuildMessageIsError
    {
        get => _buildMessageIsError;
        private set => SetProperty(ref _buildMessageIsError, value);
    }

    /// <summary>The version the next build gets; the project's last build plus one until the folders have been looked at.</summary>
    public int NextVersion => _nextVersion ?? (_project.LastBuildVersion ?? 0) + 1;

    public bool HasLastBuild => _project.LastBuild is not null;

    /// <summary>"Version 3, built 10 Dec 2026 14:02 · 12 files · 1.2 MB".</summary>
    public string LastBuildDetail => _project.LastBuild is { } last
        ? $"Version {last.Version}, built {last.Built.LocalDateTime.ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture)} · {Files(last.Files.Count)} · {Size(last.Size)}"
        : "Not built yet.";

    /// <summary>"In AddonPackages", "Waiting in Pending …", or "Not in AddonPackages …".</summary>
    public string LastBuildState => _buildStatus?.State switch
    {
        BuildStates.Installed => "In AddonPackages.",
        BuildStates.Pending => "Waiting in Pending: Apply there puts it in AddonPackages.",
        BuildStates.Gone => "Not in AddonPackages: it was removed from Pending, or moved since.",
        _ => "",
    };

    public bool IsInstalled => _buildStatus?.State == BuildStates.Installed;

    /// <summary>Files changed, added or removed since the last build.</summary>
    public ObservableCollection<BuildChangeViewModel> Changes { get; } = [];

    public bool HasChanges => Changes.Count > 0;

    /// <summary>"Since version 3: 2 changed, 1 added" or "No changes since version 3".</summary>
    public string ChangesSummary
    {
        get => _changesSummary;
        private set => SetProperty(ref _changesSummary, value);
    }

    public bool IsLookingForChanges
    {
        get => _isLookingForChanges;
        private set
        {
            if (SetProperty(ref _isLookingForChanges, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Cleanup is offered once the last build is in AddonPackages.</summary>
    public bool CanCleanUp => _builds is not null && VamRoot is not null && IsInstalled && !_isPlanningCleanup && _cleanup is null && !_isBuilding;

    public string CleanUpToolTip => IsInstalled
        ? "Find the files in Custom and Saves that the package holds, to move them to the archive, so VaM doesn't see them twice. You review the list first; nothing moves until you Apply in Pending."
        : "Offered once the package is in AddonPackages (Apply the build in Pending first).";

    /// <summary>The cleanup card: the loose originals found and what happens to each; null when not shown.</summary>
    public LooseCleanupViewModel? Cleanup
    {
        get => _cleanup;
        private set
        {
            if (SetProperty(ref _cleanup, value))
            {
                OnPropertyChanged(nameof(HasCleanup));
                BuildStateChanged();
            }
        }
    }

    public bool HasCleanup => _cleanup is not null;

    private void CancelBuild()
    {
        ConfirmingBuild = false;
        BuildProblems.Clear();
        ShowBuildMessage("Not built.", isError: false);
    }

    private async Task BuildAsync(bool allowProblems)
    {
        if (_builds is null || VamRoot is not { } root || (!allowProblems && !CanBuild) || (allowProblems && (BuildHint is not null || _isBuilding)))
            return;
        Flush();
        ConfirmingBuild = false;
        SelectedTab = BuildTab;
        BuildCatalogue catalogue;
        BuildContext context;
        try
        {
            catalogue = _catalogue?.Invoke() ?? BuildCatalogue.Empty;
            context = _builds.Context(_records());
        }
        catch (InvalidOperationException)
        {
            ShowBuildMessage("The library is being refreshed. Build again when it's done.", isError: true);
            return;
        }
        var snapshot = Snapshot();
        IsBuilding = true;
        ShowBuildMessage("Building…", isError: false);
        BuildOutcome outcome;
        try
        {
            outcome = await Task.Run(() => _builds.Build(snapshot, root, catalogue, context, allowProblems));
        }
        catch (Exception ex)
        {
            ShowBuildMessage($"The package couldn't be built: {ex.Message}", isError: true);
            return;
        }
        finally
        {
            IsBuilding = false;
        }

        if (outcome.NeedsConfirmation)
        {
            BuildProblems.Clear();
            foreach (var problem in outcome.Problems)
                BuildProblems.Add(problem.Kind == BuildIssueKinds.Unreadable ? $"{problem.Reference}: {problem.Message}" : $"{problem.Reference} · {problem.Message}");
            OnPropertyChanged(nameof(ConfirmBuildText));
            ShowBuildMessage("", isError: false);
            ConfirmingBuild = true;
            return;
        }
        if (!outcome.Built)
        {
            ShowBuildMessage(outcome.Error ?? "The package couldn't be built.", isError: true);
            return;
        }
        if (_builds.Stage(_project, outcome) is { } error)
        {
            ShowBuildMessage(error, isError: true);
            return;
        }
        BuildProblems.Clear();
        _save(_project);
        _changed?.Invoke();
        var name = Path.GetFileName(outcome.OutputPath!);
        var message = $"Built and checked {name}. It waits in Pending: Apply there puts it in AddonPackages.";
        if (outcome.Warnings.Count > 0)
            message += "\n" + string.Join("\n", outcome.Warnings);
        ShowBuildMessage(message, isError: false);
        _messageIsStagedBuild = true;
        _nextVersion = null;
        await Task.WhenAll(RefreshBuildStatusAsync(), RefreshBuildInfoAsync());
    }

    private PackageProject Snapshot() => new()
    {
        Id = _project.Id,
        Creator = _project.Creator,
        PackageName = _project.PackageName,
        License = _project.License,
        Description = _project.Description,
        Credits = _project.Credits,
        Instructions = _project.Instructions,
        PromotionalLink = _project.PromotionalLink,
        Folders = [.. _project.Folders],
        Files = [.. _project.Files],
        Excluded = [.. _project.Excluded],
        StandardReferenceOption = _project.StandardReferenceOption,
        ScriptReferenceOption = _project.ScriptReferenceOption,
        ReferenceFixes = new Dictionary<string, string>(_project.ReferenceFixes),
        LastBuildVersion = _project.LastBuildVersion,
        LastBuilt = _project.LastBuilt,
        Builds = [.. _project.Builds],
    };

    /// <summary>Works out where the last build is now (<see cref="RefreshBuildStatusAsync"/>).</summary>
    public void RefreshBuildStatus() => LastWork = RefreshBuildStatusAsync();

    /// <summary>
    /// Where the last build is now: a file check, and the package's SHA-256 the first time it is seen (off the
    /// UI thread). A newer call wins over a slower earlier one.
    /// </summary>
    private async Task RefreshBuildStatusAsync()
    {
        var run = ++_statusRun;
        BuildStatus? status = null;
        if (_builds is { } builds && _project.LastBuild is { } last)
        {
            try
            {
                var context = builds.Context(_records());
                status = await Task.Run(() => builds.StatusOf(last, context));
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                status = null;
            }
        }
        if (run != _statusRun)
            return;
        _buildStatus = status;
        OnPropertyChanged(nameof(HasLastBuild));
        OnPropertyChanged(nameof(LastBuildDetail));
        OnPropertyChanged(nameof(LastBuildState));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(LastBuildText));
        OnPropertyChanged(nameof(CleanUpToolTip));
        if (!IsInstalled && _cleanup is not null)
            Cleanup = null;
        if (_messageIsStagedBuild && _buildStatus?.State != BuildStates.Pending)
            ShowBuildMessage("", isError: false);
        BuildStateChanged();
    }

    /// <summary>The next version and the changes since the last build, worked out off the UI thread.</summary>
    private async Task RefreshBuildInfoAsync()
    {
        if (_builds is null || VamRoot is not { } root)
            return;
        var run = ++_infoRun;
        BuildContext context;
        try
        {
            context = _builds.Context(_records());
        }
        catch (InvalidOperationException)
        {
            return; // the index is being refreshed; LibraryChanged comes after it
        }
        var snapshot = Snapshot();
        try
        {
            var next = NamesAreValid ? await Task.Run(() => _builds.NextVersion(snapshot, context)) : (int?)null;
            if (run != _infoRun)
                return;
            _nextVersion = next;
            OnPropertyChanged(nameof(NextVersion));
            OnPropertyChanged(nameof(FullNameText));
            OnPropertyChanged(nameof(BuildToolTip));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The last build's number plus one stands.
        }
        if (run == _infoRun)
            await ChangesAsync();
    }

    /// <summary>
    /// Compares the included files with the newest build that is installed or in Pending (<see cref="PackageBuildService.Baseline"/>),
    /// off the UI thread. Only the newest call shows its result: a slower earlier one is dropped.
    /// </summary>
    private async Task ChangesAsync()
    {
        var run = ++_changesRun;
        if (_builds is not { } builds || VamRoot is not { } root || _project.LastBuild is not { } last)
        {
            Changes.Clear();
            OnPropertyChanged(nameof(HasChanges));
            ChangesSummary = "";
            IsLookingForChanges = false;
            return;
        }
        IsLookingForChanges = true;
        ChangesSummary = "Looking for changes…";
        var snapshot = Snapshot();
        BuildContext context;
        try
        {
            context = builds.Context(_records());
        }
        catch (InvalidOperationException)
        {
            context = BuildContext.Empty; // the index is being refreshed: the top of AddonPackages and Pending still count
        }
        try
        {
            var (baseline, changes) = await Task.Run(() =>
            {
                var b = builds.Baseline(snapshot, context) ?? last;
                return (b, builds.Changes(snapshot, b, root));
            });
            if (run != _changesRun)
                return;
            Changes.Clear();
            foreach (var change in changes)
                Changes.Add(new BuildChangeViewModel(change));
            OnPropertyChanged(nameof(HasChanges));
            ChangesSummary = SummarizeChanges(baseline.Version, changes, installedOlder: !ReferenceEquals(baseline, last));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (run == _changesRun)
                ChangesSummary = $"The files couldn't be compared with the last build: {ex.Message}";
        }
        finally
        {
            if (run == _changesRun)
                IsLookingForChanges = false;
        }
    }

    /// <param name="installedOlder">The comparison is with an older build than the last, because the last isn't installed.</param>
    private static string SummarizeChanges(int version, IReadOnlyList<BuildFileChange> changes, bool installedOlder = false)
    {
        if (installedOlder)
            return changes.Count == 0
                ? $"No changes since version {version}, the newest build installed or waiting in Pending."
                : $"Since version {version}, the newest build installed or waiting in Pending: {Counts(changes)}. Build again for a new version.";
        if (changes.Count == 0)
            return $"No changes since version {version}: a build now holds the same files.";
        return $"Since version {version}: {Counts(changes)}. Build again for version {version + 1} or later.";
    }

    private static string Counts(IReadOnlyList<BuildFileChange> changes)
    {
        var parts = new List<string>();
        void Part(string kind, string word)
        {
            var n = changes.Count(c => c.Kind == kind);
            if (n > 0)
                parts.Add($"{n:N0} {word}");
        }
        Part(BuildChangeKinds.Changed, "changed");
        Part(BuildChangeKinds.Added, "added");
        Part(BuildChangeKinds.Removed, "removed");
        return string.Join(", ", parts);
    }

    private async Task PlanCleanupAsync()
    {
        if (!CanCleanUp || _project.LastBuild is not { } last || _buildStatus?.Path is not { } package || VamRoot is not { } root)
            return;
        _isPlanningCleanup = true;
        BuildStateChanged();
        ShowBuildMessage("Comparing the loose files with the package…", isError: false);
        var snapshot = Snapshot();
        LooseCleanupPlan plan;
        try
        {
            plan = await Task.Run(() => _builds!.PlanCleanup(snapshot, last, package, root));
        }
        catch (Exception ex)
        {
            ShowBuildMessage($"The loose files couldn't be compared with the package: {ex.Message}", isError: true);
            return;
        }
        finally
        {
            _isPlanningCleanup = false;
            BuildStateChanged();
        }
        if (plan.Error is { } error)
        {
            ShowBuildMessage(error, isError: true);
            return;
        }
        ShowBuildMessage("", isError: false);
        Cleanup = new LooseCleanupViewModel(this, plan);
    }

    internal void StageCleanup(LooseCleanupViewModel cleanup)
    {
        if (_builds is null || !ReferenceEquals(cleanup, _cleanup))
            return;
        var staged = _builds.StageCleanup(cleanup.Plan, cleanup.IncludeRewritten);
        Cleanup = null;
        ShowBuildMessage(staged == 0
            ? "Nothing new was put in Pending: those files are queued already."
            : $"{Files(staged)} put in Pending to move to the archive. Nothing moves until you Apply there.", isError: false);
    }

    internal void CancelCleanup() => Cleanup = null;

    private void ShowBuildMessage(string message, bool isError)
    {
        _messageIsStagedBuild = false;
        BuildMessageIsError = isError;
        BuildMessage = message;
    }

    /// <summary>The names changed: the next version is that of another package now.</summary>
    private void NamesChanged()
    {
        _nextVersion = null;
        OnPropertyChanged(nameof(NextVersion));
        BuildStateChanged();
        LastWork = RefreshBuildInfoAsync();
    }

    private void BuildStateChanged()
    {
        OnPropertyChanged(nameof(CanBuild));
        OnPropertyChanged(nameof(BuildHint));
        OnPropertyChanged(nameof(BuildToolTip));
        OnPropertyChanged(nameof(CanCleanUp));
        RelayCommand.RaiseCanExecuteChanged();
    }

    internal static string Files(int n) => n == 1 ? "1 file" : $"{n:N0} files";

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
        _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
    };
}

/// <summary>A file that differs from the last build.</summary>
public sealed class BuildChangeViewModel(BuildFileChange change)
{
    public string Path { get; } = change.Path;

    public string Kind { get; } = change.Kind;

    /// <summary>"Changed", "Added" or "Removed".</summary>
    public string KindText => Kind switch
    {
        BuildChangeKinds.Changed => "Changed",
        BuildChangeKinds.Added => "Added",
        _ => "Removed",
    };

    public string Name => Path[(Path.LastIndexOf('/') + 1)..];

    public string Folder => Path.LastIndexOf('/') is var slash and > 0 ? Path[..slash] : "";
}

/// <summary>
/// The cleanup card (D17-4): the loose files in Custom and Saves that the installed package holds, each with
/// what happens to it, and the choice to include the scenes and presets the package holds rewritten.
/// </summary>
public sealed class LooseCleanupViewModel : ObservableObject
{
    private readonly PackageProjectEditorViewModel _owner;
    private bool _includeRewritten;

    public LooseCleanupViewModel(PackageProjectEditorViewModel owner, LooseCleanupPlan plan)
    {
        _owner = owner;
        Plan = plan;
        StageCommand = new RelayCommand(() => _owner.StageCleanup(this), () => SelectedCount > 0);
        CancelCommand = new RelayCommand(_owner.CancelCleanup);
        Refresh();
    }

    public LooseCleanupPlan Plan { get; }

    public ICommand StageCommand { get; }

    public ICommand CancelCommand { get; }

    public ObservableCollection<LooseCleanupItemViewModel> Items { get; } = [];

    public bool HasItems => Plan.Items.Any(i => i.Kind != LooseCleanupKinds.Missing);

    public int RewrittenCount => Plan.Count(LooseCleanupKinds.Rewritten);

    public bool HasRewritten => RewrittenCount > 0;

    /// <summary>Also archive the files the package holds with rewritten references (unchanged since the build).</summary>
    public bool IncludeRewritten
    {
        get => _includeRewritten;
        set
        {
            if (SetProperty(ref _includeRewritten, value))
                Refresh();
        }
    }

    public string IncludeRewrittenText => RewrittenCount == 1
        ? "Also archive the 1 scene or preset the package holds with its references rewritten (unchanged since the build)"
        : $"Also archive the {RewrittenCount:N0} scenes and presets the package holds with their references rewritten (unchanged since the build)";

    public int SelectedCount { get; private set; }

    public string Title => $"Clean up the loose originals of {Plan.PackageName}";

    /// <summary>"Archive 12 files".</summary>
    public string StageText => SelectedCount == 1 ? "Archive 1 file" : $"Archive {SelectedCount:N0} files";

    public string Summary { get; private set; } = "";

    /// <summary>Only the package's own loose files are checked: other loose scenes may use these files too.</summary>
    public string OutsideUsesText =>
        "Only this package's own loose files are checked. Other loose scenes and presets outside this package that use these files will lose them; they can use the package instead.";

    /// <summary>Where they go: the creator's archive folder, under _loose.</summary>
    public string DestinationText
    {
        get
        {
            var first = Plan.Items.FirstOrDefault(i => i.Destination is not null);
            if (first?.Destination is not { } destination)
                return "";
            var folder = destination[..^(first.Path.Length + 1)];
            return $"They move to {folder}, keeping their paths. To update the package later, copy them back from there first.";
        }
    }

    private void Refresh()
    {
        var selection = LooseCleanup.Choose(Plan, _includeRewritten);
        var selected = selection.Archive.Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var kept = selection.Kept.ToDictionary(k => k.Item.Path, StringComparer.OrdinalIgnoreCase);
        SelectedCount = selected.Count;
        Items.Clear();
        foreach (var item in Plan.Items.Where(i => i.Kind != LooseCleanupKinds.Missing))
            Items.Add(new LooseCleanupItemViewModel(item, selected.Contains(item.Path), kept.GetValueOrDefault(item.Path)));
        var left = Plan.Items.Count(i => i.Kind != LooseCleanupKinds.Missing) - SelectedCount;
        var gone = Plan.Count(LooseCleanupKinds.Missing);
        var parts = new List<string> { $"{PackageProjectEditorViewModel.Files(SelectedCount)} to archive" };
        if (left > 0)
            parts.Add($"{left:N0} left in place");
        if (gone > 0)
            parts.Add($"{gone:N0} no longer loose");
        Summary = HasItems
            ? string.Join(" · ", parts) + ". Only files that are inside the package and identical to its copy are archived."
            : "None of the package's files are loose in Custom or Saves any more.";
        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(StageText));
        OnPropertyChanged(nameof(Summary));
        RelayCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>One loose file in the cleanup card.</summary>
/// <param name="kept">Set when an archivable file stays: a loose file that stays uses it, or it goes with one.</param>
public sealed class LooseCleanupItemViewModel(LooseCleanupItem item, bool selected, LooseCleanupKept? kept = null)
{
    public LooseCleanupItem Item { get; } = item;

    public string Path => Item.Path;

    public bool IsSelected { get; } = selected;

    public LooseCleanupKept? Kept { get; } = kept;

    /// <summary>"Archive", "Already archived", "Kept: rewritten in the package", "Kept: changed since the build", ...</summary>
    public string Action => IsSelected
        ? Item.AlreadyArchived ? "Already archived: removed here" : "Archive"
        : Kept?.UsedBy is not null ? "Kept: a loose file that stays uses it"
        : Kept is not null ? "Kept: goes with a file that stays"
        : Item.Kind switch
        {
            LooseCleanupKinds.Rewritten => "Kept: rewritten in the package",
            LooseCleanupKinds.Different => "Kept: changed since the build",
            LooseCleanupKinds.Blocked => "Kept: another file in the archive",
            _ => "Kept: goes with a file that stays",
        };

    public string ToolTip => (Item.Reason ?? Kept?.Reason) is { } reason ?$"{Path}\n{reason}" : Item.Destination is { } d && IsSelected ? $"{Path}\n→ {d}" : Path;
}
