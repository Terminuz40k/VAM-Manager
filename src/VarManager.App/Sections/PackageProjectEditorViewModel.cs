using System.IO;
using System.Collections.ObjectModel;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Builder;

namespace VarManager.App.Sections;

/// <summary>
/// One package project open in the Package Builder (D17-2): the metadata form (names checked against
/// VaM's rules, the licence from VaM's list) and the file picker, a tree of the VaM folder's Custom and
/// Saves with checkboxes and search. The tree loads a folder's contents only when it is opened, off the UI
/// thread. Ticking a folder includes it as a folder (files added to it later are included); unticking a
/// file or folder inside one excludes it. Ticking a scene, look or preset offers the local files it uses
/// (<see cref="LocalFiles"/>), each of which can be unticked before adding. Every change is saved at once.
/// </summary>
public sealed partial class PackageProjectEditorViewModel : ObservableObject
{
    private const int SearchLimit = 500;

    private readonly PackageProject _project;
    private readonly Func<PackageProject, bool> _save;
    private readonly List<PickerNodeViewModel> _loadedNodes = [];
    private CancellationTokenSource? _searchCancel;
    private CancellationTokenSource? _countCancel;
    private string _searchText = "";
    private bool _isSearching;
    private string _searchStatus = "";
    private string _includedSummary = "";
    private LocalFileOfferViewModel? _offer;
    private readonly Func<IEnumerable<PackageProject>> _allProjects;
    private readonly Action? _changed;
    private CancellationTokenSource? _saveDelay;
    private bool _dirty;
    /// <summary>Raised by each offer started and each untick of the file an offer is for; a stale offer is dropped.</summary>
    private int _offerGeneration;
    private string? _pendingOffer;
    private readonly Func<BuildCatalogue>? _catalogue;
    private CancellationTokenSource? _checkCancel;
    private bool _isChecking;
    private bool _hasCheck;
    private bool _isCheckStale;
    private string _checkSummary = "";
    private int _checkRun;
    private readonly Action<string>? _showError;

    /// <summary>How long after the last keystroke a typed field is saved.</summary>
    public static TimeSpan SaveDelay { get; set; } = TimeSpan.FromMilliseconds(600);

    /// <param name="vamRoot">The VaM folder; null when Settings has none (the picker then says so).</param>
    /// <param name="save">Saves the project; false when the save failed (the section shows why).</param>
    /// <param name="allProjects">Every project, to warn when another one builds the same package.</param>
    /// <param name="changed">Called at once on every change, before the (delayed) save; the list shows the new name.</param>
    /// <param name="catalogue">The installed packages, for the reference check (D17-3); none when null.</param>
    /// <param name="showError">Shows an error notice (the section's toast); the check reports a failure through it.</param>
    /// <param name="builds">Builds the package and stages it (D17-4); no Build button when null.</param>
    /// <param name="records">The index's records, for the next version and where a build is (D17-4).</param>
    public PackageProjectEditorViewModel(
        PackageProject project, string? vamRoot, Func<PackageProject, bool> save,
        Func<IEnumerable<PackageProject>>? allProjects = null, Action? changed = null, Func<BuildCatalogue>? catalogue = null,
        Action<string>? showError = null, PackageBuildService? builds = null, Func<IEnumerable<Core.Index.IndexRecord>>? records = null)
    {
        _builds = builds;
        _records = records ?? (() => []);
        _project = project;
        _save = save;
        _allProjects = allProjects ?? (() => []);
        _changed = changed;
        _catalogue = catalogue;
        _showError = showError;
        CheckCommand = new RelayCommand(() => LastWork = CheckAsync(), () => VamRoot is not null && !_isChecking);
        VamRoot = string.IsNullOrEmpty(vamRoot) || !Directory.Exists(vamRoot) ? null : vamRoot;
        if (VamRoot is not null)
        {
            foreach (var root in ProjectFiles.Roots)
            {
                if (Directory.Exists(Path.Combine(VamRoot, root)))
                    Roots.Add(new PickerNodeViewModel(this, root, root, isFolder: true));
            }
        }
        RemoveIncludedCommand = new RelayCommand(p => { if (p is IncludedItemViewModel item) RemoveIncluded(item); });
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
        RebuildIncluded();
        BuildCommand = new RelayCommand(() => LastWork = BuildAsync(allowProblems: false), () => CanBuild);
        BuildAnywayCommand = new RelayCommand(() => LastWork = BuildAsync(allowProblems: true), () => ConfirmingBuild && !IsBuilding);
        CancelBuildCommand = new RelayCommand(CancelBuild, () => ConfirmingBuild);
        LookForChangesCommand = new RelayCommand(() => LastWork = ChangesAsync(), () => _builds is not null && VamRoot is not null && _project.LastBuild is not null && !IsLookingForChanges);
        CleanUpCommand = new RelayCommand(() => LastWork = PlanCleanupAsync(), () => CanCleanUp);
        LastWork = Task.WhenAll(RecountAsync(), RefreshBuildStatusAsync(), RefreshBuildInfoAsync());
    }

