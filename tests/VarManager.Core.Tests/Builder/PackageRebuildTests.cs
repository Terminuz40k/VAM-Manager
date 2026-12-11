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
        _service = new PackageBuildService(_data, _queue, () => new BuildLocations(_addon, _archive));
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
        return new PackageProject { Id = "p1", Creator = "Alice", PackageName = "Beach", Folders = ["Saves/scene/Alice"], Files = [Skin, Torso] };
    }

    private BuildOutcome Build(PackageProject project, params string[] leaveOut) =>
        _service.Build(project, _vam, BuildCatalogue.Empty, _service.Context([]), allowProblems: true, leaveOut: leaveOut);

    private void Apply() => Assert.All(_queue.Apply(allowWhileVamRunning: false).Entries, e => Assert.True(e.Status == EntryRunStatus.Done, e.Reason));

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
        var reopened = Assert.Single(store.LoadAll().Projects);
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
