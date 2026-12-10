using VarManager.App.Sections;
using VarManager.App.TextureStudio;
using VarManager.Core.Data;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

/// <summary>D18-4: the Backup card in Settings and the Restore dialog.</summary>
public sealed class BackupTests : IDisposable
{
    private static readonly DateTimeOffset When = new(2026, 12, 10, 14, 30, 0, TimeSpan.FromHours(1));
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vm-backup-" + Guid.NewGuid().ToString("N"));
    private readonly string _data;
    private readonly string _target;
    private readonly AppSettings _settings = new();
    private int _saves;
    private DateTimeOffset _now = When;

    public BackupTests()
    {
        _data = Directory.CreateDirectory(Path.Combine(_root, "VarManagerData")).FullName;
        _target = Directory.CreateDirectory(Path.Combine(_root, "Google Drive", "Var Manager")).FullName;
        File.WriteAllText(Path.Combine(_data, "user.json"), "{ \"schemaVersion\": 2 }");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private BackupService Service() => new(_data, () => _settings.Backup, "1.0.0", () => _now);

    private BackupCardViewModel Card(BackupService? service = null, Func<string?, string?>? pick = null, Func<IReadOnlyList<BackupInfo>, Task>? openRestore = null) =>
        new(_settings.Backup, () => _saves++, pick ?? (_ => null), service ?? Service(), openRestore);

    [Fact]
    public void Backups_are_off_until_a_folder_is_chosen()
    {
        var card = Card();

        Assert.False(card.HasFolder);
        Assert.False(card.BackUpNowCommand.CanExecute(null));
        Assert.False(card.RestoreCommand.CanExecute(null));
        Assert.Equal("Backups are off until you choose a folder.", card.LastBackupText);
        Assert.True(card.Daily);
        Assert.True(card.BeforeApply);
        Assert.Equal(10, card.KeepCount);
    }

    [Fact]
    public async Task Choosing_a_folder_saves_it_and_Back_up_now_shows_the_time()
    {
        var card = Card(pick: _ => _target);

        card.BrowseCommand.Execute(null);
        Assert.Equal(_target, _settings.Backup.Folder);
        Assert.Equal(1, _saves);
        Assert.True(card.BackUpNowCommand.CanExecute(null));

        await card.BackUpNowAsync();

        Assert.False(card.StatusIsError);
        Assert.StartsWith("Backed up 1 file to VarManager backup ", card.Status);
        Assert.Equal(When, card.LastBackup);
        Assert.StartsWith("Last backup: ", card.LastBackupText);
        Assert.Single(DataBackup.List(_target));
    }

    [Fact]
    public async Task A_missing_folder_shows_a_clear_error()
    {
        _settings.Backup.Folder = Path.Combine(_root, "G", "My Drive");
        var card = Card();

        await card.BackUpNowAsync();

        Assert.True(card.StatusIsError);
        Assert.Contains("can't be found", card.Status);
        Assert.Contains("Google Drive", card.Status);

        await card.OpenRestoreAsync();
        Assert.Contains("can't be found", card.Status);
    }

    [Fact]
    public void Keep_count_stays_between_1_and_999_and_saves()
    {
        var card = Card();

        card.KeepCount = 0;
        Assert.Equal(1, card.KeepCount);
        card.KeepCount = 5000;
        Assert.Equal(999, card.KeepCount);
        card.Daily = false;
        card.BeforeApply = false;

        Assert.Equal(4, _saves);
        Assert.False(_settings.Backup.Daily);
        Assert.False(_settings.Backup.BeforeApply);
    }

    [Fact]
    public async Task Restore_lists_the_backups_newest_first_with_what_they_contain()
    {
        _settings.Backup.Folder = _target;
        var service = Service();
        await service.BackUpAsync(BackupReasons.Daily);
        _now = When.AddDays(1);
        File.WriteAllText(Path.Combine(_data, "pending.json"), "{ }");
        await service.BackUpAsync(BackupReasons.Manual);
        IReadOnlyList<BackupInfo>? shown = null;
        var card = Card(service, openRestore: list => { shown = list; return Task.CompletedTask; });

        await card.OpenRestoreAsync();

        Assert.NotNull(shown);
        var dialog = new RestoreBackupViewModel(shown, (_, _) => Task.FromResult<string?>(null));
        Assert.Equal(2, dialog.Backups.Count);
        Assert.Same(dialog.Backups[0], dialog.SelectedBackup);
        Assert.Contains("Var Manager 1.0.0 · backed up by you · 2 files", dialog.Backups[0].Details);
        Assert.Contains("daily · 1 file", dialog.Backups[1].Details);
        Assert.Equal(["Your tags, favorites, ratings, collections and notes (user.json)", "Pending changes (pending.json)"],
            dialog.Backups[0].Files.Select(f => f.Label));
    }

    [Fact]
    public async Task Restore_passes_only_the_ticked_files_and_shows_an_error()
    {
        _settings.Backup.Folder = _target;
        File.WriteAllText(Path.Combine(_data, "pending.json"), "{ }");
        var backup = await Service().BackUpAsync(BackupReasons.Manual);
        IReadOnlyCollection<string>? asked = null;
        var dialog = new RestoreBackupViewModel([backup], (_, files) => { asked = files; return Task.FromResult<string?>("Changes are being applied."); });

        dialog.SelectedBackup!.Files.Single(f => f.Path == "pending.json").IsSelected = false;
        await dialog.RestoreAsync();

        Assert.Equal(["user.json"], asked);
        Assert.Equal("Changes are being applied.", dialog.Error);

        foreach (var file in dialog.SelectedBackup.Files)
            file.IsSelected = false;
        Assert.False(dialog.CanRestore);
    }

    [Fact]
    public async Task Restoring_the_action_log_says_what_happens_to_newer_entries()
    {
        _settings.Backup.Folder = _target;
        File.WriteAllText(Path.Combine(_data, "actions.jsonl"), "{}\n");
        var backup = await Service().BackUpAsync(BackupReasons.Manual);
        var dialog = new RestoreBackupViewModel([backup], (_, _) => Task.FromResult<string?>(null));
        var item = dialog.SelectedBackup!;
        var changed = new List<string?>();
        item.PropertyChanged += (_, args) => changed.Add(args.PropertyName);

        Assert.Contains("before a restore", item.ActionLogNote);
        item.Files.Single(f => f.Path == "actions.jsonl").IsSelected = false;

        Assert.Null(item.ActionLogNote);
        Assert.Contains(nameof(BackupItemViewModel.ActionLogNote), changed);
    }

    [Fact]
    public void The_jobs_folder_backed_up_is_where_Texture_Studio_saves_jobs()
    {
        var paths = TextureStudioPaths.ForDataFolder(_data);

        Assert.Equal(Path.GetFullPath(Path.Combine(_data, DataBackup.JobsFolder)), Path.GetFullPath(paths.JobsFolder));
        Assert.Equal(Path.Combine(_data, "studiohistory.json"), paths.HistoryFile);
        Assert.Contains("studiohistory.json", DataBackup.DataFiles);
    }
}
