using System.IO.Compression;
using System.Text.Json.Nodes;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.Strip;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Strip;

/// <summary>D11-2: what a package uses of each dependency, the strip settings, and stripping through the queue.</summary>
public class DependencyStripTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;
    private readonly ActionLog _log;

    public DependencyStripTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
        _log = new ActionLog(_data);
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

    /// <summary>
    /// A look whose dependencies cover every case: a missing texture pack the character uses, an
    /// installed hair whose nested base the preset uses, a plugin, a scene environment, and one
    /// nothing uses.
    /// </summary>
    private string Look()
    {
        new VarBuilder("Gale", "Bob", 3).AddHair("Bob").Build(_addon);
        var envScene = new JsonObject
        {
            ["atoms"] = new JsonArray(
                new JsonObject { ["id"] = "Room", ["type"] = "CustomUnityAsset", ["storables"] = new JsonArray(new JsonObject { ["assetUrl"] = "Scene.Env.1:/Custom/Assets/room.assetbundle" }) }),
        };
        return new VarBuilder("Kestrel", "Hana", 1)
            .DependsOn("Missing.Skin.1")
            .DependsOn("Gale.Bob.3", "Gale.Base.1")
            .DependsOn("Plug.In.2")
            .DependsOn("Scene.Env.1")
            .DependsOn("Nobody.Uses.4")
            .AddScene("Hana", 1, "Missing.Skin.1:/Custom/Atom/Person/Textures/skin_D.jpg", "Plug.In.2:/Custom/Scripts/Plug/Pose.cs")
            .AddAppearancePreset("Hana", "Gale.Base.1:/Custom/Hair/Female/Gale/Base/Base.vam")
            .AddFile("Saves/scene/Room.json", envScene.ToJsonString())
            .Build(_addon);
    }

    private static IReadOnlyList<StripCandidate> Analyze(string path, PackageIndex index)
    {
        var graph = new DependencyGraph(index);
        using var zip = ZipFile.OpenRead(path);
        return StripAnalyzer.Analyze(zip, r => graph.Resolve(r) is null);
    }

    [Fact]
    public async Task Each_dependency_says_whether_it_is_missing_and_who_uses_it()
    {
        var look = Look();
        var candidates = Analyze(look, await Index());

        Assert.Equal(["Missing.Skin.1", "Gale.Bob.3", "Plug.In.2", "Scene.Env.1", "Nobody.Uses.4"], candidates.Select(c => c.Name));
        var skin = candidates[0];
        Assert.True(skin.Missing);
        Assert.True(skin.UsedByCharacter);
        Assert.Equal("Saves/scene/Hana.json", Assert.Single(skin.Uses).Entry);

        var hair = candidates[1];
        Assert.False(hair.Missing);
        Assert.Equal(["Gale.Base.1"], hair.Nested);
        Assert.Equal(1, hair.MissingNested);
        Assert.Equal(StripUseKind.Character, Assert.Single(hair.Uses).Kind);

        Assert.True(candidates[2].OnlyPlugins);
        Assert.Equal(StripUseKind.Scene, Assert.Single(candidates[3].Uses).Kind);
        Assert.False(candidates[4].Used);
    }

    [Fact]
    public async Task Missing_ones_are_ticked_except_plugins_while_you_keep_those()
    {
        var look = Look();
        var candidates = Analyze(look, await Index());

        var keep = new StripSettings();
        Assert.Equal(["Missing.Skin.1", "Scene.Env.1", "Nobody.Uses.4"], candidates.Where(c => StripRules.TickedByDefault(c, keep)).Select(c => c.Name));
        Assert.True(StripRules.KeptAsPlugin(candidates[2], keep));

        var dontKeep = new StripSettings { KeepPluginDependencies = false };
        Assert.Contains("Plug.In.2", candidates.Where(c => StripRules.TickedByDefault(c, dontKeep)).Select(c => c.Name));
    }

    [Theory]
    [InlineData(StripUsePolicy.WarnIfCharacter, new[] { "Missing.Skin.1" }, false)]
    [InlineData(StripUsePolicy.Warn, new[] { "Missing.Skin.1", "Plug.In.2", "Scene.Env.1" }, false)]
    [InlineData(StripUsePolicy.Block, new[] { "Missing.Skin.1", "Plug.In.2", "Scene.Env.1" }, true)]
    [InlineData(StripUsePolicy.SayNothing, new string[0], false)]
    public async Task The_setting_decides_what_a_used_dependency_warns_about(StripUsePolicy policy, string[] warned, bool blocked)
    {
        var look = Look();
        var candidates = Analyze(look, await Index());
        var ticked = candidates.Where(c => c.Name != "Gale.Bob.3");

        var (warnings, isBlocked) = StripRules.Check(ticked, new StripSettings { WhenUsed = policy });

        Assert.Equal(warned, warnings.Select(w => w.Split(' ')[0]));
        Assert.Equal(blocked, isBlocked);
        if (policy == StripUsePolicy.WarnIfCharacter)
            Assert.Equal("Missing.Skin.1 is used by the character (1 file: Missing.Skin.1:/Custom/Atom/Person/Textures/skin_D.jpg). Those parts load without it.", warnings[0]);
    }

    [Fact]
    public async Task Block_refuses_to_plan_a_strip_the_package_uses()
    {
        var look = Look();
        var index = await Index();
        var candidates = Analyze(look, index);

        var plan = new StripPlanner().Plan(index.ByPath(look)!, candidates, ["Missing.Skin.1"], index, _archive, new StripSettings { WhenUsed = StripUsePolicy.Block });

        Assert.False(plan.CanStage);
        Assert.Contains("block", plan.Problem);
    }

    [Fact]
    public async Task Stripping_keeps_the_name_archives_the_original_and_a_rescan_no_longer_reports_them_missing()
    {
        var look = Look();
        var original = File.ReadAllBytes(look);
        var index = await Index();
        Assert.Contains("Missing.Skin.1", new DependencyGraph(index).MissingDependencies(index.ByPath(look)!));
        var candidates = Analyze(look, index);

        var plan = new StripPlanner().Plan(index.ByPath(look)!, candidates, ["Missing.Skin.1", "gale.bob.3"], index, _archive, new StripSettings());
        Assert.True(plan.CanStage, plan.Problem);
        Assert.DoesNotContain("Missing.Skin.1", plan.NewMeta);
        Assert.DoesNotContain("Gale.Base.1", plan.NewMeta);
        Assert.Contains("Plug.In.2", plan.NewMeta);
        var queue = Queue();
        Assert.True(StripPlanner.Stage(queue, plan));
        Assert.False(StripPlanner.Stage(queue, plan));

        var entry = Assert.Single(queue.Entries);
        Assert.Equal("Strip 2 dependencies from Kestrel.Hana.1", entry.Title);
        Assert.Equal([PendingStepKind.Copy, PendingStepKind.Repack], entry.Steps.Select(s => s.Kind));
        Assert.Equal("strip dependencies Missing.Skin.1, gale.bob.3", entry.Steps[1].Repack!.Describe());
        Assert.Contains(entry.Warnings, w => w.StartsWith("Missing.Skin.1 is used by the character"));

        var dry = queue.DryRun();
        Assert.Contains("Would strip Missing.Skin.1, Gale.Bob.3 from meta.json's dependencies", dry.Entries.Single().Steps.Last().Message);
        Assert.Equal(original, File.ReadAllBytes(look));

        var report = queue.Apply(allowWhileVamRunning: false);

        Assert.Equal(EntryRunStatus.Done, report.Entries.Single().Status);
        Assert.True(File.Exists(look));
        Assert.Equal(original, File.ReadAllBytes(Path.Combine(_archive, "Kestrel", "Kestrel.Hana.1.var")));
        var rescanned = await Index();
        var record = rescanned.ByPath(look)!;
        Assert.Equal(["Plug.In.2", "Scene.Env.1", "Nobody.Uses.4"], record.Dependencies);
        Assert.DoesNotContain("Missing.Skin.1", new DependencyGraph(rescanned).MissingDependencies(record));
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