    public PackageProject Project => _project;

    public string? VamRoot { get; }

    public bool HasVamRoot => VamRoot is not null;

    public IReadOnlyList<string> Licenses => PackageLicenses.All;

    // ---- Metadata ----

    public string Creator
    {
        get => _project.Creator;
        set => SetField(_project.Creator, value ?? "", v => _project.Creator = v, nameof(Creator), nameof(CreatorError), nameof(FullNameText), nameof(DuplicateWarning), nameof(HasDuplicateWarning));
    }

    public string PackageName
    {
        get => _project.PackageName;
        set => SetField(_project.PackageName, value ?? "", v => _project.PackageName = v, nameof(PackageName), nameof(PackageNameError), nameof(FullNameText), nameof(DuplicateWarning), nameof(HasDuplicateWarning));
    }

    /// <summary>Why the creator can't be used; null when it can.</summary>
    public string? CreatorError => PackageNameRules.Check(_project.Creator, "creator");

    public string? PackageNameError => PackageNameRules.Check(_project.PackageName, "package name");

    public bool NamesAreValid => CreatorError is null && PackageNameError is null;

    public bool HasDuplicateWarning => DuplicateWarning is not null;

    /// <summary>"Another project builds Creator.Package too" when one does; null otherwise.</summary>
    public string? DuplicateWarning
    {
        get
        {
            if (_project.Creator.Length == 0 || _project.PackageName.Length == 0)
                return null;
            var other = _allProjects().FirstOrDefault(p => !ReferenceEquals(p, _project) && p.Id != _project.Id
                && string.Equals(p.Creator, _project.Creator, StringComparison.OrdinalIgnoreCase)
                && string.Equals(p.PackageName, _project.PackageName, StringComparison.OrdinalIgnoreCase));
            return other is null ? null : $"Another project also builds {_project.Creator}.{_project.PackageName}; their versions would clash.";
        }
    }

    /// <summary>"Builds as Creator.Package.1.var", or what still needs filling in.</summary>
    public string FullNameText => NamesAreValid
        ? $"Builds as {_project.Creator}.{_project.PackageName}.{NextVersion}.var"
        : "Fill in a valid creator and package name.";

    public string License
    {
        get => _project.License;
        set => SetField(_project.License, value, v => _project.License = v, nameof(License), nameof(LicenseDescription));
    }

    public string LicenseDescription => PackageLicenses.Describe(_project.License);

    public string Description
    {
        get => _project.Description;
        set => SetField(_project.Description, value, v => _project.Description = v, nameof(Description));
    }

    public string Credits
    {
        get => _project.Credits;
        set => SetField(_project.Credits, value, v => _project.Credits = v, nameof(Credits));
    }

    public string Instructions
    {
        get => _project.Instructions;
        set => SetField(_project.Instructions, value, v => _project.Instructions = v, nameof(Instructions));
    }

    public string PromotionalLink
    {
        get => _project.PromotionalLink;
        set => SetField(_project.PromotionalLink, (value ?? "").Trim(), v => _project.PromotionalLink = v, nameof(PromotionalLink));
    }

    /// <summary>"Last built as version 3" or "Not built yet".</summary>
    public string LastBuildText => _project.LastBuildText + (_buildStatus?.State == BuildStates.Gone ? " (not installed)" : "");

    // ---- Reference check (D17-3) ----

    public IReadOnlyList<string> ReferenceOptionChoices => ReferenceOptions.All;

    /// <summary>How references to packages without scripts are written: Latest (VaM's default), Minimum or Exact.</summary>
    public string StandardReferenceOption
    {
        get => _project.StandardReferenceOption;
        set => SetOption(_project.StandardReferenceOption, value, v => _project.StandardReferenceOption = v, nameof(StandardReferenceOption));
    }

