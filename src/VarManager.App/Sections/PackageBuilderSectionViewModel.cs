using System.IO;
using System.Collections.ObjectModel;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Builder;

namespace VarManager.App.Sections;

/// <summary>
/// Var Management › Package Builder (D17-2): the saved package projects on the left, the open project's
/// metadata form and file picker on the right. Projects are the user's own data, saved as they change
/// (VarManagerData\PackageProjects). The check list (D17-3) shows the references and dependencies a build
/// would write. Build (D17-4) writes the package into VarManagerData\BuilderStaging and puts its move into
/// AddonPackages in Pending; the cleanup of loose originals goes through Pending too.
/// </summary>
public sealed class PackageBuilderSectionViewModel : SectionViewModel
{
    public const string SectionKey = "package-builder";

    private readonly PackageProjectStore _store;
    private readonly Func<string?> _vamRoot;
    private readonly Func<DateTimeOffset> _now;
    private readonly Func<BuildCatalogue>? _catalogue;
    private readonly PackageBuildService? _builds;
    private readonly Func<IEnumerable<Core.Index.IndexRecord>>? _records;
    private PackageProjectItemViewModel? _selected;
    private PackageProjectEditorViewModel? _editor;
    private bool _loaded;
    private int _statusRun;
    private bool _confirmingDelete;
    /// <summary>Projects deleted this session: a change of theirs still waiting to be saved must not write them back (D17-6).</summary>
    private readonly HashSet<string> _deleted = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="store">Where projects are saved.</param>
    /// <param name="vamRoot">The VaM folder from Settings, read each time it is needed; null when not set.</param>
    /// <param name="now">The clock, for the projects' dates.</param>
    /// <param name="catalogue">The installed packages from the index, for the reference check (D17-3).</param>
    /// <param name="builds">Builds and stages packages (D17-4); no building without it.</param>
    /// <param name="records">The index's records, for the next version and where a build is (D17-4).</param>
    public PackageBuilderSectionViewModel(PackageProjectStore store, Func<string?> vamRoot, Func<DateTimeOffset>? now = null, Func<BuildCatalogue>? catalogue = null,
        PackageBuildService? builds = null, Func<IEnumerable<Core.Index.IndexRecord>>? records = null)
        : base(SectionKey, "Package Builder", "")
    {
        _builds = builds;
        _records = records;
        Description = "Your own package projects: the metadata and the files each .var you build will hold.";
        _store = store;
        _vamRoot = vamRoot;
        _now = now ?? (() => DateTimeOffset.Now);
        _catalogue = catalogue;
        NewProjectCommand = new RelayCommand(NewProject);
        DeleteProjectCommand = new RelayCommand(() => ConfirmingDelete = true, () => _selected is not null);
        ConfirmDeleteCommand = new RelayCommand(DeleteSelected, () => _selected is not null);
        CancelDeleteCommand = new RelayCommand(() => ConfirmingDelete = false);
    }

    public ObservableCollection<PackageProjectItemViewModel> Projects { get; } = [];

    public ICommand NewProjectCommand { get; }

    public ICommand DeleteProjectCommand { get; }

    public ICommand ConfirmDeleteCommand { get; }

    public ICommand CancelDeleteCommand { get; }

    public bool HasProjects => Projects.Count > 0;

