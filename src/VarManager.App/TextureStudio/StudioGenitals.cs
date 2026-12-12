using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.Core.Settings;
using VarManager.Core.TextureSets;
using VarManager.Textures.Genitals;
using VarManager.Textures.Jobs;
using VarManager.Textures.Tone;

namespace VarManager.App.TextureStudio;

/// <summary>
/// What the Texture Studio needs from the app for the genitals tile (T11-8d): the donor settings
/// (settings.json <c>genitals</c>, T11-8b) and how to save them, the VaM folder (VaM's FemaleBase maps,
/// read in place), the donors the texture-set index knows, and a file dialog for adding a donor.
/// </summary>
public sealed class StudioGenitalsHost
{
    /// <summary>The live <c>genitals</c> settings (the default donor and the added files), read on every use.</summary>
    public required Func<GenitalDonorSettings> Settings { get; init; }

    /// <summary>Saves settings.json after the default or the added files changed.</summary>
    public Action SaveSettings { get; init; } = () => { };

    /// <summary>The VaM folder from settings, or null when it isn't set.</summary>
    public required Func<string?> VamRoot { get; init; }

    /// <summary>The donors the texture-set index knows (<see cref="GenitalDonorFinder.FromLibrary"/>), given the sets now; null: none.</summary>
    public Func<IReadOnlyList<TextureSetEntry>, IReadOnlyList<GenitalDonorSource>>? FromLibrary { get; init; }

    /// <summary>Opens an image file dialog (title, current file) to add a donor; null in tests that don't add.</summary>
    public Func<string, string?, string?>? PickFile { get; init; }
}

/// <summary>One donor in the picker (T11-8d): its thumbnail, name, where it is from, and whether it can be used.</summary>
public sealed class GenitalDonorItem : ObservableObject
{
    private bool _isDefault;
    private bool _isLookChoice;

    public GenitalDonorItem(GenitalDonor donor, ImageSource? thumbnail)
    {
        Donor = donor;
        Thumbnail = thumbnail;
    }

    public GenitalDonor Donor { get; }

    public string Key => Donor.Key;

    public string Name => Donor.Name;

    /// <summary>"VaM's own maps", "In your library: Creator.Package.3", "Added by you".</summary>
    public string Origin => Donor.Source.Origin switch
    {
        GenitalDonorOrigin.VamFallback => "VaM's own maps",
        GenitalDonorOrigin.Library => $"In your library: {Donor.Source.Location}",
        _ => "Added by you",
    };

    public ImageSource? Thumbnail { get; }

    /// <summary>True when the tile can use it; a refused donor is shown, with the reason, and can't be picked.</summary>
    public bool IsValid => Donor.Valid;

    /// <summary>Why it can't be used, or null.</summary>
    public string? Problem => Donor.Problems.Count > 0 ? Donor.Problems[0] : null;

    /// <summary>Hair in its islands, a map of another size: things to know that don't stop it being used; null when none.</summary>
    public string? Warning => Donor.Warnings.Count > 0 ? string.Join(" ", Donor.Warnings) : null;

    public bool HasWarning => Warning is not null;

    /// <summary>Where it is and the check's numbers, for the tooltip.</summary>
    public string ToolTip => string.Join(Environment.NewLine, new[] { Name, Origin, Donor.Source.Location, Problem, Warning, Donor.Report }
        .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());

    /// <summary>The default donor (settings).</summary>
    public bool IsDefault
    {
        get => _isDefault;
        internal set => SetProperty(ref _isDefault, value);
    }

    /// <summary>The donor chosen for the look (or skin folder) on screen (user.json).</summary>
    public bool IsLookChoice
    {
        get => _isLookChoice;
        internal set => SetProperty(ref _isLookChoice, value);
    }
}

/// <summary>
/// The genitals donor list of the Texture Studio (T11-8d), shared by the tabs: VaM's FemaleBase, the
/// donors the texture-set index knows and the files you added, each checked by
/// <see cref="GenitalDonorCatalog"/> (T11-8b, cached in app data) with its thumbnail; the default donor
/// (settings) and the genitals step's switch. The check reads images, so the list is built off the UI
/// thread (<see cref="StudioWork"/>) the first time a tab with the step is shown, and again on
/// <see cref="ReloadCommand"/> or after a donor is added.
/// </summary>
public sealed class GenitalDonorListViewModel : ObservableObject
{
    private readonly TextureStudioSectionViewModel _studio;
    private readonly StudioGenitalsHost _host;
    private bool _isOn;
    private bool _isLoading;
    private bool _loaded;
    private string? _problem;
    private string? _template;
    private string? _femaleBase;
    private int _version;

