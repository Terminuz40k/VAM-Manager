using VarManager.Core.Data;

namespace VarManager.Core.Settings;

/// <summary>Contents of settings.json: folder paths and remembered UI state (docs/UI.md).</summary>
public sealed class AppSettings : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>Upgrades for older settings.json files, one per schema version step.</summary>
    public static IReadOnlyList<DataFileMigration> Migrations { get; } = [];

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public FolderSettings Folders { get; set; } = new();

    public UiState Ui { get; set; } = new();

    public StripSettings Strip { get; set; } = new();

    /// <summary>Backing up your own data to a folder you pick (D18-4). Off until a folder is chosen.</summary>
    public BackupSettings Backup { get; set; } = new();

    /// <summary>
    /// Genitals donors for the Texture Studio's genitals tile (T11-8b). Empty by default: no default
    /// donor (VaM's FemaleBase is used) and no added files, which is what settings from before T11-8b load as.
    /// </summary>
    public GenitalDonorSettings Genitals
    {
        get => _genitals;
        set => _genitals = value ?? new(); // "genitals": null in a hand-edited file
    }

    private GenitalDonorSettings _genitals = new();

    /// <summary>
    /// The Skin Builder's settings (T13). Empty by default, which is what settings from before T13-6 load
    /// as: every value then uses its default.
    /// </summary>
    public SkinBuilderSettings SkinBuilder
    {
        get => _skinBuilder;
        set => _skinBuilder = value ?? new(); // "skinBuilder": null in a hand-edited file
    }

    private SkinBuilderSettings _skinBuilder = new();
}

/// <summary>The Skin Builder's settings (T13, docs/phase2/CONVERT-EXTRAS-AND-SKIN-BUILDER.md section 3).</summary>
public sealed class SkinBuilderSettings
{
    /// <summary>The pack counts' default colour on a skin preset's thumbnail (T13-6).</summary>
    public const string DefaultSwatchTextColor = "#FFD400";

    /// <summary>
    /// The colour of the pack counts on a skin preset's thumbnail (T13-6), written <c>#RRGGBB</c>. Null (the
    /// default, and what older settings load as) means <see cref="DefaultSwatchTextColor"/>.
    /// </summary>
    public string? SwatchTextColor { get; set; }

    /// <summary>The colour to draw the counts in: <see cref="SwatchTextColor"/> when it reads as #RRGGBB, else the default.</summary>
    public string EffectiveSwatchTextColor() => IsHexColor(SwatchTextColor) ? SwatchTextColor!.Trim().ToUpperInvariant() : DefaultSwatchTextColor;

    /// <summary>True for a colour written <c>#RRGGBB</c> (any case, surrounding spaces allowed).</summary>
    public static bool IsHexColor(string? text)
    {
        if (text is null)
            return false;
        text = text.Trim();
        return text.Length == 7 && text[0] == '#' && text.Skip(1).All(Uri.IsHexDigit);
    }
}

/// <summary>
/// The genitals donor list's settings (T11-8b, docs/phase2/T11-8-genitals-tile.md 3.2). Both fields are
/// null until the user sets them, so an older settings.json keeps today's behaviour.
/// </summary>
public sealed class GenitalDonorSettings
{
    /// <summary>
    /// The default donor's key (<c>GenitalDonorKeys</c>); a look (user.json) or a job can override it.
    /// Null: VaM's own FemaleBase maps.
    /// </summary>
    public string? DefaultDonor { get; set; }

    /// <summary>Files and folders the user added to the donor list (full paths); null when none.</summary>
    public List<string>? AddedDonors { get; set; }
}

/// <summary>
/// Backups of the data that can't be downloaded again (D18-4). Nothing is backed up until
/// <see cref="Folder"/> is set, so an older settings.json keeps today's behaviour.
/// </summary>
public sealed class BackupSettings
{
    public const int DefaultKeepCount = 10;

    /// <summary>The folder backups go to, for example one Google Drive for desktop syncs; null: no backups.</summary>
    public string? Folder { get; set; }

    /// <summary>How many backups to keep; older ones made by Var Manager are deleted.</summary>
    public int KeepCount { get; set; } = DefaultKeepCount;

    /// <summary>Back up once a day, when the app starts or while it runs.</summary>
    public bool Daily { get; set; } = true;

    /// <summary>Back up before each Apply of the pending changes.</summary>
    public bool BeforeApply { get; set; } = true;
}

/// <summary>What to do when a dependency you strip is used by the package (D11-2).</summary>
public enum StripUsePolicy
{
    /// <summary>Warn only when the character uses it: appearance presets or a Person atom, not plugins.</summary>
    WarnIfCharacter,
    Warn,
    Block,
    SayNothing,
}

/// <summary>Choices for stripping dependencies (D11-2, docs/SPEC.md §7).</summary>
public sealed class StripSettings
{
    /// <summary>Leave dependencies the package only uses for plugins unticked.</summary>
    public bool KeepPluginDependencies { get; set; } = true;

    public StripUsePolicy WhenUsed { get; set; } = StripUsePolicy.WarnIfCharacter;
}