    public PackageProjectItemViewModel? SelectedProject
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value))
                return;
            _editor?.Flush();
            SetProperty(ref _selected, value);
            ConfirmingDelete = false;
            Editor = value is null ? null : new PackageProjectEditorViewModel(
                value.Project, _vamRoot(), Save, () => Projects.Select(p => p.Project), value.Refresh, _catalogue,
                message => ShowNotice(message, isError: true), _builds, _records);
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The open project's form and picker; null when none is open.</summary>
    public PackageProjectEditorViewModel? Editor
    {
        get => _editor;
        private set
        {
            if (SetProperty(ref _editor, value))
                OnPropertyChanged(nameof(HasEditor));
        }
    }

    public bool HasEditor => _editor is not null;

    /// <summary>Delete asks first, in place: "Send this project to the Recycle Bin?".</summary>
    public bool ConfirmingDelete
    {
        get => _confirmingDelete;
        private set => SetProperty(ref _confirmingDelete, value);
    }

    /// <summary>Saves a typed change still waiting for its delay; the app calls it when it closes.</summary>
    public void Flush() => _editor?.Flush();

    /// <summary>The library was refreshed (also after Apply): the open project's check may be out of date (D17-3).</summary>
    public void LibraryChanged()
    {
        _editor?.LibraryChanged();
        StatusWork = RefreshStatusesAsync();
    }

    /// <summary>
    /// An Apply ran (D17-6): builds that reached AddonPackages, and files put back out of the archive or cleaned up, are
    /// noted with the projects they belong to, also when this screen hasn't been opened yet.
    /// </summary>
    public void Applied(Core.Pending.QueueRunReport report)
    {
        if (_builds is null)
            return;
        var projects = _loaded ? Projects.Select(p => p.Project).ToList() : _store.LoadAll().Projects;
        foreach (var project in _builds.Applied(projects, report, _vamRoot()))
            Save(project);
    }

    /// <summary>Pending changed (an entry removed, or Apply ran): where the open project's last build is may have changed (D17-4).</summary>
    public void QueueChanged()
    {
        _editor?.RefreshBuildStatus();
        StatusWork = RefreshStatusesAsync();
    }

    /// <summary>The last list status refresh, for tests.</summary>
    public Task StatusWork { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Marks the projects whose last build isn't in AddonPackages or Pending any more: "(not installed)" in the
    /// list (D17-4). Off the UI thread (it may hash a package once); a newer refresh wins.
    /// </summary>
    private async Task RefreshStatusesAsync()
    {
        if (_builds is not { } builds || _records is null)
            return;
        var run = ++_statusRun;
        var items = Projects.Where(p => p.Project.LastBuild is not null).Select(p => (Item: p, Build: p.Project.LastBuild!)).ToList();
        Core.Builder.BuildContext context;
        try
        {
            context = builds.Context(_records());
        }
        catch (InvalidOperationException)
        {
            return; // the index is being refreshed; LibraryChanged comes after it
        }
        List<bool> gone;
        try
        {
            gone = await Task.Run(() => items.Select(i => builds.StatusOf(i.Build, context).State == BuildStates.Gone).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }
        if (run != _statusRun)
            return;
        for (var i = 0; i < items.Count; i++)
            items[i].Item.NotInstalled = gone[i];
    }

    /// <summary>Reads the projects the first time the screen is shown.</summary>
    public override void OnActivated()
    {
        if (!_loaded)
            Load();
    }

    /// <summary>Reads every project from disk again.</summary>
    public void Load()
    {
        _loaded = true;
        var load = _store.LoadAll();
        Projects.Clear();
        foreach (var project in load.Projects)
            Projects.Add(new PackageProjectItemViewModel(project));
        OnPropertyChanged(nameof(HasProjects));
        ShowNotice(load.Problems.Count == 0 ? null : string.Join("\n", load.Problems.Select(p => p.Message)), isError: true);
        SelectedProject = Projects.FirstOrDefault();
        StatusWork = RefreshStatusesAsync();
    }

    private void NewProject()
    {
        var project = PackageProject.New(_now());
        if (!Save(project))
            return;
        var item = new PackageProjectItemViewModel(project);
        Projects.Insert(0, item);
        OnPropertyChanged(nameof(HasProjects));
        SelectedProject = item;
    }

    private void DeleteSelected()
    {
        if (_selected is not { } item)
            return;
        ConfirmingDelete = false;
        try
        {
            if (!_store.Delete(item.Project.Id))
            {
                ShowNotice("The project couldn't be sent to the Recycle Bin.", isError: true);
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice($"The project couldn't be sent to the Recycle Bin: {ex.Message}", isError: true);
            return;
        }
        // Before the selection changes: that flushes the open editor, whose typed change would bring the project back.
        _deleted.Add(item.Project.Id);
        var at = Projects.IndexOf(item);
        Projects.Remove(item);
        OnPropertyChanged(nameof(HasProjects));
        SelectedProject = Projects.Count == 0 ? null : Projects[Math.Min(at, Projects.Count - 1)];
        Notice = $"{item.Name} was sent to the Recycle Bin.";
    }

    /// <summary>Saves a project as it changes; a failed save shows a notice and keeps the change in memory.</summary>
    private bool Save(PackageProject project)
    {
        if (_deleted.Contains(project.Id))
            return false;
        try
        {
            _store.Save(project, _now());
            Projects.FirstOrDefault(p => ReferenceEquals(p.Project, project))?.Refresh();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowNotice($"The project couldn't be saved: {ex.Message}", isError: true);
            return false;
        }
    }
}

/// <summary>A project in the list: its name and last build.</summary>
public sealed class PackageProjectItemViewModel(PackageProject project) : ObservableObject
{
    public PackageProject Project { get; } = project;

    public string Name => Project.DisplayName;

    private bool _notInstalled;

    /// <summary>"Last built as version 3", with "(not installed)" when that build is neither in AddonPackages nor Pending; or "Not built yet".</summary>
    public string LastBuildText => Project.LastBuildText + (_notInstalled && Project.LastBuild is not null ? " (not installed)" : "");

    /// <summary>The last build is neither in AddonPackages nor waiting in Pending (D17-4).</summary>
    public bool NotInstalled
    {
        get => _notInstalled;
        set
        {
            if (SetProperty(ref _notInstalled, value))
                OnPropertyChanged(nameof(LastBuildText));
        }
    }

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(LastBuildText));
    }
}
