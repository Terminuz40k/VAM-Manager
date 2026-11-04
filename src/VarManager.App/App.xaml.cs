using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.App.Thumbnails;
using VarManager.Core;
using VarManager.Core.Archive;
using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Core.Inbox;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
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
        var vam = new VamProcessDetector();
        _vamIndicator = new VamIndicator(vam, libraryStatus);

        // Every file change goes through the queue, and every file operation writes the action log.
        var fileOps = new LoggingFileOps(
            new FileOps(() => new FileOpsLocations(settingsSection.Validation.Vam?.AddonPackages, settingsSection.Validation.ArchiveRoot), vam, new WindowsRecycleBin()),
            actionLog);
        QueueLocations QueueLocations() =>
            new(settingsSection.Validation.Vam?.AddonPackages, settingsSection.Validation.ArchiveRoot, settingsSection.Validation.InboxFolder);
        var queue = new PendingQueue(dataDirectory, fileOps, vam, QueueLocations);

        // Archive (D4-2): plan off the UI thread (it may hash), then stage on it.
        var planner = new ArchivePlanner(path => KnownHash(library.Current, path));
        async Task<string> StageArchiveAsync(IReadOnlyList<IndexRecord> records)
        {
            var root = settingsSection.Validation.ArchiveRoot;
            if (string.IsNullOrEmpty(root))
                return "Choose an archive folder in Settings first.";
            var plan = await Task.Run(() => planner.Plan(records, root));
            var staged = ArchivePlanner.Stage(queue, plan);
            return ArchiveNotice.For(plan, staged);
        }

        // Restore (D4-3): archive copies into the top of AddonPackages.
        Task<string> StageRestoreAsync(IReadOnlyList<IndexRecord> records)
        {
            var addon = settingsSection.Validation.Vam?.AddonPackages;
            if (string.IsNullOrEmpty(addon))
                return Task.FromResult("Choose your VaM folder in Settings first.");
            var plan = RestorePlanner.Plan(records, addon, library.Current);
            return Task.FromResult(RestorePlanner.Notice(plan, RestorePlanner.Stage(queue, plan)));
        }

        var thumbnails = new ThumbnailCache(Path.Combine(dataDirectory, "thumbs"));
        var thumbnailLoader = new ThumbnailLoader(thumbnails);
        var librarySection = new LibrarySectionViewModel(
            _settings.Ui.List(LibrarySectionViewModel.SectionKey),
            () => settingsSection.Validation.Vam?.AddonPackages,
            Clipboard.SetText,
            ShowInExplorer,
            record => new ThumbnailViewModel(record, (r, ct) => thumbnailLoader.LoadAsync(r, ThumbnailDecodeWidth, ct)),
            StageArchiveAsync,
            StageRestoreAsync);
        librarySection.Load(library.Current);
        var missingSection = new MissingSectionViewModel(librarySection.Open, StageRestoreAsync);
        missingSection.Load(library.Current);
        var classifier = new InboxClassifier(path => KnownHash(library.Current, path));
        var inboxSection = new InboxSectionViewModel(
            queue,
            index => classifier.ClassifyAll(index),
            () => settingsSection.Validation.ArchiveRoot,
            () => settingsSection.Validation.Vam?.AddonPackages,
            path => KnownHash(library.Current, path));
        _ = inboxSection.LoadAsync(library.Current);
        library.IndexChanged += (_, _) =>
        {
            // On the refreshing thread: drop thumbnails of packages that changed or are gone.
            thumbnails.Prune(library.Current.Records);
            Dispatcher.BeginInvoke(() =>
            {
                libraryStatus.Totals = LibraryTotals.From(library.Current);
                librarySection.Load(library.Current);
                missingSection.Load(library.Current);
                _ = inboxSection.LoadAsync(library.Current);
            });
        };

        // Applied changes moved files: rescan so the Library matches the disk.
        var pendingSection = new PendingSectionViewModel(queue, async report =>
        {
            if (!settingsSection.CanScan)
                return null;
            await _scan.RefreshAsync();
            return ImportFollowUp.For(report, library.Current);
        }, QueueLocations);

        var shell = new ShellViewModel(
            [librarySection, inboxSection, missingSection, pendingSection, new LogSectionViewModel(actionLog.ReadAll), settingsSection],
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

    /// <summary>The hash the index already has for an unchanged file; otherwise it is computed now.</summary>
    private static string KnownHash(PackageIndex index, string path)
    {
        if (index.ByPath(path) is { Sha256: { } hash } record)
        {
            var info = new FileInfo(path);
            if (info.Exists && info.Length == record.Size && info.LastWriteTimeUtc == record.ModifiedUtc)
                return hash;
        }
        return FileHash.Sha256(path);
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
