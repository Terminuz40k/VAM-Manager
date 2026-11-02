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
}

public sealed class UiState
{
    public const double DefaultDetailPaneWidth = 320;

    public WindowPlacement? Window { get; set; }

    public string? LastSection { get; set; }

    public double DetailPaneWidth { get; set; } = DefaultDetailPaneWidth;

    public bool DetailPaneCollapsed { get; set; }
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