    /// <summary>How references to packages with scripts are written: Exact (VaM's default), Minimum or Latest.</summary>
    public string ScriptReferenceOption
    {
        get => _project.ScriptReferenceOption;
        set => SetOption(_project.ScriptReferenceOption, value, v => _project.ScriptReferenceOption = v, nameof(ScriptReferenceOption));
    }

    /// <summary>Runs the check: the references the build would write, the dependencies and the issues.</summary>
    public ICommand CheckCommand { get; }

    public ObservableCollection<BuildDependencyViewModel> CheckDependencies { get; } = [];

    /// <summary>The issues, problems first; a missing package shows in <see cref="CheckDependencies"/> instead.</summary>
    public ObservableCollection<BuildIssueViewModel> CheckIssues { get; } = [];

    public bool HasCheckDependencies => CheckDependencies.Count > 0;

    public bool HasCheckIssues => CheckIssues.Count > 0;

    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (SetProperty(ref _isChecking, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>A check has run for this project (its results show).</summary>
    public bool HasCheck
    {
        get => _hasCheck;
        private set => SetProperty(ref _hasCheck, value);
    }

    /// <summary>The project changed after the check, so its results may be out of date.</summary>
    public bool IsCheckStale
    {
        get => _isCheckStale;
        private set => SetProperty(ref _isCheckStale, value);
    }

    /// <summary>"3 dependencies, 1 missing · 2 to look at", or why there is nothing to check.</summary>
    public string CheckSummary
    {
        get => _checkSummary;
        private set => SetProperty(ref _checkSummary, value);
    }

    /// <summary>"Add it": puts the file in the project, with its companions (a morph's .vmb, an item's .vaj and .vab), and checks again.</summary>
    internal void AddIssueFile(BuildIssueViewModel issue)
    {
        if (VamRoot is not { } root || issue.Issue.File is not { } file || !issue.CanAdd)
            return;
        foreach (var path in BuildChecker.WithCompanions(root, file).Where(p => ProjectFiles.IsAllowed(p) && !IsIncluded(p)))
            ProjectFiles.Include(_project, path, isFolder: false);
        Changed();
        LastWork = CheckAsync();
    }

    /// <summary>"Fix": the build writes the file's real path for this reference (the source file isn't changed), and checks again.</summary>
    internal void FixIssue(BuildIssueViewModel issue)
    {
        if (issue.Issue.FixPath is not { } path)
            return;
        _project.ReferenceFixes[issue.Issue.Reference] = path;
        Changed();
        LastWork = CheckAsync();
    }

    private void SetOption(string current, string value, Action<string> apply, string name)
    {
        value = ReferenceOptions.Normalize(value, current);
        if (value == current)
            return;
        apply(value);
        Changed();
        OnPropertyChanged(name);
    }

    /// <summary>"Undo fix": the build writes the reference as the source file has it again, and checks again.</summary>
    internal void UndoFix(BuildIssueViewModel item)
    {
        if (!item.IsFixed || !_project.ReferenceFixes.Remove(item.Issue.Reference))
            return;
        Changed();
        LastWork = CheckAsync();
    }

    /// <summary>The installed packages changed (a library refresh, which Apply also runs): an earlier check may be out of date.</summary>
    public void LibraryChanged()
    {
        if (_hasCheck)
            IsCheckStale = true;
        // D17-4: Apply may have put a build into AddonPackages, and the next version may have moved.
        LastWork = Task.WhenAll(RefreshBuildStatusAsync(), RefreshBuildInfoAsync());
    }

    private async Task CheckAsync()
    {
        if (VamRoot is not { } root)
        {
            CheckSummary = "Set the VaM folder in Settings to check the package.";
            return;
        }
        // The catalogue first: if it can't be read, the check that may be running keeps going.
        BuildCatalogue catalogue;
        try
        {
            catalogue = _catalogue?.Invoke() ?? BuildCatalogue.Empty;
        }
        catch (InvalidOperationException)
        {
            // The index changed while it was read (a refresh is running).
            CheckSummary = "The library is being refreshed. Check again when it's done.";
            return;
        }
        catch (Exception ex)
        {
            Fail(ex);
            return;
        }
        _checkCancel?.Cancel();
        var cancel = _checkCancel = new CancellationTokenSource();
        var run = ++_checkRun;
        IsChecking = true;
        CheckSummary = "Checking…";
        var snapshot = new PackageProject
        {
            Creator = _project.Creator,
            PackageName = _project.PackageName,
            Folders = [.. _project.Folders],
            Files = [.. _project.Files],
            Excluded = [.. _project.Excluded],
            StandardReferenceOption = _project.StandardReferenceOption,
            ScriptReferenceOption = _project.ScriptReferenceOption,
            ReferenceFixes = new Dictionary<string, string>(_project.ReferenceFixes),
        };
        try
        {
            var check = await Task.Run(() => BuildChecker.Run(snapshot, root, catalogue, cancel.Token), cancel.Token);
            if (run != _checkRun)
                return; // a later check replaced this one

            CheckDependencies.Clear();
            foreach (var dependency in check.Dependencies)
                CheckDependencies.Add(new BuildDependencyViewModel(dependency));
            CheckIssues.Clear();
            foreach (var issue in check.Issues.Where(i => i.Kind != BuildIssueKinds.MissingPackage).OrderBy(i => i.IsBroken ? 0 : 1))
                CheckIssues.Add(new BuildIssueViewModel(this, issue));
            // The stored fixes, each shown as fixed with "Undo fix".
            foreach (var (reference, path) in snapshot.ReferenceFixes.OrderBy(f => f.Key, StringComparer.Ordinal))
                CheckIssues.Add(BuildIssueViewModel.Fixed(this, reference, path));
            OnPropertyChanged(nameof(HasCheckDependencies));
            OnPropertyChanged(nameof(HasCheckIssues));
            CheckSummary = Summarize(check);
            IsCheckStale = false;
            HasCheck = true;
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            // Replaced by a later check.
        }
        catch (Exception ex)
        {
            if (run == _checkRun)
                Fail(ex);
        }
        finally
        {
            if (run == _checkRun)
                IsChecking = false;
        }
    }

    /// <summary>A check that failed: said in the summary and as an error notice, never lost.</summary>
    private void Fail(Exception ex)
    {
        CheckSummary = "The check couldn't finish.";
        _showError?.Invoke($"The package check couldn't finish: {ex.Message}");
    }

    private string Summarize(BuildCheck check)
    {
        var dependencies = check.Dependencies.Count;
        var missing = check.Dependencies.Count(d => d.Status == DependencyStatus.Missing);
        var other = check.Dependencies.Count(d => d.Status == DependencyStatus.OtherVersion);
        var parts = new List<string>
        {
            dependencies == 0 ? "No dependencies" : dependencies == 1 ? "1 dependency" : $"{dependencies:N0} dependencies",
        };
        if (missing > 0)
            parts[0] += $", {missing:N0} missing";
        if (other > 0)
            parts[0] += $", {other:N0} in another version";
        var broken = CheckIssues.Count(i => i.IsBroken);
        var warnings = CheckIssues.Count(i => !i.IsBroken && !i.IsFixed);
        if (broken > 0)
            parts.Add(broken == 1 ? "1 problem" : $"{broken:N0} problems");
        if (warnings > 0)
            parts.Add(warnings == 1 ? "1 warning" : $"{warnings:N0} warnings");
        if (broken == 0 && warnings == 0)
            parts.Add("no reference problems");
        var fixes = CheckIssues.Count(i => i.IsFixed);
        if (fixes > 0)
            parts.Add(fixes == 1 ? "1 fixed reference" : $"{fixes:N0} fixed references");
        var files = check.Files.Count(f => f.Changed);
        parts.Add(files == 1 ? "1 file gets SELF:/ or version changes" : $"{files:N0} files get SELF:/ or version changes");
        return string.Join(" · ", parts);
    }

    // ---- File picker ----

    /// <summary>Custom and Saves, each loaded when opened.</summary>
    public ObservableCollection<PickerNodeViewModel> Roots { get; } = [];

    public ObservableCollection<PickerNodeViewModel> SearchResults { get; } = [];

    /// <summary>The included folders and files and the excluded ones, as the project stores them.</summary>
    public ObservableCollection<IncludedItemViewModel> Included { get; } = [];

    public bool HasIncluded => Included.Count > 0;

    public ICommand RemoveIncludedCommand { get; }

    public ICommand ClearSearchCommand { get; }

    /// <summary>"14 files · 1 missing", from resolving the project now.</summary>
    public string IncludedSummary
    {
        get => _includedSummary;
        private set => SetProperty(ref _includedSummary, value);
    }

    /// <summary>The last background job started (a folder load, a search, an offer or a count); for tests.</summary>
    public Task LastWork { get; private set; } = Task.CompletedTask;

    /// <summary>Searches file and folder names under Custom and Saves; two characters or more.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (!SetProperty(ref _searchText, value))
                return;
            OnPropertyChanged(nameof(ShowSearch));
            OnPropertyChanged(nameof(HasSearchText));
            LastWork = SearchAsync(value);
        }
    }

