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
/// (VarManagerData\PackageProjects); the screen writes nothing else. Reference rewriting (D17-3) and the
/// build itself (D17-4) come later.
/// </summary>
public sealed class PackageBuilderSectionViewModel : SectionViewModel
{
    public const string SectionKey = "package-builder";

    private readonly PackageProjectStore _store;
    private readonly Func<string?> _vamRoot;
    private readonly Func<DateTimeOffset> _now;
    private PackageProjectItemViewModel? _selected;
    private PackageProjectEditorViewModel? _editor;
    private bool _loaded;
    private bool _confirmingDelete;
    private string? _notice;

    /// <param name="store">Where projects are saved.</param>
    /// <param name="vamRoot">The VaM folder from Settings, read each time it is needed; null when not set.</param>
    /// <param name="now">The clock, for the projects' dates.</param>
    public PackageBuilderSectionViewModel(PackageProjectStore store, Func<string?> vamRoot, Func<DateTimeOffset>? now = null)
        : base(SectionKey, "Package Builder", "")
    {
        Description = "Your own package projects: the metadata and the files each .var you build will hold.";
        _store = store;
        _vamRoot = vamRoot;
        _now = now ?? (() => DateTimeOffset.Now);
        NewProjectCommand = new RelayCommand(NewProject);
        DeleteProjectCommand = new RelayCommand(() => ConfirmingDelete = true, () => _selected is not null);
        ConfirmDeleteCommand = new RelayCommand(DeleteSelected, () => _selected is not null);
        CancelDeleteCommand = new RelayCommand(() => ConfirmingDelete = false);
        DismissNoticeCommand = new RelayCommand(() => Notice = null);
    }

    public ObservableCollection<PackageProjectItemViewModel> Projects { get; } = [];

    public ICommand NewProjectCommand { get; }

    public ICommand DeleteProjectCommand { get; }

    public ICommand ConfirmDeleteCommand { get; }

    public ICommand CancelDeleteCommand { get; }

    public ICommand DismissNoticeCommand { get; }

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
                value.Project, _vamRoot(), Save, () => Projects.Select(p => p.Project), value.Refresh);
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

    /// <summary>Projects that couldn't be read, or a save that failed.</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
                OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => !string.IsNullOrEmpty(_notice);

    protected override void ShowNotice(string text) => Notice = text;

    /// <summary>Saves a typed change still waiting for its delay; the app calls it when it closes.</summary>
    public void Flush() => _editor?.Flush();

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
        Notice = load.Problems.Count == 0 ? null : string.Join("\n", load.Problems.Select(p => p.Message));
        SelectedProject = Projects.FirstOrDefault();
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
                Notice = "The project couldn't be sent to the Recycle Bin.";
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = $"The project couldn't be sent to the Recycle Bin: {ex.Message}";
            return;
        }
        var at = Projects.IndexOf(item);
        Projects.Remove(item);
        OnPropertyChanged(nameof(HasProjects));
        SelectedProject = Projects.Count == 0 ? null : Projects[Math.Min(at, Projects.Count - 1)];
        Notice = $"{item.Name} was sent to the Recycle Bin.";
    }

    /// <summary>Saves a project as it changes; a failed save shows a notice and keeps the change in memory.</summary>
    private bool Save(PackageProject project)
    {
        try
        {
            _store.Save(project, _now());
            Projects.FirstOrDefault(p => ReferenceEquals(p.Project, project))?.Refresh();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = $"The project couldn't be saved: {ex.Message}";
            return false;
        }
    }
}

/// <summary>A project in the list: its name and last build.</summary>
public sealed class PackageProjectItemViewModel(PackageProject project) : ObservableObject
{
    public PackageProject Project { get; } = project;

    public string Name => Project.DisplayName;

    /// <summary>"Last built as version 3" or "Not built yet".</summary>
    public string LastBuildText => Project.LastBuildText;

    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(LastBuildText));
    }
}
