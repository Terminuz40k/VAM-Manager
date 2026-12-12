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

    public const int FilesTab = 0;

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
    /// <summary>The message says files were put in Pending; out of date once the library was read again after Apply.</summary>
    private bool _messageIsStagedFiles;
    private bool _confirmingMissing;
    /// <summary>The missing files the user was asked about; building without them passes them on (D17-6).</summary>
    private IReadOnlyList<string> _leaveOut = [];
    /// <summary>The files put back and then removed whose archived copy the user chose for this build (D17-6).</summary>
    private IReadOnlyList<string> _useArchived = [];
    private CancellationTokenSource _workCancel = new();
    private int _works;
    private string _workText = "";
    /// <summary>The project changed after the last comparison; it is made again when the Build tab opens (D17-6).</summary>
    private bool _changesStale;

    /// <summary>Builds the next version and stages it into AddonPackages through Pending.</summary>
    public ICommand BuildCommand { get; private set; } = null!;

    /// <summary>Builds although the check found problems; they are written to meta.json, as VaM does.</summary>
    public ICommand BuildAnywayCommand { get; private set; } = null!;

    public ICommand CancelBuildCommand { get; private set; } = null!;

    /// <summary>Compares the included files with the last build again.</summary>
    public ICommand LookForChangesCommand { get; private set; } = null!;

    /// <summary>Works out which loose originals the installed package holds, for the cleanup card.</summary>
    public ICommand CleanUpCommand { get; private set; } = null!;

    /// <summary>Builds the next version without the files that can't be found (D17-6).</summary>
    public ICommand BuildWithoutMissingCommand { get; private set; } = null!;

    /// <summary>Builds with the archived copies of the files that were put back and then removed (D17-6).</summary>
    public ICommand UseArchivedCommand { get; private set; } = null!;

    /// <summary>Stops what <see cref="WorkText"/> says is running (D17-6).</summary>
    public ICommand CancelWorkCommand { get; private set; } = null!;

    /// <summary>Opens the Files tab, to change a project that was built (D17-6).</summary>
    public ICommand ChangeFilesCommand { get; private set; } = null!;

    /// <summary>Stages copying the cleaned-up files back into Custom and Saves (D17-6).</summary>
    public ICommand PutBackCommand { get; private set; } = null!;

    /// <summary>The files card's tab; Build switches to <see cref="BuildTab"/> to show what happened.</summary>
    public int SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (!SetProperty(ref _selectedTab, value))
                return;
            if (value == BuildTab && _changesStale && !_isBuilding)
                LastWork = ChangesAsync();
            else if (value == FilesTab && _countStopped)
                LastWork = RecountAsync();
        }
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

    /// <summary>The Build button: "Build version 2", or "Build" until the names are filled in (D17-6).</summary>
    public string BuildText => NamesAreValid ? $"Build version {NextVersion}" : "Build";

    /// <summary>After a build: how the next version is made (D17-6).</summary>
    public string NextVersionText => $"To change it, add or remove files on the Files tab. Then press {BuildText}.";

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

    /// <summary>Included files were found neither loose nor in the archive: the card asks whether to build without them (D17-6).</summary>
    public bool ConfirmingMissing
    {
        get => _confirmingMissing;
        private set
        {
            if (SetProperty(ref _confirmingMissing, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The files (and folders) that can't be found, each with why.</summary>
    public ObservableCollection<MissingFile> MissingFiles { get; } = [];

    public string ConfirmMissingText
    {
        get
        {
            var one = MissingFiles.Count == 1;
            if (CanUseArchived && MissingFiles.All(m => m.InArchive))
                return one
                    ? $"1 file was put back from the archive and is gone again. {BuildText} with the archived copy, or without it?"
                    : $"{MissingFiles.Count:N0} files were put back from the archive and are gone again. {BuildText} with the archived copies, or without them?";
            return one
                ? $"1 file of this project can't be found. {BuildText} without it?"
                : $"{MissingFiles.Count:N0} files of this project can't be found. {BuildText} without them?";
        }
    }

    public string BuildWithoutText => MissingFiles.Count == 1 ? "Build without it" : "Build without them";

    /// <summary>Some of the listed files were put back and then removed: their archived copies can be used (D17-6).</summary>
    public bool CanUseArchived => MissingFiles.Any(m => m.InArchive);

    public string UseArchivedText => MissingFiles.Count(m => m.InArchive) == 1 ? "Use the archived copy" : "Use the archived copies";

    /// <summary>How to keep, or decide about, the listed files one by one.</summary>
    public string MissingHint => CanUseArchived
        ? MissingFiles.Count == 1 ? "Renamed or deleted it on purpose? Then build without it."
            : "Renamed or deleted them on purpose? Then build without them. To decide file by file, cancel and take the ones you don't want out on the Files tab."
        : "To keep what is listed, cancel, put it back in your VaM folder and build again.";

    /// <summary>"Checking the files kept in the archive: 12 of 340", "Building…"; empty when nothing the user waits for runs (D17-6).</summary>
    public string WorkText
    {
        get => _workText;
        private set
        {
            if (!SetProperty(ref _workText, value))
                return;
            OnPropertyChanged(nameof(IsWorking));
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsWorking => _workText.Length > 0;

    private void CancelWork()
    {
        _workCancel.Cancel();
        _workCancel = new CancellationTokenSource();
    }

    /// <summary>
    /// Runs work that may have to check archived files off the UI thread: <see cref="WorkText"/> shows how far it is
    /// and Cancel stops it. The check of a file is remembered while its size and date stay the same.
    /// </summary>
    /// <param name="text">Shown from the start; null shows something only once files have to be checked.</param>
    /// <param name="also">A second way to stop it, for work a newer run replaces.</param>
    private async Task<T> WorkAsync<T>(Func<IProgress<ArchiveProgress>, CancellationToken, T> job, string? text = null, CancellationToken also = default)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_workCancel.Token, also);
        var token = cancel.Token;
        var finished = false;
        var progress = new Progress<ArchiveProgress>(p =>
        {
            if (!finished)
                WorkText = $"Checking the files kept in the archive: {p.Done + 1:N0} of {p.Total:N0}";
        });
        Interlocked.Increment(ref _works);
        if (text is not null)
            WorkText = text;
        try
        {
            return await Task.Run(() => job(progress, token), token);
        }
        finally
        {
            finished = true;
            if (Interlocked.Decrement(ref _works) == 0)
                WorkText = "";
        }
    }

    /// <summary>Files of the project are kept in the archive after a cleanup (D17-6).</summary>
    public bool HasArchived => _builds is not null && _resolved.Archived.Count > 0;

    /// <summary>None of the project's files is loose any more: there is nothing to clean up.</summary>
    public bool AllArchived => HasArchived && _resolved.Archived.Count == _resolved.Files.Count;

    /// <summary>"3 files were cleaned up and are kept in the archive. Version 2 still contains them."</summary>
    public string ArchivedText => _resolved.Archived.Count == 1
        ? $"1 file of this project was cleaned up and is kept in the archive. Version {NextVersion} still contains it."
        : $"{_resolved.Archived.Count:N0} files of this project were cleaned up and are kept in the archive. Version {NextVersion} still contains them.";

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
        ConfirmingMissing = false;
        BuildProblems.Clear();
        MissingFiles.Clear();
        ShowBuildMessage("Not built.", isError: false);
    }

    /// <param name="leaveOut">The files that can't be found which the user agreed to build without.</param>
    /// <param name="useArchived">The files put back and then removed whose archived copy the user chose.</param>
    private async Task BuildAsync(bool allowProblems, IReadOnlyList<string> leaveOut, IReadOnlyList<string> useArchived)
    {
        if (_builds is null || VamRoot is not { } root || !CanBuild)
            return;
        Flush();
        ConfirmingBuild = false;
        ConfirmingMissing = false;
        _leaveOut = leaveOut;
        _useArchived = useArchived;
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
        // Kept until the build is staged, also when it fails or asks first: an Apply pressed meanwhile waits for it.
        using (var hold = _builds.TryHold())
        {
            if (hold is null)
            {
                ShowBuildMessage(PackageBuildService.Busy, isError: true);
                return;
            }
            if (await BuildAndStageAsync(hold, root, catalogue, context, allowProblems, leaveOut, useArchived) is not { } outcome)
                return;
            ShowStaged(outcome);
        }
        await Task.WhenAll(RefreshBuildStatusAsync(), RefreshBuildInfoAsync());
    }

    /// <summary>Builds, then queues the package's move. Null when nothing was staged: the message or the question says why.</summary>
    private async Task<BuildOutcome?> BuildAndStageAsync(IDisposable hold, string root, BuildCatalogue catalogue, BuildContext context, bool allowProblems,
        IReadOnlyList<string> leaveOut, IReadOnlyList<string> useArchived)
    {
        var snapshot = Snapshot();
        IsBuilding = true;
        ShowBuildMessage("Building…", isError: false);
        BuildOutcome outcome;
        try
        {
            outcome = await WorkAsync((progress, token) => _builds!.Build(snapshot, root, catalogue, context, allowProblems, token, leaveOut, useArchived, progress, hold), "Building…");
        }
        catch (OperationCanceledException)
        {
            ShowBuildMessage("Stopped. Nothing was built.", isError: false);
            return null;
        }
        catch (Exception ex)
        {
            ShowBuildMessage($"The package couldn't be built: {ex.Message}", isError: true);
            return null;
        }
        finally
        {
            IsBuilding = false;
        }

        if (outcome.Missing.Count > 0)
        {
            MissingFiles.Clear();
            foreach (var missing in outcome.Missing)
                MissingFiles.Add(missing);
            _leaveOut = outcome.Missing.Select(m => m.Path).ToList();
            OnPropertyChanged(nameof(ConfirmMissingText));
            OnPropertyChanged(nameof(BuildWithoutText));
            OnPropertyChanged(nameof(CanUseArchived));
            OnPropertyChanged(nameof(UseArchivedText));
            OnPropertyChanged(nameof(MissingHint));
            ShowBuildMessage("", isError: false);
            ConfirmingMissing = true;
            return null;
        }
        if (outcome.NeedsConfirmation)
        {
            BuildProblems.Clear();
            foreach (var problem in outcome.Problems)
                BuildProblems.Add(problem.Kind == BuildIssueKinds.Unreadable ? $"{problem.Reference}: {problem.Message}" : $"{problem.Reference} · {problem.Message}");
            OnPropertyChanged(nameof(ConfirmBuildText));
            ShowBuildMessage("", isError: false);
            ConfirmingBuild = true;
            return null;
        }
        if (!outcome.Built)
        {
            ShowBuildMessage(outcome.Error ?? "The package couldn't be built.", isError: true);
            return null;
        }
        string? error;
        try
        {
            error = _builds!.Stage(_project, outcome);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = $"The package was built, but pending.json couldn't be saved, so it isn't in Pending: {ex.Message} Build again.";
        }
        if (error is not null)
        {
            ShowBuildMessage(error, isError: true);
            return null;
        }
        return outcome;
    }

    private void ShowStaged(BuildOutcome outcome)
    {
        BuildProblems.Clear();
        _save(_project);
        _changed?.Invoke();
        var name = Path.GetFileName(outcome.OutputPath!);
        var message = $"Built and checked {name}. It waits in Pending: Apply there puts it in AddonPackages.";
        if (outcome.Warnings.Count > 0)
            message += "\n" + string.Join("\n", outcome.Warnings);
        if (outcome.Notes.Count > 0)
            message += "\n" + string.Join("\n", outcome.Notes);
        ShowBuildMessage(message, isError: false);
        _messageIsStagedBuild = true;
        _nextVersion = null;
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
        PutBack = _project.PutBack,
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
        // Normally known since the Apply itself (PackageBuildService.Applied); here if the app closed in between.
        if (status?.State == BuildStates.Installed && _project.LastBuild is { } built && PackageBuildService.MarkApplied(_project, built))
            _save(_project);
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
            NextVersionChanged();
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
        _changesStale = false;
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
            var (baseline, changes) = await WorkAsync((progress, token) =>
            {
                var b = builds.Baseline(snapshot, context) ?? last;
                return (b, builds.Changes(snapshot, b, root, token, progress));
            });
            if (run != _changesRun)
                return;
            Changes.Clear();
            foreach (var change in changes)
                Changes.Add(new BuildChangeViewModel(change));
            OnPropertyChanged(nameof(HasChanges));
            ChangesSummary = SummarizeChanges(baseline.Version, changes, installedOlder: !ReferenceEquals(baseline, last));
        }
        catch (OperationCanceledException)
        {
            if (run == _changesRun)
                ChangesSummary = "Stopped. Press Look again to compare with the last build.";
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
        Part(BuildChangeKinds.RemovedAfterPutBack, "removed after being put back");
        Part(BuildChangeKinds.Missing, "not found");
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
            plan = await WorkAsync((_, token) => _builds!.PlanCleanup(snapshot, last, package, root, token), "Comparing the loose files with the package…");
        }
        catch (OperationCanceledException)
        {
            ShowBuildMessage("Stopped. Nothing was put in Pending.", isError: false);
            return;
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
        _messageIsStagedFiles = true;
    }

    internal void CancelCleanup() => Cleanup = null;

    /// <summary>Stages copying the project's archived files back to where they were in Custom and Saves (D17-6).</summary>
    private void PutBack()
    {
        if (_builds is null || VamRoot is not { } root || !HasArchived)
            return;
        var staged = _builds.StagePutBack(_project, _resolved.Archived.Values, root);
        ShowBuildMessage(staged == 0
            ? "Nothing new was put in Pending: those files are queued already."
            : $"{Files(staged)} put in Pending to copy back to Custom and Saves. Nothing is copied until you Apply there.", isError: false);
        _messageIsStagedFiles = true;
    }

    /// <summary>The files kept in the archive changed (D17-6).</summary>
    private void ArchivedChanged()
    {
        OnPropertyChanged(nameof(HasArchived));
        OnPropertyChanged(nameof(AllArchived));
        OnPropertyChanged(nameof(ArchivedText));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void NextVersionChanged()
    {
        OnPropertyChanged(nameof(NextVersion));
        OnPropertyChanged(nameof(FullNameText));
        OnPropertyChanged(nameof(BuildText));
        OnPropertyChanged(nameof(NextVersionText));
        OnPropertyChanged(nameof(ArchivedText));
        OnPropertyChanged(nameof(ConfirmMissingText));
        OnPropertyChanged(nameof(BuildToolTip));
    }

    private void ShowBuildMessage(string message, bool isError)
    {
        _messageIsStagedBuild = false;
        _messageIsStagedFiles = false;
        BuildMessageIsError = isError;
        BuildMessage = message;
    }

    /// <summary>The names changed: the next version is that of another package now.</summary>
    private void NamesChanged()
    {
        _nextVersion = null;
        NextVersionChanged();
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

    /// <summary>"Changed", "Added", "Removed" or "Not found".</summary>
    public string KindText => Kind switch
    {
        BuildChangeKinds.Changed => "Changed",
        BuildChangeKinds.Added => "Added",
        BuildChangeKinds.Missing => "Not found",
        _ => "Removed",
    };

    public string Name => Path[(Path.LastIndexOf('/') + 1)..];

    public string Folder => Path.LastIndexOf('/') is var slash and > 0 ? Path[..slash] : "";

    /// <summary>The folder, with what happened to a file that was put back and is gone again.</summary>
    public string Detail => Kind == BuildChangeKinds.RemovedAfterPutBack ? $"After it was put back · {Folder}" : Folder;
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
            // Not one that goes against a copy an earlier version's cleanup left in the archive: that has its own folder.
            var first = Plan.Items.FirstOrDefault(i => i.Destination is not null && !i.AlreadyArchived);
            if (first?.Destination is not { } destination)
                return "";
            var folder = destination[..^(first.Path.Length + 1)];
            return $"They move to {folder}, keeping their paths. They stay part of this project: the next version still contains them.";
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
