using System.IO;
using System.Windows;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core;
using VarManager.Core.Data;
using VarManager.Core.Settings;

namespace VarManager.App;

public partial class App : Application
{
    private SettingsStore? _settingsStore;
    private AppSettings? _settings;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _settingsStore = new SettingsStore(AppDataLocation.DefaultDirectory);
        var loaded = _settingsStore.Load();
        _settings = loaded.Value;

        var shell = new ShellViewModel(
            [new LogSectionViewModel(), new SettingsSectionViewModel()],
            _settings.Ui,
            StartupStatus(loaded.Status));

        MainWindow = new MainWindow(shell, _settings.Ui);
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_settingsStore is not null && _settings is not null)
        {
            try
            {
                _settingsStore.Save(_settings);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Remembered UI state is a convenience; losing it must not stop the app from closing.
            }
        }
        base.OnExit(e);
    }

    private static string StartupStatus(DataFileLoadStatus status) => status switch
    {
        DataFileLoadStatus.LoadedFromBackup => "settings.json was unreadable, so the previous version was used. The unreadable file was kept.",
        DataFileLoadStatus.Unreadable => "settings.json was unreadable, so defaults are used. The unreadable file was kept.",
        _ => "Not scanned yet",
    };
}
