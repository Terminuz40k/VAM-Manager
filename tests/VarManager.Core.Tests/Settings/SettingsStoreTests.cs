using VarManager.Core.Data;
using VarManager.Core.Settings;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Settings;

public class SettingsStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void First_run_gives_defaults()
    {
        var result = new SettingsStore(_temp.Path).Load();

        Assert.Equal(DataFileLoadStatus.Missing, result.Status);
        Assert.Equal(AppSettings.CurrentSchemaVersion, result.Value.SchemaVersion);
        Assert.Null(result.Value.Ui.Window);
        Assert.Equal(UiState.DefaultDetailPaneWidth, result.Value.Ui.DetailPaneWidth);
        Assert.Null(result.Value.Ui.DetailTab);
    }

    [Fact]
    public void Ui_state_survives_a_restart()
    {
        var store = new SettingsStore(_temp.Path);
        var settings = new AppSettings();
        settings.Ui.LastSection = "settings";
        settings.Ui.DetailPaneWidth = 410;
        settings.Ui.DetailPaneCollapsed = true;
        settings.Ui.DetailTab = "dependencies";
        settings.Ui.Window = new WindowPlacement { Left = 10, Top = 20, Width = 1300, Height = 850, Maximized = true };

        store.Save(settings);
        var reloaded = new SettingsStore(_temp.Path).Load().Value;

        Assert.Equal("settings", reloaded.Ui.LastSection);
        Assert.Equal(410, reloaded.Ui.DetailPaneWidth);
        Assert.True(reloaded.Ui.DetailPaneCollapsed);
        Assert.Equal("dependencies", reloaded.Ui.DetailTab);
        Assert.NotNull(reloaded.Ui.Window);
        Assert.Equal(1300, reloaded.Ui.Window!.Width);
        Assert.True(reloaded.Ui.Window.Maximized);
    }

    [Fact]
    public void File_is_named_settings_json_in_the_data_folder()
    {
        var store = new SettingsStore(_temp.Path);

        store.Save(new AppSettings());

        Assert.True(File.Exists(Path.Combine(_temp.Path, "settings.json")));
    }
}
