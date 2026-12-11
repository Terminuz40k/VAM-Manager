using System.IO;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Settings;
using VarManager.Textures.Daz;

namespace VarManager.App.Sections;

/// <summary>
/// Folders and preferences. Folder changes are validated and saved right away; scanning is
/// only allowed while <see cref="Validation"/> is valid.
/// </summary>
public sealed class SettingsSectionViewModel : SectionViewModel
{
    public const string SectionKey = "settings";

    private readonly AppSettings _settings;
    private readonly Action<AppSettings> _save;
    private FolderValidation _validation;
    private string? _saveError;
    private string? _dazScannedPath;
    private bool _dazScanStarted;
    private DazLibraryScan? _dazScan;
    private string? _dazScanError;
    private bool _isDazScanning;
    private CancellationTokenSource? _dazScanCts;
    private RelayCommand? _rescanDazCommand;

    /// <summary>The tags in use, to rename or delete across all packages (D7-2); set by the app.</summary>
    public NameListViewModel? Tags { get; init; }

    public bool HasTags => Tags is not null;

    /// <summary>The collections, to create, rename or delete (D7-3); set by the app.</summary>
    public NameListViewModel? Collections { get; init; }

    public bool HasCollections => Collections is not null;

    /// <summary>Backing up your own data (D18-4); set by the app.</summary>
    public BackupCardViewModel? Backup { get; init; }

    public bool HasBackup => Backup is not null;

    /// <summary>The settings, for cards the app builds over them (D18-4 Backup).</summary>
    public AppSettings Settings => _settings;

    /// <summary>Saves settings.json, showing an error on the screen when it fails.</summary>
    public void SaveSettings() => Save();

    public SettingsSectionViewModel(AppSettings settings, Action<AppSettings> save, Func<string?, string?> pickFolder, string dataDirectory)
        : base(SectionKey, "Settings", "", pinnedToBottom: true)
    {
        Description = "Folders, tags, collections, stripping, Skin Builder, backup and where the app keeps its data.";
        _settings = settings;
        _save = save;
        DataDirectory = dataDirectory;
        var folders = settings.Folders;

        Folders =
        [
            new(FolderField.VamRoot, "VaM folder",
                "The folder VaM is installed in. AddonPackages, Saves and Custom are read from here.",
                () => folders.VamRoot, v => folders.VamRoot = v, pickFolder, OnFoldersChanged),
            new(FolderField.ArchiveRoot, "Archive folder",
                "Optional. Where packages you archive are kept, one subfolder per creator. Var Manager only ever adds to it.",
                () => folders.ArchiveRoot, v => folders.ArchiveRoot = v, pickFolder, OnFoldersChanged),
            new(FolderField.InboxFolder, "Inbox folder",
                "Optional. Where new downloads land. Var Manager checks it on start and on Refresh.",
                () => folders.InboxFolder, v => folders.InboxFolder = v, pickFolder, OnFoldersChanged),
            new(FolderField.ToBeDeleted, "To be deleted folder",
                "Optional. Delete moves packages here instead of deleting them. They stay until you delete them yourself.",
                () => folders.ToBeDeletedFolder, v => folders.ToBeDeletedFolder = v, pickFolder, OnFoldersChanged),
            new(FolderField.Keep, "Keep folder",
                "Optional. Keep parks looks here, out of VaM and out of the Looks list, while you sort. Move them back to AddonPackages when you're done.",
                () => folders.KeepFolder, v => folders.KeepFolder = v, pickFolder, OnFoldersChanged),
            new(FolderField.DazLibrary, "DAZ library",
                "Optional, for Texture Studio. Var Manager looks for the DAZ files it needs in the \"DAZ files\" folder in its data folder first (drop your copies there; its README lists them), then in this DAZ library. It only reads them.",
                () => folders.DazLibrary, v => folders.DazLibrary = v, pickFolder, OnFoldersChanged),
        ];

        _validation = FolderValidator.Validate(folders);
        ApplyValidation();
    }

    public IReadOnlyList<FolderSettingViewModel> Folders { get; }

    /// <summary>
    /// U2-5: a folder field to focus when the view is ready (the drop notice's Open Settings); the view takes it with
    /// <see cref="TakeFocusRequest"/>, also when it is shown later.
    /// </summary>
    public FolderField? FocusRequest { get; private set; }

    /// <summary>Raised by <see cref="FocusFolder"/>, for a view already on screen.</summary>
    public event EventHandler? FocusRequested;

