using System.IO;
using VarManager.App.Shell;
using VarManager.Core.Settings;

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

    /// <summary>The tags in use, to rename or delete across all packages (D7-2); set by the app.</summary>
    public NameListViewModel? Tags { get; init; }

    public bool HasTags => Tags is not null;

    /// <summary>The collections, to create, rename or delete (D7-3); set by the app.</summary>
    public NameListViewModel? Collections { get; init; }

    public bool HasCollections => Collections is not null;

    public SettingsSectionViewModel(AppSettings settings, Action<AppSettings> save, Func<string?, string?> pickFolder, string dataDirectory)
        : base(SectionKey, "Settings", "", pinnedToBottom: true)
    {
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
        ];

        _validation = FolderValidator.Validate(folders);
        ApplyValidation();
    }

    public IReadOnlyList<FolderSettingViewModel> Folders { get; }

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
            row.Note = row.Field == FolderField.VamRoot && row.Problem is null && Validation.Vam is { } vam
                ? $"Found {vam.AddonPackages}"
                : null;
        }
    }
}

/// <summary>One choice for what a stripped dependency in use does.</summary>
public sealed record StripUseOption(StripUsePolicy Value, string Label, string Description);