/// <summary>The folders the user chooses. Everything else is derived from these (see <see cref="VamFolders"/>).</summary>
public sealed class FolderSettings
{
    /// <summary>The VaM install folder, the one that holds AddonPackages, Saves and Custom.</summary>
    public string? VamRoot { get; set; }

    /// <summary>Root of the creator-sorted archive: one subfolder per creator.</summary>
    public string? ArchiveRoot { get; set; }

    /// <summary>Where new downloads land before they are imported.</summary>
    public string? InboxFolder { get; set; }

    /// <summary>
    /// Where Delete moves packages out of AddonPackages (R1-3). They stay there until the user
    /// deletes them; Var Manager never does. Blank (the default) means Delete isn't available yet.
    /// </summary>
    public string? ToBeDeletedFolder { get; set; }

    /// <summary>
    /// Where Keep parks looks out of VaM while sorting (R1-13), scanned as its own location. Blank
    /// (the default) means there is no Keep folder.
    /// </summary>
    public string? KeepFolder { get; set; }

    /// <summary>
    /// The user's DAZ content library (Phase 2, T2-2), the folder that holds <c>data</c>. Texture
    /// Studio reads figure and UV set files from it and never writes there. Blank (the default)
    /// means no DAZ library: everything else works as before.
    /// </summary>
    public string? DazLibrary { get; set; }
}

public sealed class UiState
{
    public const double DefaultDetailPaneWidth = 320;

    public WindowPlacement? Window { get; set; }

    public string? LastSection { get; set; }

    public double DetailPaneWidth { get; set; } = DefaultDetailPaneWidth;

    public bool DetailPaneCollapsed { get; set; }

    /// <summary>
    /// The detail pane's last chosen tab (U2-4): "overview", "dependencies" or "contents". Null (the
    /// default, and what settings from before U2-4 load as) opens Overview, which starts with what the
    /// pane used to show first.
    /// </summary>
    public string? DetailTab { get; set; }

    /// <summary>
    /// Whether the Texture Studio guide in the detail pane is folded (T9-8). False (the default, and what
    /// settings from before T9-8 load as) shows the guide open.
    /// </summary>
    public bool StudioGuideCollapsed { get; set; }

    /// <summary>
    /// Keys of the sidebar groups the user collapsed (U1-1). Null or empty (the default, and what
    /// settings from before U1-1 load as) means every group is expanded.
    /// </summary>
    public List<string>? CollapsedSidebarGroups { get; set; }

    /// <summary>Column widths and sort order per list, keyed by list (for example "library").</summary>
    public Dictionary<string, ListViewState> Lists { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The state for one list, created on first use.</summary>
    public ListViewState List(string key)
    {
        if (!Lists.TryGetValue(key, out var state))
            Lists[key] = state = new ListViewState();
        return state;
    }
}

/// <summary>Remembered state of one list: grid or list mode, tile size, sort order and column widths (keyed by column).</summary>
public sealed class ListViewState
{
    /// <summary>"grid" or "list"; null means the default (grid).</summary>
    public string? ViewMode { get; set; }

    /// <summary>Tile width in the grid; null means the default.</summary>
    public double? TileSize { get; set; }

    public string? SortColumn { get; set; }

    public bool SortDescending { get; set; }

    public Dictionary<string, double> ColumnWidths { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Locations unticked in the Location filter ("AddonPackages", "Archive", "Inbox"); null or empty shows all.</summary>
    public List<string>? HiddenLocations { get; set; }

    /// <summary>
    /// Whether packages in the Keep folder are listed (R1-13). False by default: kept looks stay
    /// out of the way until asked for. Separate from <see cref="HiddenLocations"/> so the default
    /// is hidden without changing what older settings mean.
    /// </summary>
    public bool ShowKept { get; set; }

    /// <summary>Whether looks the user hid are listed (R1-15); false by default.</summary>
    public bool ShowHidden { get; set; }

    /// <summary>Folder view: the AddonPackages folder tree beside the grid or list. False is the flat view.</summary>
    public bool FolderView { get; set; }

    /// <summary>The folder chosen in the tree, relative to AddonPackages ("" for AddonPackages itself); null for all packages.</summary>
    public string? SelectedFolder { get; set; }

    /// <summary>Whether a chosen folder also shows the packages in its subfolders; null means yes.</summary>
    public bool? IncludeSubfolders { get; set; }

    /// <summary>One row per file (every version) instead of one per package (D14-1); false by default.</summary>
    public bool AllVersions { get; set; }

    /// <summary>
    /// Used-by counts and lists include packages in the archive and Keep folder, not only
    /// installed ones (D18-6); false by default, which is what used-by meant before.
    /// </summary>
    public bool UsedByIncludesStored { get; set; }
}

/// <summary>Restore bounds of the main window, in device-independent pixels.</summary>
public sealed class WindowPlacement
{
    public double Left { get; set; }

    public double Top { get; set; }

    public double Width { get; set; }

    public double Height { get; set; }

    public bool Maximized { get; set; }
}
