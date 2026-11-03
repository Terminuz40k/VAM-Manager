using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.App.Thumbnails;
using VarManager.Core;
using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Settings;
using VarManager.Core.Thumbnails;

namespace VarManager.App;

public partial class App : Application
{
    /// <summary>Decoded width of thumbnails: enough for the largest tile and the detail pane.</summary>
    private const int ThumbnailDecodeWidth = 384;

    private SettingsStore? _settingsStore;
    private AppSettings? _settings;
    private ScanStatusViewModel? _scan;
    private VamIndicator? _vamIndicator;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var dataDirectory = AppDataLocation.DefaultDirectory;
        _settingsStore = new SettingsStore(dataDirectory);
        var loaded = _settingsStore.Load();
        _settings = loaded.Value;

        var actionLog = new ActionLog(dataDirectory);
        var library = new LibraryService(new IndexStore(dataDirectory));
        var settingsSection = new SettingsSectionViewModel(_settings, _settingsStore.Save, PickFolder, dataDirectory);

        // Until the folders are set up there is nothing to scan, so open on Settings.
        if (!settingsSection.CanScan)
            _settings.Ui.LastSection = SettingsSectionViewModel.SectionKey;

        _scan = new ScanStatusViewModel(
            (progress, ct) => library.RefreshAsync(LocationsFrom(settingsSection.Validation), progress, ct),
            () => settingsSection.CanScan,
            library.Current.ScannedAt);

        // Totals follow the index; IndexChanged arrives on the refreshing thread.
        var libraryStatus = new LibraryStatusViewModel(LibraryTotals.From(library.Current));
        var thumbnails = new ThumbnailCache(Path.Combine(dataDirectory, "thumbs"));
        var thumbnailLoader = new ThumbnailLoader(thumbnails);
        var librarySection = new LibrarySectionViewModel(
            _settings.Ui.List(LibrarySectionViewModel.SectionKey),
            () => settingsSection.Validation.Vam?.AddonPackages,
            Clipboard.SetText,
            ShowInExplorer,
            record => new ThumbnailViewModel(record, (r, ct) => thumbnailLoader.LoadAsync(r, ThumbnailDecodeWidth, ct)));
        librarySection.Load(library.Current);
        library.IndexChanged += (_, _) =>
        {
            // On the refreshing thread: drop thumbnails of packages that changed or are gone.
            thumbnails.Prune(library.Current.Records);
            Dispatcher.BeginInvoke(() =>
            {
                libraryStatus.Totals = LibraryTotals.From(library.Current);
                librarySection.Load(library.Current);
            });
        };
        _vamIndicator = new VamIndicator(new VamProcessDetector(), libraryStatus);

        var shell = new ShellViewModel(
            [librarySection, new LogSectionViewModel(actionLog.ReadAll), settingsSection],
            _settings.Ui,
            StatusFor(loaded.Status),
            _scan,
            libraryStatus);

        settingsSection.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsSectionViewModel.CanScan))
                _scan.OnFoldersChanged();
        };

        MainWindow = new MainWindow(shell, _settings.Ui);
        MainWindow.Show();
        _vamIndicator.Start();

        // Scan on start (docs/UI.md): once the window is up, so it never blocks showing it.
        if (settingsSection.CanScan)
            Dispatcher.BeginInvoke(() => _ = _scan.RefreshAsync(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _scan?.Cancel();
        _vamIndicator?.Dispose();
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

    private static ScanLocations LocationsFrom(FolderValidation folders) =>
        new(folders.Vam?.AddonPackages, folders.ArchiveRoot, folders.InboxFolder);

    /// <summary>Opens Explorer with the file selected. Opening a window, not a file action.</summary>
    private static void ShowInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Nothing to do if Explorer can't be started.
        }
    }

    private static string? PickFolder(string? current)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder" };
        if (!string.IsNullOrEmpty(current) && Directory.Exists(current))
            dialog.InitialDirectory = current;
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    /// <summary>Problems loading settings.json; scan and folder messages live in the scan status.</summary>
    private static string StatusFor(DataFileLoadStatus status) => status switch
    {
        DataFileLoadStatus.LoadedFromBackup => "settings.json was unreadable, so the previous version was used. The unreadable file was kept.",
        DataFileLoadStatus.Unreadable => "settings.json was unreadable, so defaults are used. The unreadable file was kept.",
        DataFileLoadStatus.LoadedNewerVersion => "settings.json was written by a newer version of Var Manager. A copy was kept.",
        _ => "",
    };
}
