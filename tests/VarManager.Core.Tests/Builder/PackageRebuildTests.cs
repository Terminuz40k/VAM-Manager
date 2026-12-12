using System.IO.Compression;
using System.Text;
using VarManager.Core.Builder;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Undo;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Builder;

/// <summary>
/// D17-6: the next version of a project whose loose originals were cleaned up: archived originals are still part of
/// it (verified by SHA-256), nothing is left out without asking, and they can be put back through Pending.
/// </summary>
public sealed class PackageRebuildTests : IDisposable
{
    private const string Scene = "Saves/scene/Alice/Beach.json";
    private const string Thumb = "Saves/scene/Alice/Beach.jpg";
    private const string Skin = "Custom/Atom/Person/Textures/Alice/faceD.png";
    private const string Torso = "Custom/Atom/Person/Textures/Alice/torsoD.png";
    private const string Extra = "Saves/scene/Alice/Second.json";

    private readonly TempDirectory _temp = new();
    private readonly string _vam;
    private readonly string _addon;
    private readonly string _data;
    private readonly FakeVam _vamProcess = new();
    private readonly ActionLog _log;
    private readonly PendingQueue _queue;
    private readonly PackageBuildService _service;
    private string _archive;
    /// <summary>The project an Apply is reported to, as the app does.</summary>
    private PackageProject? _project;
    private Action<string>? _hashing;

