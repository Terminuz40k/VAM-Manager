using System.IO.Compression;
using System.Text;
using System.Text.Json;
using VarManager.Core.Builder;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Undo;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Builder;

/// <summary>
/// D17-4: building a project into a package (next version, never overwriting, verified before it is kept,
/// staged into AddonPackages through Pending and logged), changed-file detection and the cleanup of loose
/// originals. Synthetic VaM, archive and data folders in a temp folder.
/// </summary>
public sealed class PackageBuildTests : IDisposable
{
    private const string Scene = "Saves/scene/Alice/Beach.json";
    private const string Thumb = "Saves/scene/Alice/Beach.jpg";
    private const string Skin = "Custom/Atom/Person/Textures/Alice/faceD.png";
    private const string Morph = "Custom/Atom/Person/Morphs/female/Alice/Smile.vmi";
    private const string MorphData = "Custom/Atom/Person/Morphs/female/Alice/Smile.vmb";
    private const string Fav = "Saves/scene/Alice/Beach.json.fav";

    private static readonly DateTimeOffset When = new(2026, 12, 10, 14, 0, 0, TimeSpan.FromHours(1));

    private readonly TempDirectory _temp = new();
    private readonly string _vam;
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;
    private readonly string _toBeDeleted;
    private readonly FakeVam _vamProcess = new();
    private readonly ActionLog _log;
    private readonly PendingQueue _queue;
    private readonly PackageBuildService _service;
    private int _hashes;