    /// <summary>The VaM folder from settings, or null when it isn't set.</summary>
    internal string? VamRoot => _host.VamRoot();

    internal GenitalDonorListViewModel(TextureStudioSectionViewModel studio, StudioGenitalsHost host)
    {
        _studio = studio;
        _host = host;
        // SPEC T11-8 3.4: the step is made automatically when a default donor exists; anyone can switch it on.
        _isOn = !string.IsNullOrWhiteSpace(host.Settings().DefaultDonor);
        ReloadCommand = new RelayCommand(Reload, () => !_isLoading && _studio.IsIdle);
        AddDonorCommand = new RelayCommand(AddDonor, () => _host.PickFile is not null && !_isLoading && _studio.IsIdle);
    }

    /// <summary>Raised on the UI thread when the list, the default or the switch changed; the tabs' steps update.</summary>
    public event EventHandler? Changed;

    /// <summary>The donors, VaM's FemaleBase first; empty until the first load ends.</summary>
    public ObservableCollection<GenitalDonorItem> Items { get; } = [];

    /// <summary>Whether Run builds the genitals tile after a run that makes a torso (Convert, Body swap, a torso clean).</summary>
    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (SetProperty(ref _isOn, value))
            {
                if (value)
                    EnsureLoaded();
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>True once a load has ended (whatever it found).</summary>
    public bool IsLoaded => _loaded;

    /// <summary>
    /// Why no genitals tile can be built at all (the template isn't in the DAZ files folder, the VaM
    /// folder isn't set, VaM's FemaleBase maps are missing); null when it can.
    /// </summary>
    public string? Problem
    {
        get => _problem;
        private set
        {
            if (SetProperty(ref _problem, value))
                OnPropertyChanged(nameof(HasProblem));
        }
    }

    public bool HasProblem => _problem is not null;

    /// <summary>The genitals UV template found by the last load, or null.</summary>
    public string? TemplatePath => _template;

    /// <summary>The default donor's key (settings), or FemaleBase when none is set.</summary>
    public string DefaultKey => GenitalDonorKeys.Resolve(null, null, _host.Settings().DefaultDonor);

    /// <summary>The load in progress (or the last one, done); tests await it.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    public ICommand ReloadCommand { get; }

    public ICommand AddDonorCommand { get; }

    /// <summary>Starts the first load unless one ran or runs.</summary>
    public void EnsureLoaded()
    {
        if (!_loaded && !_isLoading)
            Pending = LoadAsync();
    }

    /// <summary>Loads the list again (Check again, a library reload); a run's genitals step waits for it through <see cref="Pending"/>.</summary>
    public void Reload() => Pending = LoadAsync();

    /// <summary>The donor chosen for a look or skin folder (user.json), or null when it uses the default.</summary>
    public string? LookChoice(string? subject) => _studio.User.GenitalDonor(subject);

    /// <summary>
    /// The donor the tile uses for <paramref name="subject"/> (T11-8b's order: the look's choice, then the
    /// default, then FemaleBase); <paramref name="note"/> says so when a chosen donor is gone or refused.
    /// Null before the list is loaded, or when not even FemaleBase can be used.
    /// </summary>
    public GenitalDonor? Pick(string? subject, out string? note)
    {
        note = null;
        if (!_loaded)
            return null;
        return GenitalDonorCatalog.Pick(Items.Select(i => i.Donor).ToList(), null, LookChoice(subject), _host.Settings().DefaultDonor, out note);
    }

    /// <summary>Remembers the donor for a look or skin folder (user.json); null forgets it, so the default is used.</summary>
    public void SetLookChoice(string subject, string? key)
    {
        _studio.User.SetGenitalDonor(subject, key);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Makes a donor the default (settings.json). FemaleBase is stored as no default, as before T11-8d.</summary>
    public void SetDefault(string key)
    {
        _host.Settings().DefaultDonor = GenitalDonorKeys.IsFemaleBase(key) ? null : key;
        _host.SaveSettings();
        MarkFlags();
        OnPropertyChanged(nameof(DefaultKey));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// The genitals-tile job (T11-8c) for one torso set and a donor, without its output folder; null when
    /// the template or VaM's FemaleBase folder isn't known (<see cref="Problem"/>).
    /// </summary>
    /// <param name="featureColour">The <c>featureColour</c> the torso was made with (<see cref="GenitalsTorsos.ColourOf"/>); null when its run isn't known.</param>
    public JobFile? CreateJob(IReadOnlyDictionary<string, string> torso, GenitalDonor donor, string? featureColour = ToneFeatureStyle.Skin)
    {
        if (_template is null || _femaleBase is null || !torso.ContainsKey(TextureSlots.Diffuse))
            return null;
        var job = GenitalsTileJob.Create(_template, torso, donor, _femaleBase, _studio.Paths.CacheFolder);
        job.Output = "";
        var colour = TileColour(featureColour);
        if (colour != ToneFeatureStyle.Skin)
            job.Parameters["featureColour"] = colour;
        if (featureColour is null)
            job.Parameters["featureColourNote"] = "The torso doesn't come from a Body swap run in the history, so the genitals weren't given a colour of their own (As the skin).";
        else if (featureColour == ToneFeatureStyle.Look)
            job.Parameters["featureColourNote"] = "The torso was made with Like the look's own; a genitals tile from a donor gets Natural instead.";
        return job;
    }

    /// <summary>
    /// T5-6: the genitals tile's colour for a torso's: the same, but natural for "like the look's own" (the tile
    /// comes from a donor, not from the look), and the skin's when the torso's isn't known.
    /// </summary>
    internal static string TileColour(string? torsoColour) =>
        torsoColour is null ? ToneFeatureStyle.Skin : torsoColour == ToneFeatureStyle.Look ? ToneFeatureStyle.Natural : torsoColour;

    /// <summary>Adds a genitals diffuse map you pick to the donor list (settings <c>genitals.addedDonors</c>), then checks the list again.</summary>
    private void AddDonor()
    {
        if (_host.PickFile?.Invoke("Choose a genitals diffuse map to add as a donor", null) is not { } path)
            return;
        AddDonor(path);
    }

    /// <summary>Adds a file or folder to the donor list (settings), once, and loads the list again.</summary>
    public Task AddDonor(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Task.CompletedTask;
        }
        var settings = _host.Settings();
        var added = settings.AddedDonors ?? [];
        if (!added.Any(a => GenitalDonorKeys.Same(a, full)))
        {
            added.Add(full);
            settings.AddedDonors = added;
            _host.SaveSettings();
        }
        return Pending = LoadAsync();
    }

    private sealed record Loaded(string? Problem, string? Template, string? FemaleBase, IReadOnlyList<(GenitalDonor Donor, ImageSource? Thumbnail)> Donors);

    /// <summary>Finds and checks every donor off the UI thread; a load started later wins over one still running.</summary>
    public async Task LoadAsync()
    {
        var version = ++_version;
        IsLoading = true;
        var vam = _host.VamRoot();
        var added = _host.Settings().AddedDonors?.ToList() ?? [];
        var sets = _studio.Sets;
        var fromLibrary = _host.FromLibrary;
        var dazFiles = _studio.Paths.DazFilesFolder;
        var cache = _studio.Paths.CacheFolder;
        Loaded loaded;
        try
        {
            loaded = await _studio.Work.Run(() => Load(vam, added, sets, fromLibrary, dazFiles, cache));
        }
        catch (Exception e)
        {
            // Never a crash: the card says what went wrong, and Check again tries once more.
            loaded = new Loaded($"The donor list couldn't be built: {e.Message}", null, null, []);
        }
        if (version != _version)
            return;
        _template = loaded.Template;
        _femaleBase = loaded.FemaleBase;
        Problem = loaded.Problem;
        Items.Clear();
        foreach (var (donor, thumbnail) in loaded.Donors)
            Items.Add(new GenitalDonorItem(donor, thumbnail));
        MarkFlags();
        _loaded = true;
        IsLoading = false;
        OnPropertyChanged(nameof(IsLoaded));
        OnPropertyChanged(nameof(TemplatePath));
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private static Loaded Load(string? vam, IReadOnlyList<string> added, IReadOnlyList<TextureSetEntry> sets,
        Func<IReadOnlyList<TextureSetEntry>, IReadOnlyList<GenitalDonorSource>>? fromLibrary, string? dazFiles, string cache)
    {
        var template = GenitalTemplate.Find([dazFiles]);
        if (string.IsNullOrWhiteSpace(vam))
            return new Loaded("Set the VaM folder in Settings: the genitals tile reads VaM's own FemaleBase maps.", template, null, []);
        var femaleBase = FemaleBaseMaps.Folder(vam);
        string torso, genitals;
        try
        {
            (torso, genitals) = FemaleBaseMaps.Find(femaleBase);
        }
        catch (FileNotFoundException e)
        {
            return new Loaded(e.Message, template, null, []);
        }
        if (template is null)
            return new Loaded($"Put the genitals UV template \"{GenitalTemplate.FileName}\" in the DAZ files folder ({dazFiles ?? "VarManagerData\\DAZ files"}), then press Check again.", null, femaleBase, []);

        var sources = new List<GenitalDonorSource> { GenitalDonorFinder.FemaleBase(vam) };
        if (fromLibrary is not null)
            sources.AddRange(fromLibrary(sets));
        sources.AddRange(GenitalDonorFinder.FromAdded(added, vam));
        var catalog = new GenitalDonorCatalog(GenitalMaskSources.FromFiles(template, torso, genitals), cache);
        var donors = catalog.List(sources.DistinctBy(s => GenitalDonorKeys.Normalize(s.Key), StringComparer.OrdinalIgnoreCase));
        return new Loaded(null, template, femaleBase, donors.Select(d => (d, Decode(d.ThumbnailPath))).ToList());
    }

    /// <summary>The thumbnail from the catalog's cache, decoded small and frozen (made off the UI thread); null when there is none.</summary>
    private static ImageSource? Decode(string? path)
    {
        if (path is null || !File.Exists(path))
            return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelHeight = 96;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or FileFormatException or UriFormatException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>Marks the default donor in the list.</summary>
    private void MarkFlags()
    {
        var key = DefaultKey;
        foreach (var item in Items)
            item.IsDefault = GenitalDonorKeys.Same(item.Key, key);
    }
}

/// <summary>
/// The genitals step of one tab (T11-8d, docs/phase2/T11-8-genitals-tile.md 3.4): Convert, Body swap
/// and a torso Cleanup. When it is on, Run builds the genitals tile (<c>genitals-tile</c>, T11-8c) from
/// the torso the tab's run made, with the donor chosen for the look (or the default), as a job of its
/// own after the tab's job. The donor picker lists every donor with its thumbnail; a refused one shows
/// why and can't be picked. Whether the newest torso has a tile with that donor is read from the tab's
/// history, so a torso made again (a new clean, a new tone match) never keeps an old tile: Run builds it
/// at once, and with the step off or another donor picked, <see cref="BuildNowCommand"/> builds it.
/// </summary>
public sealed class StudioGenitalsStepViewModel : ObservableObject
{
    private readonly StudioTabViewModel _tab;
    private GenitalDonorItem? _selected;
    private string _donorText = "";
    private string _statusText = "";
    private string? _sheetPath;
    private ImageSource? _sheet;
    private bool _needsBuild;

    internal StudioGenitalsStepViewModel(StudioTabViewModel tab, GenitalDonorListViewModel list)
    {
        _tab = tab;
        List = list;
        List.Changed += (_, _) => Update();
        List.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(GenitalDonorListViewModel.IsOn) or nameof(GenitalDonorListViewModel.IsLoading))
                OnPropertyChanged(e.PropertyName);
        };
        MakeDefaultCommand = new RelayCommand(
            () => { if (_selected is { IsValid: true } item) List.SetDefault(item.Key); },
            () => _selected is { IsValid: true, IsDefault: false } && _tab.CanRunNow);
        UseDefaultCommand = new RelayCommand(
            () => { if (Subject is { } subject) List.SetLookChoice(subject.Key, null); },
            () => HasLookChoice && _tab.CanRunNow);
        BuildNowCommand = new RelayCommand(() => _ = _tab.BuildGenitalsNowAsync(), () => _needsBuild && _tab.CanRunNow && !List.IsLoading);
        SendCommand = new RelayCommand(() => _tab.SendGenitals(_built), () => CanSend);
    }

    private IReadOnlyList<StudioRun> _built = [];
    private string? _sendNotice;

    /// <summary>T13-2: the newest torso's genitals tile is built with the donor shown, and its maps are there to send.</summary>
    public bool CanSend => _built.Count > 0 && _built.Any(r => r.Outputs.Any(VarManager.Core.SkinBuilder.SkinTrayGather.IsMap)) && _tab.CanRunNow;

    /// <summary>Send to Skin Builder: the genitals tile of the newest torso goes to the tray.</summary>
    public ICommand SendCommand { get; }

    /// <summary>What the last send from the card did, or null.</summary>
    public string? SendNotice
    {
        get => _sendNotice;
        private set
        {
            if (SetProperty(ref _sendNotice, value))
                OnPropertyChanged(nameof(HasSendNotice));
        }
    }

    public bool HasSendNotice => _sendNotice is not null;

    internal void ShowSendNotice(string text) => SendNotice = text;

    public GenitalDonorListViewModel List { get; }

    public ObservableCollection<GenitalDonorItem> Items => List.Items;

    /// <summary>The shared switch: build the genitals tile after each run that makes a torso.</summary>
    public bool IsOn
    {
        get => List.IsOn;
        set => List.IsOn = value;
    }

    public bool IsLoading => List.IsLoading;

    /// <summary>The look (or Convert's skin folder) the donor choice is stored for; null when none is picked.</summary>
    private (string Key, string Label)? Subject => _tab.GenitalsSubject();

    /// <summary>True when the look on screen has a donor of its own (user.json), not the default.</summary>
    public bool HasLookChoice => Subject is { } s && List.LookChoice(s.Key) is not null;

    /// <summary>The donor the tile uses now, marked in the list. Picking a usable one stores it for the look (or, with no look, makes it the default).</summary>
    public GenitalDonorItem? Selected
    {
        get => _selected;
        set
        {
            if (value is null || value == _selected)
                return;
            if (!value.IsValid || !_tab.CanRunNow)
            {
                // A refused donor can't be picked: the selection stays where it was.
                OnPropertyChanged(nameof(Selected));
                return;
            }
            if (Subject is { } subject)
                List.SetLookChoice(subject.Key, value.Key);
            else
                List.SetDefault(value.Key);
        }
    }

    /// <summary>"Uses VaM default (FemaleBase), the default donor." and the like, with a fallback note.</summary>
    public string DonorText
    {
        get => _donorText;
        private set => SetProperty(ref _donorText, value);
    }

    /// <summary>Whether the newest torso has its tile, why the step can't run, or what it will do.</summary>
    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>True when the newest torso of this look has no genitals tile with the donor shown.</summary>
    public bool NeedsBuild
    {
        get => _needsBuild;
        private set
        {
            if (SetProperty(ref _needsBuild, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Why the step doesn't apply here (Cleanup on the face or limbs), or why no tile can be built; null otherwise.</summary>
    public string? Problem => _tab.GenitalsNotApplicable ?? List.Problem;

    public bool HasProblem => Problem is not null;

    /// <summary>The review sheet of the newest genitals tile for the newest torso, or null.</summary>
    public string? SheetPath
    {
        get => _sheetPath;
        private set
        {
            if (SetProperty(ref _sheetPath, value))
            {
                _sheet = null;
                OnPropertyChanged(nameof(Sheet));
                OnPropertyChanged(nameof(HasSheet));
            }
        }
    }

    public bool HasSheet => _sheetPath is not null;

    public ImageSource? Sheet => _sheet ??= LoadSheet(_sheetPath);

    public ICommand MakeDefaultCommand { get; }

    public ICommand UseDefaultCommand { get; }

    public ICommand BuildNowCommand { get; }

    /// <summary>The donor the next tile uses for the look on screen, or null (list not loaded, or none usable).</summary>
    internal GenitalDonor? Donor(out string? note) => List.Pick(Subject?.Key, out note);

    /// <summary>Reads the choice, the list and the tab's history again (on the UI thread).</summary>
    public void Update()
    {
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(HasLookChoice));
        var subject = Subject;
        var lookChoice = subject is null ? null : List.LookChoice(subject.Value.Key);
        foreach (var item in Items)
            item.IsLookChoice = lookChoice is not null && GenitalDonorKeys.Same(item.Key, lookChoice);
        var donor = Donor(out var note);
        var selected = donor is null ? null : Items.FirstOrDefault(i => GenitalDonorKeys.Same(i.Key, donor.Key));
        if (selected != _selected)
        {
            _selected = selected;
            OnPropertyChanged(nameof(Selected));
        }

        if (!List.IsLoaded)
            DonorText = List.IsLoading ? "Checking the donors…" : "The donors are checked when the step is switched on.";
        else if (donor is null)
            DonorText = note ?? "No donor can be used.";
        else
        {
            var why = lookChoice is not null && note is null
                ? subject!.Value.Label.Length > 0 ? $"chosen for {subject.Value.Label}" : "chosen for this look"
                : GenitalDonorKeys.Same(donor.Key, List.DefaultKey) ? "the default donor" : "the fallback";
            DonorText = $"Uses {donor.Name}, {why}." + (note is null ? "" : " " + note);
        }

        var (status, needs, sheet, built) = _tab.GenitalsState(donor);
        if (!built.SequenceEqual(_built))
            SendNotice = null;
        _built = built;
        StatusText = status;
        NeedsBuild = needs && Problem is null && donor is not null;
        SheetPath = sheet;
        RelayCommand.RaiseCanExecuteChanged();
    }

    private static ImageSource? LoadSheet(string? path)
    {
        if (path is null)
            return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 768;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// The torso maps a tab's run made (T11-8d), which the genitals tile is built from: Convert's
/// torso from the run's record (T11-10; a torso several sets share counts once), or from its names
/// <c>&lt;name&gt;_torso_D/S/G/N</c> in a run without one (one set per output set); Body swap's torso from the body-swap report (a
/// map a step wrote, else the body set's input), from a tone match alone (the toned torso diffuse, or the
/// body set's with direction face) or from a neck seam alone (each leveled torso map); and a Cleanup run
/// on the torso (each cleaned map). Read from the job and the files the run wrote, so a run in the
/// history counts as well as the one just done.
/// </summary>
public static partial class GenitalsTorsos
{
    private static readonly IReadOnlyDictionary<string, string> SuffixMaps = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["D"] = TextureSlots.Diffuse,
        ["S"] = TextureSlots.Specular,
        ["G"] = TextureSlots.Gloss,
        ["N"] = TextureSlots.Normal,
    };

    [GeneratedRegex(@"^(?<stem>.+)_torso_(?<map>[DSGN])_[0-9a-f]+\.png$", RegexOptions.CultureInvariant)]
    private static partial Regex ConvertName();

    /// <summary>A file name a step ended with its content's hash: such a name means the same image wherever it was copied (texture rule 2).</summary>
    [GeneratedRegex(@"_(tone|neckseam|clean)_[0-9a-f]{6,}\.png$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex StepName();

    /// <summary>
    /// T5-6: the colour of nipples and genitals (<c>featureColour</c>) the torso of a run was made with. A tone
    /// match says it itself (absent: as the skin); a run that only cleaned or leveled a torso passes on that of
    /// the run in <paramref name="history"/> that wrote its torso, found by the file, also where the file was
    /// copied into VaM's folder or a package. Null when no such run is known.
    /// </summary>
    public static string? ColourOf(JobFile job, IReadOnlyList<StudioRun> history)
    {
        for (var depth = 0; depth < 10; depth++)
        {
            if (string.Equals(job.Type, ConvertJob.TypeName, StringComparison.OrdinalIgnoreCase))
                return ToneFeatureStyle.Skin;
            var isSwap = string.Equals(job.Type, BodySwapJob.TypeName, StringComparison.OrdinalIgnoreCase);
            if ((isSwap || string.Equals(job.Type, ToneMatchJob.TypeName, StringComparison.OrdinalIgnoreCase))
                && !(isSwap && job.Parameters["tone"] is JsonValue tone && tone.TryGetValue<bool>(out var on) && !on)
                && !string.Equals(Text(job, "direction"), ToneMatchJob.DirectionFace, StringComparison.OrdinalIgnoreCase))
                return Text(job, "featureColour")?.ToLowerInvariant() ?? ToneFeatureStyle.Skin;
            if (TorsoInput(job) is not { } torso || WriterOf(torso, history) is not { } writer)
                return null;
            job = writer;
        }
        return null;
    }

    /// <summary>The <c>featureColour</c> a genitals-tile job was run with.</summary>
    public static string TileColour(JobFile job) => Text(job, "featureColour")?.ToLowerInvariant() ?? ToneFeatureStyle.Skin;

    private static string? Text(JobFile job, string name) => job.Parameters[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;

    /// <summary>The torso diffuse a run that doesn't tone it started from, or null when the job can't say.</summary>
    private static string? TorsoInput(JobFile job)
    {
        int Index(string names, string name) => Split(names).FindIndex(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));
        int at;
        if (string.Equals(job.Type, CleanupTabViewModel.CleanJobType, StringComparison.OrdinalIgnoreCase))
            at = Index(Text(job, "roles") ?? "", TextureSlots.Diffuse) is >= 0 and var role ? 2 + role : -1;
        else if (string.Equals(job.Type, NeckSeamJob.TypeName, StringComparison.OrdinalIgnoreCase))
            at = Index(Text(job, "maps") ?? TextureSlots.Diffuse, TextureSlots.Diffuse) is >= 0 and var map ? 3 + 2 * map : -1;
        else
        {
            // A swap that left the torso as it was: the look's tiles (those not in newOnlyTiles), then the body set's.
            var tiles = Text(job, "tiles") ?? string.Join(",", ToneMatchJob.BodyTiles);
            var first = string.Equals(job.Type, BodySwapJob.TypeName, StringComparison.OrdinalIgnoreCase) ? 2 : 0;
            at = Index(tiles, TextureSlots.Torso) is >= 0 and var tile ? first + Split(tiles).Count - Split(Text(job, "newOnlyTiles") ?? "").Count + tile : -1;
        }
        return at >= 0 && at < job.Inputs.Count ? job.Inputs[at] : null;
    }

    private static JobFile? WriterOf(string file, IReadOnlyList<StudioRun> history)
    {
        static string Plain(string path) => path.Replace('\\', '/');
        static string Name(string path) => Plain(path)[(Plain(path).LastIndexOf('/') + 1)..];
        var byName = StepName().IsMatch(Name(file));
        foreach (var run in history.Reverse())
        {
            if (run.Result != StudioRunResults.Done || !run.Outputs.Any(o => string.Equals(Plain(o), Plain(file), StringComparison.OrdinalIgnoreCase)
                || byName && string.Equals(Name(o), Name(file), StringComparison.OrdinalIgnoreCase)))
                continue;
            try
            {
                return JobFile.Parse(run.Job);
            }
            catch (Exception e) when (e is JsonException or JobException or NotSupportedException or InvalidOperationException)
            {
                return null;
            }
        }
        return null;
    }

    /// <summary>The torso sets of a run, each by map type (diffuse always there); empty when the run made no torso.</summary>
    public static IReadOnlyList<IReadOnlyDictionary<string, string>> Of(JobFile job, string outputFolder, IReadOnlyList<string> files)
    {
        if (string.Equals(job.Type, ConvertJob.TypeName, StringComparison.OrdinalIgnoreCase))
            return FromConvert(files);
        if (string.Equals(job.Type, BodySwapJob.TypeName, StringComparison.OrdinalIgnoreCase))
            return FromBodySwap(outputFolder, files);
        if (string.Equals(job.Type, ToneMatchJob.TypeName, StringComparison.OrdinalIgnoreCase))
            return FromTone(job, files);
        if (string.Equals(job.Type, NeckSeamJob.TypeName, StringComparison.OrdinalIgnoreCase))
            return FromSeam(job, files);
        if (string.Equals(job.Type, CleanupTabViewModel.CleanJobType, StringComparison.OrdinalIgnoreCase))
            return FromClean(job, files);
        return [];
    }

    private static List<IReadOnlyDictionary<string, string>> FromConvert(IReadOnlyList<string> files)
    {
        var records = ConvertRecord.ReadAll(files);
        if (records.Count > 0)
        {
            return records.SelectMany(r => r.Record.SkinSets.Select(set => (IReadOnlyDictionary<string, string>)set.Maps
                    .Where(m => m.Tile == TextureSlots.Torso && SuffixMaps.Values.Contains(m.Map) && File.Exists(Path.Combine(r.Folder, m.File))).DistinctBy(m => m.Map)
                    .ToDictionary(m => m.Map, m => Path.Combine(r.Folder, m.File), StringComparer.OrdinalIgnoreCase)))
                .Where(t => t.ContainsKey(TextureSlots.Diffuse))
                .DistinctBy(t => string.Join("|", t.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => m.Value)), StringComparer.OrdinalIgnoreCase).ToList();
        }
        var sets = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var match = ConvertName().Match(Path.GetFileName(file));
            if (!match.Success)
                continue;
            var stem = match.Groups["stem"].Value;
            if (!sets.TryGetValue(stem, out var set))
                sets[stem] = set = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            set.TryAdd(SuffixMaps[match.Groups["map"].Value], file);
        }
        return sets.Where(s => s.Value.ContainsKey(TextureSlots.Diffuse)).OrderBy(s => s.Key, StringComparer.Ordinal)
            .Select(s => (IReadOnlyDictionary<string, string>)s.Value).ToList();
    }

    private static List<IReadOnlyDictionary<string, string>> FromBodySwap(string outputFolder, IReadOnlyList<string> files)
    {
        var report = files.FirstOrDefault(f => Path.GetFileName(f).StartsWith("body-swap_report_", StringComparison.Ordinal)
            && f.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        if (report is null)
            return [];
        try
        {
            if (JsonNode.Parse(File.ReadAllText(report))?["maps"]?["torso"] is not JsonObject torso)
                return [];
            var set = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var map in SuffixMaps.Values)
            {
                if (torso[map] is not JsonObject entry)
                    continue;
                if (entry["output"]?.GetValue<string>() is { Length: > 0 } output)
                    set[map] = Path.Combine(outputFolder, output);
                else if (entry["input"]?.GetValue<string>() is { Length: > 0 } input)
                    set[map] = input;
            }
            return set.ContainsKey(TextureSlots.Diffuse) ? [set] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    private static List<IReadOnlyDictionary<string, string>> FromClean(JobFile job, IReadOnlyList<string> files)
    {
        var p = job.Parameters;
        if (!string.Equals(p["tile"]?.GetValue<string>(), TextureSlots.Torso, StringComparison.OrdinalIgnoreCase)
            || p["detectOnly"] is JsonValue only && only.TryGetValue<bool>(out var detectOnly) && detectOnly)
            return [];
        var roles = (p["roles"]?.GetValue<string>() ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var set = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var k = 0; k < roles.Length && 2 + k < job.Inputs.Count; k++)
        {
            var map = SuffixMaps.Values.FirstOrDefault(m => string.Equals(m, roles[k], StringComparison.OrdinalIgnoreCase));
            if (map is null)
                continue;
            // clean writes each map as <input name>_clean_<hash>.png (the input's file name without its extension).
            if (OutputOf(files, job.Inputs[2 + k], "clean") is { } file)
                set[map] = file;
        }
        return set.ContainsKey(TextureSlots.Diffuse) ? [set] : [];
    }

    /// <summary>
    /// tone-match: the inputs are the look's tiles (those not in <c>newOnlyTiles</c>), then the body set's,
    /// in the order of <c>tiles</c>. Direction body writes <c>&lt;new torso&gt;_tone_&lt;hash&gt;</c>; direction face
    /// edits only the face, so the torso is the body set's as it is.
    /// </summary>
    private static List<IReadOnlyDictionary<string, string>> FromTone(JobFile job, IReadOnlyList<string> files)
    {
        var p = job.Parameters;
        var tiles = Split(p["tiles"]?.GetValue<string>() ?? string.Join(",", ToneMatchJob.BodyTiles));
        var newOnly = Split(p["newOnlyTiles"]?.GetValue<string>() ?? "");
        var at = tiles.FindIndex(t => string.Equals(t, TextureSlots.Torso, StringComparison.OrdinalIgnoreCase));
        var index = tiles.Count - newOnly.Count + at;
        if (at < 0 || index >= job.Inputs.Count)
            return [];
        var input = job.Inputs[index];
        var toFace = string.Equals(p["direction"]?.GetValue<string>(), ToneMatchJob.DirectionFace, StringComparison.OrdinalIgnoreCase);
        var torso = toFace ? input : OutputOf(files, input, "tone");
        return torso is null ? [] : [new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [TextureSlots.Diffuse] = torso }];
    }

    /// <summary>neck-seam: the figure, the UV set, then face and torso per map of <c>maps</c>; each map is written <c>&lt;input&gt;_neckseam_&lt;hash&gt;</c>.</summary>
    private static List<IReadOnlyDictionary<string, string>> FromSeam(JobFile job, IReadOnlyList<string> files)
    {
        var maps = Split(job.Parameters["maps"]?.GetValue<string>() ?? TextureSlots.Diffuse);
        var set = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var k = 0; k < maps.Count && 3 + 2 * k < job.Inputs.Count; k++)
        {
            if (SuffixMaps.Values.FirstOrDefault(m => string.Equals(m, maps[k], StringComparison.OrdinalIgnoreCase)) is not { } map)
                continue;
            // The face of each pair is written first: with one file name on both sides, the torso's is the later one.
            if (OutputOf(files, job.Inputs[3 + 2 * k], "neckseam", last: true) is { } file)
                set[map] = file;
        }
        return set.ContainsKey(TextureSlots.Diffuse) ? [set] : [];
    }

    private static List<string> Split(string text) =>
        text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    /// <summary>The PNG a step wrote for an input: <c>&lt;input's file name without extension&gt;_&lt;tag&gt;_&lt;hash&gt;.png</c>, or null.</summary>
    private static string? OutputOf(IReadOnlyList<string> files, string input, string tag, bool last = false)
    {
        var path = input.Replace('\\', '/');
        var prefix = Path.GetFileNameWithoutExtension(path[(path.LastIndexOf('/') + 1)..]) + "_" + tag + "_";
        var matches = files.Where(f =>
        {
            var name = Path.GetFileName(f);
            return name.StartsWith(prefix, StringComparison.Ordinal) && name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && IsHash(name[prefix.Length..^4]);
        });
        return last ? matches.LastOrDefault() : matches.FirstOrDefault();
    }

    private static bool IsHash(string text) => text.Length > 0 && text.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
