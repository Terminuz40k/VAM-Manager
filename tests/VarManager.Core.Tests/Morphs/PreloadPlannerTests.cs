using System.IO.Compression;
using System.Text.Json.Nodes;
using VarManager.Core.Debloat;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Morphs;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.Strip;
using VarManager.Core.Undo;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Morphs;

/// <summary>D18-3: turning preload morphs off or on in a package's meta.json, through the queue, archive first, logged and undoable.</summary>
public sealed class PreloadPlannerTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;
    private readonly ActionLog _log;
    private readonly UserStore _user;

    public PreloadPlannerTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
        _log = new ActionLog(_data);
        _user = new UserStore(_data);
        _user.Load();
    }

    public void Dispose() => _temp.Dispose();

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new NoBin()), _log),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, null));

    private async Task<PackageIndex> Index()
    {
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, _archive, null));
        return service.Current;
    }

    /// <summary>A morph pack with a scene, preload morphs on or off (or not set).</summary>
    private string Faces(bool? preload = true, string? folder = null)
    {
        var builder = new VarBuilder("Lark", "Faces", 1)
            .AddFile("Custom/Atom/Person/Morphs/female/Lark/Brow.vmi", "{\"id\":\"Brow\",\"displayName\":\"Brow\"}")
            .AddFile("Custom/Atom/Person/Morphs/female/Lark/Brow.vmb", new byte[4096])
            .AddScene("Demo");
        if (preload is { } on)
            builder.WithPreloadMorphs(on);
        return builder.Build(folder ?? _addon);
    }

    private async Task<PreloadPlan> Plan(string path, bool turnOn)
    {
        var index = await Index();
        var record = index.ByPath(path)!;
        return new PreloadPlanner().Plan(record, index, _archive, turnOn, _user.ActiveStrip(record.FullName));
    }

    private QueueRunReport Apply(PreloadPlan plan)
    {
        Assert.True(plan.CanStage, plan.Problem);
        var queue = Queue();
        Assert.True(PreloadPlanner.Stage(queue, plan));
        Assert.All(queue.DryRun().Entries, e => Assert.Equal(EntryRunStatus.WouldRun, e.Status));
        var report = queue.Apply(allowWhileVamRunning: false);
        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        StripLog.Update(report, _user);
        return report;
    }

    private static JsonObject Meta(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        using var reader = new StreamReader(zip.GetEntry("meta.json")!.Open());
        return JsonNode.Parse(reader.ReadToEnd())!.AsObject();
    }

    private static Dictionary<string, (long, uint)> EntriesButMeta(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.Where(e => e.FullName != "meta.json").ToDictionary(e => e.FullName, e => (e.Length, e.Crc32));
    }

    private static List<string> EntryOrder(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.Select(e => e.FullName).ToList();
    }

    [Fact]
    public async Task Turning_off_archives_the_original_first_then_sets_the_flag_and_keeps_everything_else()
    {
        var package = Faces(preload: true);
        var original = File.ReadAllBytes(package);
        var before = Meta(package);

        var plan = await Plan(package, turnOn: false);

        Assert.True(plan.NeedsArchiveCopy);
        Assert.False(plan.RestoresOriginal);
        var queue = Queue();
        Assert.True(PreloadPlanner.Stage(queue, plan));
        var entry = Assert.Single(queue.Entries);
        Assert.Equal(PreloadPlanner.Action, entry.Action);
        Assert.Equal("Turn preload morphs off in Lark.Faces.1", entry.Title);
        Assert.Equal([PendingStepKind.Copy, PendingStepKind.Repack], entry.Steps.Select(s => s.Kind));
        Assert.Equal("false", entry.Steps[1].Repack!.PreloadMorphs);
        Assert.Contains("would turn preload morphs off in meta.json", Assert.Single(queue.DryRun().Entries).Steps.Last().Message, StringComparison.OrdinalIgnoreCase);

        var report = queue.Apply(allowWhileVamRunning: false);
        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        StripLog.Update(report, _user);

        // The archive holds the original, byte for byte.
        Assert.Equal(original, File.ReadAllBytes(plan.ArchiveCopy!));
        // The flag is "false", VaM style; every other field keeps its value and place.
        var after = Meta(package);
        Assert.Equal("false", after["customOptions"]!["preloadMorphs"]!.GetValue<string>());
        Assert.Equal(before.Select(p => p.Key), after.Select(p => p.Key));
        after["customOptions"]!["preloadMorphs"] = "true";
        Assert.True(JsonNode.DeepEquals(before, after));
        // Every other entry is byte-identical and in the same order.
        Assert.Equal(EntriesButMeta(plan.ArchiveCopy!), EntriesButMeta(package));
        Assert.Equal(EntryOrder(plan.ArchiveCopy!), EntryOrder(package));
        // Logged like a strip: the archive copy is the original.
        var strip = _user.ActiveStrip("Lark.Faces.1")!;
        Assert.Equal("false", strip.PreloadMorphs);
        Assert.Empty(strip.Dependencies);
        Assert.Null(strip.CodeFiles);
        Assert.Equal(plan.ArchiveCopy, strip.ArchiveCopy);
        Assert.Equal(FileHash.Sha256(plan.ArchiveCopy!), strip.OriginalSha256);
        Assert.Equal(FileHash.Sha256(package), strip.StrippedSha256);
    }

    [Fact]
    public async Task Turning_it_back_on_puts_the_archive_original_back()
    {
        var package = Faces(preload: true);
        var original = File.ReadAllBytes(package);
        Apply(await Plan(package, turnOn: false));

        var plan = await Plan(package, turnOn: true);

        Assert.True(plan.RestoresOriginal);
        Assert.False(plan.NeedsArchiveCopy);
        var report = Apply(plan);
        Assert.Equal(PendingStepKind.RestoreOriginal, Assert.Single(Assert.Single(report.Entries).Entry.Steps).Kind);
        Assert.Equal(original, File.ReadAllBytes(package));
        Assert.Null(_user.ActiveStrip("Lark.Faces.1"));
        Assert.Single(Directory.GetFiles(_archive, "*.var", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Turning_on_a_package_without_the_flag_writes_true_and_off_again_restores_it()
    {
        var package = Faces(preload: null);
        var original = File.ReadAllBytes(package);

        var on = await Plan(package, turnOn: true);
        Apply(on);

        Assert.Equal("true", Meta(package)["customOptions"]!["preloadMorphs"]!.GetValue<string>());
        Assert.Equal("true", Meta(package)["customOptions"]!["disableMorphPreload"]!.GetValue<string>());
        var off = await Plan(package, turnOn: false);
        Assert.True(off.RestoresOriginal);
        Apply(off);
        Assert.Equal(original, File.ReadAllBytes(package));
    }

    [Fact]
    public async Task A_second_change_of_a_package_changed_otherwise_too_repacks_from_the_logged_original_without_archiving_it()
    {
        var package = Faces(preload: true);
        var first = await Plan(package, turnOn: false);
        Apply(first);
        // The same version was also changed another way (a code strip): it isn't a preload change only any more.
        _user.RecordStrip(new StripRecord { FullName = "Lark.Faces.1", CodeFiles = ["Custom/Scripts/x.cs"], StrippedSha256 = FileHash.Sha256(package) });

        var plan = await Plan(package, turnOn: true);

        Assert.False(plan.RestoresOriginal);
        Assert.False(plan.NeedsArchiveCopy);
        Assert.Equal(first.ArchiveCopy, plan.ArchiveCopy);
        Assert.NotNull(plan.Spec!.ChangedFrom);
        Apply(plan);
        Assert.Equal("true", Meta(package)["customOptions"]!["preloadMorphs"]!.GetValue<string>());
        Assert.Single(Directory.GetFiles(_archive, "*.var", SearchOption.AllDirectories));
        var strip = _user.ActiveStrip("Lark.Faces.1")!;
        Assert.Equal("true", strip.PreloadMorphs);
        Assert.Equal(FileHash.Sha256(package), strip.StrippedSha256);
    }

    [Fact]
    public async Task The_original_is_only_put_back_while_the_file_is_still_the_logged_change()
    {
        var package = Faces(preload: true);
        Apply(await Plan(package, turnOn: false));
        var index = await Index();
        var record = index.ByPath(package)!;
        // The file's SHA-256 isn't the one the strip log has: not Var Manager's logged change any more.
        var planner = new PreloadPlanner(path => string.Equals(path, package, StringComparison.OrdinalIgnoreCase) ? "0000" : FileHash.Sha256(path));

        var plan = planner.Plan(record, index, _archive, turnOn: true, _user.ActiveStrip(record.FullName));

        Assert.False(plan.RestoresOriginal);
        Assert.NotNull(plan.Spec!.ChangedFrom);
        Assert.Equal(_user.ActiveStrip("Lark.Faces.1")!.StrippedSha256, plan.Spec.ChangedFrom!.ChangedSha256);
    }

    [Fact]
    public async Task A_meta_json_with_a_key_twice_is_refused_with_a_reason()
    {
        var package = new VarBuilder("Lark", "Faces", 1)
            .WithRawMeta("{ \"creatorName\" : \"Lark\", \"packageName\" : \"Faces\", \"customOptions\" : { \"preloadMorphs\" : \"true\" }, \"packageName\" : \"Faces\" }")
            .AddFile("Custom/Atom/Person/Morphs/female/Lark/Brow.vmi", "{}")
            .Build(_addon);

        var plan = await Plan(package, turnOn: false);

        Assert.False(plan.CanStage);
        Assert.StartsWith("Its meta.json can't be changed", plan.Problem);
    }

    [Fact]
    public async Task A_preload_change_does_not_hide_the_redo_of_an_earlier_strip()
    {
        var v3 = new VarBuilder("Lark", "Faces", 3).DependsOn("Missing.Skin.1").WithPreloadMorphs(true).Build(_addon);
        _user.RecordStrip(new StripRecord
        {
            FullName = "Lark.Faces.1",
            StrippedAt = DateTimeOffset.Now.AddDays(-2),
            Dependencies = [new StrippedDependency { Name = "Missing.Skin.1" }],
            OriginalSha256 = "aa",
            StrippedSha256 = "bb",
        });
        _user.RecordStrip(new StripRecord { FullName = "Lark.Faces.2", StrippedAt = DateTimeOffset.Now.AddDays(-1), PreloadMorphs = "false", OriginalSha256 = "cc", StrippedSha256 = "dd" });
        var record = (await Index()).ByPath(v3)!;

        var offer = StripLog.RedoFor(record, _user);
        Assert.NotNull(offer);
        Assert.Equal("Lark.Faces.1", offer.From.FullName);

        // A preload change on this very version doesn't hide it either.
        _user.RecordStrip(new StripRecord { FullName = "Lark.Faces.3", PreloadMorphs = "false", OriginalSha256 = "ee", StrippedSha256 = "ff" });
        Assert.NotNull(StripLog.RedoFor(record, _user));
    }

    [Fact]
    public async Task A_preload_change_only_shows_as_changed_in_the_archive_status()
    {
        var package = Faces(preload: true);
        Apply(await Plan(package, turnOn: false));
        var index = await Index();

        var status = StripLog.Status(index.ByPath(package)!, index, _user);

        Assert.Equal(ArchiveState.Stripped, status.State);
        Assert.True(status.ChangedOnly);
        _user.RecordStrip(new StripRecord { FullName = "Lark.Faces.1", Dependencies = [new StrippedDependency { Name = "Missing.Skin.1" }], StrippedSha256 = FileHash.Sha256(package) });
        Assert.False(StripLog.Status(index.ByPath(package)!, index, _user).ChangedOnly);
    }

    [Fact]
    public async Task Undo_of_the_Apply_restores_the_original_bytes()
    {
        var package = Faces(preload: true);
        var original = File.ReadAllBytes(package);
        Apply(await Plan(package, turnOn: false));
        Assert.NotEqual(original, File.ReadAllBytes(package));

        var undo = new UndoPlanner(() => new QueueLocations(_addon, _archive, null)).Plan(ApplyHistory.From(_log.ReadAll().Entries)[0]);

        Assert.Equal(PendingStepKind.RestoreOriginal, Assert.Single(Assert.Single(undo.Entries).Steps).Kind);
        var queue = Queue();
        Assert.Equal(1, UndoPlanner.Stage(queue, undo));
        var report = queue.Apply(allowWhileVamRunning: false);
        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        StripLog.Update(report, _user);
        Assert.Equal(original, File.ReadAllBytes(package));
        Assert.Null(_user.ActiveStrip("Lark.Faces.1"));
    }

    [Fact]
    public async Task An_archive_package_is_refused()
    {
        var archived = Faces(preload: true, folder: Directory.CreateDirectory(Path.Combine(_archive, "Lark")).FullName);

        var plan = await Plan(archived, turnOn: false);

        Assert.False(plan.CanStage);
        Assert.Contains("archive", plan.Problem);
        Assert.False(PreloadPlanner.Stage(Queue(), plan));
    }

    [Fact]
    public async Task Already_off_is_refused_and_a_package_with_a_queued_change_is_not_staged_again()
    {
        var off = Faces(preload: false);
        Assert.Equal("Preload morphs is off already.", (await Plan(off, turnOn: false)).Problem);

        File.Delete(off);
        var on = Faces(preload: true);
        var plan = await Plan(on, turnOn: false);
        var queue = Queue();
        Assert.Equal(1, PreloadPlanner.StageAll(queue, [plan]));
        Assert.Equal(0, PreloadPlanner.StageAll(queue, [plan]));
        Assert.Equal("It is in the Pending queue already", PreloadPlanner.Notice([plan], 0));
        Assert.Single(queue.Entries);
    }

    [Fact]
    public async Task Several_packages_stage_as_one_group_with_a_notice()
    {
        var a = Faces(preload: true);
        var b = new VarBuilder("Lark", "Bodies", 1).AddFile("Custom/Atom/Person/Morphs/female/Lark/Hip.vmi", "{}").WithPreloadMorphs(true).Build(_addon);
        var index = await Index();
        var planner = new PreloadPlanner();
        var plans = new[] { a, b }.Select(p => planner.Plan(index.ByPath(p)!, index, _archive, false)).ToList();
        var queue = Queue();

        var staged = PreloadPlanner.StageAll(queue, plans);

        Assert.Equal(2, staged);
        Assert.All(queue.Entries, e => Assert.Equal("Turn preload morphs off · 2 packages", e.Group));
        Assert.StartsWith("Staged 2 packages to turn preload morphs off.", PreloadPlanner.Notice(plans, staged));
    }

    [Fact]
    public void SetPreloadMorphs_keeps_field_order_replaces_the_key_as_spelled_and_adds_customOptions_last_when_missing()
    {
        var existing = ReferenceRewriter.SetPreloadMorphs("{\"a\":\"1\",\"customOptions\":{\"PreloadMorphs\":\"true\",\"x\":\"y\"},\"z\":[1,2]}", "false");
        var node = JsonNode.Parse(existing)!.AsObject();
        Assert.Equal(["a", "customOptions", "z"], node.Select(p => p.Key));
        Assert.Equal(["PreloadMorphs", "x"], node["customOptions"]!.AsObject().Select(p => p.Key));
        Assert.Equal("false", node["customOptions"]!["PreloadMorphs"]!.GetValue<string>());

        var missing = JsonNode.Parse(ReferenceRewriter.SetPreloadMorphs("﻿{\"a\":\"1\", /* c */ \"b\":\"2\",}", "true"))!.AsObject();
        Assert.Equal(["a", "b", "customOptions"], missing.Select(p => p.Key));
        Assert.Equal("true", missing["customOptions"]!["preloadMorphs"]!.GetValue<string>());

        Assert.Throws<System.Text.Json.JsonException>(() => ReferenceRewriter.SetPreloadMorphs("{\"customOptions\":\"no\"}", "false"));
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException("Nothing should be recycled.");
    }
}
