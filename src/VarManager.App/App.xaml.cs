using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.App.TextureStudio;
using VarManager.App.Thumbnails;
using VarManager.Core;
using VarManager.Core.Archive;
using VarManager.Core.Assets;
using VarManager.Core.Bridge;
using VarManager.Core.Cleanup;
using VarManager.Core.Data;
using VarManager.Core.Debloat;
using VarManager.Core.Files;
using VarManager.Core.Inbox;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Morphs;
using VarManager.Core.OwnContent;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.Sorting;
using VarManager.Core.Strip;
using VarManager.Core.TextureSets;
using VarManager.Core.Thumbnails;
using VarManager.Core.Undo;
using VarManager.Core.User;

namespace VarManager.App;

public partial class App : Application
{
    /// <summary>Decoded width of thumbnails: enough for the largest tile and the detail pane.</summary>
    private const int ThumbnailDecodeWidth = 384;

    /// <summary>U2-4: the widest the enlarged preview decodes an image (it is never scaled up).</summary>
    private const int EnlargedDecodeWidth = 1600;

    private SettingsStore? _settingsStore;
    private AppSettings? _settings;
    private ScanStatusViewModel? _scan;
    private VamIndicator? _vamIndicator;
    private StudioRunner? _studioRuns;
    /// <summary>Set after a restore (D18-4): the restored settings.json must not be overwritten on exit.</summary>
    private bool _skipSettingsSaveOnExit;
    private System.Windows.Threading.DispatcherTimer? _dailyBackupTimer;
    private PackageBuilderSectionViewModel? _packageBuilder;
    private SkinBuilderViewModel? _skinBuilder;