    public bool HasSearchText => _searchText.Length > 0;

    /// <summary>The search results replace the tree while there is a search.</summary>
    public bool ShowSearch => _searchText.Trim().Length >= 2;

    public bool IsSearching
    {
        get => _isSearching;
        private set => SetProperty(ref _isSearching, value);
    }

    /// <summary>"23 found", "Showing the first 500", "Nothing found".</summary>
    public string SearchStatus
    {
        get => _searchStatus;
        private set => SetProperty(ref _searchStatus, value);
    }

    /// <summary>The local files a just-ticked scene, look or preset uses, waiting for Add or Skip.</summary>
    public LocalFileOfferViewModel? Offer
    {
        get => _offer;
        private set
        {
            if (SetProperty(ref _offer, value))
                OnPropertyChanged(nameof(HasOffer));
        }
    }

    public bool HasOffer => _offer is not null;

    /// <summary>Whether the file or folder is in the package now (<see cref="ProjectFiles.IsIncluded"/>).</summary>
    public bool IsIncluded(string path) => ProjectFiles.IsIncluded(_project, path);

    /// <summary>Whether anything inside the folder is included, for the half-ticked box.</summary>
    public bool HasIncludedInside(string folder) =>
        _project.Files.Concat(_project.Folders).Any(p => !string.Equals(p, folder, StringComparison.OrdinalIgnoreCase) && ProjectFiles.IsUnder(p, folder) && IsIncluded(p));