    /// <summary>Asks the view to focus a folder's path box, scrolled into view.</summary>
    public void FocusFolder(FolderField field)
    {
        FocusRequest = field;
        FocusRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The field to focus, once: the request is cleared.</summary>
    public FolderField? TakeFocusRequest()
    {
        var field = FocusRequest;
        FocusRequest = null;
        return field;
    }

    /// <summary>Where settings.json and the other data files live.</summary>
    public string DataDirectory { get; }

    public FolderValidation Validation
    {
        get => _validation;
        private set
        {
            if (SetProperty(ref _validation, value))
                OnPropertyChanged(nameof(CanScan));
        }
    }

    /// <summary>Scanning (D2) must check this first; it is false until the VaM folder, and any archive or inbox that is set, are valid.</summary>
    public bool CanScan => Validation.IsValid;

    /// <summary>What the last scan of the DAZ library found (T2-2); null before a scan or without a library.</summary>
    public DazLibraryScan? DazScan
    {
        get => _dazScan;
        private set => SetProperty(ref _dazScan, value);
    }

    /// <summary>True while a DAZ scan runs (T9-1a: Texture Studio's Check again is off meanwhile).</summary>
    public bool IsDazScanning
    {
        get => _isDazScanning;
        private set => SetProperty(ref _isDazScanning, value);
    }

    /// <summary>Why the last DAZ scan failed or is incomplete, or null.</summary>
    public string? DazScanError => _dazScanError;

    /// <summary>The DAZ library scan running now, or the last one; completed when there is none.</summary>
    public Task DazScanTask { get; private set; } = Task.CompletedTask;

    public string? SaveError
    {
        get => _saveError;
        private set => SetProperty(ref _saveError, value);
    }

    /// <summary>Stripping (D11-2): what is ticked and what a used dependency warns about.</summary>
    public StripSettings Strip => _settings.Strip;

    /// <summary>Leave dependencies the package only uses for plugins unticked when stripping.</summary>
    public bool KeepPluginDependencies
    {
        get => _settings.Strip.KeepPluginDependencies;
        set
        {
            if (_settings.Strip.KeepPluginDependencies == value)
                return;
            _settings.Strip.KeepPluginDependencies = value;
            OnPropertyChanged();
            Save();
        }
    }

    public IReadOnlyList<StripUseOption> StripUseOptions { get; } =
    [
        new(StripUsePolicy.WarnIfCharacter, "Warn only if it affects the character", "Its appearance presets, or a Person in its scenes, use it: clothing, hair, morphs, skin, decals. Plugins and the rest of the scene don't count."),
        new(StripUsePolicy.Warn, "Warn", "Warn for any use, the scene's environment and plugins included."),
        new(StripUsePolicy.Block, "Block", "Refuse to strip a dependency the package uses."),
        new(StripUsePolicy.SayNothing, "Say nothing", "Strip without checking what uses it."),
    ];

    public StripUseOption SelectedStripUse
    {
        get => StripUseOptions.First(o => o.Value == _settings.Strip.WhenUsed);
        set
        {
            if (value is null || _settings.Strip.WhenUsed == value.Value)
                return;
            _settings.Strip.WhenUsed = value.Value;
            OnPropertyChanged();
            Save();
        }
    }

    /// <summary>
    /// The colour of the pack counts on skin preset thumbnails (T13-6), as typed: #RRGGBB. A valid colour is
    /// saved right away (the default is stored as none, so settings.json only changes when it differs); an
    /// invalid one shows <see cref="SwatchTextColorError"/> and isn't saved.
    /// </summary>
    public string SwatchTextColor
    {
        get => _swatchTextColor ??= _settings.SkinBuilder.EffectiveSwatchTextColor();
        set
        {
            value ??= "";
            if (_swatchTextColor == value)
                return;
            _swatchTextColor = value;
            OnPropertyChanged();
            if (!SkinBuilderSettings.IsHexColor(value))
            {
                SwatchTextColorError = "Write the colour as # and six hex digits, for example " + SkinBuilderSettings.DefaultSwatchTextColor + ".";
                return;
            }
            SwatchTextColorError = null;
            var normalized = value.Trim().ToUpperInvariant();
            var stored = normalized == SkinBuilderSettings.DefaultSwatchTextColor ? null : normalized;
            if (_settings.SkinBuilder.SwatchTextColor == stored)
                return;
            _settings.SkinBuilder.SwatchTextColor = stored;
            // Raised after the setting changes: the sample reads the saved colour.
            OnPropertyChanged(nameof(SwatchTextColorPreview));
            Save();
        }
    }

    private string? _swatchTextColor;
    private string? _swatchTextColorError;
    private RelayCommand? _resetSwatchTextColorCommand;

    /// <summary>Why the typed colour isn't used, or null.</summary>
    public string? SwatchTextColorError
    {
        get => _swatchTextColorError;
        private set => SetProperty(ref _swatchTextColorError, value);
    }

    /// <summary>The colour in use, for the sample next to the box (the saved one while the typed text is invalid).</summary>
    public string SwatchTextColorPreview => _settings.SkinBuilder.EffectiveSwatchTextColor();

    /// <summary>Puts the counts' colour back to the default.</summary>
    public RelayCommand ResetSwatchTextColorCommand => _resetSwatchTextColorCommand ??= new RelayCommand(() => SwatchTextColor = SkinBuilderSettings.DefaultSwatchTextColor);

    private void OnFoldersChanged()
    {
        Validation = FolderValidator.Validate(_settings.Folders);
        ApplyValidation();
        Save();
    }

    private void Save()
    {
        try
        {
            _save(_settings);
            SaveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = $"Settings couldn't be saved: {ex.Message}";
        }
    }

    private void ApplyValidation()
    {
        foreach (var row in Folders)
        {
            row.Problem = Validation.ProblemFor(row.Field);
            row.Note = row.Field switch
            {
                FolderField.VamRoot when row.Problem is null && Validation.Vam is { } vam => $"Found {vam.AddonPackages}",
                FolderField.DazLibrary => DazNote(),
                _ => null,
            };
        }
        StartDazScan();
    }

    /// <summary>Scans the DAZ files folder and library again, for after the user drops files in (T2-2).</summary>
    public RelayCommand RescanDazCommand => _rescanDazCommand ??= new RelayCommand(() => StartDazScan(force: true));

    /// <summary>
    /// Scans the DAZ library off the UI thread when its path changes (T2-2), or when the user asks.
    /// Only lists folders. A scan still running is cancelled.
    /// </summary>
    private void StartDazScan(bool force = false)
    {
        var path = Validation.DazLibrary;
        if (!force && _dazScanStarted && string.Equals(path, _dazScannedPath, StringComparison.OrdinalIgnoreCase))
            return;
        _dazScanCts?.Cancel();
        _dazScanCts = new CancellationTokenSource();
        _dazScanStarted = true;
        _dazScannedPath = path;
        // Scanning first, so a listener sees "scanning" before the old scan is cleared.
        IsDazScanning = true;
        DazScan = null;
        _dazScanError = null;
        OnPropertyChanged(nameof(DazScanError));
        SetDazNote();

        DazScanTask = ScanDazAsync(path, _dazScanCts);
    }

    /// <summary>The app's drop-in folder for DAZ files (user decision, T2-2): created with its README on the first scan.</summary>
    public string DazDropFolderPath => DazDropFolder.PathIn(DataDirectory);

    private async Task ScanDazAsync(string? path, CancellationTokenSource cts)
    {
        DazLibraryScan? scan = null;
        string? error = null;
        try
        {
            (scan, error) = await Task.Run(() =>
            {
                // The drop folder is set up on its own: if that fails, the library is still scanned.
                string? dropError = null;
                var drop = DazDropFolder.PathIn(DataDirectory);
                try
                {
                    DazDropFolder.Ensure(DataDirectory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    dropError = $"The DAZ files folder couldn't be set up: {ex.Message}";
                }
                List<string> roots = Directory.Exists(drop) ? [drop] : [];
                if (path is not null)
                    roots.Add(path);
                // The DAZ files folder is scanned whole (its own folders and a data folder copied in);
                // a library only inside its data folder.
                return (DazLibraryScanner.Scan(roots, ct: cts.Token, wholeRoots: [drop]), dropError);
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return; // a newer scan replaced this one
        }
        catch (Exception ex)
        {
            // The scan only reads and is advisory: any failure becomes the row's note, never a crash.
            error = $"The DAZ library couldn't be scanned: {ex.Message}";
        }

        // A newer scan started while this one ran: it reports.
        if (cts != _dazScanCts)
            return;
        _dazScanError = error;
        OnPropertyChanged(nameof(DazScanError));
        DazScan = scan;
        // Set last, so a listener reading the scan and the error on this change sees both.
        IsDazScanning = false;
        SetDazNote();
    }

    private void SetDazNote()
    {
        var row = Folders.First(r => r.Field == FolderField.DazLibrary);
        row.Note = DazNote();
    }

    private string? DazNote()
    {
        if (DazScan is null)
            return _dazScanError ?? "Scanning…";
        var note = $"DAZ files folder: {DazDropFolderPath}{Environment.NewLine}{DazScan.Summary()}";
        return _dazScanError is null ? note : _dazScanError + Environment.NewLine + note;
    }
}

/// <summary>One choice for what a stripped dependency in use does.</summary>
public sealed record StripUseOption(StripUsePolicy Value, string Label, string Description);
