using System.IO;
using System.ComponentModel;
using System.Windows.Media;
using VarManager.App.Shell;
using VarManager.App.TextureSets;
using VarManager.Core.Shared;
using VarManager.Core.TextureSets;
using VarManager.Core.User;
using VarManager.Textures.Daz;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Where the Texture Studio's jobs write and cache (T9-1): all in app data. Outputs go under the
/// staging folder (<see cref="TextureOutputRoots"/>, texture rule 2); caches are rebuildable.
/// </summary>
public sealed class TextureStudioPaths
{
    /// <summary>The studio's folder inside the staging folder.</summary>
    public const string StudioFolderName = "studio";

    /// <summary>The cache folder's name inside VarManagerData (UV maps, masks, correspondences; safe to delete).</summary>
    public const string CacheFolderName = "TextureCache";

    /// <param name="dataDirectory">The VarManagerData folder, for the DAZ files folder in it; null when there is none.</param>
    /// <param name="historyFile">The job history (T9-4); <c>studiohistory.json</c> next to the staging folder when null.</param>
    public TextureStudioPaths(TextureOutputRoots roots, string cacheFolder, string? dataDirectory = null, string? historyFile = null)
    {
        Roots = roots;
        CacheFolder = Path.GetFullPath(cacheFolder);
        DataDirectory = dataDirectory is null ? null : Path.GetFullPath(dataDirectory);
        HistoryFile = Path.GetFullPath(historyFile ?? Path.Combine(Path.GetDirectoryName(roots.Staging)!, StudioHistory.FileName));
    }

    /// <summary>The paths for a VarManagerData folder.</summary>
    public static TextureStudioPaths ForDataFolder(string dataDirectory) =>
        new(TextureOutputRoots.ForDataFolder(dataDirectory), Path.Combine(dataDirectory, CacheFolderName), dataDirectory);

    /// <summary>The VarManagerData folder, or null when the paths weren't made for one.</summary>
    public string? DataDirectory { get; }

    /// <summary>The app's DAZ files folder (<c>VarManagerData\DAZ files</c>, T2-2), or null without a data folder.</summary>
    public string? DazFilesFolder => DataDirectory is null ? null : DazDropFolder.PathIn(DataDirectory);

    public TextureOutputRoots Roots { get; }

    /// <summary><c>TextureStaging\studio</c>: each tab's jobs write into a subfolder named after the tab.</summary>
    public string StudioFolder => Path.Combine(Roots.Staging, StudioFolderName);

    /// <summary>Where Save puts job files: <c>TextureStaging\studio\jobs</c>.</summary>
    public string JobsFolder => Path.Combine(StudioFolder, "jobs");

    public string CacheFolder { get; }

    /// <summary>The job history file (T9-4): <c>VarManagerData\studiohistory.json</c>.</summary>
    public string HistoryFile { get; }

    /// <summary>The Cleanup tab's choices per look (T9-2): <c>cleanupchoices.json</c> next to the history file.</summary>
    public string ChoicesFile => Path.Combine(Path.GetDirectoryName(HistoryFile)!, CleanupChoicesStore.FileName);

    /// <summary>The Cleanup tab's painted masks (T9-2b): <c>CleanupMasks</c> next to the choices file (in the D18-4 backup).</summary>
    public string CleanupMasksFolder => Path.Combine(Path.GetDirectoryName(HistoryFile)!, CleanupChoicesStore.MasksFolderName);

    /// <summary>The Skin Builder tray (T13-2): <c>skinbuildertray.json</c> next to the history file.</summary>
    public string SkinTrayFile => Path.Combine(Path.GetDirectoryName(HistoryFile)!, VarManager.Core.SkinBuilder.SkinTrayStore.FileName);

    /// <summary>The skin preset being built (T13-3): <c>skinbuilder.json</c> next to the tray.</summary>
    public string SkinGridFile => Path.Combine(Path.GetDirectoryName(HistoryFile)!, VarManager.Core.SkinBuilder.SkinGridStore.FileName);

    /// <summary>The user's slider profiles (T13-4): <c>skinprofiles.json</c> next to the tray.</summary>
    public string SkinProfilesFile => Path.Combine(Path.GetDirectoryName(HistoryFile)!, VarManager.Core.SkinBuilder.SkinProfileStore.FileName);
}

/// <summary>
/// Where the Texture Studio does work that may read the disk (the texture set catalog, a skin folder,
/// the job checks, review sheets): <see cref="Background"/> runs it on the thread pool so the UI never
/// waits; <see cref="Inline"/> runs it at once, for tests that step through the screen.
/// </summary>
public class StudioWork
{
    public static readonly StudioWork Background = new();