    /// <summary>
    /// Ticks or unticks a file or folder in the picker (<see cref="ProjectFiles.Include"/>,
    /// <see cref="ProjectFiles.Exclude"/>). Ticking a scene, look or preset offers the local files it uses.
    /// </summary>
    public void SetIncluded(string path, bool isFolder, bool include)
    {
        path = ProjectFiles.Normalize(path);
        if (IsIncluded(path) == include)
            return;
        if (include)
            ProjectFiles.Include(_project, path, isFolder);
        else
            ProjectFiles.Exclude(_project, path, isFolder);
        Changed();

        if (!include)
        {
            // Unticked before its offer arrived, or while it shows: the offer is for nothing now.
            if (_pendingOffer is { } pending && ProjectFiles.IsUnder(pending, path))
            {
                _offerGeneration++;
                _pendingOffer = null;
            }
            if (_offer is { } shown && ProjectFiles.IsUnder(shown.Source, path))
                Offer = null;
        }
        else if (!isFolder && VamRoot is not null && LocalFiles.HasUses(path))
        {
            LastWork = OfferAsync(path);
        }
    }

    /// <summary>Adds the ticked files of the offer as single files; the unticked ones stay out.</summary>
    public void AcceptOffer()
    {
        if (_offer is not { } offer)
            return;
        foreach (var file in offer.Files.Where(f => f.IsChecked && !IsIncluded(f.Path)))
            ProjectFiles.Include(_project, file.Path, isFolder: false);
        Offer = null;
        Changed();
    }

    public void DismissOffer() => Offer = null;

    private void RemoveIncluded(IncludedItemViewModel item)
    {
        var list = item.Role switch
        {
            IncludedItemViewModel.Folder => _project.Folders,
            IncludedItemViewModel.File => _project.Files,
            _ => _project.Excluded,
        };
        list.RemoveAll(p => string.Equals(p, item.Path, StringComparison.OrdinalIgnoreCase));
        // A folder taken out takes its left-out parts with it, unless another included folder still holds them.
        if (item.Role == IncludedItemViewModel.Folder)
            _project.Excluded.RemoveAll(e => ProjectFiles.IsUnder(e, item.Path) && !_project.Folders.Any(f => ProjectFiles.IsUnder(e, f)));
        Changed();
    }