    /// <summary>The argument a restarted app gets after a restore: wait for the old process to close first.</summary>
    private const string AfterRestoreArgument = "--after-restore";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var dataDirectory = AppDataLocation.DefaultDirectory;
        WaitForRestartedProcess(e.Args);
        // A different version than last time: copy what can't be rebuilt before anything reads or saves it (R0-9).
        try
        {
            UpgradeBackup.Run(dataDirectory, AppVersion.Current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A failed backup must not stop the app; the data files keep their own .bak copies.
        }
        _settingsStore = new SettingsStore(dataDirectory);
        var loaded = _settingsStore.Load();
        _settings = loaded.Value;

        var actionLog = new ActionLog(dataDirectory);
        var library = new LibraryService(new IndexStore(dataDirectory));
        // user.json: looks overrides, favorites, ratings, tags and collections. They apply at once, not through the queue.
        var user = new UserStore(dataDirectory);
        var userLoad = user.Load();
        // D18-4: back up your own data to a folder you pick; off until one is chosen.
        var backupService = new BackupService(dataDirectory, () => _settings!.Backup, AppVersion.Current);
        SettingsSectionViewModel? settingsRef = null;
        PendingSectionViewModel? pendingRef = null;
        var backupCard = new BackupCardViewModel(
            _settings.Backup,
            () => settingsRef?.SaveSettings(),
            PickFolder,
            backupService,
            backups =>
            {
                var dialog = new RestoreBackupWindow(new RestoreBackupViewModel(backups, RestoreBackupAsync)) { Owner = MainWindow };
                dialog.ShowDialog();
                return Task.CompletedTask;
            });
        async Task<string?> RestoreBackupAsync(BackupInfo backup, IReadOnlyCollection<string> files)
        {
            if (pendingRef?.IsRunning == true)
                return "Changes are being applied. Restore once Apply has finished.";
            if (_studioRuns?.IsBusy == true)
                return "A Texture Studio job is running. Restore once it has finished, or cancel it.";
            var when = backup.Created.ToLocalTime().ToString("d MMM yyyy HH:mm", System.Globalization.CultureInfo.CurrentCulture);
            if (!Confirm($"Restore {BackupCardViewModel.Files(files.Count)} from the backup of {when}?\n\n" +
                    "Your current data is backed up to the backup folder first. Then Var Manager restarts with the restored data."))
                return null;
            RestoreResult result;
            try
            {
                result = await backupService.RestoreAsync(backup.Path, files);
            }
            catch (BackupException ex)
            {
                return ex.Message;
            }
            MessageBox.Show($"Restored {BackupCardViewModel.Files(result.Restored.Count)}. Your data from before the restore is in {result.SafetyBackup.Path}.\n\nVar Manager restarts now.",
                "Var Manager", MessageBoxButton.OK, MessageBoxImage.Information);
            RestartAfterRestore();
            return null;
        }
        var settingsSection = new SettingsSectionViewModel(_settings, _settingsStore.Save, PickFolder, dataDirectory)
        {
            Tags = NameListViewModel.ForTags(user, Confirm),
            Collections = NameListViewModel.ForCollections(user, Confirm),
            Backup = backupCard,
        };
        settingsRef = settingsSection;

        // Until the folders are set up there is nothing to scan, so open on Settings.
        if (!settingsSection.CanScan)
            _settings.Ui.LastSection = SettingsSectionViewModel.SectionKey;

        // Your own scenes and presets (D9-1): read after the packages, in the same Refresh.
        var ownContent = new OwnContentService(dataDirectory);
        _scan = new ScanStatusViewModel(
            async (progress, ct) =>
            {
                var outcome = await library.RefreshAsync(LocationsFrom(settingsSection.Validation), progress, ct);
                if (!outcome.Cancelled)
                    await ownContent.RefreshAsync(settingsSection.Validation.Vam?.Root, progress, ct);
                return outcome;
            },
            () => settingsSection.CanScan,
            library.Current.ScannedAt);

        // Totals follow the index; IndexChanged arrives on the refreshing thread.
        var libraryStatus = new LibraryStatusViewModel(LibraryTotals.From(library.Current));
        var vam = new VamProcessDetector();
        _vamIndicator = new VamIndicator(vam, libraryStatus);

        // Every file change goes through the queue, and every file operation writes the action log.
        var fileOps = new LoggingFileOps(
            new FileOps(() => new FileOpsLocations(settingsSection.Validation.Vam?.AddonPackages, settingsSection.Validation.ArchiveRoot, settingsSection.Validation.Vam?.Root), vam, new WindowsRecycleBin()),
            actionLog);
        QueueLocations QueueLocations() =>
            new(settingsSection.Validation.Vam?.AddonPackages, settingsSection.Validation.ArchiveRoot, settingsSection.Validation.InboxFolder,
                settingsSection.Validation.Keep, settingsSection.Validation.ToBeDeleted, settingsSection.Validation.Vam?.Root);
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

        // Disable (D8-1): archive first when needed, delete against the verified copy. Plans off the UI thread.
        var disabler = new DisablePlanner(path => KnownHash(library.Current, path), record => user.ActiveStrip(record.FullName));
        Task<string> StageDisableAsync(IReadOnlyList<IndexRecord> records) => StageDisableGroupAsync(records, null);
        async Task<string> StageDisableGroupAsync(IReadOnlyList<IndexRecord> records, string? group)
        {
            var root = settingsSection.Validation.ArchiveRoot;
            if (string.IsNullOrEmpty(root))
                return "Choose an archive folder in Settings first: Disable keeps an archive copy of every package.";
            var index = library.Current;
            var (plan, impact) = await Task.Run(() => (disabler.Plan(records, root, index), new DisableImpact(index, records, ownContent.Current)));
            return DisablePlanner.Notice(plan, DisablePlanner.Stage(queue, plan, impact.Warnings, group));
        }

        // Delete (R1-3): installed packages move to the To be deleted folder; nothing is deleted.
        async Task<string> StageDeleteAsync(IReadOnlyList<IndexRecord> records)
        {
            var folder = settingsSection.Validation.ToBeDeleted;
            if (string.IsNullOrEmpty(folder))
                return "Choose a To be deleted folder in Settings first: Delete moves packages there, and you empty it yourself.";
            var index = library.Current;
            var impact = await Task.Run(() => new DisableImpact(index, records, ownContent.Current));
            var staged = DeletePlanner.Stage(queue, records, folder, out var skipped, impact.Warnings);
            return DeletePlanner.Notice(records.DistinctBy(r => r.Path, StringComparer.OrdinalIgnoreCase).Count(), staged, skipped);
        }

        // Keep (R1-14): parked in the Keep folder, with an archive copy first; Move back returns them.
        var keeper = new KeepPlanner(disabler);
        async Task<string> StageKeepAsync(IReadOnlyList<IndexRecord> records)
        {
            var keep = settingsSection.Validation.Keep;
            var addon = settingsSection.Validation.Vam?.AddonPackages;
            if (string.IsNullOrEmpty(keep) || string.IsNullOrEmpty(addon))
                return "Choose a Keep folder in Settings first: Keep parks looks there while you sort.";
            var index = library.Current;
            var archive = settingsSection.Validation.ArchiveRoot;
            var plan = await Task.Run(() => keeper.PlanKeep(records, keep, addon, archive, index));
            return KeepPlanner.Notice(plan, KeepPlanner.Stage(queue, plan, KeepPlanner.Action), KeepPlanner.Action);
        }
        Task<string> StageMoveBackAsync(IReadOnlyList<IndexRecord> records, string? group)
        {
            var keep = settingsSection.Validation.Keep;
            var addon = settingsSection.Validation.Vam?.AddonPackages;
            if (string.IsNullOrEmpty(keep) || string.IsNullOrEmpty(addon))
                return Task.FromResult("Choose your VaM folder and a Keep folder in Settings first.");
            var plan = KeepPlanner.PlanMoveBack(records, keep, addon, library.Current);
            return Task.FromResult(KeepPlanner.Notice(plan, KeepPlanner.Stage(queue, plan, KeepPlanner.BackAction, group), KeepPlanner.BackAction));
        }

        // Enable (D8-1): back into the subfolder the package was disabled from.
        Task<string> StageEnableAsync(IReadOnlyList<IndexRecord> records)
        {
            var addon = settingsSection.Validation.Vam?.AddonPackages;
            if (string.IsNullOrEmpty(addon))
                return Task.FromResult("Choose your VaM folder in Settings first.");
            var plan = EnablePlanner.Plan(records, addon, library.Current, user.Disabled);
            return Task.FromResult(EnablePlanner.Notice(plan, EnablePlanner.Stage(queue, plan, warning: record => StripLog.EnableWarning(record, user))));
        }

        // Bulk (D8-2): Disable or Enable everything by a creator, with a tag or in a collection,
        // staged under one group on the Pending screen.
        async Task<string> StageBulkAsync(BulkGroup group, bool disable)
        {
            var index = library.Current;
            var pick = group.Kind switch
            {
                "tag" => BulkSelection.ByPackageIds(index.Records.Select(r => r.PackageId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(id => user.Tags(id).Contains(group.Name, StringComparer.OrdinalIgnoreCase))),
                "collection" => BulkSelection.ByPackageIds(index.Records.Select(r => r.PackageId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(id => user.CollectionsOf(id).Contains(group.Name, StringComparer.OrdinalIgnoreCase))),
                _ => BulkSelection.ByCreator(group.Name),
            };
            if (disable)
            {
                var root = settingsSection.Validation.ArchiveRoot;
                if (string.IsNullOrEmpty(root))
                    return "Choose an archive folder in Settings first: Disable keeps an archive copy of every package.";
                var records = BulkSelection.Installed(index, pick);
                if (records.Count == 0)
                    return $"Nothing installed for {group.Kind} {group.Name}.";
                var (plan, impact) = await Task.Run(() => (disabler.Plan(records, root, index), new DisableImpact(index, records, ownContent.Current)));
                return DisablePlanner.Notice(plan, DisablePlanner.Stage(queue, plan, impact.Warnings, group.Label(disable: true)));
            }
            var addon = settingsSection.Validation.Vam?.AddonPackages;
            if (string.IsNullOrEmpty(addon))
                return "Choose your VaM folder in Settings first.";
            var archived = BulkSelection.Enableable(index, pick);
            if (archived.Count == 0)
                return $"Nothing to restore for {group.Kind} {group.Name}: everything is installed or not archived.";
            var enable = EnablePlanner.Plan(archived, addon, index, user.Disabled);
            return EnablePlanner.Notice(enable, EnablePlanner.Stage(queue, enable, group.Label(disable: false), record => StripLog.EnableWarning(record, user)));
        }
        settingsSection.Tags!.SetBulk((name, disable) => StageBulkAsync(BulkGroup.Tag(name), disable));
        settingsSection.Collections!.SetBulk((name, disable) => StageBulkAsync(BulkGroup.Collection(name), disable));

        var thumbnails = new ThumbnailCache(Path.Combine(dataDirectory, "thumbs"));
        var thumbnailLoader = new ThumbnailLoader(thumbnails);

        // Looks (D6): the heuristic with the user's overrides.
        LibrarySectionViewModel? librarySection = null, looksSection = null;
        void SetLook(IReadOnlyList<IndexRecord> records, Core.User.LookOverride value)
        {
            try
            {
                foreach (var id in records.Select(r => r.PackageId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                    user.SetLookOverride(id, value);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show($"user.json couldn't be saved: {ex.Message}", "Var Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            librarySection!.Load(library.Current);
            looksSection!.Load(library.Current);
        }
        LibrarySectionViewModel Section(bool looksOnly) => new(
            _settings.Ui.List(looksOnly ? LibrarySectionViewModel.LooksSectionKey : LibrarySectionViewModel.SectionKey),
            () => settingsSection.Validation.Vam?.AddonPackages,
            Clipboard.SetText,
            ShowInExplorer,
            record => new ThumbnailViewModel(record, (r, ct) => thumbnailLoader.LoadAsync(r, ThumbnailDecodeWidth, ct)) { LoadLarge = ct => thumbnailLoader.LoadLargeAsync(record, EnlargedDecodeWidth, ct) },
            StageArchiveAsync,
            StageEnableAsync,
            record => LookDetection.For(record, user),
            SetLook,
            looksOnly,
            user,
            StageDisableAsync,
            StageBulkAsync);
        librarySection = Section(looksOnly: false);
        looksSection = Section(looksOnly: true);
        librarySection.DeleteStager = looksSection.DeleteStager = StageDeleteAsync;
        librarySection.KeepStager = looksSection.KeepStager = StageKeepAsync;
        librarySection.MoveBackStager = looksSection.MoveBackStager = StageMoveBackAsync;

        // De-bloat (D12-4): bundled copies of installed originals go; only non-looks can be originals.
        // One asset-hash cache, and one check at a time, so two checks never save assethashes.json at once.
        var assetHashes = new AssetHashCache(dataDirectory);
        var assetGate = new SemaphoreSlim(1, 1);
        var debloater = new DebloatPlanner(assetHashes, path => KnownHash(library.Current, path));
        // Looks, Library and Duplicate morphs (D18-2) all go through DebloatHold: a package a queued
        // de-bloat points at is held back, and nothing sent now or already queued is pointed at, so two
        // de-bloats never remove what the other relies on.
        async Task<string> StageDebloatAsync(IReadOnlyList<IndexRecord> records)
        {
            var index = library.Current;
            var root = settingsSection.Validation.ArchiveRoot;
            // The hold is read and the plans staged inside the gate, so a second de-bloat from another
            // screen (or the plugin bridge) always plans against a queue that already holds the first one.
            await assetGate.WaitAsync();
            try
            {
                var hold = DebloatHold.For(records, queue.Entries, target => !LookDetection.For(target, user).IsLook);
                var plans = await Task.Run(() => hold.Send
                    .Where(r => r.Location == PackageLocation.AddonPackages)
                    .Select(r => debloater.Plan(r, index, root, hold.CanBeTarget, stripped: user.ActiveStrip(r.FullName)))
                    .ToList());
                return DebloatPlanner.Notice(plans, DebloatPlanner.Stage(queue, plans)) + hold.Notice();
            }
            finally
            {
                assetGate.Release();
            }
        }
        // Extract (R1-6): a bundled morph or texture out to the same path in the VaM folder.
        Task<string> StageExtractAsync(IndexRecord look, BundledItem item)
        {
            var vam = settingsSection.Validation.Vam?.Root;
            if (string.IsNullOrEmpty(vam))
                return Task.FromResult("Choose your VaM folder in Settings first.");
            var problem = ExtractPlanner.Stage(queue, look.Path, look.FullName ?? Path.GetFileNameWithoutExtension(look.Path), item.Item, vam);
            return Task.FromResult(problem ?? ExtractPlanner.Notice(item.Item));
        }

        // R1-9: everything in a bundled folder at once, grouped on the Pending screen.
        Task<string> StageExtractFolderAsync(IndexRecord look, string folder, IReadOnlyList<BundledItem> items)
        {
            var vam = settingsSection.Validation.Vam?.Root;
            if (string.IsNullOrEmpty(vam))
                return Task.FromResult("Choose your VaM folder in Settings first.");
            var batch = ExtractPlanner.StageAll(queue, look.Path, look.FullName ?? Path.GetFileNameWithoutExtension(look.Path), items.Select(i => i.Item), vam, folder);
            return Task.FromResult(ExtractPlanner.Notice(batch));
        }

        // Bundled content in a look's detail pane (D14-7): the same matching de-bloat does.
        var bundleMatcher = new AssetMatcher(assetHashes);
        async Task<BundleReport> BundlesAsync(IndexRecord look)
        {
            var index = library.Current;
            await assetGate.WaitAsync();
            try
            {
                return await Task.Run(() =>
                {
                    bool Original(IndexRecord target) => !LookDetection.For(target, user).IsLook;
                    var matches = bundleMatcher.Match(look, index, Original);
                    var report = BundleReport.Build(look, matches);
                    // R1-4: other creators' items with no original installed may have one in the archive.
                    if (report.NotInstalled.Count > 0)
                        report = BundleReport.Build(look, matches, bundleMatcher.Match(look, index, Original, location: PackageLocation.Archive));
                    // R1-5: presets and skin slots for the folder view.
                    return report with { Contents = BundleContents.Read(look.Path) };
                });
            }
            finally
            {
                assetGate.Release();
            }
        }
        Task<string> StageRestoreOriginalAsync(IReadOnlyList<IndexRecord> records)
        {
            var index = library.Current;
            var staged = 0;
            foreach (var record in records.Where(r => r.Location == PackageLocation.AddonPackages))
            {
                // A stripped version goes back to the archive copy whose SHA-256 the strip log recorded (D11-3).
                var strip = user.ActiveStrip(record.FullName);
                var copies = ArchiveStatusResolver.ArchiveCopies(record, index);
                var original = strip is null
                    ? copies.FirstOrDefault(c => !c.IsReupload)?.Path
                    : copies.FirstOrDefault(c => string.Equals(c.Sha256, strip.OriginalSha256, StringComparison.OrdinalIgnoreCase))?.Path
                        ?? (File.Exists(strip.ArchiveCopy) ? strip.ArchiveCopy : null);
                if (original is not null)
                {
                    DebloatPlanner.StageRestore(queue, record, original);
                    staged++;
                }
            }
            return Task.FromResult(staged == 0 ? "No archive original to restore from." : staged == 1 ? "Staged 1 to restore its archive original" : $"Staged {staged:N0} to restore their archive originals");
        }
        // Strip dependencies (D11-2): from the detail pane, the original archived first.
        var stripper = new StripPlanner(path => KnownHash(library.Current, path));
        // Strip flagged code (U1-5); also used to redo a code strip on a new version.
        var codeStripper = new CodeStripPlanner(path => KnownHash(library.Current, path));
        var strip = new StripActions(
            record => Task.Run(() =>
            {
                var graph = new DependencyGraph(library.Current);
                using var zip = System.IO.Compression.ZipFile.OpenRead(record.Path);
                return StripAnalyzer.Analyze(zip, reference => graph.Resolve(reference) is null);
            }),
            (record, candidates, names) => Task.Run(() =>
                stripper.Plan(record, candidates, names, library.Current, settingsSection.Validation.ArchiveRoot, _settings!.Strip, user.ActiveStrip(record.FullName))),
            plan => StripPlanner.Stage(queue, plan) ? "Staged. Apply it on the Pending screen." : "It is in the Pending queue already.",
            () => _settings!.Strip)
        {
            Active = record => user.ActiveStrip(record.FullName),
            RedoFor = record => StripLog.RedoFor(record, user),
            RedoOffers = index => StripLog.RedoOffers(index, user),
            StageRedo = StageRedoAsync,
        };
        // Bulk strip (D11-4): one dependency from every package that lists it, as one Pending group.
        async Task<string> StageBulkStripAsync(MissingDependency missing)
        {
            var index = library.Current;
            var root = settingsSection.Validation.ArchiveRoot;
            var settings = _settings!.Strip;
            var items = await Task.Run(() =>
            {
                var graph = new DependencyGraph(index);
                return BulkStrip.Plan(missing.Reference, missing.NeededBy, (record, name) =>
                {
                    try
                    {
                        using var zip = System.IO.Compression.ZipFile.OpenRead(record.Path);
                        var candidates = StripAnalyzer.Analyze(zip, reference => graph.Resolve(reference) is null);
                        return stripper.Plan(record, candidates, [name], index, root, settings, user.ActiveStrip(record.FullName));
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
                    {
                        return new StripPlan(record, [name], null, null, false, null, [], $"it couldn't be read: {ex.Message}");
                    }
                });
            });
            return BulkStrip.Notice(missing.Reference, items, BulkStrip.Stage(queue, missing.Reference, items));
        }
        // Redo (D11-3): the same dependencies, checked against the settings like any strip. When the
        // earlier strip removed flagged code and this version's code is flagged too (U1-5), that is
        // redone as well: in the same repack when there are dependencies, else as a code strip.
        async Task<string> StageRedoAsync(IReadOnlyList<RedoOffer> offers)
        {
            var index = library.Current;
            var root = settingsSection.Validation.ArchiveRoot;
            var vam = settingsSection.Validation.Vam?.Root;
            var own = ownContent.Current;
            var settings = _settings!.Strip;
            var plans = await Task.Run(() => offers.Select(offer =>
            {
                // The same search for uses as Strip flagged code: other packages and your own files.
                CodeStripPlan? code = offer.Code
                    ? codeStripper.Plan(offer.Package, index, root, user.ActiveStrip(offer.Package.FullName),
                        files => CodeStripAnalyzer.UsesElsewhere(offer.Package, index, own.WithReferences, vam, files))
                    : null;
                if (offer.Dependencies.Count == 0)
                    return ((StripPlan?)null, code, (string?)null);
                try
                {
                    var graph = new DependencyGraph(index);
                    StripPlan plan;
                    using (var zip = System.IO.Compression.ZipFile.OpenRead(offer.Package.Path))
                        plan = stripper.Plan(offer.Package, StripAnalyzer.Analyze(zip, reference => graph.Resolve(reference) is null), offer.Dependencies, index, root, settings);
                    if (code is null)
                        return (plan, (CodeStripPlan?)null, (string?)null);
                    // The code part that can't be staged is skipped, and the notice says why.
                    var skipped = plan.CanStage && !code.CanStage ? CodeStripPlanner.SkippedCode(code) : null;
                    return (CodeStripPlanner.Combine(plan, code), (CodeStripPlan?)null, skipped);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    return (new StripPlan(offer.Package, offer.Dependencies, null, null, false, null, [], $"The package couldn't be read: {ex.Message}"), (CodeStripPlan?)null, (string?)null);
                }
            }).ToList());
            var staged = plans.Count(p => p.Item1 is { } plan ? StripPlanner.Stage(queue, plan) : p.Item2 is { } code && CodeStripPlanner.Stage(queue, code));
            var refused = plans.Select(p => p.Item1 is { } plan ? (plan.Package, plan.CanStage, plan.Problem) : (p.Item2!.Package, p.Item2.CanStage, p.Item2.Problem))
                .Where(p => !p.CanStage).ToList();
            return CodeStripPlanner.RedoNotice(staged, refused.Select(r => $"{r.Package.FullName}: {r.Problem}").ToList(), plans.Select(p => p.Item3).OfType<string>().ToList());
        }
        // Strip flagged code (U1-5): the files the security scan flagged, out of installed packages, the
        // originals archived first. Scenes and presets that load them are named: in the package, in other
        // installed packages that depend on it, and in your own loose files.
        async Task<string> StageCodeStripAsync(IReadOnlyList<IndexRecord> records)
        {
            var index = library.Current;
            var root = settingsSection.Validation.ArchiveRoot;
            var vam = settingsSection.Validation.Vam?.Root;
            var own = ownContent.Current;
            var plans = await Task.Run(() => records.Select(r =>
            {
                var record = index.ByPath(r.Path) ?? r;
                return codeStripper.Plan(record, index, root, user.ActiveStrip(record.FullName),
                    files => CodeStripAnalyzer.UsesElsewhere(record, index, own.WithReferences, vam, files));
            }).ToList());
            return CodeStripPlanner.Notice(plans, CodeStripPlanner.StageAll(queue, plans));
        }
        // The "Can be de-bloated" badge (D14-8): every installed look, checked in the background after
        // start and each Refresh. It doesn't wait for the gate: the cache saves one at a time on its own.
        IReadOnlyDictionary<string, int> bundledOriginals = new Dictionary<string, int>();
        // The health check (D18-5) says "Not checked yet" for bloat until the first check has finished.
        var bloatChecked = false;
        CancellationTokenSource? bloatCheck = null;
        async Task CheckBloatAsync()
        {
            bloatCheck?.Cancel();
            var cancel = bloatCheck = new CancellationTokenSource();
            var index = library.Current;
            IReadOnlyDictionary<string, int> counts;
            try
            {
                counts = await Task.Run(() =>
                {
                    var looks = index.In(PackageLocation.AddonPackages).Where(r => !r.Unreadable && LookDetection.For(r, user).IsLook).ToList();
                    return bundleMatcher.CountMatches(looks, index, target => !LookDetection.For(target, user).IsLook, cancel.Token);
                }, cancel.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (!cancel.IsCancellationRequested)
                bloatChecked = true;
            if (cancel.IsCancellationRequested || (counts.Count == bundledOriginals.Count && counts.All(c => bundledOriginals.TryGetValue(c.Key, out var n) && n == c.Value)))
                return;
            bundledOriginals = counts;
            librarySection.Load(library.Current);
            looksSection.Load(library.Current);
        }
        // Sort into folders (D16-1): only when the user starts it, as moves through the queue. The type
        // is the rule's (with the look choice) unless the user reclassified the package.
        PackageTypeInfo TypeOf(IndexRecord record) =>
            PackageTypeInfo.Of(record, LookDetection.For(record, user).IsLook, user.SortType(record.PackageId));
        SortPlanner Sorter()
        {
            // Archive copies a strip log points at stay put: a stripped package is deleted against that path (D11-3).
            var pinned = user.StripArchiveCopies();
            return new SortPlanner(TypeOf, pinned.Contains);
        }
        async Task<string> StageSortAsync(IReadOnlyList<IndexRecord> records, string group)
        {
            var addon = settingsSection.Validation.Vam?.AddonPackages;
            var archive = settingsSection.Validation.ArchiveRoot;
            if (string.IsNullOrEmpty(addon) && string.IsNullOrEmpty(archive))
                return "Choose your VaM and archive folders in Settings first.";
            var sorter = Sorter();
            var plan = await Task.Run(() => sorter.Plan(records, addon, archive));
            return SortPlanner.Notice(plan, SortPlanner.Stage(queue, plan, group));
        }
        SortPreview PreviewSort(IndexRecord record) =>
            Sorter().Preview(record, settingsSection.Validation.Vam?.AddonPackages, settingsSection.Validation.ArchiveRoot);
        Task<string> StageSortLibraryAsync()
        {
            var records = library.Current.Records.Where(r => r.Location is PackageLocation.AddonPackages or PackageLocation.Archive).ToList();
            return StageSortAsync(records, "Sort into folders · whole library");
        }

        // Presets the plugin generated (P4-4), from the own-content scan of the same Refresh.
        var generatedPresets = new GeneratedPresets(ownContent.Current, settingsSection.Validation.Vam?.Root);
        foreach (var section in new[] { librarySection, looksSection })
        {
            section.GeneratedPresets = record => generatedPresets.Files(record);
            section.OwnContent = () => ownContent.Current;
            section.DebloatStager = StageDebloatAsync;
            section.Bundles = BundlesAsync;
            section.Extractor = StageExtractAsync;
            section.FolderExtractor = StageExtractFolderAsync;
            section.OpenUrl = OpenInBrowser;
            section.BundledOriginals = record => bundledOriginals.TryGetValue(record.Path, out var count) ? count : 0;
            section.RestoreOriginalStager = StageRestoreOriginalAsync;
            section.Stripper = strip;
            section.CodeStripStager = StageCodeStripAsync;
            section.SortStager = StageSortAsync;
            section.SortPreviewer = PreviewSort;
        }
        looksSection.OpenInLibrary = librarySection.Open;
        looksSection.SelectInLibrary = librarySection.SelectPackages;
        librarySection.Load(library.Current);
        looksSection.Load(library.Current);
        _ = CheckBloatAsync();
        var missingSection = new MissingSectionViewModel(librarySection.Open, StageRestoreAsync, StageBulkStripAsync);
        missingSection.Load(library.Current);
        // Security scan (U1-4): the results the scan stored in the index; flagged packages open in the Library.
        var securitySection = new SecuritySectionViewModel(librarySection.Open, StageCodeStripAsync);
        securitySection.Load(library.Current);

        // Duplicate morphs (D18-2): read on demand, hashes in the de-bloat cache. Send to de-bloat uses
        // the D12 flow and its DebloatHold rule, so two copies can't both be removed in favour of each other.
        var morphFinder = new DuplicateMorphFinder(new MorphScanner(), assetHashes);
        var preloader = new PreloadPlanner(path => KnownHash(library.Current, path));
        var morphsSection = new DuplicateMorphsSectionViewModel(
            (progress, cancel) =>
            {
                var index = library.Current;
                return Task.Run(() => morphFinder.Find(index, record => LookDetection.For(record, user).IsLook, progress, cancel), cancel);
            },
            librarySection.Open,
            StageDebloatAsync,
            StagePreloadAsync,
            () => queue.Entries.SelectMany(e => e.Steps).Select(s => Path.GetFullPath(s.Source)).ToHashSet(StringComparer.OrdinalIgnoreCase));
        // Preload morphs off or on (D18-3; user decision 2026-12-10): the flag in meta.json, archive original
        // first, one repack through Pending; logged in the strip log so Restore original, Disable and Undo use the original.
        async Task<string> StagePreloadAsync(IReadOnlyList<IndexRecord> records, bool turnOn)
        {
            var index = library.Current;
            var root = settingsSection.Validation.ArchiveRoot;
            var plans = await Task.Run(() => records
                .Select(r => index.ByPath(r.Path) ?? r)
                .Select(r => preloader.Plan(r, index, root, turnOn, user.ActiveStrip(r.FullName)))
                .ToList());
            return PreloadPlanner.Notice(plans, PreloadPlanner.StageAll(queue, plans));
        }
        queue.Changed += (_, _) => Dispatcher.BeginInvoke(() => morphsSection.RefreshQueued());

        // Assets (D15-3): every installed hair and clothing item, with its own thumbnail.
        var assetsSection = new AssetsSectionViewModel(
            index => AssetCatalog.Build(index, record => LookDetection.For(record, user).IsLook, ownContent.Current.WearableUses.ToList()),
            (record, item) => new ThumbnailViewModel(record, (r, ct) => thumbnailLoader.LoadAsync(r, ThumbnailDecodeWidth, ct, item)) { LoadLarge = ct => thumbnailLoader.LoadLargeAsync(record, EnlargedDecodeWidth, ct, item) },
            librarySection.Open,
            ShowInExplorer)
        {
            // Disable from Assets (D15-6): the Library's Disable, archive first and through the queue.
            DisableStager = StageDisableAsync,
        };
        // Your own scenes count as uses (D15-5): they are read after the packages, in the same Refresh.
        ownContent.Changed += (_, _) => Dispatcher.BeginInvoke(() => _ = assetsSection.LoadAsync(library.Current));
        _ = assetsSection.LoadAsync(library.Current);
        // Marking a package as a look or not moves its items in or out of "bundled in looks".
        user.Changed += (_, _) => Dispatcher.BeginInvoke(() => _ = assetsSection.LoadAsync(library.Current));

        // Cleanup (D9-5): old versions are disabled through D8; duplicate extras removed.
        Task<string> StageRemoveDuplicatesAsync(IReadOnlyList<DuplicateGroup> groups)
        {
            var toBeDeleted = settingsSection.Validation.ToBeDeleted;
            var staged = DuplicateRemoval.Stage(queue, groups, library.Current, settingsSection.Validation.Vam?.AddonPackages, toBeDeleted);
            var waiting = toBeDeleted is null ? DuplicateRemoval.NotArchived(groups, library.Current) : 0;
            var notice = DuplicateRemoval.Notice(groups.Sum(g => g.Extras.Count) - waiting, staged);
            return Task.FromResult(waiting > 0 ? $"{notice} · {waiting:N0} with no archive copy need a To be deleted folder (Settings)" : notice);
        }
        var cleanupSection = new CleanupSectionViewModel(
            () => (library.Current, ownContent.Current),
            StageDisableGroupAsync,
            StageRemoveDuplicatesAsync);
        cleanupSection.SortLibraryStager = StageSortLibraryAsync;
        ownContent.Changed += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            cleanupSection.Invalidate();
            var found = new GeneratedPresets(ownContent.Current, settingsSection.Validation.Vam?.Root);
            if (found.SameAs(generatedPresets))
            {
                // Your own scenes and presets count as uses (D18-6): count again with what was just read.
                librarySection.RecountUsedBy();
                looksSection.RecountUsedBy();
                return;
            }
            generatedPresets = found;
            librarySection.Load(library.Current);
            looksSection.Load(library.Current);
        });

        // Health check (D18-5): what the other screens find, in one list. Each Fix is the owning
        // feature's own staging (the same functions those screens call); nothing is planned here.
        var healthFixes = new Core.Health.HealthFixActions
        {
            Current = () => library.Current,
            IsQueued = path => queue.Entries.Any(e => e.Steps.Any(step => string.Equals(Path.GetFullPath(step.Source), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase))),
            Restore = StageRestoreAsync,
            StripDependency = StageBulkStripAsync,
            MoveToBeDeleted = StageDeleteAsync,
            RemoveDuplicates = StageRemoveDuplicatesAsync,
            Disable = records => StageDisableGroupAsync(records, CleanupSectionViewModel.OldVersionsGroup),
            StripCode = StageCodeStripAsync,
            Debloat = StageDebloatAsync,
        };
        var healthSection = new HealthCheckSectionViewModel(
            async (progress, cancel) =>
            {
                var index = library.Current;
                var own = ownContent.Current;
                bool IsLook(IndexRecord record) => LookDetection.For(record, user).IsLook;
                // The duplicate morph report (D18-2), with its own cache; a failure leaves the morph groups "not checked".
                DuplicateMorphReport? morphs = null;
                try
                {
                    var morphProgress = new Progress<MorphScanProgress>(p => progress.Report(p.Phase == MorphScanProgress.Reading
                        ? $"Reading morphs: {p.Done:N0} of {p.Total:N0} packages"
                        : $"Comparing morphs: {p.Done:N0} of {p.Total:N0} packages"));
                    morphs = await Task.Run(() => morphFinder.Find(index, IsLook, morphProgress, cancel), cancel);
                }
                catch (Exception ex) when (ex is not OperationCanceledException && !cancel.IsCancellationRequested)
                {
                    Trace.WriteLine("Health check: the morph check failed: " + ex.Message);
                }
                progress.Report("Gathering problems…");
                var bundled = bloatChecked ? bundledOriginals : null;
                var ignored = user.HealthIgnored();
                return await Task.Run(() => Core.Health.HealthCheck.Gather(new Core.Health.HealthInputs
                {
                    Index = index,
                    Own = own,
                    IsLook = IsLook,
                    BundledOriginals = bundled is null ? null : record => bundled.TryGetValue(record.Path, out var count) ? count : 0,
                    BundleAccepted = record => user.BundleAccepted(record.PackageId),
                    Note = record => user.Note(record.PackageId, record.Version),
                    Morphs = morphs,
                    Ignored = ignored,
                }, DateTimeOffset.Now), cancel);
            },
            user,
            librarySection.Open,
            problems => Core.Health.HealthFixer.StageAsync(problems, healthFixes));
        // Notes, look choices and the de-bloat badge choice change what the list would show.
        user.Changed += (_, _) => Dispatcher.BeginInvoke(healthSection.Invalidate);

        // Package Builder (D17-2): saved package projects, their metadata and files. D17-4: Build stages the
        // verified package's move into AddonPackages, and the loose originals' move to the archive, in Pending.
        var packageBuilds = new Core.Builder.PackageBuildService(dataDirectory, queue,
            () => new Core.Builder.BuildLocations(settingsSection.Validation.Vam?.AddonPackages, settingsSection.Validation.ArchiveRoot,
                settingsSection.Validation.InboxFolder, settingsSection.Validation.Keep, settingsSection.Validation.ToBeDeleted),
            hash: path => KnownHash(library.Current, path));
        var packageBuilderSection = new PackageBuilderSectionViewModel(
            new Core.Builder.PackageProjectStore(dataDirectory, new WindowsRecycleBin()),
            () => settingsSection.Validation.Vam?.Root,
            catalogue: () => Core.Builder.BuildCatalogue.FromIndex(library.Current.Records), // D17-3: the check list's installed packages
            builds: packageBuilds,
            records: () => library.Current.Records);
        _packageBuilder = packageBuilderSection;
        // D17-3: a refresh (also the one after Apply) changes the installed packages, so a shown check may be out of date.
        library.IndexChanged += (_, _) => Dispatcher.BeginInvoke(packageBuilderSection.LibraryChanged);
        // D17-4: a build removed from Pending, or applied, changes where the last build is.
        queue.Changed += (_, _) => Dispatcher.BeginInvoke(packageBuilderSection.QueueChanged);

        // Report (D10-1): the numbers from the index; Restore from archive is D4-3.
        var reportSection = new ReportSectionViewModel(
            () => (library.Current, record => LookDetection.For(record, user)),
            StageRestoreAsync,
            librarySection.Open);
        user.Changed += (_, _) => reportSection.Invalidate();
        var classifier = new InboxClassifier(path => KnownHash(library.Current, path));
        var inboxSection = new InboxSectionViewModel(
            queue,
            index => classifier.ClassifyAll(index),
            () => settingsSection.Validation.ArchiveRoot,
            () => settingsSection.Validation.Vam?.AddonPackages,
            path => KnownHash(library.Current, path),
            record => new ThumbnailViewModel(record, (r, ct) => thumbnailLoader.LoadAsync(r, ThumbnailDecodeWidth, ct)) { LoadLarge = ct => thumbnailLoader.LoadLargeAsync(record, EnlargedDecodeWidth, ct) },
            _settings.Ui.List(InboxSectionViewModel.SectionKey))
        {
            // U2-3: the type badge on inbox rows and tiles: the Library's type, with the Looks verdict.
            TypeOf = TypeOf,
            // U2-4: a dependency in the inbox file's pane opens in the Library.
            OpenInLibrary = librarySection.Open,
            // U2-6: Open folder.
            InboxFolder = () => settingsSection.Validation.InboxFolder ?? _settings.Folders.InboxFolder,
            OpenFolder = OpenFolderInExplorer,
        };
        _ = inboxSection.LoadAsync(library.Current);
        // U2-3: Set type and the look marks change the inbox badges too; they are worked out again.
        user.Changed += (_, _) => Dispatcher.BeginInvoke(inboxSection.RefreshTypes);
        // The plugin's index (D13-1): written after every refresh and whenever your marks change.
        var exportGate = new SemaphoreSlim(1, 1);
        async Task ExportBridgeAsync()
        {
            var folder = settingsSection.Validation.Vam?.PluginData;
            if (string.IsNullOrEmpty(folder))
                return;
            var index = library.Current;
            await exportGate.WaitAsync();
            try
            {
                var own = ownContent.Current;
                await Task.Run(() =>
                {
                    var assets = AssetCatalog.Build(index, record => LookDetection.For(record, user).IsLook, own.WearableUses.ToList());
                    BridgeExporter.Write(folder, BridgeExporter.Build(index, user, record => LookDetection.For(record, user), assets: assets));
                });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The plugin keeps the previous export; the next refresh writes it again.
            }
            finally
            {
                exportGate.Release();
            }
        }
        user.Changed += (_, _) => _ = ExportBridgeAsync();
        // Your own scenes change the assets' use counts (P7-1).
        ownContent.Changed += (_, _) => Dispatcher.BeginInvoke(() => _ = ExportBridgeAsync());

        library.IndexChanged += (_, _) =>
        {
            _ = ExportBridgeAsync();
            // On the refreshing thread: drop thumbnails of packages that changed or are gone.
            thumbnails.Prune(library.Current.Records);
            Dispatcher.BeginInvoke(() =>
            {
                libraryStatus.Totals = LibraryTotals.From(library.Current);
                librarySection.Load(library.Current);
                looksSection.Load(library.Current);
                missingSection.Load(library.Current);
                securitySection.Load(library.Current);
                morphsSection.Invalidate();
                healthSection.Invalidate();
                _ = assetsSection.LoadAsync(library.Current);
                cleanupSection.Invalidate();
                reportSection.Invalidate();
                _ = inboxSection.LoadAsync(library.Current);
                _ = CheckBloatAsync();
            });
        };

        // Requests from the VaM plugin (D13-2): read on start and Refresh, confirmed on the Pending screen.
        BridgeQueue? PluginQueue() => settingsSection.Validation.Vam?.PluginData is { Length: > 0 } shared ? new BridgeQueue(shared) : null;
        async Task<(string, string)> AcceptPluginActionAsync(PluginAction action)
        {
            var index = library.Current;
            var id = action.Package.Count(c => c == '.') >= 2 && Core.Shared.PackageName.TryParseFullName(action.Package, out var name, out _)
                ? $"{name.Creator}.{name.Package}" : action.Package;
            try
            {
                switch (action.Type)
                {
                    case PluginActionTypes.Debloat:
                        return index.ByFullName(action.Package).FirstOrDefault(r => r.Location == PackageLocation.AddonPackages) is { } look
                            ? (BridgeQueue.Staged, await StageDebloatAsync([look]))
                            : (BridgeQueue.Failed, "It isn't installed.");
                    case PluginActionTypes.RestoreFromArchive:
                        // A full name in the archive, or a reference ("Creator.Package.latest") the archive can fill.
                        var archived = index.ByFullName(action.Package).Where(r => r.Location == PackageLocation.Archive).OrderBy(r => r.IsReupload).FirstOrDefault();
                        if (archived is null && new DependencyGraph(index).ResolveElsewhere(action.Package) is { Location: PackageLocation.Archive } copy)
                            archived = copy;
                        return archived is null
                            ? (BridgeQueue.Failed, "The archive has no copy of it.")
                            : (BridgeQueue.Staged, await StageEnableAsync([archived]));
                    case PluginActionTypes.Strip:
                        return await AcceptStripAsync(action, index);
                    case PluginActionTypes.AddTag when !string.IsNullOrWhiteSpace(action.Tag):
                        user.AddTag([id], action.Tag);
                        return (BridgeQueue.Applied, "Tagged.");
                    case PluginActionTypes.RemoveTag when !string.IsNullOrWhiteSpace(action.Tag):
                        user.RemoveTag([id], action.Tag);
                        return (BridgeQueue.Applied, "Tag removed.");
                    case PluginActionTypes.Favorite:
                        user.SetFavorite([id], action.Favorite ?? true);
                        return (BridgeQueue.Applied, action.Favorite == false ? "Removed from favorites." : "Marked as a favorite.");
                    case PluginActionTypes.Rating:
                        user.SetRating([id], action.Rating ?? 0);
                        return (BridgeQueue.Applied, "Rated.");
                    default:
                        return (BridgeQueue.Failed, "Var Manager can't do this request.");
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return (BridgeQueue.Failed, ex.Message);
            }
        }
        // A strip asked for in VaM (P6-2): the named dependencies, as the package lists them, through the same planner and settings.
        async Task<(string, string)> AcceptStripAsync(PluginAction action, PackageIndex index)
        {
            if (index.ByFullName(action.Package).FirstOrDefault(r => r.Location == PackageLocation.AddonPackages) is not { } package)
                return (BridgeQueue.Failed, "It isn't installed.");
            var names = PluginStripRequest.TopLevel(package, action.Dependencies);
            if (names.Count == 0)
                return (BridgeQueue.Failed, "It doesn't list those dependencies itself (they may be nested under another one).");
            var root = settingsSection.Validation.ArchiveRoot;
            var plan = await Task.Run(() =>
            {
                var graph = new DependencyGraph(index);
                using var zip = System.IO.Compression.ZipFile.OpenRead(package.Path);
                var candidates = StripAnalyzer.Analyze(zip, reference => graph.Resolve(reference) is null);
                return stripper.Plan(package, candidates, names, index, root, _settings!.Strip, user.ActiveStrip(package.FullName));
            });
            if (!plan.CanStage)
                return (BridgeQueue.Failed, plan.Problem ?? "It can't be stripped.");
            var skipped = action.Dependencies.Count - names.Count;
            var message = StripPlanner.Stage(queue, plan) ? $"Staged stripping {string.Join(", ", names)}" : "It is in the Pending queue already";
            return (BridgeQueue.Staged, skipped == 0 ? message + "." : $"{message}; {skipped:N0} not listed by the package itself.");
        }

        var pluginRequests = new PluginRequestsViewModel(PluginQueue, AcceptPluginActionAsync);

        // Undo an earlier Apply (D18-1): planned from the action log off the UI thread, staged as one Pending group.
        var undoPlanner = new UndoPlanner(
            QueueLocations,
            path => KnownHash(library.Current, path),
            ArchiveOriginalFor);
        string? ArchiveOriginalFor(string packagePath)
        {
            // An older repack line names no archive original: the strip log's, else the one archive copy of the
            // same version. With several (re-uploads) and no strip log to decide, none: undo doesn't guess.
            var fullName = Path.GetFileNameWithoutExtension(packagePath);
            if (user.ActiveStrip(fullName)?.ArchiveCopy is { } stripped)
                return stripped;
            var archived = library.Current.ByFullName(fullName).Where(r => r.Location == PackageLocation.Archive).ToList();
            return archived.Count == 1 ? archived[0].Path : null;
        }
        Task<UndoPlan> PlanUndoAsync(AppliedRun run) => Task.Run(() => undoPlanner.Plan(run));
        string StageUndo(UndoPlan plan) => UndoPlanner.Notice(plan, UndoPlanner.Stage(queue, plan));
        async Task<string> UndoApplyAsync(Guid applyId)
        {
            var history = await Task.Run(() => ApplyHistory.From(actionLog.ReadAll().Entries));
            var run = history.FirstOrDefault(r => r.ApplyId == applyId);
            return run is null ? "This Apply isn't in the action log, so it can't be undone." : StageUndo(await PlanUndoAsync(run));
        }

        // Applied changes moved files: rescan so the Library matches the disk.
        var pendingSection = new PendingSectionViewModel(queue, async report =>
        {
            try
            {
                DisabledRecords.Update(report, user, settingsSection.Validation.Vam?.AddonPackages);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show($"user.json couldn't be saved, so Restore may not know where archived packages came from: {ex.Message}",
                    "Var Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            try
            {
                await Task.Run(() => StripLog.Update(report, user, path => KnownHash(library.Current, path)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                MessageBox.Show($"The strip log couldn't be saved to user.json: {ex.Message}",
                    "Var Manager", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            try
            {
                packageBuilderSection.Applied(report); // D17-6: before the refresh, which shows the projects again
            }
            finally
            {
                // Files moved, so the refresh runs also when the projects couldn't be noted; the Pending screen shows the error.
                if (settingsSection.CanScan)
                    await _scan.RefreshAsync();
            }
            return settingsSection.CanScan ? ImportFollowUp.For(report, library.Current) : null;
        }, QueueLocations)
        {
            PluginRequests = pluginRequests,
            UndoApply = UndoApplyAsync,
            // D18-4: a quick backup before each Apply; a missing folder or a slow one warns and Apply goes ahead.
            BeforeApply = () => backupService.BackUpBeforeApplyAsync(TimeSpan.FromSeconds(5)),
        };
        pendingRef = pendingSection;
        library.IndexChanged += (_, _) => Dispatcher.BeginInvoke(() => _ = pluginRequests.ReloadAsync());
        // T8-3: the characters and UV sets the plugin reported (characters.json), copied into app data
        // on start and Refresh like its requests; a generated look made for a UV set takes a character from it.
        var characterUvSets = new CharacterUvSetStore(dataDirectory);
        SkinBuilderViewModel? skinBuilderRef = null;
        library.IndexChanged += (_, _) =>
        {
            var shared = settingsSection.Validation.Vam?.PluginData;
            _ = Task.Run(() =>
            {
                lock (characterUvSets)
                    characterUvSets.Import(shared, DateTimeOffset.Now);
                // T13-3: the Skin Builder's character list, when it is on screen already.
                Dispatcher.BeginInvoke(() => _ = skinBuilderRef?.Grid.ReloadCharactersAsync());
            });
        };

        // Texture Studio (T9-1): pickers over the texture set index (T8-1), jobs into the staging folder.
        var studioSection = new TextureStudioSectionViewModel(
            () => TextureSetCatalog.Build(library.Current, ownContent.Current, settingsSection.Validation.Vam?.Root),
            user,
            (set, ct) => thumbnailLoader.LoadTextureSetAsync(set, ThumbnailDecodeWidth, ct),
            TextureStudioPaths.ForDataFolder(dataDirectory),
            PickFolder,
            // T9-1a: the DAZ files card checks again with Settings' scan and opens the DAZ files folder.
            checkDazAgain: () => settingsSection.RescanDazCommand.Execute(null),
            openFolder: OpenFolderInExplorer,
            // T9-6: a loose map file from anywhere on disk; only read, never moved or changed.
            pickFile: PickImageFile,
            // T11-8d: the genitals step's donors (settings.json "genitals", T11-8b) and VaM's FemaleBase maps, read in place.
            genitals: new StudioGenitalsHost
            {
                Settings = () => _settings!.Genitals,
                SaveSettings = () => settingsSection.SaveSettings(),
                VamRoot = () => settingsSection.Validation.Vam?.Root,
                FromLibrary = sets => GenitalDonorFinder.FromLibrary(sets, library.Current, ownContent.Current, settingsSection.Validation.Vam?.Root),
                PickFile = PickImageFile,
            },
            // T13-3: the characters the Skin Builder offers, by the UV set the plugin reported (T8-3).
            characters: () =>
            {
                lock (characterUvSets)
                    return characterUvSets.Known;
            });
        skinBuilderRef = _skinBuilder = studioSection.SkinBuilder;
        studioSection.SetDazScanState(settingsSection.IsDazScanning, settingsSection.DazScanError);
        // T7-7: Cleanup's Reset asks first.
        studioSection.Confirm = Confirm;
        // T11-13b: Convert's whole set can be a package; it is only read, never changed.
        studioSection.Convert.PickPackage = current => PickImageFile("Choose a package", current, "VaM packages (*.var)|*.var");
        _studioRuns = studioSection.Runs;
        studioSection.SetDazScan(settingsSection.DazScan);
        settingsSection.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsSectionViewModel.DazScan))
                studioSection.SetDazScan(settingsSection.DazScan);
            else if (args.PropertyName is nameof(SettingsSectionViewModel.IsDazScanning) or nameof(SettingsSectionViewModel.DazScanError))
                studioSection.SetDazScanState(settingsSection.IsDazScanning, settingsSection.DazScanError);
        };
        library.IndexChanged += (_, _) => Dispatcher.BeginInvoke(studioSection.Invalidate);
        ownContent.Changed += (_, _) => Dispatcher.BeginInvoke(studioSection.Invalidate);

        // R1-17: Apply straight from the "Staged …" notice on each screen that stages changes (U2-5: its toast; Security's
        // Strip flagged code and the Log's Undo stage changes too, so their toasts get Apply as well).
        var logSection = new LogSectionViewModel(actionLog.ReadAll, PlanUndoAsync, StageUndo);
        var quickApply = new QuickApplyViewModel(queue, pendingSection);
        foreach (var staging in new SectionViewModel[] { librarySection, looksSection, assetsSection, inboxSection, cleanupSection, reportSection, missingSection, securitySection, morphsSection, healthSection, logSection })
            staging.QuickApply = quickApply;

        var shell = new ShellViewModel(
            [librarySection, looksSection, assetsSection, inboxSection, cleanupSection, reportSection, missingSection, packageBuilderSection, securitySection, morphsSection, healthSection, studioSection, pendingSection, logSection, settingsSection],
            _settings.Ui,
            string.Join(" ", new[] { StatusFor(loaded.Status), UserStatusFor(userLoad.Status) }.Where(m => m.Length > 0)),
            _scan,
            libraryStatus,
            PlannedMenu.Items);

        // U2-5: .var files dropped onto the window are staged as copies into the inbox folder (hard rule 4: through the queue).
        shell.FileDrop = new FileDropHandler(queue, () =>
        {
            var problem = settingsSection.Validation.ProblemFor(FolderField.InboxFolder);
            return (settingsSection.Validation.InboxFolder ?? _settings.Folders.InboxFolder, problem);
        }, () => pendingSection.IsRunning,
            // U2-6: a Shift+drop never moves a file out of AddonPackages or the archive; it copies it.
            // The raw settings too, in case validation hasn't confirmed a folder yet.
            copyOnlyFolders: () => [settingsSection.Validation.Vam?.AddonPackages, settingsSection.Validation.ArchiveRoot,
                _settings.Folders.ArchiveRoot, _settings.Folders.VamRoot is { Length: > 0 } vamRoot ? Path.Combine(vamRoot, "AddonPackages") : null]);

        settingsSection.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsSectionViewModel.CanScan))
                _scan.OnFoldersChanged();
            // U2-6: the Open folder tooltip follows the Inbox folder in Settings.
            inboxSection.FolderChanged();
        };

        MainWindow = new MainWindow(shell, _settings.Ui);
        MainWindow.Show();
        _vamIndicator.Start();

        // Scan on start (docs/UI.md): once the window is up, so it never blocks showing it.
        if (settingsSection.CanScan)
            Dispatcher.BeginInvoke(() => _ = _scan.RefreshAsync(), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

        // D18-4: the daily backup, on start once the window is up, and checked every hour while the app runs.
        Dispatcher.BeginInvoke(async () =>
        {
            await backupCard.RefreshAsync();
            await backupCard.BackUpIfDailyDueAsync();
        }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        _dailyBackupTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(1) };
        _dailyBackupTimer.Tick += (_, _) => _ = backupCard.BackUpIfDailyDueAsync();
        _dailyBackupTimer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _scan?.Cancel();
        // T9-4: a Texture Studio job still running is cancelled and given a few seconds to remove what it wrote.
        _studioRuns?.CancelAndWait(TimeSpan.FromSeconds(5));
        _vamIndicator?.Dispose();
        _dailyBackupTimer?.Stop();
        // D17-2: a name typed in the Package Builder in the last moment before closing. Not after a restore,
        // which has just put the backed-up projects back.
        if (!_skipSettingsSaveOnExit)
        {
            _packageBuilder?.Flush();
            // T13-4: a Skin Builder slider changed in the last moment.
            _skinBuilder?.Grid.Sliders.Flush();
        }
        if (_settingsStore is not null && _settings is not null && !_skipSettingsSaveOnExit)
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

    /// <summary>
    /// After a restore (D18-4): start the app again, so every screen loads the restored files, and close
    /// this one without saving its settings over the restored settings.json.
    /// </summary>
    private void RestartAfterRestore()
    {
        _skipSettingsSaveOnExit = true;
        try
        {
            if (Environment.ProcessPath is { } exe)
                Process.Start(new ProcessStartInfo(exe, $"{AfterRestoreArgument} {Environment.ProcessId}") { UseShellExecute = false })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            MessageBox.Show("Var Manager couldn't start again by itself. Start it again to use the restored data.",
                "Var Manager", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        Shutdown();
    }

    /// <summary>Started by <see cref="RestartAfterRestore"/>: wait for the old window to close before reading the data.</summary>
    private static void WaitForRestartedProcess(string[] args)
    {
        var at = Array.IndexOf(args, AfterRestoreArgument);
        if (at < 0 || at + 1 >= args.Length || !int.TryParse(args[at + 1], out var pid))
            return;
        try
        {
            using var old = Process.GetProcessById(pid);
            old.WaitForExit(TimeSpan.FromSeconds(15));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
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
        new(folders.Vam?.AddonPackages, folders.ArchiveRoot, folders.InboxFolder, folders.Keep);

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

    /// <summary>Opens a folder in Explorer (T9-1a). Opening a window, not a file action.</summary>
    private static void OpenFolderInExplorer(string folder)
    {
        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Nothing to do if Explorer can't be started.
        }
    }

    /// <summary>Opens a web address in the default browser (D14-9). Opening a window, not a file action.</summary>
    private static void OpenInBrowser(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Nothing to do if no browser can be started.
        }
    }

    private static bool Confirm(string question) =>
        MessageBox.Show(question, "Var Manager", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private static string? PickFolder(string? current)
    {
        var dialog = new OpenFolderDialog { Title = "Choose a folder" };
        if (!string.IsNullOrEmpty(current) && Directory.Exists(current))
            dialog.InitialDirectory = current;
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    /// <summary>An image file dialog for a loose map (T9-6), opening where the current file is.</summary>
    private static string? PickImageFile(string title, string? current) => PickImageFile(title, current, LooseMapsViewModel.FileFilter);

    private static string? PickImageFile(string title, string? current, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        var folder = string.IsNullOrEmpty(current) ? null : Path.GetDirectoryName(current);
        if (folder is not null && Directory.Exists(folder))
            dialog.InitialDirectory = folder;
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    /// <summary>Problems loading user.json, which can't be rebuilt, so the user is always told.</summary>
    private static string UserStatusFor(DataFileLoadStatus status) => status switch
    {
        DataFileLoadStatus.LoadedFromBackup => "user.json was unreadable, so the previous version was used. The unreadable file was kept.",
        DataFileLoadStatus.Unreadable => "user.json was unreadable, so look overrides start empty. The unreadable file was kept next to it.",
        DataFileLoadStatus.LoadedNewerVersion => "user.json was written by a newer version of Var Manager. A copy was kept.",
        _ => "",
    };

    /// <summary>Problems loading settings.json; scan and folder messages live in the scan status.</summary>
    private static string StatusFor(DataFileLoadStatus status) => status switch
    {
        DataFileLoadStatus.LoadedFromBackup => "settings.json was unreadable, so the previous version was used. The unreadable file was kept.",
        DataFileLoadStatus.Unreadable => "settings.json was unreadable, so defaults are used. The unreadable file was kept.",
        DataFileLoadStatus.LoadedNewerVersion => "settings.json was written by a newer version of Var Manager. A copy was kept.",
        _ => "",
    };
}
