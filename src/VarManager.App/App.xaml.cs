using System.ComponentModel;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core;
using VarManager.Core.Data;
using VarManager.Core.Logging;
using VarManager.Core.Settings;

namespace VarManager.App;

public partial class App : Application
{
    private SettingsStore? _settingsStore;
    private AppSettings? _settings;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var dataDirectory = AppDataLocation.DefaultDirectory;
        _settingsStore = new SettingsStore(dataDirectory);
        var loaded = _settingsStore.Load();
        _settings = loaded.Value;

        var actionLog = new ActionLog(dataDirectory);
        var settingsSection = new SettingsSectionViewModel(_settings, _settingsStore.Save, PickFolder, dataDirectory);

        // Until the folders are set up there is nothing to scan, so open on Settings.
        if (!settingsSection.CanScan)
            _settings.Ui.LastSection = SettingsSectionViewModel.SectionKey;

        var shell = new ShellViewModel(
            [new LogSectionViewModel(actionLog.ReadAll), settingsSection],
            _settings.Ui,
            StatusFor(loaded.Status, settingsSection.CanScan));

        settingsSection.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsSectionViewModel.CanScan))
                shell.StatusText = StatusFor(DataFileLoadStatus.Loaded, settingsSection.CanScan);
        };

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

    private static string? PickFolder(string? current)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder" };
        if (!string.IsNullOrEmpty(current) && Directory.Exists(current))
            dialog.InitialDirectory = current;
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    private static string StatusFor(DataFileLoadStatus status, bool canScan) => status switch
    {
        DataFileLoadStatus.LoadedFromBackup => "settings.json was unreadable, so the previous version was used. The unreadable file was kept.",
        DataFileLoadStatus.Unreadable => "settings.json was unreadable, so defaults are used. The unreadable file was kept.",
        DataFileLoadStatus.LoadedNewerVersion => "settings.json was written by a newer version of Var Manager. A copy was kept.",
        _ when !canScan => "Choose your folders in Settings before the first scan.",
        _ => "Not scanned yet",
    };
}
