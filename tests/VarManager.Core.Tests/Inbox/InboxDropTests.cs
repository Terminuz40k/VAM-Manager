using VarManager.Core.Files;
using VarManager.Core.Inbox;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Inbox;

/// <summary>U2-5: .var files dropped onto the window are staged as copies into the inbox, never copied at once.</summary>
public class InboxDropTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _data;
    private readonly string _addon;
    private readonly string _inbox;
    private readonly string _downloads;
    private readonly FakeVam _vam = new();
    private readonly ActionLog _log;

    public InboxDropTests()
    {
        _data = _temp.Combine("VarManagerData");
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
        _downloads = Directory.CreateDirectory(_temp.Combine("Downloads")).FullName;
        _log = new ActionLog(_data);
    }

    public void Dispose() => _temp.Dispose();

    private static readonly DateTimeOffset Now = new(2026, 12, 10, 14, 32, 5, TimeSpan.Zero);

    [Fact]
    public void Var_files_are_staged_as_copies_into_the_inbox_and_nothing_touches_the_disk()
    {
        var a = Write(_downloads, "Kestrel.Hana.3.var", "hana");
        var b = Write(_downloads, "Gale.Bob.1.VAR", "bob");
        var queue = Queue();

        var plan = InboxDrop.Plan([a, b], _inbox, queue);
        var staged = InboxDrop.Stage(queue, plan, Now);

        Assert.Equal(2, staged);
        Assert.Equal(2, queue.Count);
        Assert.All(queue.Entries, e => Assert.Equal(InboxDrop.Action, e.Action));
        var steps = queue.Entries.SelectMany(e => e.Steps).ToList();
        Assert.All(steps, s => Assert.Equal(PendingStepKind.Copy, s.Kind));
        Assert.Equal([Path.Combine(_inbox, "Kestrel.Hana.3.var"), Path.Combine(_inbox, "Gale.Bob.1.VAR")], steps.Select(s => s.Destination));
        Assert.Equal([a, b], steps.Select(s => s.Source));
        Assert.Empty(Directory.GetFiles(_inbox));
        Assert.Empty(_log.ReadAll().Entries);
        Assert.StartsWith("Staged 2 dropped files to copy into the inbox. Press Apply", InboxDrop.Notice(plan, staged));
    }

    [Fact]
    public void Apply_copies_into_the_inbox_logs_the_hash_and_leaves_the_source_untouched()
    {
        var a = Write(_downloads, "Kestrel.Hana.3.var", "hana");
        var before = File.GetLastWriteTimeUtc(a);
        var queue = Queue();
        InboxDrop.Stage(queue, InboxDrop.Plan([a], _inbox, queue), Now);

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        var copy = Path.Combine(_inbox, "Kestrel.Hana.3.var");
        Assert.Equal("hana", File.ReadAllText(copy));
        Assert.Equal("hana", File.ReadAllText(a));
        Assert.Equal(before, File.GetLastWriteTimeUtc(a));
        var line = Assert.Single(_log.ReadAll().Entries);
        Assert.Equal(FileOpKind.Copy, line.Action);
        Assert.Equal(FileOpOutcome.Done, line.Result);
        Assert.Equal(a, line.Source);
        Assert.Equal(copy, line.Destination);
        Assert.Equal(FileHash.Sha256(a), line.Sha256);
        Assert.Equal(InboxDrop.Action, line.EntryAction);
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void Copying_into_the_inbox_is_not_blocked_while_VaM_runs()
    {
        // The inbox is never inside AddonPackages (Settings refuses it), so hard rule 5 doesn't apply.
        _vam.Running = true;
        var a = Write(_downloads, "Kestrel.Hana.3.var", "hana");
        var queue = Queue();
        InboxDrop.Stage(queue, InboxDrop.Plan([a], _inbox, queue), Now);

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.False(report.BlockedByVam);
        Assert.True(File.Exists(Path.Combine(_inbox, "Kestrel.Hana.3.var")));
    }

    [Fact]
    public void Non_var_files_are_named_as_ignored_and_nothing_is_staged()
    {
        var zip = Write(_downloads, "Look.zip", "z");
        var png = Write(_downloads, "shot.png", "p");
        var queue = Queue();

        var plan = InboxDrop.Plan([zip, png], _inbox, queue);
        var staged = InboxDrop.Stage(queue, plan, Now);

        Assert.Equal(0, staged);
        Assert.Equal(0, queue.Count);
        Assert.Equal(["Look.zip", "shot.png"], plan.NotVar);
        Assert.Equal("Nothing to copy into the inbox. Ignored, only .var files are taken: Look.zip, shot.png.", InboxDrop.Notice(plan, staged));
    }

    [Fact]
    public void A_mixed_drop_stages_the_var_files_and_names_the_rest()
    {
        var a = Write(_downloads, "Kestrel.Hana.3.var", "hana");
        var txt = Write(_downloads, "readme.txt", "t");
        var queue = Queue();

        var plan = InboxDrop.Plan([a, txt], _inbox, queue);
        var staged = InboxDrop.Stage(queue, plan, Now);

        Assert.Equal(1, staged);
        var notice = InboxDrop.Notice(plan, staged);
        Assert.StartsWith("Staged 1 dropped file to copy into the inbox.", notice);
        Assert.EndsWith("Ignored, only .var files are taken: readme.txt.", notice);
    }

    [Fact]
    public void A_name_the_inbox_already_has_is_skipped_never_overwritten()
    {
        Write(_inbox, "Kestrel.Hana.3.var", "older");
        var a = Write(_downloads, "Kestrel.Hana.3.var", "newer");
        var queue = Queue();

        var plan = InboxDrop.Plan([a], _inbox, queue);
        var staged = InboxDrop.Stage(queue, plan, Now);

        Assert.Equal(0, staged);
        Assert.Equal(["Kestrel.Hana.3.var"], plan.NameTaken);
        Assert.Equal("older", File.ReadAllText(Path.Combine(_inbox, "Kestrel.Hana.3.var")));
        Assert.Contains("Skipped, the inbox already has a file with that name: Kestrel.Hana.3.var.", InboxDrop.Notice(plan, staged));
    }

    [Fact]
    public void Two_dropped_files_with_one_name_take_the_first_and_a_staged_name_is_not_staged_again()
    {
        var first = Write(_downloads, "Kestrel.Hana.3.var", "one");
        var second = Write(_temp.Combine("Elsewhere"), "Kestrel.Hana.3.var", "two");
        var queue = Queue();

        var plan = InboxDrop.Plan([first, second], _inbox, queue);
        InboxDrop.Stage(queue, plan, Now);
        var again = InboxDrop.Plan([first], _inbox, queue);

        Assert.Equal(first, Assert.Single(plan.Copies).Source);
        Assert.Equal(["Kestrel.Hana.3.var"], plan.NameTaken);
        Assert.Empty(again.Copies);
        Assert.Equal(["Kestrel.Hana.3.var"], again.AlreadyStaged);
    }

    [Fact]
    public void A_file_already_in_the_inbox_folder_is_left_alone()
    {
        var a = Write(_inbox, "Kestrel.Hana.3.var", "hana");

        var plan = InboxDrop.Plan([a], _inbox, Queue());

        Assert.Empty(plan.Copies);
        Assert.Equal(["Kestrel.Hana.3.var"], plan.AlreadyInInbox);
    }

    [Fact]
    public void A_folder_gives_the_var_files_directly_inside_not_its_subfolders()
    {
        Write(_downloads, "Kestrel.Hana.3.var", "hana");
        Write(_downloads, "notes.txt", "n");
        Write(Path.Combine(_downloads, "Sub"), "Gale.Bob.1.var", "bob");
        var empty = Directory.CreateDirectory(_temp.Combine("Pictures")).FullName;
        Write(empty, "shot.png", "p");

        var plan = InboxDrop.Plan([_downloads, empty], _inbox, Queue());

        Assert.Equal(Path.Combine(_inbox, "Kestrel.Hana.3.var"), Assert.Single(plan.Copies).Destination);
        Assert.Equal(["folder Pictures (no .var files directly inside)"], plan.NotVar);
    }

    [Fact]
    public void A_long_list_of_names_is_cut_short()
    {
        var files = Enumerable.Range(1, 8).Select(i => Write(_downloads, $"file{i}.txt", "t")).ToList();

        var plan = InboxDrop.Plan(files, _inbox, Queue());

        Assert.EndsWith("file1.txt, file2.txt, file3.txt, file4.txt, file5.txt and 3 more.", InboxDrop.Notice(plan, 0));
    }

    [Theory]
    [InlineData(@"D:\", @"D:\a.var", true)]
    [InlineData(@"D:\Inbox", @"D:\Inbox\a.var", true)]
    [InlineData(@"D:\Inbox\", @"D:\Inbox\a.var", true)]
    [InlineData(@"D:\", @"D:\Inbox\a.var", false)]
    [InlineData(@"D:\Inbox", @"D:\Inbox2\a.var", false)]
    public void The_inbox_folder_is_recognised_also_as_a_drive_root(string inbox, string file, bool inInbox) =>
        Assert.Equal(inInbox, InboxDrop.SameFolder(Path.GetDirectoryName(file), inbox));

    [Fact]
    public void Each_drop_is_its_own_group_named_with_its_time()
    {
        var a = Write(_downloads, "Kestrel.Hana.3.var", "a");
        var b = Write(_downloads, "Gale.Bob.1.var", "b");
        var c = Write(_downloads, "Wren.Look.1.var", "c");
        var queue = Queue();

        InboxDrop.Stage(queue, InboxDrop.Plan([a, b], _inbox, queue), Now);
        InboxDrop.Stage(queue, InboxDrop.Plan([c], _inbox, queue), Now.AddMinutes(1));

        Assert.Equal(["Copy into inbox · 2 dropped files · 14:32:05", "Copy into inbox · 2 dropped files · 14:32:05", "Copy into inbox · 1 dropped file · 14:33:05"],
            queue.Entries.Select(e => e.GroupName));
    }

    [Fact]
    public void Two_names_differing_only_in_case_count_as_one_name()
    {
        var first = Write(_downloads, "Kestrel.Hana.3.var", "one");
        var second = Write(_temp.Combine("Elsewhere"), "KESTREL.hana.3.VAR", "two");
        Write(_inbox, "Gale.Bob.1.var", "inbox");
        var third = Write(_downloads, "gale.bob.1.var", "three");

        var plan = InboxDrop.Plan([first, second, third], _inbox, Queue());

        Assert.Equal(first, Assert.Single(plan.Copies).Source);
        Assert.Equal(["KESTREL.hana.3.VAR", "gale.bob.1.var"], plan.NameTaken);
    }

    [Fact]
    public void A_dropped_path_that_does_not_exist_is_named_as_not_found()
    {
        var gone = _temp.Combine("Downloads", "Gone.Pack.1.var");

        var plan = InboxDrop.Plan([gone], _inbox, Queue());

        Assert.Empty(plan.Copies);
        Assert.Equal(["Gone.Pack.1.var"], plan.Missing);
        Assert.Equal("Nothing to copy into the inbox. Not found: Gone.Pack.1.var.", InboxDrop.Notice(plan, 0));
    }

    [Fact]
    public void A_move_already_staged_into_the_inbox_counts_as_staged()
    {
        var elsewhere = Write(_temp.Combine("Elsewhere"), "Kestrel.Hana.3.var", "one");
        var dropped = Write(_downloads, "Kestrel.Hana.3.var", "two");
        var queue = Queue();
        queue.Stage("Move", "Kestrel.Hana.3", [PendingStep.Move(elsewhere, Path.Combine(_inbox, "Kestrel.Hana.3.var"))]);

        var plan = InboxDrop.Plan([dropped], _inbox, queue);

        Assert.Empty(plan.Copies);
        Assert.Equal(["Kestrel.Hana.3.var"], plan.AlreadyStaged);
    }

    [Fact]
    public void A_shift_drop_stages_moves_and_apply_leaves_nothing_at_the_source()
    {
        var a = Write(_downloads, "Kestrel.Hana.3.var", "hana");
        var queue = Queue();

        var plan = InboxDrop.Plan([a], _inbox, queue, move: true, copyOnlyFolders: [_addon]);
        var staged = InboxDrop.Stage(queue, plan, Now);

        Assert.Equal(1, staged);
        var entry = Assert.Single(queue.Entries);
        Assert.Equal(InboxDrop.MoveAction, entry.Action);
        Assert.Equal(PendingStepKind.Move, Assert.Single(entry.Steps).Kind);
        Assert.True(File.Exists(a));
        Assert.StartsWith("Staged 1 dropped file to move into the inbox.", InboxDrop.Notice(plan, staged));

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        Assert.False(File.Exists(a));
        Assert.Equal("hana", File.ReadAllText(Path.Combine(_inbox, "Kestrel.Hana.3.var")));
    }

    [Fact]
    public void A_shift_drop_from_addonpackages_or_the_archive_is_copied_and_says_why()
    {
        var archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        var installed = Write(Path.Combine(_addon, "Sub"), "Kestrel.Hana.3.var", "hana");
        var archived = Write(Path.Combine(archive, "Gale"), "Gale.Bob.1.var", "bob");
        var download = Write(_downloads, "Ash.Cat.2.var", "cat");
        var queue = Queue();

        var plan = InboxDrop.Plan([installed, archived, download], _inbox, queue, move: true, copyOnlyFolders: [_addon, archive, null]);
        var staged = InboxDrop.Stage(queue, plan, Now);

        Assert.Equal(3, staged);
        var kinds = queue.Entries.ToDictionary(e => Path.GetFileName(e.Steps[0].Source!), e => e.Steps[0].Kind);
        Assert.Equal(PendingStepKind.Copy, kinds["Kestrel.Hana.3.var"]);
        Assert.Equal(PendingStepKind.Copy, kinds["Gale.Bob.1.var"]);
        Assert.Equal(PendingStepKind.Move, kinds["Ash.Cat.2.var"]);
        Assert.Equal(["Kestrel.Hana.3.var", "Gale.Bob.1.var"], plan.CopiedNotMoved);
        var notice = InboxDrop.Notice(plan, staged);
        Assert.Contains("1 to move and 2 to copy", notice);
        Assert.Contains("Copied, not moved, because they are in AddonPackages or the archive: Kestrel.Hana.3.var, Gale.Bob.1.var.", notice);
    }

    [Fact]
    public void A_shift_drop_from_an_archive_at_a_drive_root_is_copied()
    {
        var root = Path.GetPathRoot(_downloads)!;
        var a = Write(_downloads, "Kestrel.Hana.3.var", "hana");
        var queue = Queue();

        // The archive at the drive root holds every file on the drive, the download included.
        var plan = InboxDrop.Plan([a], _inbox, queue, move: true, copyOnlyFolders: [root]);

        Assert.False(Assert.Single(plan.Copies).Move);
        Assert.Equal(["Kestrel.Hana.3.var"], plan.CopiedNotMoved);
    }

    [Fact]
    public void A_shift_drop_from_addonpackages_given_with_other_case_and_a_trailing_separator_is_copied()
    {
        var installed = Write(_addon, "Kestrel.Hana.3.var", "hana");
        var queue = Queue();

        var plan = InboxDrop.Plan([installed], _inbox, queue, move: true, copyOnlyFolders: [_addon.ToUpperInvariant() + Path.DirectorySeparatorChar]);

        Assert.False(Assert.Single(plan.Copies).Move);
    }

    [Fact]
    public void A_plain_drop_still_copies_even_with_copy_only_folders_given()
    {
        var a = Write(_downloads, "Kestrel.Hana.3.var", "hana");
        var queue = Queue();

        var plan = InboxDrop.Plan([a], _inbox, queue, move: false, copyOnlyFolders: [_addon]);

        Assert.False(Assert.Single(plan.Copies).Move);
        Assert.Empty(plan.CopiedNotMoved);
    }

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, null), _vam, new NoRecycleBin()), _log),
            _vam,
            () => new QueueLocations(_addon, null, _inbox));

    private static string Write(string folder, string name, string content)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllText(path, content);
        return path;
    }

    private sealed class FakeVam : IVamProcessDetector
    {
        public bool Running { get; set; }

        public bool IsVamRunning() => Running;
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("A drop never deletes anything.");
    }
}
