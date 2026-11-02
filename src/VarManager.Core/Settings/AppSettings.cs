using VarManager.Core.Data;

namespace VarManager.Core.Settings;

/// <summary>Contents of settings.json: folder paths (D0-2) and remembered UI state (docs/UI.md).</summary>
public sealed class AppSettings : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public UiState Ui { get; set; } = new();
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