    public PackageBuildTests()
    {
        _vam = _temp.Combine("VaM");
        _addon = Path.Combine(_vam, "AddonPackages");
        _archive = _temp.Combine("Archive");
        _data = _temp.Combine("VarManagerData");
        _toBeDeleted = _temp.Combine("ToBeDeleted");
        foreach (var folder in new[] { _vam, _addon, _archive, _data, _toBeDeleted })
            Directory.CreateDirectory(folder);
        _log = new ActionLog(_data);
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), _vamProcess, new FakeRecycleBin()), _log);
        _queue = new PendingQueue(_data, fileOps, _vamProcess, () => new QueueLocations(_addon, _archive, null));
        _service = new PackageBuildService(_data, _queue, () => new BuildLocations(_addon, _archive, ToBeDeleted: _toBeDeleted), () => When,
            path => { _hashes++; return FileHash.Sha256(path); });
    }

    public void Dispose() => _temp.Dispose();

    private string Full(string relative) => Path.Combine(_vam, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text) => Write(relative, Encoding.UTF8.GetBytes(text));

    private void Write(string relative, byte[] bytes)
    {
        var path = Full(relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }

    private static string Lines(params (string Key, string Value)[] pairs) =>
        "{ \r\n" + string.Join(", \r\n", pairs.Select(p => $"   \"{p.Key}\" : \"{p.Value}\"")) + "\r\n}";

    /// <summary>A scene that uses a local skin, a local morph and a package hair, with its thumbnail, and a .fav VaM leaves out.</summary>
    private PackageProject SceneProject()
    {
        Write(Scene, Lines(("faceDiffuseUrl", Skin), ("uid", Morph), ("id", "Bob.Hair.3:/Custom/Hair/Female/Bob/Short/Short.vam")));
        Write(Thumb, VarBuilder.TinyJpeg);
        Write(Skin, new byte[4096]);
        Write(Morph, "{ \"id\" : \"Smile\" }");
        Write(MorphData, [1, 2, 3]);
        Write(Fav, "");
        return new PackageProject
        {
            Id = "p1",
            Creator = "Alice",
            PackageName = "Beach",
            License = "CC BY",
            Description = "Two people \"at\" the beach.",
            Folders = ["Saves/scene/Alice"],
            Files = [Skin, Morph, MorphData],
        };
    }

    private static BuildCatalogue Catalogue() => new BuildCatalogue()
        .Add("Bob.Hair", 3, license: "CC BY-NC", dependencies: ["Carol.Base.2", "Dana.Gone.1"])
        .Add("Carol.Base", 2, license: "FC", dependencies: ["Bob.Hair.3"]);

    private BuildOutcome Build(PackageProject project, bool allowProblems = false, BuildCatalogue? catalogue = null) =>
        _service.Build(project, _vam, catalogue ?? Catalogue(), _service.Context([]), allowProblems);

    private static Dictionary<string, byte[]> Entries(string var)
    {
        using var zip = ZipFile.OpenRead(var);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var stream = e.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        });
    }

    // ---- Version ----

    [Fact]
    public void The_next_version_is_above_every_version_found_anywhere()
    {
        var project = SceneProject();
        new VarBuilder("Alice", "Beach", 2).Build(_addon);
        new VarBuilder("alice", "beach", 5).Build(Path.Combine(_archive, "Alice"));
        new VarBuilder("Alice", "Beach", 7).Build(Path.Combine(_archive, "Alice", "_reuploads", "2026-01-01"));
        new VarBuilder("Alice", "Beach", 8).Build(_toBeDeleted);
        new VarBuilder("Alice", "BeachDay", 30).Build(_addon); // another package
        new VarBuilder("Bob", "Beach", 40).Build(_addon);      // another creator

        Assert.Equal(9, _service.NextVersion(project, BuildContext.Empty));

        project.LastBuildVersion = 11; // a build that went elsewhere since
        Assert.Equal(12, _service.NextVersion(project, BuildContext.Empty));

        var indexed = new IndexRecord { Path = @"D:\gone\Alice.Beach.20.var", Location = PackageLocation.Archive, Creator = "Alice", Package = "Beach", Version = 20 };
        Assert.Equal(21, _service.NextVersion(project, new BuildContext([indexed], new HashSet<string>(), new HashSet<string>())));
    }

    [Fact]
    public void A_project_never_built_starts_at_version_1()
    {
        Assert.Equal(1, _service.NextVersion(SceneProject(), BuildContext.Empty));
    }

    // ---- Build ----

    [Fact]
    public void A_build_writes_the_files_with_rewritten_references_and_a_meta_json_in_VaMs_format()
    {
        var project = SceneProject();

        var outcome = Build(project);

        Assert.True(outcome.Built, outcome.Error);
        Assert.Equal(Path.Combine(_service.StagingFolder, "Alice.Beach.1.var"), outcome.OutputPath);
        var entries = Entries(outcome.OutputPath!);
        Assert.Equal(new[] { "meta.json", Morph, MorphData, Skin, Scene, Thumb }.Order(StringComparer.Ordinal), entries.Keys.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(Fav, entries.Keys); // VaM leaves .fav files out

        // Local references became SELF:/; the package reference follows the Latest option.
        var scene = Encoding.UTF8.GetString(entries[Scene]);
        Assert.Contains($"\"faceDiffuseUrl\" : \"SELF:/{Skin}\"", scene);
        Assert.Contains($"\"uid\" : \"SELF:/{Morph}\"", scene);
        Assert.Contains("\"id\" : \"Bob.Hair.latest:/Custom/Hair/Female/Bob/Short/Short.vam\"", scene);
        // Files the rewrite doesn't change go in byte for byte.
        Assert.Equal(File.ReadAllBytes(Full(Skin)), entries[Skin]);
        Assert.Equal(File.ReadAllBytes(Full(Morph)), entries[Morph]);

        var meta = Encoding.UTF8.GetString(entries["meta.json"]);
        Assert.StartsWith("{ \n   \"licenseType\" : \"CC BY\", \n   \"creatorName\" : \"Alice\", \n   \"packageName\" : \"Beach\", \n", meta);
        Assert.DoesNotContain("\r", meta);
        Assert.False(meta.EndsWith('\n'));
        using var document = JsonDocument.Parse(meta);
        var root = document.RootElement;
        Assert.Equal(["licenseType", "creatorName", "packageName", "standardReferenceVersionOption", "scriptReferenceVersionOption", "description", "credits",
            "instructions", "promotionalLink", "programVersion", "contentList", "dependencies", "customOptions", "hadReferenceIssues", "referenceIssues"],
            root.EnumerateObject().Select(p => p.Name));
        Assert.Equal("Two people \"at\" the beach.", root.GetProperty("description").GetString());
        Assert.Equal("Latest", root.GetProperty("standardReferenceVersionOption").GetString());
        Assert.Equal(["Saves/scene/Alice", Skin, Morph, MorphData], root.GetProperty("contentList").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal("false", root.GetProperty("hadReferenceIssues").GetString());
        Assert.Equal("false", root.GetProperty("customOptions").GetProperty("preloadMorphs").GetString());

        // Dependencies: the licence and, recursively, the package's own dependencies; a missing one marked.
        var hair = root.GetProperty("dependencies").GetProperty("Bob.Hair.latest");
        Assert.Equal("CC BY-NC", hair.GetProperty("licenseType").GetString());
        var nested = hair.GetProperty("dependencies");
        Assert.Equal("FC", nested.GetProperty("Carol.Base.2").GetProperty("licenseType").GetString());
        // Carol.Base depends on Bob.Hair.3, a key not met yet in this subtree (it was Bob.Hair.latest), so it shows;
        // under it Carol.Base.2 was met already and isn't repeated (VaM's guard against cycles), and the
        // missing Dana.Gone.1 is marked missing there, met first, so not again beside Carol.Base.2.
        var again = nested.GetProperty("Carol.Base.2").GetProperty("dependencies").GetProperty("Bob.Hair.3").GetProperty("dependencies");
        Assert.False(again.TryGetProperty("Carol.Base.2", out _));
        Assert.Equal("true", again.GetProperty("Dana.Gone.1").GetProperty("missing").GetString());
        Assert.Equal("MISSING", again.GetProperty("Dana.Gone.1").GetProperty("licenseType").GetString());
        Assert.False(nested.TryGetProperty("Dana.Gone.1", out _));

        // The record: every file with its source's size, date and hash; the rewritten scene's packaged hash differs.
        var record = outcome.Record!;
        Assert.Equal(1, record.Version);
        Assert.Equal(meta, record.MetaJson);
        Assert.Equal(5, record.Files.Count);
        var builtScene = record.Files.Single(f => f.Path == Scene);
        Assert.True(builtScene.Rewritten);
        Assert.Equal(FileHash.Sha256(Full(Scene)), builtScene.Sha256);
        Assert.False(record.Files.Single(f => f.Path == Skin).Rewritten);
        Assert.Equal(File.GetLastWriteTimeUtc(Full(Skin)), record.Files.Single(f => f.Path == Skin).ModifiedUtc);
        Assert.Equal(FileHash.Sha256(outcome.OutputPath!), record.Sha256);
    }

    [Fact]
    public void Images_are_stored_uncompressed_and_other_files_compressed_like_VaM()
    {
        var outcome = Build(SceneProject());

        using var zip = ZipFile.OpenRead(outcome.OutputPath!);
        var thumb = zip.GetEntry(Thumb)!;
        Assert.True(thumb.CompressedLength >= thumb.Length);
        var skin = zip.GetEntry(Skin)!; // .png, stored even though it is all zeros
        Assert.True(skin.CompressedLength >= skin.Length);
        var scene = zip.GetEntry(Scene)!;
        Assert.True(scene.CompressedLength < scene.Length);
        // Each entry keeps its source's modified date (zip dates have a 2-second step).
        Assert.True(Math.Abs((skin.LastWriteTime.DateTime - File.GetLastWriteTime(Full(Skin))).TotalSeconds) <= 2);
    }

    [Fact]
    public void Problems_stop_the_build_until_the_user_confirms_and_are_then_written_to_meta_json()
    {
        var project = SceneProject();
        Write(Scene, Lines(("faceDiffuseUrl", "Custom/Atom/Person/Textures/Alice/gone.png"), ("id", "Bob.Hair.3:/Custom/Hair/Female/Bob/Short/Short.vam")));

        var stopped = Build(project, catalogue: BuildCatalogue.Empty);

        Assert.True(stopped.NeedsConfirmation);
        Assert.False(stopped.Built);
        Assert.Contains(stopped.Problems, p => p.Message == "BROKEN: References local file not included in package. File is missing");
        Assert.Contains(stopped.Problems, p => p.Kind == BuildIssueKinds.MissingPackage);
        Assert.False(Directory.Exists(_service.StagingFolder) && Directory.EnumerateFiles(_service.StagingFolder).Any());

        var built = Build(project, allowProblems: true, catalogue: BuildCatalogue.Empty);

        Assert.True(built.Built, built.Error);
        using var meta = JsonDocument.Parse(Entries(built.OutputPath!)["meta.json"]);
        Assert.Equal("true", meta.RootElement.GetProperty("hadReferenceIssues").GetString());
        var issues = meta.RootElement.GetProperty("referenceIssues").EnumerateArray().Select(i => i.GetProperty("issue").GetString()).ToList();
        Assert.Contains("BROKEN: References local file not included in package. File is missing", issues);
        Assert.Contains("BROKEN: Missing package that is referenced", issues);
        Assert.Equal("true", meta.RootElement.GetProperty("dependencies").GetProperty("Bob.Hair.latest").GetProperty("missing").GetString());
    }

    [Fact]
    public void A_package_that_fails_verification_is_not_kept()
    {
        var project = SceneProject();
        string? temp = null;

        var outcome = PackageWriter.Build(new BuildRequest
        {
            Project = project,
            VamRoot = _vam,
            Version = 1,
            OutputFolder = _service.StagingFolder,
            Catalogue = Catalogue(),
            AfterWrite = path =>
            {
                temp = path;
                // Cut the central directory off: the zip no longer opens.
                using var stream = new FileStream(path, FileMode.Open);
                stream.SetLength(stream.Length - 30);
            },
        });

        Assert.False(outcome.Built);
        Assert.StartsWith("The package didn't pass verification, so it wasn't kept:", outcome.Error);
        Assert.NotNull(temp);
        Assert.False(File.Exists(temp));
        Assert.Empty(Directory.EnumerateFiles(_service.StagingFolder));
    }

    [Fact]
    public void Verification_reads_meta_json_and_every_entry()
    {
        var path = Path.Combine(_temp.Path, "check.var");
        void Zip(string? meta, params (string Name, string Text)[] files)
        {
            File.Delete(path);
            using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
            if (meta is not null)
                using (var writer = new StreamWriter(zip.CreateEntry("meta.json").Open()))
                    writer.Write(meta);
            foreach (var (name, text) in files)
                using (var writer = new StreamWriter(zip.CreateEntry(name).Open()))
                    writer.Write(text);
        }
        const string good = "{ \"creatorName\" : \"Alice\", \"packageName\" : \"Beach\" }";
        var sha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes("x")));

        Zip(good, ("Saves/a.json", "x"));
        Assert.Null(PackageWriter.Verify(path, "Alice", "Beach", new Dictionary<string, string> { ["Saves/a.json"] = sha }));
        Assert.Contains("doesn't match", PackageWriter.Verify(path, "Alice", "Beach", new Dictionary<string, string> { ["Saves/a.json"] = new string('0', 64) }));
        Assert.Contains("missing", PackageWriter.Verify(path, "Alice", "Beach", new Dictionary<string, string> { ["Saves/a.json"] = sha, ["Saves/b.json"] = sha }));
        Assert.Contains("another package", PackageWriter.Verify(path, "Alice", "Other"));

        Zip(null, ("Saves/a.json", "x"));
        Assert.Equal("it has no meta.json.", PackageWriter.Verify(path, "Alice", "Beach"));

        Zip("{ \"creatorName\" : ", ("Saves/a.json", "x"));
        Assert.StartsWith("it couldn't be read", PackageWriter.Verify(path, "Alice", "Beach"));
    }

    [Theory]
    [InlineData("", "Beach", "The creator is empty.")]
    [InlineData("Alice", "Be.ach", "dots")]
    public void Invalid_names_build_nothing(string creator, string package, string expected)
    {
        var project = SceneProject();
        project.Creator = creator;
        project.PackageName = package;

        var outcome = Build(project);

        Assert.False(outcome.Built);
        Assert.Contains(expected, outcome.Error);
    }

    [Fact]
    public void PC_EA_is_refused_until_its_end_date_and_secondary_licence_can_be_set()
    {
        var project = SceneProject();
        project.License = "PC EA";

        Assert.Contains("PC EA", Build(project).Error);
    }

    [Fact]
    public void Licence_warnings_follow_VaMs()
    {
        BuildDependency Dep(string key, string license) => new(key, key[..key.LastIndexOf('.')], "latest", DependencyStatus.Installed, 1, license, []);

        var warnings = PackageWriter.LicenceWarnings("PC", [Dep("Bob.A.latest", "PC"), Dep("Bob.B.latest", "Questionable"), Dep("Bob.C.latest", "CC BY-NC"), Dep("Bob.D.latest", "FC")]);

        Assert.Equal(3, warnings.Count);
        Assert.Contains(warnings, w => w.StartsWith("Bob.A.latest is paid content"));
        Assert.Contains(warnings, w => w.StartsWith("Bob.B.latest has a questionable licence"));
        Assert.Contains(warnings, w => w.StartsWith("Bob.C.latest is non-commercial"));
        Assert.Empty(PackageWriter.LicenceWarnings("FC", [Dep("Bob.C.latest", "CC BY-NC")]));
    }

    // ---- Stage, Apply and the log ----

    [Fact]
    public void A_build_is_staged_as_a_move_into_AddonPackages_and_logged_when_applied()
    {
        var project = SceneProject();
        var outcome = Build(project);

        Assert.Null(_service.Stage(project, outcome));

        var entry = Assert.Single(_queue.Entries);
        Assert.Equal(PackageBuildService.BuildAction, entry.Action);
        Assert.Equal("Build Alice.Beach.1", entry.Title);
        var step = Assert.Single(entry.Steps);
        Assert.Equal(PendingStepKind.Move, step.Kind);
        Assert.Equal(Path.Combine(_addon, "Alice.Beach.1.var"), step.Destination);
        Assert.Empty(entry.Warnings); // no licence warning for a CC BY package with a CC BY-NC dependency
        // The project keeps the build.
        Assert.Equal(1, project.LastBuildVersion);
        Assert.Same(outcome.Record, project.LastBuild);
        Assert.Equal(BuildStates.Pending, _service.StatusOf(outcome.Record!, _service.Context([])).State);

        var report = _queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Done, Assert.Single(report.Entries).Status);
        var installed = Path.Combine(_addon, "Alice.Beach.1.var");
        Assert.Equal(outcome.Record!.Sha256, FileHash.Sha256(installed));
        Assert.False(File.Exists(outcome.OutputPath)); // no copy left behind
        Assert.False(Directory.Exists(Path.Combine(_vam, "AddonPackagesBuilder")));
        Assert.Equal(BuildStates.Installed, _service.StatusOf(outcome.Record, _service.Context([])).State);
        var line = Assert.Single(_log.ReadAll().Entries);
        Assert.Equal(FileOpKind.Move, line.Action);
        Assert.Equal(installed, line.Destination);
        Assert.Equal(outcome.Record.Sha256, line.Sha256);
        Assert.Equal("Build Alice.Beach.1", line.EntryTitle);
    }

    [Fact]
    public void A_build_never_overwrites_a_package_in_AddonPackages()
    {
        var project = SceneProject();
        var outcome = Build(project);
        // A package of that name arrives in AddonPackages after the build.
        var existing = Path.Combine(_addon, "Alice.Beach.1.var");
        File.WriteAllText(existing, "someone else's");

        var error = _service.Stage(project, outcome);

        Assert.Contains("never overwritten", error);
        Assert.Empty(_queue.Entries);
        Assert.Null(project.LastBuildVersion);
        Assert.Equal("someone else's", File.ReadAllText(existing));
        // The next build takes the next version instead.
        var next = Build(project);
        Assert.Equal("Alice.Beach.2.var", next.Record!.FileName);
    }

    [Fact]
    public void Apply_never_overwrites_a_package_that_arrived_after_staging()
    {
        var project = SceneProject();
        Assert.Null(_service.Stage(project, Build(project)));
        var existing = Path.Combine(_addon, "Alice.Beach.1.var");
        File.WriteAllText(existing, "arrived later");

        var report = _queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Failed, Assert.Single(report.Entries).Status);
        Assert.Equal("arrived later", File.ReadAllText(existing));
    }

    [Fact]
    public void Rebuilding_takes_the_next_version_and_a_staged_build_counts()
    {
        var project = SceneProject();
        Assert.Null(_service.Stage(project, Build(project)));

        var again = _service.Build(project, _vam, Catalogue(), _service.Context([]), allowProblems: false);

        Assert.Equal(2, again.Record!.Version);
        Assert.True(File.Exists(Path.Combine(_service.StagingFolder, "Alice.Beach.1.var"))); // still in Pending: kept
    }

    [Fact]
    public void A_build_removed_from_Pending_leaves_nothing_in_the_build_folder_after_the_next_build()
    {
        var project = SceneProject();
        var first = Build(project);
        Assert.Null(_service.Stage(project, first));
        _queue.Clear();

        Build(project);

        Assert.False(File.Exists(first.OutputPath));
        Assert.Equal(BuildStates.Gone, _service.StatusOf(first.Record!, _service.Context([])).State);
    }

    [Fact]
    public void Installed_means_the_same_SHA_256_and_the_package_is_hashed_at_most_once()
    {
        var (project, record, package) = Installed();
        _hashes = 0;

        // The move kept the file's size and date, so the hash recorded at build time stands in.
        Assert.Equal(BuildStates.Installed, _service.StatusOf(record, _service.Context([])).State);
        Assert.Equal(BuildStates.Installed, _service.StatusOf(record, _service.Context([])).State);
        Assert.Equal(0, _hashes);

        // Same size, other bytes: not the build.
        var bytes = File.ReadAllBytes(package);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(package, bytes);
        File.SetLastWriteTimeUtc(package, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal(BuildStates.Gone, _service.StatusOf(record, _service.Context([])).State);
        Assert.Equal(BuildStates.Gone, _service.StatusOf(record, _service.Context([])).State);
        Assert.Equal(1, _hashes);
    }

    [Fact]
    public void Changes_compare_with_the_newest_build_that_is_installed_or_in_Pending()
    {
        var (project, first, _) = Installed();
        File.AppendAllText(Full(Morph), " ");
        var second = Build(project);
        Assert.Null(_service.Stage(project, second));
        Assert.Same(second.Record, _service.Baseline(project, _service.Context([])));
        Assert.Empty(_service.Changes(project, second.Record!, _vam));

        _queue.Clear(); // the second build never gets installed

        Assert.Same(first, _service.Baseline(project, _service.Context([])));
        Assert.Equal([(Morph, BuildChangeKinds.Changed)], _service.Changes(project, first, _vam).Select(c => (c.Path, c.Kind)));
    }

    [Fact]
    public void Only_the_last_three_builds_keep_their_file_lists()
    {
        var project = SceneProject();
        project.Id = "trim";
        for (var i = 0; i < 4; i++)
            Assert.Null(_service.Stage(project, Build(project)));

        Assert.Equal([1, 2, 3, 4], project.Builds.Select(b => b.Version));
        var oldest = project.Builds[0];
        Assert.True(oldest.Trimmed);
        Assert.Empty(oldest.Files);
        Assert.Equal("", oldest.MetaJson);
        Assert.False(string.IsNullOrEmpty(oldest.Sha256));
        Assert.Equal("Alice.Beach.1.var", oldest.FileName);
        Assert.All(project.Builds.Skip(1), b => Assert.False(b.Trimmed));
        Assert.All(project.Builds.Skip(1), b => Assert.NotEmpty(b.Files));

        var store = new PackageProjectStore(_data);
        store.Save(project, When);
        var loaded = store.LoadAll().Projects.Single(p => p.Id == "trim");
        Assert.Equal([true, false, false, false], loaded.Builds.Select(b => b.Trimmed));
        Assert.Equal(oldest.Sha256, loaded.Builds[0].Sha256);
        Assert.Equal(4, loaded.LastBuildVersion);
        var text = File.ReadAllText(Path.Combine(_data, PackageProjectStore.FolderName, "trim.json"));
        Assert.Equal(1, text.Split("\"trimmed\"").Length - 1); // left out where false
    }

    // ---- Changed files ----

    [Fact]
    public void Changed_files_are_found_by_size_then_date_then_hash()
    {
        var project = SceneProject();
        Assert.Null(_service.Stage(project, Build(project)));
        _hashes = 0;
        Assert.Empty(_service.Changes(project, _vam));
        Assert.Equal(0, _hashes); // same size and date: not hashed

        // Same content, new date: hashed, unchanged.
        File.SetLastWriteTimeUtc(Full(Skin), DateTime.UtcNow.AddMinutes(5));
        // Same size, new content and date: hashed, changed.
        var morph = File.ReadAllBytes(Full(MorphData));
        morph[0] = 9;
        File.WriteAllBytes(Full(MorphData), morph);
        File.SetLastWriteTimeUtc(Full(MorphData), DateTime.UtcNow.AddMinutes(5));
        // Another size: changed without hashing.
        File.AppendAllText(Full(Morph), " ");
        // Added and removed.
        Write("Saves/scene/Alice/Second.json", "{}");
        project.Files.Remove(Skin);
        project.Files.Add("Custom/Atom/Person/Textures/Alice/other.png");
        Write("Custom/Atom/Person/Textures/Alice/other.png", [1]);
        _hashes = 0;

        var changes = _service.Changes(project, _vam);

        Assert.Equal(1, _hashes); // only the morph data: same size, new date (the skin is no longer included)
        Assert.Equal(
            [(MorphData, BuildChangeKinds.Changed), (Morph, BuildChangeKinds.Changed), ("Custom/Atom/Person/Textures/Alice/other.png", BuildChangeKinds.Added),
             ("Saves/scene/Alice/Second.json", BuildChangeKinds.Added), (Skin, BuildChangeKinds.Removed)],
            changes.Select(c => (c.Path, c.Kind)).OrderBy(c => c.Kind == BuildChangeKinds.Removed).ThenBy(c => c.Kind == BuildChangeKinds.Added).ThenBy(c => c.Path, StringComparer.Ordinal));
    }

    [Fact]
    public void A_date_only_change_is_not_a_change()
    {
        var project = SceneProject();
        Assert.Null(_service.Stage(project, Build(project)));
        File.SetLastWriteTimeUtc(Full(Skin), DateTime.UtcNow.AddMinutes(5));
        _hashes = 0;

        Assert.Empty(_service.Changes(project, _vam));
        Assert.Equal(1, _hashes);
    }

    // ---- Cleanup ----

    private (PackageProject Project, PackageBuildRecord Record, string Package) Installed()
    {
        var project = SceneProject();
        var outcome = Build(project);
        Assert.Null(_service.Stage(project, outcome));
        Assert.Equal(EntryRunStatus.Done, Assert.Single(_queue.Apply(allowWhileVamRunning: false).Entries).Status);
        return (project, outcome.Record!, Path.Combine(_addon, outcome.Record!.FileName));
    }

    [Fact]
    public void Cleanup_archives_only_files_inside_the_package_and_identical_to_it()
    {
        var (project, record, package) = Installed();
        // Not in the package: a file in the scene folder made after the build, and the .fav VaM leaves out.
        Write("Saves/scene/Alice/Later.json", "{}");
        // Changed since the build.
        File.WriteAllBytes(Full(MorphData), [7, 7, 7]);

        var plan = _service.PlanCleanup(project, record, package, _vam);

        Assert.Null(plan.Error);
        Assert.Equal(
            [(MorphData, LooseCleanupKinds.Different), (Morph, LooseCleanupKinds.Identical), (Skin, LooseCleanupKinds.Identical),
             (Thumb, LooseCleanupKinds.Identical), (Scene, LooseCleanupKinds.Rewritten)],
            plan.Items.Select(i => (i.Path, i.Kind)));
        var folder = Path.Combine(_archive, "Alice", "_loose", "Alice.Beach.1");
        Assert.Equal(Path.Combine(folder, "Custom", "Atom", "Person", "Textures", "Alice", "faceD.png"), plan.Items.Single(i => i.Path == Skin).Destination);

        // By default the scene (rewritten) stays loose, and it keeps what it needs: its thumbnail, and the skin it
        // names by plain path although the skin is identical. The morph stays with its changed .vmb.
        var selection = LooseCleanup.Choose(plan, includeRewritten: false);
        Assert.Empty(selection.Archive);
        Assert.Equal(Scene, selection.Kept.Single(k => k.Item.Path == Skin).UsedBy);
        Assert.Null(selection.Kept.Single(k => k.Item.Path == Thumb).UsedBy);
        Assert.Equal(0, _service.StageCleanup(plan, includeRewritten: false));
        Assert.Equal([Skin, Thumb, Scene], LooseCleanup.Select(plan, includeRewritten: true).Select(i => i.Path));

        Assert.Equal(3, _service.StageCleanup(plan, includeRewritten: true));
        var entry = _queue.Entries.Single(e => e.Steps[0].Source == Full(Skin));
        Assert.Equal(LooseCleanup.Action, entry.Action);
        Assert.Equal("Archive loose originals · Alice.Beach.1", entry.Group);
        Assert.Equal(0, _service.StageCleanup(plan, includeRewritten: true)); // queued already

        var skinBytes = File.ReadAllBytes(Full(Skin));
        Assert.All(_queue.Apply(allowWhileVamRunning: false).Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        Assert.False(File.Exists(Full(Skin)));
        Assert.Equal(skinBytes, File.ReadAllBytes(Path.Combine(folder, "Custom", "Atom", "Person", "Textures", "Alice", "faceD.png")));
        Assert.True(File.Exists(Full("Saves/scene/Alice/Later.json")));
        Assert.True(File.Exists(Full(Fav)));
        Assert.True(File.Exists(Full(MorphData)));
        Assert.True(File.Exists(Full(Morph)));
        Assert.False(File.Exists(Full(Scene)));
    }

    [Fact]
    public void Cleanup_keeps_what_a_loose_scene_that_stays_uses_even_with_rewritten_files_included()
    {
        var (project, record, package) = Installed();
        // The scene changed since the build: it stays loose whatever is ticked, and keeps the skin it names.
        Write(Scene, Lines(("faceDiffuseUrl", Skin), ("uid", Morph), ("note", "edited")));

        var plan = _service.PlanCleanup(project, record, package, _vam);
        var selection = LooseCleanup.Choose(plan, includeRewritten: true);

        Assert.Equal(LooseCleanupKinds.Different, plan.Items.Single(i => i.Path == Scene).Kind);
        Assert.DoesNotContain(selection.Archive, i => i.Path == Skin);
        Assert.Contains($"{Scene} stays loose and uses it.", selection.Kept.Single(k => k.Item.Path == Skin).Reason);
        Assert.DoesNotContain(selection.Archive, i => i.Path == Thumb); // goes with the scene
        Assert.Empty(selection.Archive); // the morph's .vmi is used by the scene too
    }

    [Fact]
    public void Cleanup_steps_carry_the_loose_files_hash_so_a_later_change_is_skipped()
    {
        var (project, record, package) = Installed();
        var plan = _service.PlanCleanup(project, record, package, _vam);
        _service.StageCleanup(plan, includeRewritten: true);

        var steps = _queue.Entries.SelectMany(e => e.Steps).ToList();
        Assert.All(steps, s => Assert.Equal(FileHash.Sha256(s.Source), s.ExpectedSha256));

        // Same size and date, other bytes: only the hash tells, and Apply leaves it alone.
        var skin = Full(Skin);
        var stamp = File.GetLastWriteTimeUtc(skin);
        var bytes = File.ReadAllBytes(skin);
        bytes[0] ^= 0xFF;
        File.WriteAllBytes(skin, bytes);
        File.SetLastWriteTimeUtc(skin, stamp);

        var report = _queue.Apply(allowWhileVamRunning: false);

        Assert.NotEqual(EntryRunStatus.Done, report.Entries.Single(e => e.Entry.Steps[0].Source == skin).Status);
        Assert.True(File.Exists(skin));
    }

    [Fact]
    public void Undoing_a_cleanup_copies_the_loose_files_back_from_the_archive()
    {
        var (project, record, package) = Installed();
        var plan = _service.PlanCleanup(project, record, package, _vam);
        _service.StageCleanup(plan, includeRewritten: true);
        var skinBytes = File.ReadAllBytes(Full(Skin));
        Assert.All(_queue.Apply(allowWhileVamRunning: false).Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        Assert.False(File.Exists(Full(Skin)));

        var run = ApplyHistory.From(_log.ReadAll().Entries)[0];
        var undo = new UndoPlanner(() => new QueueLocations(_addon, _archive, null)).Plan(run);
        Assert.True(UndoPlanner.Stage(_queue, undo) > 0);
        Assert.All(_queue.Apply(allowWhileVamRunning: false).Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));

        Assert.Equal(skinBytes, File.ReadAllBytes(Full(Skin)));
        Assert.True(File.Exists(Full(Scene)));
        Assert.True(File.Exists(Full(Thumb)));
        // The archive is append-only: its copies stay.
        Assert.True(File.Exists(Path.Combine(_archive, "Alice", "_loose", "Alice.Beach.1", "Custom", "Atom", "Person", "Textures", "Alice", "faceD.png")));
    }

    [Fact]
    public void Cleanup_with_rewritten_files_archives_the_scene_with_its_thumbnail()
    {
        var (project, record, package) = Installed();
        var plan = _service.PlanCleanup(project, record, package, _vam);

        Assert.Equal(5, _service.StageCleanup(plan, includeRewritten: true));
        var report = _queue.Apply(allowWhileVamRunning: false);

        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        Assert.False(File.Exists(Full(Scene)));
        Assert.False(File.Exists(Full(Thumb)));
        Assert.True(File.Exists(Full(Fav)));
        var archived = Path.Combine(_archive, "Alice", "_loose", "Alice.Beach.1", "Saves", "scene", "Alice", "Beach.json");
        Assert.Equal(record.Files.Single(f => f.Path == Scene).Sha256, FileHash.Sha256(archived));
        // The archived loose files aren't packages: the library scan doesn't list them.
        Assert.DoesNotContain(LibraryScanner.FindFiles(new ScanLocations(_addon, _archive, null)), f => f.Path.Contains("_loose"));
    }

    [Fact]
    public void Cleanup_never_overwrites_the_archive()
    {
        var (project, record, package) = Installed();
        var folder = Path.Combine(_archive, "Alice", "_loose", "Alice.Beach.1");
        // An identical copy already archived: the loose file is deleted against it. A different one: left alone.
        var skin = Path.Combine(folder, "Custom", "Atom", "Person", "Textures", "Alice", "faceD.png");
        Directory.CreateDirectory(Path.GetDirectoryName(skin)!);
        File.Copy(Full(Skin), skin);
        var morph = Path.Combine(folder, "Custom", "Atom", "Person", "Morphs", "female", "Alice", "Smile.vmi");
        Directory.CreateDirectory(Path.GetDirectoryName(morph)!);
        File.WriteAllText(morph, "different");

        var plan = _service.PlanCleanup(project, record, package, _vam);

        Assert.True(plan.Items.Single(i => i.Path == Skin).AlreadyArchived);
        Assert.Equal(LooseCleanupKinds.Blocked, plan.Items.Single(i => i.Path == Morph).Kind);
        // With the scene archived too, nothing that stays loose names the skin.
        _service.StageCleanup(plan, includeRewritten: true);
        var steps = _queue.Entries.SelectMany(e => e.Steps).ToList();
        Assert.Equal(PendingStepKind.Delete, steps.Single(s => s.Source == Full(Skin)).Kind);
        Assert.DoesNotContain(steps, s => s.Source == Full(Morph));

        _queue.Apply(allowWhileVamRunning: false);
        Assert.False(File.Exists(Full(Skin)));
        Assert.True(File.Exists(skin));
        Assert.Equal("different", File.ReadAllText(morph));
        Assert.True(File.Exists(Full(Morph)));
    }

    [Fact]
    public void Cleanup_needs_an_archive_folder()
    {
        var (project, record, package) = Installed();
        var service = new PackageBuildService(_data, _queue, () => new BuildLocations(_addon, null));

        Assert.Contains("archive folder", service.PlanCleanup(project, record, package, _vam).Error);
    }

    // ---- Data ----

    [Fact]
    public void A_project_saved_before_builds_loads_with_no_builds_and_a_build_record_survives_a_restart()
    {
        var folder = Path.Combine(_data, PackageProjectStore.FolderName);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "old.json"), """
            {
              "schemaVersion": 1,
              "id": "old",
              "creator": "Alice",
              "packageName": "Beach",
              "license": "FC",
              "folders": [ "Saves/scene/Alice" ],
              "files": [],
              "excluded": [],
              "lastBuildVersion": null,
              "lastBuilt": null,
              "created": "2026-11-01T10:00:00+01:00",
              "modified": "2026-11-01T10:00:00+01:00"
            }
            """);
        var store = new PackageProjectStore(_data);

        var old = Assert.Single(store.LoadAll().Projects);
        Assert.Empty(old.Builds);
        Assert.Null(old.LastBuild);

        var project = SceneProject();
        project.Id = "built";
        Assert.Null(_service.Stage(project, Build(project)));
        store.Save(project, When);
        var loaded = store.LoadAll().Projects.Single(p => p.Id == "built");

        var build = Assert.Single(loaded.Builds);
        Assert.Equal(1, build.Version);
        Assert.Equal(project.LastBuild!.MetaJson, build.MetaJson);
        Assert.Equal(project.LastBuild.Sha256, build.Sha256);
        Assert.Equal(project.LastBuild.Files.Select(f => (f.Path, f.Size, f.ModifiedUtc, f.Sha256, f.PackagedSha256)),
            build.Files.Select(f => (f.Path, f.Size, f.ModifiedUtc, f.Sha256, f.PackagedSha256)));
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
