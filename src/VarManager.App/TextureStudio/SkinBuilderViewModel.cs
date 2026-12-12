using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.App.TextureStudio.Tabs;
using VarManager.Core.Data;
using VarManager.Core.Shared;
using VarManager.Core.SkinBuilder;

namespace VarManager.App.TextureStudio;

/// <summary>A kind the tray's kind picker offers: its id and label.</summary>
public sealed record SkinTrayKindChoice(string Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The Skin Builder tab of the Texture Studio (T13 epic). T13-2 builds its tray: every tool sends the
/// maps of a run here (<see cref="Send"/>), and a job output folder can be added (<see cref="AddFolder"/>,
/// for <c>vmtex</c> runs and the merge and set jobs, which have no tab). The tray lists references to
/// the files (never copies, never into VaM) with a thumbnail, what each map is and where it came from,
/// kept in <c>skinbuildertray.json</c> across restarts. Above it is the skin preset being built
/// (<see cref="Grid"/>, T13-3): its slots, filled from the tray, its character, and its sliders (T13-4).
/// </summary>
public sealed class SkinBuilderViewModel : ObservableObject
{
    public const string TabKey = "skin-builder";

    private readonly TextureStudioSectionViewModel _studio;
    private readonly Func<string?, string?>? _pickFolder;
    private SkinTrayStore? _store;
    private string? _notice;
    private bool _noticeIsWarning;
    private string? _lastFolder;

    /// <param name="pickFile">Opens an image file dialog (title, current file) for a slot; null in tests.</param>
    /// <param name="readCharacters">Which UV set each VaM character uses, as the plugin reported it (T8-3); may read the disk. Null when not known.</param>
    internal SkinBuilderViewModel(TextureStudioSectionViewModel studio, Func<string?, string?>? pickFolder,
        Func<string, string?, string?>? pickFile = null, Func<IReadOnlyList<CharacterUvSet>>? readCharacters = null)
    {
        _studio = studio;
        Grid = new SkinGridViewModel(studio, pickFile, readCharacters);
        _pickFolder = pickFolder;
        AddFolderCommand = new RelayCommand(AddFolderPicked, () => _pickFolder is not null);
        RemoveMissingCommand = new RelayCommand(RemoveMissing, () => Groups.Any(g => g.Items.Any(i => i.IsMissing)));
    }

    public string Key => TabKey;

    public string Title => "Skin Builder";

    public string Description =>
        "Gathers the maps the other tools make, to build one VaM skin preset per look. Every tool has a Send to Skin Builder button; the maps land in the tray below, and a whole skin fills the slots by itself.";

    /// <summary>U3-3: the page (settings, parts, preview and bottom bar) the Skin Builder is drawn from; made when the tab is first shown.</summary>
    public SkinBuilderPage Page => _page ??= new SkinBuilderPage(this, _studio);

    /// <summary>Tests: draws the Skin Builder from a page of their own (a procedural figure, no wait before the preview).</summary>
    public void UsePage(SkinBuilderPage page) => _page = page;

    private SkinBuilderPage? _page;

    /// <summary>The skin preset being built (T13-3): slots, character and genital blend, and the sliders (T13-4).</summary>
    public SkinGridViewModel Grid { get; }

    /// <summary>Every kind the kind picker offers, tile maps first.</summary>
    public static IReadOnlyList<SkinTrayKindChoice> KindChoices { get; } =
        [.. SkinTrayKinds.All.Select(k => new SkinTrayKindChoice(k, SkinTrayKinds.Label(k)))];

    /// <summary>The tray file, loaded on first use.</summary>
    public SkinTrayStore Store
    {
        get
        {
            if (_store is null)
            {
                _store = new SkinTrayStore(_studio.Paths.SkinTrayFile);
                var result = _store.Load();
                if (result.Status is DataFileLoadStatus.LoadedFromBackup or DataFileLoadStatus.Unreadable)
                    SetNotice(result.Status == DataFileLoadStatus.LoadedFromBackup
                        ? "The tray file couldn't be read; its previous copy was used. The unreadable file was kept beside it."
                        : "The tray file couldn't be read, so the tray starts empty. The unreadable file was kept beside it.", warning: true);
                Rebuild();
            }
            return _store;
        }
    }

    /// <summary>The tray: one group per send, newest first.</summary>
    public ObservableCollection<SkinTrayGroupViewModel> Groups { get; } = [];

    public bool HasGroups => Groups.Count > 0;

    /// <summary>Every map in the tray.</summary>
    public int MapCount => Groups.Sum(g => g.Items.Count);

    public string SummaryText
    {
        get
        {
            var maps = MapCount;
            var missing = Groups.Sum(g => g.Items.Count(i => i.IsMissing));
            if (maps == 0)
                return "The tray is empty.";
            var text = $"{Count(maps, "map")} from {Count(Groups.Count, "send")}";
            return missing > 0 ? $"{text}, {missing} missing" : text;
        }
    }

    /// <summary>What the last send, add or remove did, or why it couldn't; null before any.</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
                OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => _notice is not null;

    public bool NoticeIsWarning
    {
        get => _noticeIsWarning;
        private set => SetProperty(ref _noticeIsWarning, value);
    }

    /// <summary>Add from a job folder…: picks a job's output folder and adds its maps as one group.</summary>
    public ICommand AddFolderCommand { get; }

    /// <summary>Removes every map whose file is gone.</summary>
    public ICommand RemoveMissingCommand { get; }

    /// <summary>The tab is shown: the tray is read again from the disk state (files that went missing since).</summary>
    public void Refresh()
    {
        _ = Store;
        foreach (var item in Groups.SelectMany(g => g.Items))
            item.CheckMissing();
        Changed();
        Grid.Refresh();
    }

    /// <summary>
    /// Puts a send in the tray as one group and saves: a tool's run, or a job folder. Returns the line
    /// the sending tool shows. Nothing is copied or moved; a run already in the tray isn't added twice.
    /// </summary>
    /// <param name="character">The VaM character the maps' look named, or empty: it tells their UV set (T13-3).</param>
    public (bool Added, string Message) Send(SkinTrayGathered gathered, string runId = "", string character = "")
    {
        var store = Store;
        if (gathered.Items.Count == 0)
            return (false, gathered.Problem ?? "The run wrote no maps to send (only review sheets, masks and reports).");
        var label = Label(gathered.Tool, gathered.Source);
        if (store.FindSame(gathered.Items.Select(i => i.Path)) is { } same)
        {
            var message = $"These maps are already in the Skin Builder tray ({Label(same.Tool, same.Source)}).";
            SetNotice(message, warning: false);
            return (false, message);
        }
        var group = new SkinTrayGroup
        {
            Tool = gathered.Tool,
            Source = gathered.Source,
            Folder = gathered.Folder,
            RunId = runId,
            IsSet = gathered.IsSet,
            Character = character,
            Added = DateTimeOffset.Now,
            Items = [.. gathered.Items.Select(i => new SkinTrayItem { Path = i.Path, Kind = i.Kind })],
        };
        string result;
        var saved = true;
        try
        {
            store.Add(group);
            result = $"Sent {Count(group.Items.Count, "map")} to the Skin Builder tray: {label}{(group.IsSet ? ", as one set" : "")}.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            saved = false;
            result = $"Sent {Count(group.Items.Count, "map")} to the Skin Builder tray, but the tray couldn't be saved: {e.Message}";
        }
        Rebuild();
        result += Grid.OnSent(group);
        if (gathered.Problem is { } problem)
            result += " " + problem;
        SetNotice(result, warning: !saved || gathered.Problem is not null);
        return (true, result);
    }

    /// <summary>Adds a job's output folder as one group (a set job's folder arrives as one set).</summary>
    public (bool Added, string Message) AddFolder(string folder)
    {
        _lastFolder = folder;
        var gathered = SkinTrayGather.FromFolder(folder);
        if (gathered is null)
        {
            var message = $"No maps found in {Path.GetFileName(Path.TrimEndingDirectorySeparator(folder))}: choose the folder a job wrote its maps to.";
            SetNotice(message, warning: true);
            return (false, message);
        }
        return Send(gathered);
    }

    private void AddFolderPicked()
    {
        var start = _lastFolder ?? (Directory.Exists(_studio.Paths.StudioFolder) ? _studio.Paths.StudioFolder : null);
        if (_pickFolder?.Invoke(start) is { } folder)
            AddFolder(folder);
    }

    internal void RemoveGroup(SkinTrayGroupViewModel group)
    {
        Save(() => Store.RemoveGroup(group.Model.Id));
        Rebuild();
        SetNotice($"Removed {group.Header} from the tray. The files are left where they are.", warning: false);
    }

    internal void RemoveItem(SkinTrayItemViewModel item)
    {
        Save(() => Store.RemoveItem(item.Model.Id));
        Rebuild();
        SetNotice($"Removed {item.FileName} from the tray. The file is left where it is.", warning: false);
    }

    internal void SetKind(SkinTrayItemViewModel item, string kind) => Save(() => Store.SetKind(item.Model.Id, kind));

    private void RemoveMissing()
    {
        var count = 0;
        Save(() => count = Store.RemoveMissing(IsMissing));
        Rebuild();
        SetNotice(count == 0 ? "No missing maps." : $"Removed {Count(count, "missing map")} from the tray.", warning: false);
    }

    private void Save(Action change)
    {
        try
        {
            change();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetNotice($"The tray couldn't be saved: {e.Message}", warning: true);
        }
    }

    private void Rebuild()
    {
        if (_store is null)
            return;
        Groups.Clear();
        foreach (var group in _store.Groups)
            Groups.Add(new SkinTrayGroupViewModel(this, group));
        Changed();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(HasGroups));
        OnPropertyChanged(nameof(MapCount));
        OnPropertyChanged(nameof(SummaryText));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void SetNotice(string text, bool warning)
    {
        NoticeIsWarning = warning;
        Notice = text;
    }

    internal StudioWork Work => _studio.Work;

    internal void OpenFolder(string folder) => _studio.Runs.OpenFolder(folder);

    internal static string Label(string tool, string source) =>
        source.Length > 0 ? $"{SkinTrayTools.Label(tool)} · {source}" : SkinTrayTools.Label(tool);

    internal static bool IsMissing(string path)
    {
        try
        {
            return !File.Exists(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return true;
        }
    }

    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
}

/// <summary>One send in the tray: its tool and source, when, and its maps.</summary>
public sealed class SkinTrayGroupViewModel
{
    private readonly SkinBuilderViewModel _tray;

    internal SkinTrayGroupViewModel(SkinBuilderViewModel tray, SkinTrayGroup model)
    {
        _tray = tray;
        Model = model;
        Items = [.. model.Items.Select(i => new SkinTrayItemViewModel(tray, i))];
        RemoveCommand = new RelayCommand(() => _tray.RemoveGroup(this));
        OpenFolderCommand = new RelayCommand(() => _tray.OpenFolder(Model.Folder), () => HasFolder && Directory.Exists(Model.Folder));
        FillGridCommand = new RelayCommand(() => _tray.Grid.Fill(this), () => SkinGrid.CanFill(Model));
    }

    public SkinTrayGroup Model { get; }

    /// <summary>"Convert · hana": the tool and a short source label.</summary>
    public string Header => SkinBuilderViewModel.Label(Model.Tool, Model.Source);

    public string ToolLabel => SkinTrayTools.Label(Model.Tool);

    public string Source => Model.Source;

    /// <summary>A bulk set job's maps, arrived as one group.</summary>
    public bool IsSet => Model.IsSet;

    /// <summary>"12 maps, sent 2026-12-11 14:02".</summary>
    public string DetailText
    {
        get
        {
            var count = Items.Count == 1 ? "1 map" : $"{Items.Count} maps";
            var missing = Items.Count(i => i.IsMissing);
            var when = Model.Added == default ? "" : ", sent " + Model.Added.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            return count + (missing > 0 ? $" ({missing} missing)" : "") + when;
        }
    }

    public string? Folder => HasFolder ? Model.Folder : null;

    public bool HasFolder => Model.Folder.Length > 0;

    public IReadOnlyList<SkinTrayItemViewModel> Items { get; }

    public ICommand RemoveCommand { get; }

    public ICommand OpenFolderCommand { get; }

    /// <summary>Fill grid: puts the group's maps in their slots of the skin preset (T13-3).</summary>
    public ICommand FillGridCommand { get; }
}

/// <summary>One map in the tray: thumbnail, what it is (the user can change it), file name, and whether the file is still there.</summary>
public sealed class SkinTrayItemViewModel : ObservableObject
{
    /// <summary>The thumbnail's width in pixels.</summary>
    public const int ThumbnailSize = 72;

    private readonly SkinBuilderViewModel _tray;
    private ImageSource? _thumbnail;
    private bool _loading;
    private bool _isMissing;

    internal SkinTrayItemViewModel(SkinBuilderViewModel tray, SkinTrayItem model)
    {
        _tray = tray;
        Model = model;
        _isMissing = SkinBuilderViewModel.IsMissing(model.Path);
        RemoveCommand = new RelayCommand(() => _tray.RemoveItem(this));
    }

    public SkinTrayItem Model { get; }

    public string Path => Model.Path;

    public string FileName => System.IO.Path.GetFileName(Model.Path);

    /// <summary>The kind's id; setting it saves the tray.</summary>
    public string Kind
    {
        get => Model.Kind;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value == Model.Kind)
                return;
            _tray.SetKind(this, value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(KindLabel));
            OnPropertyChanged(nameof(SelectedKind));
        }
    }

    /// <summary>"Face D", "Makeup detail", …</summary>
    public string KindLabel => SkinTrayKinds.Label(Model.Kind);

    /// <summary>The kind picker's choices: every known kind, plus this map's own when this version doesn't know it.</summary>
    public IReadOnlyList<SkinTrayKindChoice> KindChoices =>
        SkinBuilderViewModel.KindChoices.Any(c => c.Id == Model.Kind)
            ? SkinBuilderViewModel.KindChoices
            : [.. SkinBuilderViewModel.KindChoices, new SkinTrayKindChoice(Model.Kind, SkinTrayKinds.Label(Model.Kind))];

    public SkinTrayKindChoice? SelectedKind
    {
        get => KindChoices.FirstOrDefault(c => c.Id == Model.Kind);
        set
        {
            if (value is not null)
                Kind = value.Id;
        }
    }

    /// <summary>True when the file isn't there any more (moved, renamed or deleted): shown as missing, never a crash.</summary>
    public bool IsMissing
    {
        get => _isMissing;
        private set
        {
            if (SetProperty(ref _isMissing, value))
            {
                _thumbnail = null;
                _loading = false;
                OnPropertyChanged(nameof(Thumbnail));
            }
        }
    }

    internal void CheckMissing() => IsMissing = SkinBuilderViewModel.IsMissing(Model.Path);

    /// <summary>A small thumbnail, decoded off the UI thread on first use; null while loading, when missing or unreadable.</summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (_thumbnail is null && !_loading && !_isMissing)
            {
                _loading = true;
                _ = LoadAsync();
            }
            return _thumbnail;
        }
    }

    public ICommand RemoveCommand { get; }

    private async Task LoadAsync()
    {
        ImageSource? image;
        try
        {
            image = await _tray.Work.Run(() => Decode(Model.Path));
        }
        catch (Exception)
        {
            image = null;
        }
        if (image is null)
            return;
        _thumbnail = image;
        OnPropertyChanged(nameof(Thumbnail));
    }

    /// <summary>The file at thumbnail size, or null when it can't be read; run off the UI thread.</summary>
    internal static ImageSource? Decode(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = ThumbnailSize;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