    private async Task OfferAsync(string path)
    {
        // A later tick replaces an offer still being worked out.
        var generation = ++_offerGeneration;
        _pendingOffer = path;
        var root = VamRoot!;
        IReadOnlyList<LocalFileUse> uses;
        try
        {
            uses = await Task.Run(() => LocalFiles.Find(root, path));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if (generation != _offerGeneration || !IsIncluded(path))
            return; // replaced by a later tick, or unticked meanwhile
        _pendingOffer = null;
        var offered = uses.Where(u => !IsIncluded(u.Path)).ToList();
        Offer = offered.Count == 0 ? null : new LocalFileOfferViewModel(this, path, offered);
    }

    private async Task SearchAsync(string text)
    {
        _searchCancel?.Cancel();
        SearchResults.Clear();
        SearchStatus = "";
        var query = text.Trim();
        if (VamRoot is null || query.Length < 2)
        {
            IsSearching = false;
            return;
        }
        var cancel = _searchCancel = new CancellationTokenSource();
        IsSearching = true;
        var root = VamRoot;
        List<(string Path, bool IsFolder)> found;
        bool more;
        try
        {
            // A short pause so typing doesn't start a walk per key.
            await Task.Delay(150, cancel.Token);
            (found, more) = await Task.Run(() => Search(root, query, cancel.Token), cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cancel.IsCancellationRequested)
            return;
        foreach (var (path, isFolder) in found)
            SearchResults.Add(new PickerNodeViewModel(this, path, path, isFolder, lazy: false));
        SearchStatus = found.Count == 0 ? "Nothing found" : more ? $"Showing the first {SearchLimit:N0}" : $"{found.Count:N0} found";
        IsSearching = false;
    }

    private static (List<(string, bool)> Found, bool More) Search(string root, string query, CancellationToken cancel)
    {
        var found = new List<(string, bool)>();
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.Hidden };
        foreach (var top in ProjectFiles.Roots)
        {
            var folder = Path.Combine(root, top);
            if (!Directory.Exists(folder))
                continue;
            foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos("*", options))
            {
                cancel.ThrowIfCancellationRequested();
                if (!entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (found.Count == SearchLimit)
                    return (found, true);
                found.Add((ProjectFiles.ToRelative(root, entry.FullName), entry is DirectoryInfo));
            }
        }
        return (found, false);
    }

    /// <summary>Reads one folder's folders and files, folders first; off the UI thread.</summary>
    internal async Task LoadChildrenAsync(PickerNodeViewModel node)
    {
        if (VamRoot is not { } root)
            return;
        List<(string Name, bool IsFolder)> entries;
        try
        {
            entries = await Task.Run(() =>
            {
                var info = new DirectoryInfo(ProjectFiles.ToFull(root, node.Path));
                var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System | FileAttributes.Hidden };
                return info.EnumerateDirectories("*", options).Select(d => (d.Name, true)).Order(NameOrder.Instance)
                    .Concat(info.EnumerateFiles("*", options).Select(f => (f.Name, false)).Order(NameOrder.Instance))
                    .ToList();
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            entries = [];
        }
        node.Children.Clear();
        foreach (var (name, isFolder) in entries)
            node.Children.Add(Track(new PickerNodeViewModel(this, name, node.Path + "/" + name, isFolder)));
    }

    /// <summary>Opens a folder in the tree; for tests and the view's expander.</summary>
    internal void StartLoad(PickerNodeViewModel node) => LastWork = LoadChildrenAsync(node);

    private PickerNodeViewModel Track(PickerNodeViewModel node)
    {
        _loadedNodes.Add(node);
        return node;
    }

    private void SetField(string current, string value, Action<string> apply, string name, params string[] alsoChanged)
    {
        if (string.Equals(current, value, StringComparison.Ordinal))
            return;
        apply(value);
        ScheduleSave();
        if (name == nameof(Creator) || name == nameof(PackageName))
        {
            if (_hasCheck)
                IsCheckStale = true; // the package's own references are compared with its name
            NamesChanged();
        }
        if (name == nameof(License))
            BuildStateChanged();
        OnPropertyChanged(name);
        foreach (var other in alsoChanged)
            OnPropertyChanged(other);
        OnPropertyChanged(nameof(NamesAreValid));
    }

    /// <summary>Saves a typed change a moment after the last keystroke (<see cref="SaveDelay"/>).</summary>
    private void ScheduleSave()
    {
        _dirty = true;
        _changed?.Invoke();
        _saveDelay?.Cancel();
        var cancel = _saveDelay = new CancellationTokenSource();
        _ = SaveLaterAsync(cancel.Token);
    }

    private async Task SaveLaterAsync(CancellationToken cancel)
    {
        try
        {
            await Task.Delay(SaveDelay, cancel);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Flush();
    }

    /// <summary>Saves a change still waiting for its delay: when another project opens and when the app closes.</summary>
    public void Flush()
    {
        _saveDelay?.Cancel();
        if (!_dirty)
            return;
        _dirty = false;
        _save(_project);
    }

    private void Changed()
    {
        _saveDelay?.Cancel();
        _dirty = false;
        _changed?.Invoke();
        _save(_project);
        foreach (var node in _loadedNodes.Concat(Roots).Concat(SearchResults))
            node.RefreshChecked();
        RebuildIncluded();
        LastWork = RecountAsync();
        if (_hasCheck)
            IsCheckStale = true;
        BuildStateChanged();
    }

    private void RebuildIncluded()
    {
        Included.Clear();
        foreach (var folder in _project.Folders.Order(StringComparer.OrdinalIgnoreCase))
            Included.Add(new IncludedItemViewModel(folder, IncludedItemViewModel.Folder));
        foreach (var file in _project.Files.Order(StringComparer.OrdinalIgnoreCase))
            Included.Add(new IncludedItemViewModel(file, IncludedItemViewModel.File));
        foreach (var excluded in _project.Excluded.Order(StringComparer.OrdinalIgnoreCase))
            Included.Add(new IncludedItemViewModel(excluded, IncludedItemViewModel.Excluded));
        OnPropertyChanged(nameof(HasIncluded));
    }

    private async Task RecountAsync()
    {
        _countCancel?.Cancel();
        if (VamRoot is not { } root)
        {
            IncludedSummary = "Set the VaM folder in Settings to pick files.";
            return;
        }
        if (_project.Folders.Count == 0 && _project.Files.Count == 0)
        {
            IncludedSummary = "Nothing included yet.";
            return;
        }
        var cancel = _countCancel = new CancellationTokenSource();
        var snapshot = new PackageProject { Folders = [.. _project.Folders], Files = [.. _project.Files], Excluded = [.. _project.Excluded] };
        ResolvedProject resolved;
        try
        {
            resolved = await Task.Run(() => ProjectFiles.Resolve(snapshot, root, cancel.Token), cancel.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (cancel.IsCancellationRequested)
            return;
        var text = resolved.Files.Count == 1 ? "1 file in the package now" : $"{resolved.Files.Count:N0} files in the package now";
        if (resolved.Missing.Count > 0)
            text += $" · {resolved.Missing.Count:N0} missing: {string.Join(", ", resolved.Missing.Take(3))}{(resolved.Missing.Count > 3 ? "…" : "")}";
        IncludedSummary = text;
    }

    private sealed class NameOrder : IComparer<(string Name, bool IsFolder)>
    {
        public static readonly NameOrder Instance = new();

        public int Compare((string Name, bool IsFolder) x, (string Name, bool IsFolder) y) =>
            StringComparer.OrdinalIgnoreCase.Compare(x.Name, y.Name);
    }
}

/// <summary>A folder or file in the picker, with its checkbox. A folder's children load when it is opened.</summary>
public sealed class PickerNodeViewModel : ObservableObject
{
    private readonly PackageProjectEditorViewModel _owner;
    private bool _isExpanded;
    private bool _loadStarted;

    /// <param name="lazy">A folder gets a "Loading…" placeholder until it is opened (false in search results).</param>
    public PickerNodeViewModel(PackageProjectEditorViewModel owner, string name, string path, bool isFolder, bool lazy = true)
    {
        _owner = owner;
        Name = name;
        Path = path;
        IsFolder = isFolder;
        if (isFolder && lazy)
            Children.Add(Placeholder);
        else
            _loadStarted = true;
    }

    private PickerNodeViewModel(string name)
    {
        _owner = null!;
        Name = name;
        Path = "";
        IsPlaceholder = true;
        _loadStarted = true;
    }

    private static readonly PickerNodeViewModel Placeholder = new("Loading…");

    public string Name { get; }

    /// <summary>Relative to the VaM folder: "Custom/Hair/Female/Me".</summary>
    public string Path { get; }

    public bool IsFolder { get; }

    public bool IsPlaceholder { get; }

    /// <summary>A scene, look or preset: ticking it offers the local files it uses.</summary>
    public bool OffersUses => !IsFolder && !IsPlaceholder && LocalFiles.HasUses(Path);

    public string Glyph => IsFolder ? "" : "";

    public ObservableCollection<PickerNodeViewModel> Children { get; } = [];

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (!SetProperty(ref _isExpanded, value) || !value || _loadStarted)
                return;
            _loadStarted = true;
            _owner.StartLoad(this);
        }
    }

    public bool IsChecked
    {
        get => !IsPlaceholder && _owner.IsIncluded(Path);
        set
        {
            if (!IsPlaceholder)
                _owner.SetIncluded(Path, IsFolder, value);
        }
    }

    /// <summary>
    /// The checkbox: ticked when included, half-ticked for a folder that isn't included but holds something
    /// that is, empty otherwise. A click on a half-ticked folder includes all of it.
    /// </summary>
    public bool? CheckState
    {
        get
        {
            if (IsPlaceholder)
                return false;
            if (_owner.IsIncluded(Path))
                return true;
            return IsFolder && _owner.HasIncludedInside(Path) ? null : false;
        }
        set
        {
            // The box isn't three-state, so WPF turns a click on a half-ticked box into false: any click
            // on a half-ticked folder includes all of it.
            var wasHalf = CheckState is null;
            IsChecked = wasHalf || value == true;
        }
    }

    internal void RefreshChecked()
    {
        OnPropertyChanged(nameof(IsChecked));
        OnPropertyChanged(nameof(CheckState));
    }
}

/// <summary>A line in the project's list: an included folder or file, or one left out of a folder.</summary>
public sealed class IncludedItemViewModel(string path, string role)
{
    public const string Folder = "Folder";
    public const string File = "File";
    public const string Excluded = "Excluded";

    public string Path { get; } = path;

    /// <summary><see cref="Folder"/>, <see cref="File"/> or <see cref="Excluded"/>.</summary>
    public string Role { get; } = role;

    public string RoleText => Role switch
    {
        Folder => "Folder, with files added later",
        File => "File",
        _ => "Left out",
    };

    public string Glyph => Role switch
    {
        Folder => "",
        File => "",
        _ => "",
    };

    /// <summary>The last part of the path, shown first so a long path still says what it is.</summary>
    public string Name => Path[(Path.LastIndexOf('/') + 1)..];

    /// <summary>"Left out · Custom/Atom/Person/Textures/Me".</summary>
    public string Detail
    {
        get
        {
            var slash = Path.LastIndexOf('/');
            return slash > 0 ? $"{RoleText} · {Path[..slash]}" : RoleText;
        }
    }

    public string RemoveToolTip => Role == Excluded ? "Stop leaving this out" : "Take this out of the project";
}

/// <summary>The local files a scene, look or preset uses, each ticked, offered when it is added.</summary>
public sealed class LocalFileOfferViewModel : ObservableObject
{
    private readonly PackageProjectEditorViewModel _owner;

    public LocalFileOfferViewModel(PackageProjectEditorViewModel owner, string source, IReadOnlyList<LocalFileUse> uses)
    {
        _owner = owner;
        Source = source;
        Files = uses.Select(u => new OfferedFileViewModel(this, u)).ToList();
        AddCommand = new RelayCommand(owner.AcceptOffer, () => Files.Any(f => f.IsChecked));
        SkipCommand = new RelayCommand(owner.DismissOffer);
    }

    /// <summary>The scene, look or preset that was added.</summary>
    public string Source { get; }

    public string Title => $"{System.IO.Path.GetFileName(Source)} uses {(Files.Count == 1 ? "1 local file" : $"{Files.Count:N0} local files")}";

    public IReadOnlyList<OfferedFileViewModel> Files { get; }

    public ICommand AddCommand { get; }

    public ICommand SkipCommand { get; }

    /// <summary>"Add 5 files".</summary>
    public string AddText
    {
        get
        {
            var n = Files.Count(f => f.IsChecked);
            return n == 1 ? "Add 1 file" : $"Add {n:N0} files";
        }
    }

    internal void CheckedChanged()
    {
        OnPropertyChanged(nameof(AddText));
        RelayCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>One offered file, ticked until the user unticks it.</summary>
public sealed class OfferedFileViewModel(LocalFileOfferViewModel offer, LocalFileUse use) : ObservableObject
{
    private bool _isChecked = true;

    public string Path { get; } = use.Path;

    public string Kind { get; } = use.Kind;

    public string UsedBy { get; } = use.UsedBy;

    public string ToolTip => $"{Path}\nUsed by {UsedBy}";

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
                offer.CheckedChanged();
        }
    }
}
