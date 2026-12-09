using System.IO.Compression;
using System.Text.Json.Nodes;
using VarManager.Core.Archive;
using VarManager.Core.Debloat;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.Security;
using VarManager.Core.Settings;
using VarManager.Core.Strip;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Strip;

/// <summary>U1-5: stripping flagged code from packages, through the queue, logged and restorable.</summary>
public class CodeStripTests : IDisposable
{
    private const string Folder = "Custom/Scripts/Synth/Tool";
    private const string Risky = "using UnityEngine;\npublic class Main : MVRScript { public override void Init() {\nApplication.OpenURL(\"x\");\n} }\n";

    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;
    private readonly UserStore _user;

    public CodeStripTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
        _user = new UserStore(_data);
        _user.Load();
    }

    public void Dispose() => _temp.Dispose();

    private PendingQueue Queue() =>
        new(_data,
            new LoggingFileOps(new FileOps(() => new FileOpsLocations(_addon, _archive), new NotRunning(), new NoBin()), new ActionLog(_data)),
            new NotRunning(),
            () => new QueueLocations(_addon, _archive, null));

    private async Task<PackageIndex> Index()
    {
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, _archive, null));
        return service.Current;
    }

    private static string Scene(params string[] plugins)
    {
        var storables = new JsonArray();
        var pluginManager = new JsonObject { ["id"] = "PluginManager", ["plugins"] = new JsonObject() };
        for (var i = 0; i < plugins.Length; i++)
            ((JsonObject)pluginManager["plugins"]!)[$"plugin#{i}"] = plugins[i];
        storables.Add(pluginManager);
        var atoms = new JsonArray { new JsonObject { ["id"] = "Person", ["type"] = "Person", ["storables"] = storables } };
        return new JsonObject { ["atoms"] = atoms }.ToJsonString();
    }

    /// <summary>
    /// A plugin package: a two-part plugin (a flagged Main.cs and a clean Ui.cs in Tool.cslist), a
    /// separate clean plugin, a scene and a preset that load the list.
    /// </summary>
    private string Tool(int version = 1, string? folder = null) => new VarBuilder("Synth", "Tool", version)
        .AddFile($"{Folder}/Main.cs", Risky)
        .AddFile($"{Folder}/Ui.cs", VarBuilder.HarmlessPlugin)
        .AddFile($"{Folder}/Tool.cslist", "Main.cs\r\nUi.cs\r\n")
        .AddFile("Custom/Scripts/Synth/Other.cs", VarBuilder.HarmlessPlugin)
        .AddFile("Saves/scene/Demo.json", Scene($"SELF:/{Folder}/Tool.cslist"))
        .AddFile("Custom/Atom/Person/Plugins/Synth/Tool.vap", Scene($"SELF:/{Folder}/Tool.cslist"))
        .AddFile("Saves/scene/Plain.json", Scene("SELF:/Custom/Scripts/Synth/Other.cs"))
        .Build(folder ?? _addon);

    private string Scenes() => new VarBuilder("Synth", "Scenes", 1)
        .DependsOn("Synth.Tool.latest")
        .AddFile("Saves/scene/Uses tool.json", Scene($"Synth.Tool.latest:/{Folder}/Tool.cslist"))
        .AddFile("Saves/scene/Other.json", Scene("Synth.Tool.latest:/Custom/Scripts/Synth/Other.cs"))
        .Build(_addon);

    private async Task<CodeStripPlan> Plan(string path)
    {
        var index = await Index();
        var record = index.ByPath(path)!;
        return new CodeStripPlanner().Plan(record, index, _archive, _user.ActiveStrip(record.FullName));
    }

    private async Task<QueueRunReport> StripCode(string path)
    {
        var plan = await Plan(path);
        Assert.True(plan.CanStage, plan.Problem);
        var queue = Queue();
        Assert.True(CodeStripPlanner.Stage(queue, plan));
        var report = queue.Apply(allowWhileVamRunning: false);
        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        StripLog.Update(report, _user);
        return report;
    }

    [Fact]
    public void The_flagged_file_goes_with_its_script_list_and_the_list_s_other_parts_but_not_other_plugins()
    {
        var path = Tool(folder: _temp.Path);
        using var zip = ZipFile.OpenRead(path);
        var report = SecurityScanner.Scan(zip);
        Assert.Equal(SecurityVerdict.Suspicious, report.Verdict);

        var files = CodeStripAnalyzer.FilesToRemove(zip, report);

        Assert.Equal([$"{Folder}/Main.cs", $"{Folder}/Tool.cslist", $"{Folder}/Ui.cs"], files);
    }

    [Fact]
    public void A_part_another_kept_list_names_stays()
    {
        var path = new VarBuilder("Synth", "Shared", 1)
            .AddFile("Custom/Scripts/Synth/A/Main.cs", Risky)
            .AddFile("Custom/Scripts/Synth/Common.cs", VarBuilder.HarmlessPlugin)
            .AddFile("Custom/Scripts/Synth/A/A.cslist", "Main.cs\n../Common.cs\n")
            .AddFile("Custom/Scripts/Synth/B/B.cslist", "SELF:/Custom/Scripts/Synth/Common.cs\n")
            .Build(_temp.Path);
        using var zip = ZipFile.OpenRead(path);

        var files = CodeStripAnalyzer.FilesToRemove(zip, SecurityScanner.Scan(zip));

        Assert.Equal(["Custom/Scripts/Synth/A/A.cslist", "Custom/Scripts/Synth/A/Main.cs"], files);
    }

    [Fact]
    public void Script_list_lines_resolve_against_the_list_s_folder()
    {
        var files = CodeStripAnalyzer.ListedFiles("Custom/Scripts/X/Y/List.cslist", "A.cs\n  ./Sub/B.cs \n../C.cs\nSELF:/Custom/D.cs\nOther.Pkg.1:/E.cs\n// note\n\n../../../../../F.cs\n");

        Assert.Equal(["Custom/Scripts/X/Y/A.cs", "Custom/Scripts/X/Y/Sub/B.cs", "Custom/Scripts/X/C.cs", "Custom/D.cs"], files);
    }

    [Fact]
    public async Task Dry_run_lists_every_file_that_would_go_and_the_scenes_and_presets_that_load_it()
    {
        var tool = Tool();
        Scenes();
        var plan = await Plan(tool);
        Assert.True(plan.CanStage, plan.Problem);
        Assert.Equal(["Saves/scene/Demo.json", "Synth.Scenes.1: Saves/scene/Uses tool.json"], plan.Scenes.Order());
        Assert.Equal(["Custom/Atom/Person/Plugins/Synth/Tool.vap"], plan.Presets);
        var queue = Queue();
        CodeStripPlanner.Stage(queue, plan);
        var before = File.ReadAllBytes(tool);

        var report = queue.DryRun();

        Assert.Equal(before, File.ReadAllBytes(tool));
        var repack = report.Entries.Single().Steps.Last();
        var details = repack.Details!;
        Assert.StartsWith("Would remove 3 files", details[0]);
        var cslist = Assert.Single(details, d => d.Contains("Tool.cslist"));
        Assert.Contains("used by", cslist);
        Assert.Contains("Saves/scene/Demo.json", cslist);
        Assert.Contains("Synth.Scenes.1: Saves/scene/Uses tool.json", cslist);
        Assert.Contains("Custom/Atom/Person/Plugins/Synth/Tool.vap", cslist);
        Assert.Contains(details, d => d.EndsWith($"{Folder}/Main.cs"));
        Assert.Contains(details, d => d.EndsWith($"{Folder}/Ui.cs"));
        Assert.DoesNotContain(details, d => d.Contains("Other.cs"));
    }

    [Fact]
    public async Task A_warning_names_the_scenes_that_may_stop_working()
    {
        var tool = Tool();
        Scenes();

        var plan = await Plan(tool);

        var scenes = Assert.Single(plan.Warnings, w => w.Contains("may stop working"));
        Assert.Contains("Saves/scene/Demo.json", scenes);
        Assert.Contains("Synth.Scenes.1: Saves/scene/Uses tool.json", scenes);
        Assert.DoesNotContain("Plain.json", scenes);
        Assert.DoesNotContain("Other.json", scenes);
        var queue = Queue();
        CodeStripPlanner.Stage(queue, plan);
        Assert.Equal(plan.Warnings, queue.Entries.Single().Warnings);
    }

    [Fact]
    public async Task The_original_is_archived_first_and_the_package_rescans_clean()
    {
        var tool = Tool();
        var original = FileHash.Sha256(tool);

        var report = await StripCode(tool);

        Assert.Equal([PendingStepKind.Copy, PendingStepKind.Repack], report.Entries.Single().Entry.Steps.Select(s => s.Kind));
        var archived = Path.Combine(_archive, "Synth", "Synth.Tool.1.var");
        Assert.Equal(original, FileHash.Sha256(archived));
        Assert.Equal(Path.GetFileName(tool), Path.GetFileName(Assert.Single(Directory.GetFiles(_addon, "*.var"))));

        using (var zip = ZipFile.OpenRead(tool))
        {
            Assert.Null(zip.GetEntry($"{Folder}/Main.cs"));
            Assert.Null(zip.GetEntry($"{Folder}/Tool.cslist"));
            Assert.NotNull(zip.GetEntry("Custom/Scripts/Synth/Other.cs"));
            Assert.NotNull(zip.GetEntry("Saves/scene/Demo.json"));
            using var reader = new StreamReader(zip.GetEntry("meta.json")!.Open());
            var meta = JsonNode.Parse(reader.ReadToEnd())!;
            var content = meta["contentList"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
            Assert.DoesNotContain($"{Folder}/Main.cs", content);
            Assert.Contains("Custom/Scripts/Synth/Other.cs", content);
        }

        var index = await Index();
        var record = index.ByPath(tool)!;
        Assert.Equal(SecurityVerdict.Clean, record.Security!.Verdict);
        Assert.Equal(ArchiveState.Stripped, StripLog.Status(record, index, _user).State);
        Assert.Equal(original, FileHash.Sha256(archived));
    }

    [Fact]
    public async Task A_package_whose_only_code_was_flagged_rescans_without_plugins()
    {
        var path = new VarBuilder("Synth", "Lone", 1).AddPlugin("Main", Risky).AddScene("Hi").Build(_addon);

        await StripCode(path);

        Assert.Equal(SecurityVerdict.NoPlugins, (await Index()).ByPath(path)!.Security!.Verdict);
    }

    [Fact]
    public async Task The_strip_is_logged_with_the_removed_files_and_both_hashes()
    {
        var tool = Tool();
        var original = FileHash.Sha256(tool);

        await StripCode(tool);

        var log = Assert.Single(_user.Strips("Synth.Tool"));
        Assert.True(log.IsActive);
        Assert.Empty(log.Dependencies);
        Assert.Equal([$"{Folder}/Main.cs", $"{Folder}/Tool.cslist", $"{Folder}/Ui.cs"], log.CodeFiles);
        Assert.Equal(original, log.OriginalSha256);
        Assert.Equal(FileHash.Sha256(tool), log.StrippedSha256);
        Assert.Null(StripLog.RedoFor((await Index()).ByPath(tool)!, _user));
    }

    [Fact]
    public async Task Restore_puts_the_exact_original_back_and_marks_the_log()
    {
        var tool = Tool();
        var original = File.ReadAllBytes(tool);
        await StripCode(tool);
        var log = _user.ActiveStrip("Synth.Tool.1")!;
        var index = await Index();
        var queue = Queue();

        DebloatPlanner.StageRestore(queue, index.ByPath(tool)!, log.ArchiveCopy);
        var report = queue.Apply(allowWhileVamRunning: false);
        StripLog.Update(report, _user);

        Assert.Equal(original, File.ReadAllBytes(tool));
        Assert.Null(_user.ActiveStrip("Synth.Tool.1"));
        Assert.NotNull(Assert.Single(_user.Strips("Synth.Tool")).RestoredAt);
        Assert.Equal(SecurityVerdict.Suspicious, (await Index()).ByPath(tool)!.Security!.Verdict);
    }

    [Fact]
    public async Task Stripping_code_from_a_dependency_stripped_package_reuses_its_original_and_adds_to_the_record()
    {
        var tool = new VarBuilder("Synth", "Tool", 1).DependsOn("Missing.Skin.1").AddPlugin("Main", Risky).AddScene("Hi").Build(_addon);
        var original = FileHash.Sha256(tool);
        var index = await Index();
        var record = index.ByPath(tool)!;
        IReadOnlyList<StripCandidate> candidates;
        using (var zip = ZipFile.OpenRead(tool))
            candidates = StripAnalyzer.Analyze(zip, _ => true);
        var queue = Queue();
        StripPlanner.Stage(queue, new StripPlanner().Plan(record, candidates, ["Missing.Skin.1"], index, _archive, new StripSettings()));
        StripLog.Update(queue.Apply(allowWhileVamRunning: false), _user);

        var report = await StripCode(tool);

        Assert.Equal([PendingStepKind.Repack], report.Entries.Single().Entry.Steps.Select(s => s.Kind));
        Assert.Single(Directory.GetFiles(_archive, "*.var", SearchOption.AllDirectories));
        var log = Assert.Single(_user.Strips("Synth.Tool"));
        Assert.Equal("Missing.Skin.1", Assert.Single(log.Dependencies).Name);
        Assert.Equal(["Custom/Scripts/Synth/Main.cs"], log.CodeFiles);
        Assert.Equal(original, log.OriginalSha256);
        Assert.Equal(FileHash.Sha256(tool), log.StrippedSha256);
    }

    [Fact]
    public async Task Packages_with_nothing_flagged_or_not_installed_are_refused()
    {
        var clean = new VarBuilder("Synth", "Clean", 1).AddPlugin("Hello", VarBuilder.HarmlessPlugin).Build(_addon);
        var archived = Tool(folder: Directory.CreateDirectory(Path.Combine(_archive, "Synth")).FullName);

        Assert.Equal("The security scan flagged nothing in it.", (await Plan(clean)).Problem);
        Assert.Equal("Only readable, installed packages can be stripped.", (await Plan(archived)).Problem);
    }

    [Fact]
    public async Task Bulk_stages_one_group_and_skips_what_is_queued_already()
    {
        var one = Tool();
        var two = new VarBuilder("Synth", "Lone", 1).AddPlugin("Main", Risky).Build(_addon);
        var index = await Index();
        var planner = new CodeStripPlanner();
        var plans = new[] { one, two }.Select(p => planner.Plan(index.ByPath(p)!, index, _archive)).ToList();
        var queue = Queue();

        var staged = CodeStripPlanner.StageAll(queue, plans);

        Assert.Equal(2, staged);
        Assert.All(queue.Entries, e => Assert.Equal(CodeStripPlanner.Group(2), e.Group));
        Assert.Equal(0, CodeStripPlanner.StageAll(queue, plans));
        Assert.StartsWith("Staged 2 packages to strip flagged code (4 files)", CodeStripPlanner.Notice(plans, staged));
    }

    [Fact]
    public async Task The_code_files_survive_saving_and_loading_user_json()
    {
        var tool = Tool();
        await StripCode(tool);

        var again = new UserStore(_data);
        again.Load();

        Assert.Equal(3, again.ActiveStrip("Synth.Tool.1")!.CodeFiles!.Count);
    }

    [Fact]
    public async Task Enabling_a_code_stripped_package_after_Disable_warns_and_offers_the_strip_again()
    {
        var tool = Tool();
        await StripCode(tool);
        var index = await Index();
        var queue = Queue();
        DisablePlanner.Stage(queue, new DisablePlanner(stripped: r => _user.ActiveStrip(r.FullName)).Plan([index.ByPath(tool)!], _archive, index));
        var report = queue.Apply(allowWhileVamRunning: false);
        DisabledRecords.Update(report, _user, _addon);
        StripLog.Update(report, _user);
        Assert.True(Assert.Single(_user.Strips("Synth.Tool")).EndedByDisable);

        index = await Index();
        var archived = index.ByFullName("Synth.Tool.1").Single();
        var warning = StripLog.EnableWarning(archived, _user);
        Assert.NotNull(warning);
        Assert.Contains("flagged code included", warning);
        var enable = Queue();
        EnablePlanner.Stage(enable, EnablePlanner.Plan([archived], _addon, index, _user.Disabled), warning: r => StripLog.EnableWarning(r, _user));
        Assert.Equal([warning], enable.Entries.Single().Warnings);
        enable.Apply(allowWhileVamRunning: false);

        index = await Index();
        var offer = StripLog.RedoFor(index.ByPath(tool)!, _user);
        Assert.NotNull(offer);
        Assert.True(offer.Code);
        Assert.Empty(offer.Dependencies);
        Assert.Equal("its flagged plugin code", offer.What);
        Assert.Contains(StripLog.RedoOffers(index, _user), o => o.Code);
    }

    [Fact]
    public async Task A_new_version_with_flagged_code_again_is_offered_the_code_strip_and_a_clean_one_is_not()
    {
        await StripCode(Tool(1));
        var two = Tool(2);
        var clean = new VarBuilder("Synth", "Tool", 3).AddPlugin("Hello", VarBuilder.HarmlessPlugin).Build(_addon);

        var index = await Index();

        Assert.True(StripLog.RedoFor(index.ByPath(two)!, _user)!.Code);
        Assert.Null(StripLog.RedoFor(index.ByPath(clean)!, _user));
    }

    [Fact]
    public async Task Redoing_dependencies_and_code_together_is_one_repack_logged_with_both()
    {
        var one = new VarBuilder("Synth", "Tool", 1).DependsOn("Missing.Skin.1").AddPlugin("Main", Risky).Build(_addon);
        var index = await Index();
        IReadOnlyList<StripCandidate> candidates;
        using (var zip = ZipFile.OpenRead(one))
            candidates = StripAnalyzer.Analyze(zip, _ => true);
        var queue = Queue();
        StripPlanner.Stage(queue, new StripPlanner().Plan(index.ByPath(one)!, candidates, ["Missing.Skin.1"], index, _archive, new StripSettings()));
        StripLog.Update(queue.Apply(allowWhileVamRunning: false), _user);
        await StripCode(one);
        var two = new VarBuilder("Synth", "Tool", 2).DependsOn("Missing.Skin.1").AddPlugin("Main", Risky).Build(_addon);
        index = await Index();
        var offer = StripLog.RedoFor(index.ByPath(two)!, _user)!;
        Assert.Equal("Missing.Skin.1 and its flagged plugin code", offer.What);
        using (var zip = ZipFile.OpenRead(two))
            candidates = StripAnalyzer.Analyze(zip, _ => true);
        var deps = new StripPlanner().Plan(offer.Package, candidates, offer.Dependencies, index, _archive, new StripSettings());
        var code = new CodeStripPlanner().Plan(offer.Package, index, _archive);
        var redo = Queue();

        Assert.True(StripPlanner.Stage(redo, CodeStripPlanner.Combine(deps, code)));
        var report = redo.Apply(allowWhileVamRunning: false);
        StripLog.Update(report, _user);

        Assert.All(report.Entries, e => Assert.Equal(EntryRunStatus.Done, e.Status));
        var log = _user.ActiveStrip("Synth.Tool.2")!;
        Assert.Equal("Missing.Skin.1", Assert.Single(log.Dependencies).Name);
        Assert.Equal(["Custom/Scripts/Synth/Main.cs"], log.CodeFiles);
        Assert.Equal(SecurityVerdict.NoPlugins, (await Index()).ByPath(two)!.Security!.Verdict);
    }

    [Theory]
    [InlineData(@"C:\VaM\Saves\scene\Mine.json", true)]
    [InlineData("Saves/scene/Demo.json", true)]
    [InlineData("Other.Pkg.2: Saves/scene/Demo.json", true)]
    [InlineData(@"C:\VaM\Custom\Atom\Person\Plugins\Mine.vap", false)]
    [InlineData(@"C:\VaM\Saves\scene\Mine.jpg", false)]
    public void A_use_is_a_scene_by_its_folder_whatever_the_slashes(string where, bool scene) =>
        Assert.Equal(scene, new CodeUse("Custom/Scripts/A.cs", where).IsScene);

    [Fact]
    public void Unknown_fields_on_a_strip_record_survive_loading_and_saving()
    {
        Directory.CreateDirectory(_data);
        File.WriteAllText(Path.Combine(_data, "user.json"), """
            {
              "schemaVersion": 1,
              "packages": {},
              "strips": {
                "Synth.Tool": [
                  {
                    "fullName": "Synth.Tool.1",
                    "strippedAt": "2026-12-08T10:00:00+01:00",
                    "dependencies": [],
                    "codeFiles": [ "Custom/Scripts/Synth/Main.cs" ],
                    "originalSha256": "aa",
                    "strippedSha256": "bb",
                    "archiveCopy": "D:\\Archive\\Synth\\Synth.Tool.1.var",
                    "restoredAt": null,
                    "endedByDisable": false,
                    "isActive": true,
                    "fromAFutureVersion": { "keep": [ 1, 2 ] }
                  }
                ]
              }
            }
            """);
        var user = new UserStore(_data);
        user.Load();

        user.MarkStripsRestored(["Synth.Tool.1"], DateTimeOffset.Now); // any change saves the file
        var again = new UserStore(_data);
        again.Load();

        var record = Assert.Single(again.Strips("Synth.Tool"));
        Assert.NotNull(record.RestoredAt);
        var kept = record.Extra!["fromAFutureVersion"];
        Assert.Equal([1, 2], kept.GetProperty("keep").EnumerateArray().Select(e => e.GetInt32()));
        Assert.False(record.Extra.ContainsKey("isActive"));
        Assert.Contains("fromAFutureVersion", File.ReadAllText(Path.Combine(_data, "user.json")));
    }

    [Fact]
    public async Task Your_own_scenes_and_presets_that_load_a_removed_file_are_named()
    {
        var tool = Tool();
        var vam = Path.GetDirectoryName(_addon)!;
        var mine = Path.Combine(vam, "Saves", "scene", "Mine.json");
        Directory.CreateDirectory(Path.GetDirectoryName(mine)!);
        File.WriteAllText(mine, Scene($"Synth.Tool.latest:/{Folder}/Tool.cslist"));
        var unrelated = Path.Combine(vam, "Saves", "scene", "Other.json");
        File.WriteAllText(unrelated, Scene("Synth.Tool.latest:/Custom/Scripts/Synth/Other.cs"));
        var own = new[]
        {
            new VarManager.Core.OwnContent.OwnContentFile { Path = mine, References = ["Synth.Tool.latest"] },
            new VarManager.Core.OwnContent.OwnContentFile { Path = unrelated, References = ["Synth.Tool.latest"] },
            new VarManager.Core.OwnContent.OwnContentFile { Path = Path.Combine(vam, "gone.json"), References = ["Synth.Tool.latest"] },
        };
        var index = await Index();
        var record = index.ByPath(tool)!;

        var plan = new CodeStripPlanner().Plan(record, index, _archive, null, files => CodeStripAnalyzer.UsesElsewhere(record, index, own, vam, files));

        Assert.Contains("Saves/scene/Mine.json", plan.Scenes);
        Assert.DoesNotContain("Saves/scene/Other.json", plan.Scenes);
        Assert.Contains(plan.Warnings, w => w.Contains("Saves/scene/Mine.json"));
    }

    [Fact]
    public async Task A_redo_whose_code_part_can_t_be_staged_strips_the_dependencies_and_says_why_not_the_code()
    {
        var two = new VarBuilder("Synth", "Tool", 2).DependsOn("Missing.Skin.1").AddPlugin("Hello", VarBuilder.HarmlessPlugin).Build(_addon);
        var index = await Index();
        var record = index.ByPath(two)!;
        IReadOnlyList<StripCandidate> candidates;
        using (var zip = ZipFile.OpenRead(two))
            candidates = StripAnalyzer.Analyze(zip, _ => true);
        var deps = new StripPlanner().Plan(record, candidates, ["Missing.Skin.1"], index, _archive, new StripSettings());
        var code = new CodeStripPlanner().Plan(record, index, _archive);
        Assert.False(code.CanStage);

        var combined = CodeStripPlanner.Combine(deps, code);

        Assert.True(combined.CanStage);
        Assert.Empty(combined.Spec!.RemoveEntries);
        var skipped = CodeStripPlanner.SkippedCode(code);
        Assert.Equal("The flagged plugin code of Synth.Tool.2 wasn't stripped: The security scan flagged nothing in it. Only the dependencies are.", skipped);
        Assert.Contains(skipped, combined.Warnings);
        Assert.Equal($"Staged 1 strip to redo · {skipped}", CodeStripPlanner.RedoNotice(1, [], [skipped]));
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
