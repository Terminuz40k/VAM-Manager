using System.Diagnostics;
using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Fixtures;
using Xunit.Abstractions;

namespace VarManager.Core.Tests.Index;

/// <summary>D18-6: who uses each package, counted once per index load the way the dependency graph resolves.</summary>
public class DependentsIndexTests : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages\";
    private const string Archive = @"D:\Archive\";
    private const string Keep = @"D:\Keep\";
    private const string Inbox = @"D:\Inbox\";

    private readonly TempDirectory _temp = new();
    private readonly ITestOutputHelper _output;

    public DependentsIndexTests(ITestOutputHelper output) => _output = output;

    public void Dispose() => _temp.Dispose();

    /// <summary>In these tests a look is a package with an appearance preset and no scene.</summary>
    private static bool IsLook(IndexRecord record) => record.Content is { AppearancePresets: > 0, Scenes.Count: 0 };

    private async Task<PackageIndex> Scan(string addon, string archive, string keep)
    {
        var service = new LibraryService(new IndexStore(_temp.Combine("VarManagerData")));
        await service.RefreshAsync(new ScanLocations(addon, archive, null, keep));
        return service.Current;
    }

    [Fact]
    public async Task A_clothing_package_used_by_14_looks_and_scenes_shows_14_each_listed()
    {
        var addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        var archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        var keep = Directory.CreateDirectory(_temp.Combine("Keep")).FullName;
        new VarBuilder("Weaver", "Dress", 2).AddClothing("Dress").Build(addon);
        new VarBuilder("Weaver", "Dress", 3).AddClothing("Dress").Build(addon);
        string[] forms = ["Weaver.Dress.latest", "Weaver.Dress.min2", "Weaver.Dress.3"];
        var expected = new List<string>();
        for (var i = 0; i < 8; i++)
        {
            var look = new VarBuilder("Kestrel", $"Look{i:00}", 1).AddAppearancePreset($"Look{i:00}").DependsOn(forms[i % 3]);
            look.Build(addon);
            expected.Add(look.FullName);
        }
        for (var i = 0; i < 6; i++)
        {
            var scene = new VarBuilder("Velvet", $"Scene{i:00}", 1).AddScene($"Scene{i:00}", 2).DependsOn(forms[i % 3]);
            scene.Build(addon);
            expected.Add(scene.FullName);
        }
        // Not users: a package that needs nothing, and one that needs a version nothing has.
        new VarBuilder("Other", "Plain", 1).AddHair("Bob").Build(addon);
        new VarBuilder("Other", "TooNew", 1).AddScene("TooNew").DependsOn("Weaver.Dress.min4").Build(addon);
        var index = await Scan(addon, archive, keep);

        var dependents = new DependentsIndex(index, isLook: IsLook);

        var dress = index.ByFullName("Weaver.Dress.3").Single();
        Assert.Equal(14, dependents.Count(dress, includeStored: false));
        var listed = dependents.For(dress, includeStored: false);
        Assert.Equal(expected.Order(StringComparer.OrdinalIgnoreCase), listed.Select(d => d.Name).Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(Enumerable.Repeat(DependentKind.Look, 8).Concat(Enumerable.Repeat(DependentKind.Scene, 6)), listed.Select(d => d.Kind));
        // Every form resolves to the newest installed version, so the older one is used by nothing.
        Assert.Equal(0, dependents.Count(index.ByFullName("Weaver.Dress.2").Single(), includeStored: false));
    }

    [Fact]
    public async Task Counts_update_after_a_refresh()
    {
        var addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        var archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        var keep = Directory.CreateDirectory(_temp.Combine("Keep")).FullName;
        new VarBuilder("Weaver", "Dress", 1).AddClothing("Dress").Build(addon);
        new VarBuilder("Kestrel", "Hana", 1).AddAppearancePreset("Hana").DependsOn("Weaver.Dress.latest").Build(addon);
        var before = await Scan(addon, archive, keep);
        Assert.Equal(1, new DependentsIndex(before).Count(before.ByFullName("Weaver.Dress.1").Single(), false));

        new VarBuilder("Kestrel", "Mira", 1).AddAppearancePreset("Mira").DependsOn("Weaver.Dress.1").Build(addon);
        var after = await Scan(addon, archive, keep);

        Assert.Equal(2, new DependentsIndex(after).Count(after.ByFullName("Weaver.Dress.1").Single(), false));
    }

    [Theory]
    [InlineData("Base.B.latest", "Base.B.3")]
    [InlineData("Base.B.min2", "Base.B.3")]
    [InlineData("base.b.MIN2", "Base.B.3")]
    [InlineData("Base.B.2", "Base.B.2")]
    [InlineData("Base.B.1", null)]
    [InlineData("Base.B.min4", null)]
    public void References_count_against_the_package_the_graph_resolves(string reference, string? usedVersion)
    {
        var index = new PackageIndex(
        [
            Rec(Addon, "Base.B.2"),
            Rec(Addon, "Base.B.3"),
            Rec(Addon, "User.U.1", deps: [reference]),
        ]);
        var graph = new DependencyGraph(index);
        var dependents = new DependentsIndex(index, graph);

        foreach (var target in new[] { "Base.B.2", "Base.B.3" })
        {
            var record = index.ByFullName(target).Single();
            var expected = target == usedVersion ? 1 : 0;
            Assert.Equal(expected, dependents.Count(record, includeStored: false));
            // The same answer as the graph's own used-by.
            Assert.Equal(graph.UsedBy(record).Count, dependents.Count(record, includeStored: false));
        }
    }

    [Fact]
    public void Users_split_into_looks_scenes_other_packages_and_own_content()
    {
        var index = new PackageIndex(
        [
            Rec(Addon, "Hair.H.1"),
            Rec(Addon, "Look.L.1", deps: ["Hair.H.latest"], content: new IndexContent { AppearancePresets = 1 }),
            Rec(Addon, "Scene.S.1", deps: ["Hair.H.1", "Hair.H.min1"], content: new IndexContent { Scenes = [new IndexScene("Saves/scene/a.json", 2)] }),
            Rec(Addon, "Bundle.B.1", deps: ["Hair.H.1"]),
            Rec(Addon, "Self.S.1", deps: ["Self.S.latest"]),
        ]);
        var own = new OwnContentIndex(
        [
            new OwnContentFile { Path = @"C:\VaM\Saves\scene\Evening.json", References = ["Hair.H.latest", "Hair.H.1"] },
            new OwnContentFile { Path = @"C:\VaM\Saves\scene\Other.json", References = ["Nothing.N.1"] },
        ]);

        var dependents = new DependentsIndex(index, own: own, isLook: IsLook);

        var listed = dependents.For(index.ByFullName("Hair.H.1").Single(), includeStored: false);
        Assert.Equal(
            [(DependentKind.Look, "Look.L.1"), (DependentKind.Scene, "Scene.S.1"), (DependentKind.Package, "Bundle.B.1"), (DependentKind.OwnContent, "Evening.json")],
            listed.Select(d => (d.Kind, d.Name)));
        Assert.Equal(@"C:\VaM\Saves\scene\Evening.json", listed[3].File);
        Assert.Equal(4, dependents.Count(index.ByFullName("Hair.H.1").Single(), false));
        // A package that names itself doesn't use itself.
        Assert.Equal(0, dependents.Count(index.ByFullName("Self.S.1").Single(), false));
    }

    [Fact]
    public void The_switch_adds_users_in_the_archive_and_Keep_folder_and_counts_stored_targets()
    {
        var index = new PackageIndex(
        [
            Rec(Addon, "Hair.H.1"),
            Rec(Addon, "Look.Installed.1", deps: ["Hair.H.latest"]),
            Rec(Archive, "Look.Archived.1", deps: ["Hair.H.1"]),
            Rec(Keep, "Look.Kept.1", deps: ["Hair.H.min1"]),
            // The kept look's archive copy is the same package: it counts once.
            Rec(Archive, "Look.Kept.1", deps: ["Hair.H.min1"]),
            // A hair only in the archive, used by an installed look and by an archived one.
            Rec(Archive, "Hair.Old.2"),
            Rec(Addon, "Look.NeedsOld.1", deps: ["Hair.Old.latest"]),
            Rec(Archive, "Look.AlsoOld.1", deps: ["Hair.Old.2"]),
        ]);

        var dependents = new DependentsIndex(index);

        var hair = index.ByFullName("Hair.H.1").Single();
        Assert.Equal(["Look.Installed.1"], dependents.For(hair, false).Select(d => d.Name));
        Assert.Equal(["Look.Archived.1", "Look.Installed.1", "Look.Kept.1"], dependents.For(hair, true).Select(d => d.Name));
        var kept = dependents.For(hair, true).Single(d => d.Name == "Look.Kept.1");
        Assert.Equal(PackageLocation.Keep, kept.Package!.Location);
        Assert.Equal(PackageLocation.Archive, dependents.For(hair, true).Single(d => d.Name == "Look.Archived.1").Package!.Location);

        var old = index.ByFullName("Hair.Old.2").Single();
        Assert.Equal(0, dependents.Count(old, false));
        Assert.Equal(2, dependents.Count(old, true));
    }

    [Fact]
    public void Own_content_references_count_in_every_form()
    {
        var saves = Directory.CreateDirectory(_temp.Combine("VaM", "Saves", "scene")).FullName;
        File.WriteAllText(Path.Combine(saves, "Latest.json"), """{ "atoms": [ { "id": "Person", "storables": [ { "id": "x", "url": "Weaver.Dress.latest:/Custom/Clothing/Female/Weaver/Dress/Dress.vam" } ] } ] }""");
        File.WriteAllText(Path.Combine(saves, "Min.json"), """{ "atoms": [ { "id": "Person", "storables": [ { "id": "x", "url": "Weaver.Dress.min2:/Custom/a.vam" } ] } ] }""");
        File.WriteAllText(Path.Combine(saves, "Exact.json"), """{ "atoms": [ { "id": "Person", "storables": [ { "id": "x", "url": "Weaver.Dress.2:/Custom/a.vam" } ] } ] }""");
        var own = OwnContentScanner.Refresh(new OwnContentIndex(), [_temp.Combine("VaM", "Saves")]);
        var index = new PackageIndex([Rec(Addon, "Weaver.Dress.2"), Rec(Addon, "Weaver.Dress.3")]);

        var dependents = new DependentsIndex(index, own: own);

        Assert.Equal(["Latest.json", "Min.json"], dependents.For(index.ByFullName("Weaver.Dress.3").Single(), false).Select(d => d.Name));
        Assert.Equal(["Exact.json"], dependents.For(index.ByFullName("Weaver.Dress.2").Single(), false).Select(d => d.Name));
    }

    [Fact]
    public void The_switch_leaves_out_the_inbox_and_archived_re_uploads()
    {
        var index = new PackageIndex(
        [
            Rec(Addon, "Hair.H.1"),
            Rec(Archive, "Look.Archived.1", deps: ["Hair.H.1"]),
            Rec(Inbox, "Look.Arriving.1", deps: ["Hair.H.latest"]),
            Rec(Archive + @"Look\_reuploads\2026-01-02\", "Look.Reupload.1", deps: ["Hair.H.1"]),
        ]);
        Assert.True(index.ByFullName("Look.Reupload.1").Single().IsReupload);

        var dependents = new DependentsIndex(index);

        Assert.Equal(["Look.Archived.1"], dependents.For(index.ByFullName("Hair.H.1").Single(), true).Select(d => d.Name));
    }

    [Fact]
    public void A_package_installed_and_archived_counts_once_as_the_installed_copy()
    {
        var index = new PackageIndex(
        [
            Rec(Addon, "Hair.H.1"),
            // The archive copy sorts first by path; the installed copy is still the one listed.
            Rec(Archive, "Look.Both.1", deps: ["Hair.H.1"]),
            Rec(Addon, "Look.Both.1", deps: ["Hair.H.1"]),
            Rec(Keep, "Look.Both.1", deps: ["Hair.H.1"]),
        ]);

        var dependents = new DependentsIndex(index);

        var user = Assert.Single(dependents.For(index.ByFullName("Hair.H.1").Single(), true));
        Assert.Equal(PackageLocation.AddonPackages, user.Package!.Location);
        Assert.Equal(1, dependents.Count(index.ByFullName("Hair.H.1").Single(), true));
    }

    [Fact]
    public void A_readable_stored_copy_stands_in_for_an_unreadable_installed_one()
    {
        var index = new PackageIndex(
        [
            Rec(Addon, "Hair.H.1"),
            Rec(Addon, "Look.Broken.1") with { Unreadable = true },
            Rec(Archive, "Look.Broken.1", deps: ["Hair.H.1"]),
        ]);

        var dependents = new DependentsIndex(index);

        Assert.Equal(0, dependents.Count(index.ByFullName("Hair.H.1").Single(), false));
        var user = Assert.Single(dependents.For(index.ByFullName("Hair.H.1").Single(), true));
        Assert.Equal(PackageLocation.Archive, user.Package!.Location);
    }

    [Fact]
    public void Ten_thousand_packages_count_in_one_pass()
    {
        var records = new List<IndexRecord>();
        for (var i = 0; i < 2000; i++)
            records.Add(Rec(Addon, $"Asset.A{i}.1"));
        for (var i = 0; i < 8000; i++)
            records.Add(Rec(Addon, $"Look.L{i}.1", deps: [$"Asset.A{i % 2000}.latest", $"Asset.A{(i * 7) % 2000}.min1", $"Asset.A{(i * 13) % 2000}.1"]));
        var index = new PackageIndex(records);
        var graph = new DependencyGraph(index);

        var watch = Stopwatch.StartNew();
        var dependents = new DependentsIndex(index, graph);
        var total = records.Sum(r => dependents.Count(r, includeStored: false));
        var installedMs = watch.ElapsedMilliseconds;
        watch.Restart();
        var stored = records.Sum(r => dependents.Count(r, includeStored: true));
        _output.WriteLine($"10,000 packages: installed counts {installedMs} ms, with archived and kept {watch.ElapsedMilliseconds} ms");

        Assert.True(total > 8000);
        Assert.Equal(total, stored);
    }

    private static IndexRecord Rec(string folder, string fullName, string[]? deps = null, IndexContent? content = null)
    {
        var parts = fullName.Split('.');
        return new IndexRecord
        {
            Path = $"{folder}{fullName}.var",
            Location = folder == Addon ? PackageLocation.AddonPackages
                : folder == Keep ? PackageLocation.Keep
                : folder == Inbox ? PackageLocation.Inbox
                : PackageLocation.Archive,
            FullName = fullName,
            Creator = parts[0],
            Package = parts[1],
            Version = int.Parse(parts[2]),
            Dependencies = deps ?? [],
            AllDependencies = deps ?? [],
            Content = content,
        };
    }
}
