using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Inbox;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Shell;

/// <summary>
/// U2-5: files dropped onto the window. .var files are staged as copies into the inbox (hard rule 4: nothing touches
/// the disk before Apply) and the Inbox opens with the staged notice; the rest is named as ignored; without an Inbox
/// folder the notice asks for one, with a button that opens Settings at the Inbox folder.
/// </summary>
public sealed class FileDropTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _data;
    private readonly string _addon;
    private readonly string _inbox;
    private readonly string _downloads;
    private readonly ActionLog _log;
    private readonly PendingQueue _queue;
    private readonly PendingSectionViewModel _pending;
    private readonly AppSettings _settings = new();
    private readonly LibrarySectionViewModel _library;
    private readonly InboxSectionViewModel _inboxSection;
    private readonly SettingsSectionViewModel _settingsSection;
    private readonly ShellViewModel _shell;

    public FileDropTests()
    {
        _data = _temp.Combine("VarManagerData");
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        _downloads = Directory.CreateDirectory(_temp.Combine("Downloads")).FullName;
        _log = new ActionLog(_data);
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, null), new NoVam(), new NoRecycleBin()), _log);
        _queue = new PendingQueue(_data, fileOps, new NoVam(), () => new QueueLocations(_addon, null, _inbox));
        _pending = new PendingSectionViewModel(_queue);
        var quick = new QuickApplyViewModel(_queue, _pending);
        _library = new LibrarySectionViewModel(new ListViewState(), () => _addon) { QuickApply = quick };
        _inboxSection = new InboxSectionViewModel(_queue, _ => [], () => null, () => _addon) { QuickApply = quick };
        _settingsSection = new SettingsSectionViewModel(_settings, _ => { }, _ => null, _data);
        _shell = new ShellViewModel([_library, _inboxSection, _pending, _settingsSection], new UiState { LastSection = LibrarySectionViewModel.SectionKey }, "");
        _shell.FileDrop = new FileDropHandler(_queue, () => (_settings.Folders.InboxFolder, null));
    }

    public void Dispose() => _temp.Dispose();

    private string Write(string folder, string name, string content = "x")
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void Dropping_var_files_stages_copies_and_opens_the_Inbox_with_the_Apply_button()
    {
        _settings.Folders.InboxFolder = _inbox;
        var a = Write(_downloads, "Kestrel.Hana.3.var", "hana");
        var b = Write(_downloads, "Gale.Bob.1.var", "bob");

        _shell.DropFiles([a, b]);

        Assert.Same(_inboxSection, _shell.SelectedSection);
        Assert.Equal(2, _queue.Count);
        Assert.All(_queue.Entries, e => Assert.Equal(InboxDrop.Action, e.Action));
        Assert.StartsWith("Staged 2 dropped files to copy into the inbox. Press Apply", _inboxSection.Notice);
        Assert.True(_shell.Toast.IsVisible);
        Assert.True(_shell.Toast.ShowsApply);
        Assert.True(_shell.Toast.IsSticky);
        Assert.Equal("Apply 2", _inboxSection.QuickApply!.ButtonText);
        // Staged only: the inbox is still empty and nothing is logged.
        Assert.Empty(Directory.GetFiles(_inbox));
        Assert.Empty(_log.ReadAll().Entries);
    }

    [Fact]
    public async Task Apply_from_the_toast_copies_into_the_inbox_logs_it_and_leaves_the_sources()
    {
        _settings.Folders.InboxFolder = _inbox;
        var a = Write(_downloads, "Kestrel.Hana.3.var", "hana");
        _shell.DropFiles([a]);

        await _shell.SelectedSection.ApplyNowAsync();

        Assert.Equal("hana", File.ReadAllText(Path.Combine(_inbox, "Kestrel.Hana.3.var")));
        Assert.Equal("hana", File.ReadAllText(a));
        var line = Assert.Single(_log.ReadAll().Entries);
        Assert.Equal(FileOpKind.Copy, line.Action);
        Assert.Equal(FileHash.Sha256(a), line.Sha256);
        Assert.Equal(0, _queue.Count);
        Assert.False(_inboxSection.NoticeIsError);
    }

    [Fact]
    public void A_shift_drop_stages_moves_but_never_out_of_AddonPackages()
    {
        _settings.Folders.InboxFolder = _inbox;
        _shell.FileDrop = new FileDropHandler(_queue, () => (_settings.Folders.InboxFolder, null), copyOnlyFolders: () => [_addon]);
        var download = Write(_downloads, "Kestrel.Hana.3.var", "hana");
        var installed = Write(_addon, "Gale.Bob.1.var", "bob");

        _shell.DropFiles([download, installed], move: true);

        Assert.Same(_inboxSection, _shell.SelectedSection);
        var kinds = _queue.Entries.ToDictionary(e => Path.GetFileName(e.Steps[0].Source!), e => e.Steps[0].Kind);
        Assert.Equal(PendingStepKind.Move, kinds["Kestrel.Hana.3.var"]);
        Assert.Equal(PendingStepKind.Copy, kinds["Gale.Bob.1.var"]);
        Assert.Contains("Copied, not moved", _inboxSection.Notice);
    }

    [Fact]
    public void Open_folder_opens_the_inbox_folder_and_is_off_without_one()
    {
        string? folder = null;
        var opened = new List<string>();
        var vm = new InboxSectionViewModel(_queue, _ => [], () => null, () => _addon) { InboxFolder = () => folder, OpenFolder = opened.Add };

        Assert.False(vm.OpenFolderCommand.CanExecute(null));
        Assert.Contains("No Inbox folder is set", vm.OpenFolderToolTip);

        folder = _inbox;
        Assert.True(vm.OpenFolderCommand.CanExecute(null));
        vm.OpenFolderCommand.Execute(null);

        Assert.Equal([_inbox], opened);
        Assert.Equal("Open the Inbox folder in Explorer", vm.OpenFolderToolTip);
    }

    [Fact]
    public void Dropping_only_other_files_is_ignored_with_a_short_message()
    {
        _settings.Folders.InboxFolder = _inbox;
        var zip = Write(_downloads, "Look.zip");

        _shell.DropFiles([zip]);

        Assert.Same(_library, _shell.SelectedSection);
        Assert.Equal(0, _queue.Count);
        Assert.Equal("Nothing to copy into the inbox. Ignored, only .var files are taken: Look.zip.", _library.Notice);
        Assert.False(_library.NoticeIsError);
        Assert.False(_shell.Toast.ShowsApply);
    }

    [Fact]
    public void A_mixed_drop_stages_the_var_files_and_names_the_rest()
    {
        _settings.Folders.InboxFolder = _inbox;
        var a = Write(_downloads, "Kestrel.Hana.3.var");
        var png = Write(_downloads, "shot.png");

        _shell.DropFiles([a, png]);

        Assert.Same(_inboxSection, _shell.SelectedSection);
        Assert.Equal(1, _queue.Count);
        Assert.Contains("Ignored, only .var files are taken: shot.png.", _inboxSection.Notice);
    }

    [Fact]
    public void A_name_clash_is_skipped_with_a_message()
    {
        _settings.Folders.InboxFolder = _inbox;
        Write(_inbox, "Kestrel.Hana.3.var", "old");
        var a = Write(_downloads, "Kestrel.Hana.3.var", "new");

        _shell.DropFiles([a]);

        Assert.Equal(0, _queue.Count);
        Assert.Contains("Skipped, the inbox already has a file with that name: Kestrel.Hana.3.var.", _library.Notice);
        Assert.Equal("old", File.ReadAllText(Path.Combine(_inbox, "Kestrel.Hana.3.var")));
    }

    [Fact]
    public void Without_an_Inbox_folder_the_notice_asks_for_one_and_opens_Settings_at_it()
    {
        var a = Write(_downloads, "Kestrel.Hana.3.var");

        _shell.DropFiles([a]);

        Assert.Same(_library, _shell.SelectedSection);
        Assert.Equal(0, _queue.Count);
        Assert.Equal(FileDropHandler.NoInboxNotice, _library.Notice);
        Assert.Equal("Open Settings", _library.NoticeAction!.Label);
        Assert.True(_shell.Toast.IsSticky);

        _library.NoticeAction.Command.Execute(null);

        Assert.Same(_settingsSection, _shell.SelectedSection);
        Assert.Equal(FolderField.InboxFolder, _settingsSection.FocusRequest);
        Assert.False(_library.HasNotice);
        Assert.Equal(FolderField.InboxFolder, _settingsSection.TakeFocusRequest());
        Assert.Null(_settingsSection.FocusRequest);
    }

    [Fact]
    public void An_Inbox_folder_with_a_problem_asks_to_fix_it_in_Settings()
    {
        _settings.Folders.InboxFolder = _inbox;
        _shell.FileDrop = new FileDropHandler(_queue, () => (_inbox, "The folder doesn't exist."));
        var a = Write(_downloads, "Kestrel.Hana.3.var");

        _shell.DropFiles([a]);

        Assert.Equal(0, _queue.Count);
        Assert.StartsWith("The Inbox folder can't take dropped files: The folder doesn't exist.", _library.Notice);
        Assert.True(_library.NoticeIsError);
        Assert.True(_library.HasNoticeAction);
    }

    [Fact]
    public void A_drop_while_Apply_runs_is_refused_with_a_notice()
    {
        _settings.Folders.InboxFolder = _inbox;
        var applying = true;
        _shell.FileDrop = new FileDropHandler(_queue, () => (_inbox, null), () => applying);
        var a = Write(_downloads, "Kestrel.Hana.3.var");

        _shell.DropFiles([a]);

        Assert.Equal(0, _queue.Count);
        Assert.Same(_library, _shell.SelectedSection);
        Assert.Equal(FileDropHandler.ApplyingNotice, _library.Notice);
        Assert.Contains("Wait until it finishes, then drop the files again", _library.Notice);

        applying = false;
        _shell.DropFiles([a]);

        Assert.Equal(1, _queue.Count);
    }

    [Fact]
    public void Nothing_dropped_does_nothing()
    {
        _settings.Folders.InboxFolder = _inbox;

        _shell.DropFiles([]);

        Assert.False(_library.HasNotice);
        Assert.Same(_library, _shell.SelectedSection);
    }

    [Fact]
    public void The_window_takes_file_drops_and_hands_them_to_the_shell()
    {
        var code = File.ReadAllText(Path.Combine(RepoRoot(), "src", "VarManager.App", "MainWindow.xaml.cs"));
        var xaml = File.ReadAllText(Path.Combine(RepoRoot(), "src", "VarManager.App", "MainWindow.xaml"));

        Assert.Contains("AllowDrop=\"True\"", xaml);
        Assert.Contains("protected override void OnPreviewDrop(DragEventArgs e)", code);
        Assert.Contains("shell.DropFiles(paths, move)", code);
        // U2-6: Shift moves; the drop reports Copy so Explorer never removes the source itself.
        Assert.Contains("DragDropKeyStates.ShiftKey", code);
        Assert.Contains("DataFormats.FileDrop", code);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("repo root not found");
    }

    private sealed class NoVam : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("A drop never deletes anything.");
    }
}