    public static readonly StudioWork Inline = new InlineWork();

    public virtual Task<T> Run<T>(Func<T> work) => Task.Run(work);

    private sealed class InlineWork : StudioWork
    {
        public override Task<T> Run<T>(Func<T> work)
        {
            try
            {
                return Task.FromResult(work());
            }
            catch (Exception e)
            {
                return Task.FromException<T>(e);
            }
        }
    }
}

/// <summary>
/// The Texture Studio screen (T9-1, docs/phase2/SPEC.md): a look picker, a body set picker (favorites
/// first, from the T8-1 texture set index) and the tabs Body swap, Cleanup, Brows and Convert. Each tab
/// builds a job.json from the pickers and its options; the jobs are the Phase 2 job types, so the UI
/// only builds job files (SPEC 2). Each tab runs its job here too, with progress, cancel and a
/// history per look (T9-4, <see cref="StudioRunner"/>).
/// </summary>
public sealed class TextureStudioSectionViewModel : SectionViewModel
{
    public const string SectionKey = "texture-studio";

    private readonly Func<IReadOnlyList<TextureSetEntry>> _buildCatalog;
    private readonly Action? _checkDazAgain;
    private readonly Action<string>? _openFolder;
    private IReadOnlyList<TextureSetEntry> _sets = [];
    private bool _stale = true;
    private DazLibraryScan? _dazScan;
    private StudioTabViewModel _selectedTab;
    private int _loadVersion;
    private bool _isLoading;