    public PackageRebuildTests()
    {
        _vam = _temp.Combine("VaM");
        _addon = Path.Combine(_vam, "AddonPackages");
        _archive = _temp.Combine("Archive");
        _data = _temp.Combine("VarManagerData");
        foreach (var folder in new[] { _vam, _addon, _archive, _data })
            Directory.CreateDirectory(folder);
        _log = new ActionLog(_data);
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive, _vam), _vamProcess, new FakeRecycleBin()), _log);
        _queue = new PendingQueue(_data, fileOps, _vamProcess, Locations);
        _service = new PackageBuildService(_data, _queue, () => new BuildLocations(_addon, _archive), hash: path =>
        {
            _hashing?.Invoke(path);
            return FileHash.Sha256(path);
        });
    }

    public void Dispose() => _temp.Dispose();

    private QueueLocations Locations() => new(_addon, _archive, null, VamRoot: _vam);

    private string Full(string relative) => ProjectFiles.ToFull(_vam, relative);

    private string Archived(int version, string relative) =>
        Path.Combine(_archive, "Alice", "_loose", $"Alice.Beach.{version}", relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllText(Full(relative), text, new UTF8Encoding(false));
    }

    private static string Uses(params string[] paths) =>
        "{ \r\n" + string.Join(", \r\n", paths.Select((p, i) => $"   \"url{i}\" : \"{p}\"")) + "\r\n}";

    private PackageProject Project()
    {
        Write(Scene, Uses(Skin, Torso));
        Write(Thumb, "jpg");
        Write(Skin, "skin");
        Write(Torso, "torso");
        return _project = new PackageProject { Id = "p1", Creator = "Alice", PackageName = "Beach", Folders = ["Saves/scene/Alice"], Files = [Skin, Torso] };
    }

    private BuildOutcome Build(PackageProject project, params string[] leaveOut) =>
        _service.Build(project, _vam, BuildCatalogue.Empty, _service.Context([]), allowProblems: true, leaveOut: leaveOut);

    private void Apply()
    {
        var report = _queue.Apply(allowWhileVamRunning: false);
        Assert.All(report.Entries, e => Assert.True(e.Status == EntryRunStatus.Done, e.Reason));
        _service.Applied(_project is null ? [] : [_project], report, _vam);
    }

    private PackageBuildRecord BuildAndApply(PackageProject project, params string[] leaveOut)
    {
        var outcome = Build(project, leaveOut);
        Assert.True(outcome.Built, outcome.Error ?? string.Join(", ", outcome.Missing));
        Assert.Null(_service.Stage(project, outcome));
        Apply();
        return outcome.Record!;
    }

    private LooseCleanupPlan CleanUp(PackageProject project, bool rewritten = true)
    {
        var last = project.LastBuild!;
        var plan = _service.PlanCleanup(project, last, Path.Combine(_addon, last.FileName), _vam);
        Assert.Null(plan.Error);
        _service.StageCleanup(plan, rewritten);
        Apply();
        return plan;
    }

    private Dictionary<string, string> Package(int version)
    {
        using var zip = ZipFile.OpenRead(Path.Combine(_addon, $"Alice.Beach.{version}.var"));
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        });
    }

    private ResolvedProject Resolve(PackageProject project) => ProjectFiles.Resolve(project, _vam, _service.Archive);

    [Fact]
    public void Version_2_after_a_cleanup_holds_the_cleaned_up_files_and_the_changes_made_since()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        Assert.False(File.Exists(Full(Scene)));
        Assert.Empty(_service.Changes(project, _vam)); // cleaned up is not removed

        // One file added, one taken out.
        Write(Extra, Uses(Skin));
        ProjectFiles.Exclude(project, Torso, isFolder: false);
        Assert.Equal([(Extra, BuildChangeKinds.Added), (Torso, BuildChangeKinds.Removed)], _service.Changes(project, _vam).Select(c => (c.Path, c.Kind)));
        var record = BuildAndApply(project);

        var package = Package(2);
        Assert.Equal(new[] { "meta.json", Skin, Scene, Thumb, Extra }.Order(StringComparer.Ordinal), package.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("skin", package[Skin]);
        Assert.Equal("jpg", package[Thumb]);
        Assert.Equal(Uses("SELF:/" + Skin, Torso) + "\r\n", package[Scene]);
        Assert.Equal(Uses("SELF:/" + Skin) + "\r\n", package[Extra]);
        Assert.Contains("\"Saves/scene/Alice\"", package["meta.json"]);
        Assert.Null(record.LeftOut);
        // Archived files are recorded as they were, so the next version finds them again.
        Assert.Equal(project.Builds[0].Files.Single(f => f.Path == Scene).Sha256, record.Files.Single(f => f.Path == Scene).Sha256);
        Assert.Equal("skin", File.ReadAllText(Archived(1, Skin)));
    }

    [Fact]
    public void A_partial_cleanup_reads_each_file_from_where_it_is_and_a_loose_file_wins()
    {
        var project = Project();
        BuildAndApply(project);
        Write(Scene, Uses(Skin) + " "); // edited: it stays loose, with the skin it names and its thumbnail
        CleanUp(project);
        Assert.Equal([Torso], Resolve(project).Archived.Keys);

        Write(Torso, "a new torso");
        Assert.Empty(Resolve(project).Archived);
        Assert.Equal([(Scene, BuildChangeKinds.Changed), (Torso, BuildChangeKinds.Changed)],
            _service.Changes(project, _vam).Select(c => (c.Path, c.Kind)).OrderByDescending(c => c.Path, StringComparer.Ordinal));
        BuildAndApply(project);
        Assert.Equal("a new torso", Package(2)[Torso]);
        Assert.Equal("torso", File.ReadAllText(Archived(1, Torso)));
    }

    [Fact]
    public void Files_cleaned_up_after_different_versions_are_all_found_also_once_the_first_build_is_trimmed()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        for (var version = 2; version <= 5; version++)
        {
            Write($"Saves/scene/Alice/V{version}.json", "{}");
            BuildAndApply(project);
            CleanUp(project);
        }

        Assert.True(project.Builds[0].Trimmed);
        var store = new PackageProjectStore(_data);
        store.Save(project, DateTimeOffset.Now);
        var reopened = _project = Assert.Single(store.LoadAll().Projects);
        var resolved = Resolve(reopened);
        Assert.Empty(resolved.Missing);
        Assert.Equal(8, resolved.Files.Count);
        Assert.Equal(8, resolved.Archived.Count);
        Assert.Equal(Archived(1, Skin), resolved.Archived[Skin].FullPath);
        Assert.Equal(Archived(4, "Saves/scene/Alice/V4.json"), resolved.Archived["Saves/scene/Alice/V4.json"].FullPath);
        BuildAndApply(reopened);
        Assert.Equal(9, Package(6).Count);
    }

    [Fact]
    public void A_file_taken_out_stays_out_and_can_come_back_after_its_build_was_trimmed()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        ProjectFiles.Exclude(project, Thumb, isFolder: false);
        for (var i = 0; i < 4; i++)
            BuildAndApply(project);
        Assert.DoesNotContain(Thumb, Package(5).Keys);

        Assert.True(project.Builds[0].Trimmed);
        Assert.Equal([Thumb], project.Builds[0].Files.Select(f => f.Path)); // all that says which copy is the real one
        ProjectFiles.Include(project, Thumb, isFolder: false);
        BuildAndApply(project);
        Assert.Equal("jpg", Package(6)[Thumb]);
    }

    [Fact]
    public void An_archived_copy_that_is_another_file_is_never_used_and_the_build_asks()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        File.WriteAllText(Archived(1, Skin), "fake"); // the same size as the skin

        var outcome = Build(project);

        Assert.True(outcome.NeedsConfirmation);
        Assert.False(outcome.Built);
        var missing = Assert.Single(outcome.Missing);
        Assert.Equal(Skin, missing.Path);
        Assert.Contains("isn't the file the last build read", missing.Reason);
        Assert.False(File.Exists(Path.Combine(_service.StagingFolder, "Alice.Beach.2.var")));
        Assert.Equal([(Skin, BuildChangeKinds.Missing)], _service.Changes(project, _vam).Select(c => (c.Path, c.Kind)));
    }

    [Fact]
    public void A_copy_whose_remembered_hash_hides_a_change_stops_the_build_and_the_next_one_asks()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        Assert.Equal(4, Resolve(project).Archived.Count); // hashed and remembered
        foreach (var path in new[] { Skin, Scene }) // one copied as it is, one read for the rewrite
        {
            var copy = Archived(1, path);
            var (bytes, stamp) = (File.ReadAllBytes(copy), File.GetLastWriteTimeUtc(copy));
            var changed = bytes.ToArray();
            changed[0] ^= 0xFF;
            File.WriteAllBytes(copy, changed);
            File.SetLastWriteTimeUtc(copy, stamp);

            Assert.Contains(path, Build(project).Error);
            Assert.Equal([path], Build(project).Missing.Select(m => m.Path));

            File.WriteAllBytes(copy, bytes);
            File.SetLastWriteTimeUtc(copy, stamp.AddMinutes(1));
            Assert.Equal(4, Resolve(project).Archived.Count);
        }
    }

    [Fact]
    public void A_file_found_nowhere_is_named_and_left_out_only_when_agreed()
    {
        var project = Project();
        BuildAndApply(project);
        File.Delete(Full(Skin)); // listed on its own
        File.Delete(Full(Thumb)); // in the ticked folder

        Assert.Equal([Skin, Thumb], Build(project).Missing.Select(m => m.Path));
        Assert.Equal([Skin, Thumb], Build(project, Skin).Missing.Select(m => m.Path)); // not all of them agreed
        Assert.Contains("no copy of it is in the archive", Build(project).Missing[0].Reason);

        var record = BuildAndApply(project, Skin, Thumb);
        Assert.Equal([Skin, Thumb], record.LeftOut);
        Assert.Equal(new[] { "meta.json", Scene, Torso }.Order(StringComparer.Ordinal), Package(2).Keys.Order(StringComparer.Ordinal));

        // The folder's file was answered for; the one the project lists itself is asked about until it is taken out.
        Assert.Equal([Skin], Build(project).Missing.Select(m => m.Path));
        ProjectFiles.Exclude(project, Skin, isFolder: false);
        BuildAndApply(project);
        // Back in its folder, it is in again.
        Write(Thumb, "new");
        BuildAndApply(project);
        Assert.Equal("new", Package(4)[Thumb]);
    }

    [Fact]
    public void An_archive_that_cannot_be_reached_asks_every_time_and_its_files_come_back_with_it()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        Write(Extra, "{}");
        var archive = _archive;
        _archive = _temp.Combine("Unplugged");

        var missing = Build(project).Missing;
        Assert.Equal(4, missing.Count);
        Assert.All(missing, m => Assert.Contains("can't be reached", m.Reason));
        BuildAndApply(project, [.. missing.Select(m => m.Path)]);
        Assert.Equal(4, Build(project).Missing.Count);

        _archive = archive;
        Assert.Empty(Resolve(project).Missing);
        BuildAndApply(project);
        Assert.Equal(6, Package(3).Count);
    }

    [Fact]
    public void Nothing_found_at_all_says_so()
    {
        var project = Project();
        BuildAndApply(project);
        foreach (var path in new[] { Scene, Thumb, Skin, Torso })
            File.Delete(Full(path));
        Directory.Delete(Full("Saves/scene/Alice"));

        var outcome = Build(project);

        Assert.StartsWith("Nothing to build: none of the project's files were found", outcome.Error);
    }

    [Fact]
    public void A_ticked_folder_that_is_gone_and_was_never_built_is_asked_about()
    {
        var project = Project();
        project.Folders.Add("Custom/Hair/Alice");

        var missing = Assert.Single(Build(project).Missing);

        Assert.Equal("Custom/Hair/Alice", missing.Path);
    }

    [Fact]
    public void A_folder_whose_files_are_all_in_the_archive_is_not_missing_when_it_is_gone_from_disk()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        Directory.Delete(Full("Saves/scene/Alice"));

        Assert.Empty(Resolve(project).Missing);
        BuildAndApply(project);
        Assert.Contains("\"Saves/scene/Alice\"", Package(2)["meta.json"]);
    }

    [Fact]
    public void Putting_the_files_back_copies_them_verified_needs_VaM_closed_and_can_be_undone()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        var archived = Resolve(project).Archived.Values.ToList();

        Assert.Equal(4, _service.StagePutBack(project, archived, _vam));
        Assert.Equal(0, _service.StagePutBack(project, archived, _vam)); // queued already
        var step = _queue.Entries.Single(e => e.Title == $"Put back {Skin}").Steps[0];
        Assert.Equal((PendingStepKind.Copy, Archived(1, Skin), FileHash.Sha256(Archived(1, Skin))), (step.Kind, step.Source, step.ExpectedSha256));
        Assert.False(File.Exists(Full(Skin)));

        _vamProcess.Running = true;
        Assert.True(_queue.Apply(allowWhileVamRunning: false).BlockedByVam);
        _vamProcess.Running = false;
        Apply();
        Assert.Equal("skin", File.ReadAllText(Full(Skin)));
        Assert.Equal("skin", File.ReadAllText(Archived(1, Skin)));
        Assert.Empty(Resolve(project).Archived); // loose again
        Assert.Equal(0, _service.StagePutBack(project, archived, _vam));

        var undo = new UndoPlanner(Locations).Plan(ApplyHistory.From(_log.ReadAll().Entries)[0]);
        Assert.Equal(4, UndoPlanner.Stage(_queue, undo));
        Apply();
        Assert.False(File.Exists(Full(Skin)));
        Assert.Equal(4, Resolve(project).Archived.Count);
    }

    [Fact]
    public void Putting_a_file_back_never_overwrites_one_that_arrived_since()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        _service.StagePutBack(project, Resolve(project).Archived.Values, _vam);
        Write(Skin, "made in VaM");

        var report = _queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Failed, report.Entries.Single(e => e.Entry.Title == $"Put back {Skin}").Status);
        Assert.Equal("made in VaM", File.ReadAllText(Full(Skin)));
    }

    [Fact]
    public void Cleaning_up_the_next_version_stores_nothing_twice()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        _service.StagePutBack(project, Resolve(project).Archived.Values, _vam);
        Apply();
        Write(Torso, "a new torso");
        BuildAndApply(project);

        var plan = CleanUp(project);

        Assert.Equal([Skin, Thumb, Scene], plan.Items.Where(i => i.AlreadyArchived).Select(i => i.Path).Order(StringComparer.Ordinal).OrderBy(p => p == Scene));
        foreach (var path in new[] { Scene, Thumb, Skin, Torso })
            Assert.False(File.Exists(Full(path)), path);
        // Only the changed file went under version 2; the others were deleted against version 1's copies.
        Assert.Equal([Archived(2, Torso)], Directory.EnumerateFiles(Path.Combine(_archive, "Alice", "_loose", "Alice.Beach.2"), "*", SearchOption.AllDirectories));
        Assert.Equal("torso", File.ReadAllText(Archived(1, Torso)));
        BuildAndApply(project);
        Assert.Equal("a new torso", Package(3)[Torso]);
        Assert.Equal("skin", Package(3)[Skin]);
    }

    [Fact]
    public void A_project_renamed_since_still_finds_its_files()
    {
        var project = Project();
        BuildAndApply(project);
        project.Creator = "Carol"; // renamed before the cleanup: the copies still go under the package's creator
        CleanUp(project);
        Assert.True(File.Exists(Archived(1, Skin)));

        Assert.Equal(4, Resolve(project).Archived.Count);
    }

    [Fact]
    public void The_check_sees_archived_files_and_names_one_taken_out_of_the_project_honestly()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        Write(Extra, Uses(Skin, Torso, "Custom/Atom/Person/Textures/Alice/never.png", "Alice.Beach.1:/" + Torso, Torso.ToUpperInvariant().Replace(".PNG", ".png")));
        BuildCheck Check() => BuildChecker.Run(project, _vam, BuildCatalogue.Empty, default, _service.Archive);

        // Found nowhere is still broken; a wrong case is still a wrong case.
        Assert.Equal([BuildIssueKinds.MissingFile, BuildIssueKinds.CaseMismatch], Check().Issues.Select(i => i.Kind));
        ProjectFiles.Exclude(project, Torso, isFolder: false);
        var taken = Check().Issues.Where(i => i.Kind == BuildIssueKinds.NotIncluded).ToList();

        Assert.Equal([Torso, "Alice.Beach.1:/" + Torso], taken.Select(i => i.Reference));
        Assert.All(taken, i => Assert.True(i is { IsArchived: true, IsBroken: false, CanAdd: true } && i.File == Torso));
        Assert.DoesNotContain(Check().Issues, i => i.Reference == Skin);
    }

    [Fact]
    public void Adding_a_scene_offers_the_archived_files_it_uses()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        Write(Extra, Uses(Skin));
        var kept = _service.Archive.Look(project, _vam);

        Assert.Equal([Skin], LocalFiles.Find(_vam, Extra, kept: kept).Select(u => u.Path));
        Assert.Equal([Skin, Torso, Thumb], LocalFiles.Find(_vam, Scene, kept: kept).Select(u => u.Path)); // an archived scene reads too
        Assert.Equal([Scene, Thumb], BuildChecker.WithCompanions(_vam, Scene, kept));
        Assert.Empty(LocalFiles.Find(_vam, Extra));
    }

    /// <summary>Version 1 built, cleaned up and put back.</summary>
    private PackageProject PutBack()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        _service.StagePutBack(project, Resolve(project).Archived.Values, _vam);
        Apply();
        Assert.Equal(4, project.PutBack!.Count);
        return project;
    }

    [Fact]
    public void A_file_renamed_after_it_was_put_back_is_asked_about_and_left_out_for_good_when_the_user_says_so()
    {
        var project = PutBack();
        File.Move(Full(Thumb), Full("Saves/scene/Alice/Renamed.jpg"));

        var resolved = Resolve(project);
        Assert.Empty(resolved.Archived);
        Assert.Equal([Thumb], resolved.Removed.Keys);
        Assert.Contains("the archive still has its copy", resolved.Reason(Thumb));
        Assert.Equal([("Saves/scene/Alice/Renamed.jpg", BuildChangeKinds.Added), (Thumb, BuildChangeKinds.RemovedAfterPutBack)],
            _service.Changes(project, _vam).Select(c => (c.Path, c.Kind)));
        var asked = Assert.Single(Build(project).Missing);
        Assert.Equal((Thumb, true), (asked.Path, asked.InArchive));

        BuildAndApply(project, Thumb);
        Assert.DoesNotContain(Thumb, Package(2).Keys);
        Assert.Contains("Saves/scene/Alice/Renamed.jpg", Package(2).Keys);
        Assert.Empty(Build(project).Missing); // answered
        Assert.DoesNotContain(Thumb, Resolve(project).Files);
        // Ticked by name, it is wanted again.
        ProjectFiles.Include(project, Thumb, isFolder: false);
        Assert.Equal([Thumb], Resolve(project).Archived.Keys);
    }

    [Fact]
    public void The_archived_copy_of_a_file_removed_after_it_was_put_back_is_used_when_the_user_chooses_it()
    {
        var project = PutBack();
        File.Delete(Full(Skin)); // listed on its own
        File.Delete(Full(Thumb)); // in the ticked folder
        Assert.Equal([Skin, Thumb], Build(project).Missing.Select(m => m.Path));
        BuildOutcome Use() => _service.Build(project, _vam, BuildCatalogue.Empty, _service.Context([]), allowProblems: true, useArchived: [Skin, Thumb]);

        var discarded = Use();
        Assert.Null(_service.Stage(project, discarded));
        _queue.Clear();
        Assert.Equal(2, Build(project).Missing.Count); // that version never reached AddonPackages

        var outcome = Use();
        Assert.Null(_service.Stage(project, outcome));
        Assert.Equal([Skin, Thumb], outcome.Record!.FromArchive);
        Apply();
        Assert.Equal("skin", Package(outcome.Record.Version)[Skin]);
        Assert.Empty(Build(project).Missing);
        Assert.Equal([Skin, Thumb], Resolve(project).Archived.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_put_back_mark_is_saved_set_by_an_undone_cleanup_and_gone_after_the_next_cleanup()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        Assert.Null(project.PutBack);
        Assert.Equal(4, UndoPlanner.Stage(_queue, new UndoPlanner(Locations).Plan(ApplyHistory.From(_log.ReadAll().Entries)[0])));
        Apply();
        Assert.Equal(4, project.PutBack!.Count);

        var store = new PackageProjectStore(_data);
        store.Save(project, DateTimeOffset.Now);
        Assert.Equal(project.PutBack, Assert.Single(store.LoadAll().Projects).PutBack);
        File.Delete(Full(Skin));
        Assert.Equal([Skin], Resolve(project).Missing);

        File.Copy(Archived(1, Skin), Full(Skin));
        CleanUp(project);
        Assert.Null(project.PutBack);
        Assert.Equal(4, Resolve(project).Archived.Count);
        store.Save(project, DateTimeOffset.Now);
        Assert.DoesNotContain("\"putBack\"", File.ReadAllText(store.PathOf(project.Id)));
    }

    [Fact]
    public void Undoing_put_the_files_back_is_not_a_removal_by_the_user()
    {
        var project = PutBack();
        UndoPlanner.Stage(_queue, new UndoPlanner(Locations).Plan(ApplyHistory.From(_log.ReadAll().Entries)[0]));
        Apply();

        Assert.Null(project.PutBack);
        Assert.Equal(4, Resolve(project).Archived.Count);
    }

    [Fact]
    public void A_cleanup_applied_while_the_files_are_listed_leaves_none_out()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        File.Copy(Archived(1, Thumb), Full(Thumb));
        // The thumbnail is loose when the builds' files are looked up, and moved to the archive before the folder is read.
        _hashing = path =>
        {
            if (path == Archived(1, Skin))
                File.Delete(Full(Thumb));
        };
        new FileInfo(Archived(1, Skin)).LastWriteTimeUtc = DateTime.UtcNow.AddHours(-1); // hashed again

        var resolved = Resolve(project);

        Assert.Equal(4, resolved.Files.Count);
        Assert.Contains(Thumb, resolved.Archived.Keys);
        Assert.Empty(resolved.Missing);
    }

    [Fact]
    public void A_recorded_file_that_is_there_but_is_not_listed_is_asked_about()
    {
        var project = Project();
        BuildAndApply(project);
        File.SetAttributes(Full(Thumb), FileAttributes.Hidden); // the folder's listing skips hidden files

        var missing = Assert.Single(Build(project).Missing);

        Assert.Equal(Thumb, missing.Path);
        Assert.Contains("hidden", missing.Reason);
        File.SetAttributes(Full(Thumb), FileAttributes.Normal);
    }

    [Fact]
    public async Task Build_and_Apply_never_run_together()
    {
        var project = Project();
        BuildAndApply(project);
        using (_queue.TryHold())
        {
            Assert.Contains("Pending is applying changes", Build(project).Error);
            using var cancel = new CancellationTokenSource();
            _queue.Stage("Test", "Copy", [PendingStep.Copy(Full(Skin), Full("Custom/copy.png"))]);
            var apply = Task.Run(() => _queue.Apply(allowWhileVamRunning: false, cancellationToken: cancel.Token));
            Assert.False(File.Exists(Full("Custom/copy.png")));
            cancel.Cancel();
            Assert.Equal(EntryRunStatus.NotStarted, Assert.Single((await apply).Entries).Status);
        }
        Assert.True(Build(project).Built);
        Apply(); // the cancelled wait gave nothing up that it didn't hold
        Assert.NotNull(_queue.TryHold());
    }

    [Fact]
    public async Task An_Apply_pressed_during_a_build_waits_until_the_build_is_staged_and_takes_it_along()
    {
        var project = Project();
        for (var version = 1; version <= 15; version++)
        {
            Task<QueueRunReport> apply;
            using (var hold = _service.TryHold())
            {
                Assert.NotNull(hold);
                _queue.Stage("Test", "Copy", [PendingStep.Copy(Full(Skin), Full($"Custom/copy{version}.png"))]);
                apply = Task.Run(() => _queue.Apply(allowWhileVamRunning: false));
                var outcome = _service.Build(project, _vam, BuildCatalogue.Empty, _service.Context([]), allowProblems: true, hold: hold);
                Assert.True(outcome.Built, outcome.Error);
                Assert.Null(_service.TryHold()); // Build didn't give the hold up
                Assert.Null(_service.Stage(project, outcome));
                Assert.False(File.Exists(Full($"Custom/copy{version}.png")));
            }
            var report = await apply;

            Assert.Null(report.SaveError);
            Assert.Equal([EntryRunStatus.Done, EntryRunStatus.Done], report.Entries.Select(e => e.Status));
            Assert.True(File.Exists(Path.Combine(_addon, $"Alice.Beach.{version}.var")));
            Assert.Equal(0, _queue.Count);
            Assert.Empty(new PendingQueue(_data, new FileOps(() => new FileOpsLocations(_addon, _archive, _vam), _vamProcess, new FakeRecycleBin()), _vamProcess, Locations).Entries);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_discarded_build_of_another_project_with_the_same_package_is_not_marked_as_applied(bool withoutHash)
    {
        var discarded = Project();
        Assert.Null(_service.Stage(discarded, Build(discarded)));
        _queue.Clear();
        var other = new PackageProject { Id = "p2", Creator = "Alice", PackageName = "Beach", Files = [Skin] };
        Assert.Null(_service.Stage(other, Build(other)));
        Assert.Equal(discarded.LastBuild!.FileName, other.LastBuild!.FileName);
        if (withoutHash)
            other.LastBuild.Sha256 = ""; // as older data: it counts by its name

        var changed = _service.Applied([discarded, other], _queue.Apply(allowWhileVamRunning: false), _vam);

        Assert.Equal(["p2"], changed.Select(p => p.Id));
        Assert.True(other.LastBuild.Applied);
        Assert.False(discarded.LastBuild.Applied);
    }

    [Fact]
    public void After_a_creator_rename_a_cleanup_finds_the_copy_under_the_old_creator()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        _service.StagePutBack(project, Resolve(project).Archived.Values, _vam);
        Apply();
        project.Creator = "Carol";
        BuildAndApply(project);

        var plan = CleanUp(project);

        Assert.Equal("Carol.Beach.2", plan.PackageName);
        Assert.All(plan.Items, i => Assert.True(i.AlreadyArchived, i.Path));
        Assert.False(Directory.Exists(Path.Combine(_archive, "Carol")));
        Assert.Equal(4, Resolve(project).Archived.Count);
    }

    [Fact]
    public void A_gone_folder_is_not_asked_about_again_once_the_user_built_without_it()
    {
        var project = Project();
        project.Folders.Add("Custom/Hair/Alice"); // never there
        Assert.Equal(["Custom/Hair/Alice"], Build(project).Missing.Select(m => m.Path));
        BuildAndApply(project, "Custom/Hair/Alice");
        Assert.Empty(Build(project).Missing);

        Directory.Delete(Full("Saves/scene/Alice"), recursive: true); // its files were built
        Assert.Equal([Thumb, Scene], Build(project).Missing.Select(m => m.Path));
        BuildAndApply(project, Thumb, Scene);
        Assert.Empty(Build(project).Missing);
        Write(Scene, "{}");
        Assert.Contains(Scene, Resolve(project).Files);
    }

    [Fact]
    public void Built_without_it_counts_only_once_that_version_is_applied()
    {
        var project = Project();
        BuildAndApply(project);
        File.Delete(Full(Thumb));
        var outcome = Build(project, Thumb);
        Assert.Null(_service.Stage(project, outcome));
        Assert.Equal([Thumb], Build(project).Missing.Select(m => m.Path)); // only waiting in Pending

        _queue.Clear();
        Assert.Equal([Thumb], Build(project).Missing.Select(m => m.Path));

        BuildAndApply(project, Thumb);
        Assert.Empty(Build(project).Missing);
    }

    [Fact]
    public void Files_cleaned_up_after_a_build_0_9_13_trimmed_are_named_and_asked_about()
    {
        var project = Project();
        for (var i = 0; i < 4; i++)
            BuildAndApply(project);
        // As 0.9.13 writes it: version 1 trimmed to nothing, and the files cleaned up after it in no newer build.
        foreach (var path in new[] { Skin, Thumb })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Archived(1, path))!);
            File.Move(Full(path), Archived(1, path));
        }
        static string Files(int version) => version == 1 ? "" : """{ "path": "Saves/scene/Alice/Beach.json", "size": 1, "modifiedUtc": "2026-12-01T10:00:00Z", "sha256": "aa", "packagedSha256": "bb" }""";
        static string Version(int version) => $$"""
            { "version": {{version}}, "built": "2026-12-0{{version}}T10:00:00+01:00", "fileName": "Alice.Beach.{{version}}.var", "sha256": "cc", "size": 9,
              "metaJson": "", "files": [{{Files(version)}}], "referenceIssues": [], "warnings": []{{(version == 1 ? ", \"trimmed\": true" : "")}} }
            """;
        var store = new PackageProjectStore(_data);
        Directory.CreateDirectory(store.Folder);
        File.WriteAllText(store.PathOf("old"), $$"""
            { "schemaVersion": 1, "id": "old", "creator": "Alice", "packageName": "Beach", "license": "FC", "description": "", "credits": "", "instructions": "",
              "promotionalLink": "", "folders": ["Saves/scene/Alice"], "files": ["{{Skin}}"], "excluded": [], "standardReferenceOption": "Latest",
              "scriptReferenceOption": "Exact", "referenceFixes": {}, "lastBuildVersion": 4, "lastBuilt": "2026-12-04T10:00:00+01:00",
              "builds": [{{string.Join(", ", Enumerable.Range(1, 4).Select(Version))}}], "created": "2026-12-01T09:00:00+01:00", "modified": "2026-12-04T10:00:00+01:00" }
            """);
        var old = _project = Assert.Single(store.LoadAll().Projects);

        var missing = Build(old).Missing;

        Assert.Equal([Skin, Thumb], missing.Select(m => m.Path));
        Assert.All(missing, m => Assert.Contains("copy it back from", m.Reason));
        Assert.All(missing, m => Assert.False(m.InArchive)); // it can't be checked, so it isn't offered
        BuildAndApply(old, Skin, Thumb);
        Assert.Equal([Skin], Build(old).Missing.Select(m => m.Path)); // listed on its own: asked until taken out
        File.Copy(Archived(1, Skin), Full(Skin));
        Assert.Empty(Build(old).Missing);
    }

    [Fact]
    public void Archived_files_are_hashed_once_with_progress_and_Cancel()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        var hashed = new List<string>();
        var reported = new List<ArchiveProgress>();
        using var cancel = new CancellationTokenSource();
        _hashing = path =>
        {
            hashed.Add(path);
            if (hashed.Count == 2)
                cancel.Cancel();
        };

        Assert.Throws<OperationCanceledException>(() => ProjectFiles.Resolve(project, _vam, _service.Archive, cancel.Token, progress: new Listener(reported)));
        Assert.Equal([new ArchiveProgress(0, 4), new ArchiveProgress(1, 4)], reported);

        Resolve(project); // what was hashed before the cancel isn't hashed again
        Assert.Equal(4, hashed.Distinct().Count());
        Assert.Equal(4, hashed.Count);
        Resolve(project);
        Assert.Empty(Build(project).Missing);
        Assert.Equal(4, hashed.Count(h => h.StartsWith(_archive, StringComparison.OrdinalIgnoreCase)));
        File.SetLastWriteTimeUtc(Archived(1, Skin), DateTime.UtcNow.AddHours(-1));
        Resolve(project);
        Assert.Equal(5, hashed.Count(h => h.StartsWith(_archive, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public void A_loose_file_with_another_date_is_hashed_once_for_the_changes()
    {
        var project = Project();
        BuildAndApply(project);
        File.SetLastWriteTimeUtc(Full(Skin), DateTime.UtcNow.AddHours(-1));
        var hashed = new List<string>();
        _hashing = hashed.Add;

        Assert.Empty(_service.Changes(project, _vam));
        Assert.Empty(_service.Changes(project, _vam));

        Assert.Equal([Full(Skin)], hashed);
    }

    [Fact]
    public void A_build_names_links_to_archived_files_taken_out_of_the_project()
    {
        var project = Project();
        BuildAndApply(project);
        CleanUp(project);
        Assert.Empty(Build(project).Notes);
        ProjectFiles.Exclude(project, Torso, isFolder: false);

        var outcome = Build(project);

        Assert.True(outcome.Built, outcome.Error);
        Assert.Contains($"{Torso}, which is kept in the archive but isn't in this project", Assert.Single(outcome.Notes));
    }

    private sealed class Listener(List<ArchiveProgress> reported) : IProgress<ArchiveProgress>
    {
        public void Report(ArchiveProgress value) => reported.Add(value);
    }

    private sealed class FakeVam : IVamProcessDetector
    {
        public bool Running { get; set; }

        public bool IsVamRunning() => Running;
    }

    private sealed class FakeRecycleBin : IRecycleBin
    {
        public void Send(string path) => File.Delete(path);
    }
}