    /// <param name="buildCatalog">The texture sets now (<see cref="TextureSetCatalog.Build"/> over the index and your own content).</param>
    /// <param name="pickFolder">Opens a folder dialog (Convert's skin folder); null in tests.</param>
    /// <param name="work">Where disk work runs; <see cref="StudioWork.Background"/> when null.</param>
    /// <param name="checkDazAgain">Runs the DAZ scan again (Settings' scan, which hands its result to <see cref="SetDazScan"/>); null in tests.</param>
    /// <param name="openFolder">Opens a folder in Explorer; null in tests.</param>
    /// <param name="registry">The job types runs use (T9-4); vmtex's own (<see cref="JobRegistry.CreateDefault"/>) when null.</param>
    /// <param name="pickFile">Opens an image file dialog (title, current file) for a loose map (T9-6); null in tests.</param>
    /// <param name="characters">Which UV set each VaM character uses (T8-3's store, as the plugin reported it), for the Skin Builder (T13-3); read off the UI thread. Null in tests.</param>
    /// <param name="genitals">The donor settings, VaM folder and library donors for the genitals step (T11-8d); null leaves the step out.</param>
    public TextureStudioSectionViewModel(
        Func<IReadOnlyList<TextureSetEntry>> buildCatalog,
        UserStore user,
        Func<TextureSetEntry, CancellationToken, Task<ImageSource?>> loadThumbnail,
        TextureStudioPaths paths,
        Func<string?, string?>? pickFolder = null,
        StudioWork? work = null,
        Action? checkDazAgain = null,
        Action<string>? openFolder = null,
        JobRegistry? registry = null,
        Func<string, string?, string?>? pickFile = null,
        StudioGenitalsHost? genitals = null,
        Func<IReadOnlyList<CharacterUvSet>>? characters = null)
        : base(SectionKey, "Texture Studio", "")
    {
        Description = "";
        _buildCatalog = buildCatalog;
        User = user;
        _checkDazAgain = checkDazAgain;
        _openFolder = openFolder;
        Work = work ?? StudioWork.Background;
        Paths = paths;
        Runs = new StudioRunner(paths, registry);
        if (openFolder is not null)
            Runs.OpenFolder = openFolder;
        // A run killed while writing a file leaves a .tmp; only those, only under the studio folder.
        Runs.SweepTempFiles();
        Runs.BusyChanged += (_, _) => OnPropertyChanged(nameof(IsIdle));
        // Leaving the screen gives the previews' decoded maps back (T9-3); they are decoded again when needed.
        PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(IsSelected) && !IsSelected)
                PreviewRenderer.Cache.Clear();
            // T13-4: a slider changed in the last moment is saved when its tab or the screen is left.
            if ((e.PropertyName == nameof(IsSelected) && !IsSelected) || (e.PropertyName == nameof(IsSkinBuilderSelected) && !IsSkinBuilderSelected))
                SkinBuilder?.Grid.Sliders.Flush();
        };
        // A look is the character whose face is kept: a preset or a scene's Person. A body set can be any set.
        Looks = new TextureSetPickerViewModel(() => _sets.Where(s => s.Kind != TextureSetKind.Folder).ToList(), user, loadThumbnail);
        BodySets = new TextureSetPickerViewModel(() => _sets, user, loadThumbnail);
        Looks.PropertyChanged += OnPickerChanged;
        BodySets.PropertyChanged += OnPickerChanged;
        // Loose map files (T9-6): picked by hand, anywhere on disk, on top of (or instead of) the picker's set.
        LookMaps = new LooseMapsViewModel("look", pickFile, pickFolder, Work, () => OnLooseChanged(nameof(Look)));
        BodyMaps = new LooseMapsViewModel("body set", pickFile, pickFolder, Work, () => OnLooseChanged(nameof(BodySet)));
        LookMaps.FolderChosen += (_, _) => Looks.Selected = null;
        BodyMaps.FolderChosen += (_, _) => BodySets.Selected = null;

        // T11-8d: the genitals donor list, shared by the tabs that make a torso.
        if (genitals is not null)
            GenitalDonors = new GenitalDonorListViewModel(this, genitals);

        BodySwap = new BodySwapTabViewModel(this);
        Cleanup = new CleanupTabViewModel(this);
        Brows = new BrowsTabViewModel(this);
        Convert = new ConvertTabViewModel(this, pickFolder);
        Tabs = [BodySwap, Cleanup, Brows, Convert];
        // T13-2: the Skin Builder, where every tool sends its maps; a tab of its own, not a job tab.
        SkinBuilder = new SkinBuilderViewModel(this, pickFolder, pickFile, characters);
        Pages = [.. Tabs, SkinBuilder];
        _selectedTab = BodySwap;
        RefreshTabs();
        UpdateDetail();
    }

    /// <summary>U3-2: the tabs have their own title row and one "How to use this" button, so no area label and no separate pane button.</summary>
    public override bool ShowsAreaLabel => false;

    public override bool ShowsDetailToggle => false;

    /// <summary>U3-2: the guide in the detail pane is opened with "How to use this"; it starts closed.</summary>
    public override bool StartsWithDetailPaneClosed => true;

    public TextureStudioPaths Paths { get; }

    /// <summary>The genitals donor list and the genitals step's switch (T11-8d), or null when the app gave no genitals host.</summary>
    public GenitalDonorListViewModel? GenitalDonors { get; }

    /// <summary>The user's data: texture set favorites and the material choice per set (T6-3).</summary>
    internal UserStore User { get; }

    /// <summary>Runs the tabs' jobs and keeps their history (T9-4).</summary>
    public StudioRunner Runs { get; }

    /// <summary>Renders the tabs' previews (T9-3) over one cache of decoded maps, shared by every tab.</summary>
    public StudioPreviewRenderer PreviewRenderer { get; } = new(new PreviewImageCache());

    /// <summary>No job is running: the pickers and the tabs' options can change.</summary>
    public bool IsIdle => !Runs.IsBusy;

    /// <summary>The texture sets the pickers list now (for the history's newer-package check).</summary>
    internal IReadOnlyList<TextureSetEntry> Sets => _sets;

    /// <summary>Runs the catalog build and the tabs' disk work off the UI thread.</summary>
    public StudioWork Work { get; }

    /// <summary>True while the texture sets are being built.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>The look to work on: presets and scenes with skin textures.</summary>
    public TextureSetPickerViewModel Looks { get; }

    /// <summary>The set to take the body from (Body swap): every texture set, favorites first.</summary>
    public TextureSetPickerViewModel BodySets { get; }

    /// <summary>The look the tabs work on: the picked one with its loose map files (T9-6), or only loose files.</summary>
    public TextureSetEntry? Look => LookMaps.Apply(Looks.Selected?.Entry);

    /// <summary>The body set Body swap works on: the picked one with its loose map files, or only loose files.</summary>
    public TextureSetEntry? BodySet => BodyMaps.Apply(BodySets.Selected?.Entry);

    /// <summary>The look's loose map files (T9-6): any slot set to a file anywhere on disk, or a folder as the set.</summary>
    public LooseMapsViewModel LookMaps { get; }

    /// <summary>The body set's loose map files (T9-6), for Body swap.</summary>
    public LooseMapsViewModel BodyMaps { get; }

    public BodySwapTabViewModel BodySwap { get; }

    public CleanupTabViewModel Cleanup { get; }

    public BrowsTabViewModel Brows { get; }

    public ConvertTabViewModel Convert { get; }

    /// <summary>The job tabs: Body swap, Cleanup, Brows and Convert.</summary>
    public IReadOnlyList<StudioTabViewModel> Tabs { get; }

    /// <summary>The Skin Builder tab (T13): the tray every tool sends its maps to.</summary>
    public SkinBuilderViewModel SkinBuilder { get; }

    /// <summary>What the tab strip shows: the job tabs, then the Skin Builder.</summary>
    public IReadOnlyList<object> Pages { get; }

    private bool _isSkinBuilderSelected;

    /// <summary>True while the Skin Builder tab is shown (the look pickers are hidden: it reads no look).</summary>
    public bool IsSkinBuilderSelected => _isSkinBuilderSelected;

    /// <summary>The tab on screen: a job tab (<see cref="SelectedTab"/>) or the Skin Builder.</summary>
    public object SelectedPage
    {
        get => _isSkinBuilderSelected ? SkinBuilder : _selectedTab;
        set
        {
            if (value == SkinBuilder)
            {
                if (_isSkinBuilderSelected)
                    return;
                _isSkinBuilderSelected = true;
                PagesChanged();
                SkinBuilder.Refresh();
            }
            else if (value is StudioTabViewModel tab)
            {
                var was = _isSkinBuilderSelected;
                _isSkinBuilderSelected = false;
                if (tab == _selectedTab)
                {
                    if (!was)
                        return;
                    PagesChanged();
                    tab.Refresh();
                }
                else
                    SelectedTab = tab;
            }
        }
    }

    private void PagesChanged()
    {
        OnPropertyChanged(nameof(SelectedPage));
        OnPropertyChanged(nameof(IsSkinBuilderSelected));
        OnPropertyChanged(nameof(ShowsBodySet));
        OnPropertyChanged(nameof(ShowsPickers));
        UpdateDetail();
    }

    /// <summary>The job tab shown (or last shown, while the Skin Builder is on screen).</summary>
    public StudioTabViewModel SelectedTab
    {
        get => _selectedTab;
        set
        {
            if (value is not null && _isSkinBuilderSelected && value == _selectedTab)
            {
                SelectedPage = value;
                return;
            }
            if (value is not null && SetProperty(ref _selectedTab, value))
            {
                _isSkinBuilderSelected = false;
                OnPropertyChanged(nameof(SelectedPage));
                OnPropertyChanged(nameof(IsSkinBuilderSelected));
                // What the tab reads of a look (T9-7): Brows lists only looks with a face diffuse, by their face maps.
                Looks.Scope = value.LookScope;
                LookMaps.ShownZones = value.LookScope?.Zones;
                OnPropertyChanged(nameof(ShowsBodySet));
                OnPropertyChanged(nameof(ShowsPickers));
                UpdateDetail();
                value.Refresh();
            }
        }
    }

    /// <summary>
    /// T9-8: the detail pane shows the selected tab's guide; on Cleanup, the list of every change the next
    /// clean makes (T7-7, <see cref="CleanupDetailsViewModel"/>) sits below it.
    /// </summary>
    private void UpdateDetail()
    {
        if (_isSkinBuilderSelected)
        {
            Detail = _skinBuilderDetail ??= new StudioDetailViewModel(SkinBuilder, StudioGuide.For(SkinBuilder.Key, SkinBuilder.Title), null, () => DetailPane);
            return;
        }
        if (!_details.TryGetValue(_selectedTab, out var detail))
        {
            detail = new StudioDetailViewModel(_selectedTab, StudioGuide.For(_selectedTab.Key, _selectedTab.Title),
                _selectedTab == Cleanup ? Cleanup.Details : null, () => DetailPane);
            _details[_selectedTab] = detail;
        }
        Detail = detail;
    }

    /// <summary>The detail pane content per tab (T9-8), made the first time the tab is shown.</summary>
    private readonly Dictionary<StudioTabViewModel, StudioDetailViewModel> _details = [];

    private StudioDetailViewModel? _skinBuilderDetail;

    /// <summary>What the detail pane shows now: the selected tab's guide and its own detail.</summary>
    public StudioDetailViewModel StudioDetail => (StudioDetailViewModel)Detail!;

    /// <summary>Asks the user a yes/no question (Cleanup's Reset, deleting a slider profile); null answers yes (tests).</summary>
    public Func<string, bool>? Confirm
    {
        get => Cleanup.Confirm;
        set => Cleanup.Confirm = value;
    }

    /// <summary>The body set picker matters only to Body swap.</summary>
    public bool ShowsBodySet => !_isSkinBuilderSelected && _selectedTab == BodySwap;

    /// <summary>Convert reads a folder of DAZ skin files, not the library's sets; the Skin Builder reads its tray.</summary>
    public bool ShowsPickers => !_isSkinBuilderSelected && _selectedTab != Convert;

    /// <summary>What the last DAZ library scan found (Settings runs it); null before the first scan ends.</summary>
    public DazLibraryScan? DazScan => _dazScan;

    /// <summary>Takes a new DAZ scan (from Settings) and rebuilds the tabs' jobs.</summary>
    public void SetDazScan(DazLibraryScan? scan)
    {
        _dazScan = scan;
        OnPropertyChanged(nameof(DazScan));
        Convert.OnDazScanChanged();
        RefreshTabs();
    }

    /// <summary>True while Settings' DAZ scan runs; the DAZ files card says it is looking and Check again is off.</summary>
    public bool IsDazScanning { get; private set; }

    /// <summary>Why the last DAZ scan failed, or null.</summary>
    public string? DazScanError { get; private set; }

    /// <summary>Takes whether a DAZ scan runs now and why the last one failed (from Settings), and rebuilds the tab on screen.</summary>
    public void SetDazScanState(bool scanning, string? error)
    {
        if (IsDazScanning == scanning && DazScanError == error)
            return;
        IsDazScanning = scanning;
        DazScanError = error;
        OnPropertyChanged(nameof(IsDazScanning));
        OnPropertyChanged(nameof(DazScanError));
        RefreshTabs();
    }

    public bool CanCheckDazAgain => _checkDazAgain is not null;

    /// <summary>
    /// Check again on a tab's DAZ files card: the scan Settings runs (off the UI thread), which clears
    /// the scan while it looks and hands the new one to <see cref="SetDazScan"/>.
    /// </summary>
    public void CheckDazAgain() => _checkDazAgain?.Invoke();

    public bool CanOpenFolder => _openFolder is not null;

    /// <summary>Opens <paramref name="folder"/> in Explorer (opening a window, not a file action).</summary>
    public void OpenFolder(string folder) => _openFolder?.Invoke(folder);

    /// <summary>The library changed (a refresh): the sets are built again the next time the screen shows.</summary>
    public void Invalidate()
    {
        _stale = true;
        if (IsSelected)
            _ = ReloadAsync();
    }

    public override void OnActivated()
    {
        if (_stale)
            _ = ReloadAsync();
        else
            RefreshTabs();
    }

    /// <summary>
    /// Builds the texture sets again off the UI thread (<see cref="Work"/>), then reloads both pickers,
    /// keeping their selections. A reload started later wins over one still running.
    /// </summary>
    public async Task ReloadAsync()
    {
        _stale = false;
        var version = ++_loadVersion;
        IsLoading = true;
        IReadOnlyList<TextureSetEntry> sets;
        try
        {
            sets = await Work.Run(_buildCatalog);
        }
        catch
        {
            _stale = true;
            throw;
        }
        finally
        {
            if (version == _loadVersion)
                IsLoading = false;
        }
        if (version != _loadVersion)
            return;
        _sets = sets;
        Looks.Reload();
        BodySets.Reload();
        // T11-8d: the library's donors may have changed; checked donors come from the cache.
        if (GenitalDonors is { IsLoaded: true } donors)
            donors.Reload();
        RefreshTabs();
    }

    private void OnPickerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(TextureSetPickerViewModel.Selected))
            return;
        if (sender == Looks)
        {
            // Another look: the maps decoded for the previews belong to the last one (T9-3).
            PreviewRenderer.Cache.Clear();
            LookMaps.OnPickerChanged(Looks.Selected?.Entry);
        }
        else
            BodyMaps.OnPickerChanged(BodySets.Selected?.Entry);
        OnPropertyChanged(sender == Looks ? nameof(Look) : nameof(BodySet));
        RefreshTabs();
    }

    private void OnLooseChanged(string property)
    {
        if (property == nameof(Look))
            PreviewRenderer.Cache.Clear();
        OnPropertyChanged(property);
        RefreshTabs();
    }

    /// <summary>Only the tab on screen is built again; another is when it is selected (<see cref="SelectedTab"/>).</summary>
    private void RefreshTabs()
    {
        if (_isSkinBuilderSelected)
            SkinBuilder.Refresh();
        else
            _selectedTab.Refresh();
    }
}
