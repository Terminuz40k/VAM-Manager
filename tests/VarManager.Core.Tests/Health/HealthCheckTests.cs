using System.Text;
using System.Text.Json.Nodes;
using VarManager.Core.Cleanup;
using VarManager.Core.Debloat;
using VarManager.Core.Health;
using VarManager.Core.Index;
using VarManager.Core.Morphs;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Health;

/// <summary>D18-5: the health check gathers what the other features find, grouped by type, with the fix each one owns.</summary>
public class HealthCheckTests : IDisposable
{
    private static readonly DateTimeOffset RanAt = new(2026, 12, 10, 14, 0, 0, TimeSpan.FromHours(1));

    private const string Risky = "using UnityEngine;\npublic class P : MVRScript { public override void Init() {\nApplication.OpenURL(\"x\");\n} }\n";

    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _archive;
    private readonly string _data;

    public HealthCheckTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private static byte[] Shape(string seed) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(seed, 200)));

    private static VarBuilder Morph(VarBuilder builder, string folder, string file, string name, byte[] shape) => builder
        .AddFile($"Custom/Atom/Person/Morphs/female/{folder}/{file}.vmi", new JsonObject { ["id"] = file, ["displayName"] = name }.ToJsonString())
        .AddFile($"Custom/Atom/Person/Morphs/female/{folder}/{file}.vmb", shape);

    /// <summary>
    /// One of each problem: an old version, a missing dependency the archive has and one nobody has,
    /// a duplicate, an unreadable package, flagged plugin code, a morph bundled twice and a preloading pack.
    /// </summary>
    private async Task<PackageIndex> Library()
    {
        new VarBuilder("Gale", "Bob", 1).AddHair("Bob").Build(_addon);
        new VarBuilder("Gale", "Bob", 2).AddHair("Bob").Build(_addon);
        new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana")
            .DependsOn("Velvet.Noor.2")
            .DependsOn("Moss.Gone.latest")
            .Build(_addon);
        new VarBuilder("Velvet", "Noor", 2).AddClothing("Noor").Build(Directory.CreateDirectory(Path.Combine(_archive, "Velvet")).FullName);
        new VarBuilder("Lark", "Dup", 1).AddTexture("Dup").Build(_addon);
        new VarBuilder("Lark", "Dup", 1).AddTexture("Dup").Build(Directory.CreateDirectory(Path.Combine(_addon, "Sorted")).FullName);
        new VarBuilder("Broken", "Zip", 1).AsBrokenZip().Build(_addon);
        new VarBuilder("Synth", "Risky", 1).AddPlugin("P", Risky).Build(_addon);
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Shapes", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Lark", "Faces", 1).WithPreloadMorphs(true), "Lark", "Brow", "Brow", Shape("brow")).Build(_addon);
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, _archive, null));
        return service.Current;
    }

    private DuplicateMorphReport Morphs(PackageIndex index) =>
        new DuplicateMorphFinder(new MorphScanner(), new AssetHashCache(_data)).Find(index, r => r.Package == "Hana");

    private static HealthReport Gather(PackageIndex index, DuplicateMorphReport? morphs = null, IReadOnlySet<string>? ignored = null,
        Func<IndexRecord, int>? bundled = null, Func<IndexRecord, bool>? accepted = null, Func<IndexRecord, string?>? note = null) =>
        HealthCheck.Gather(new HealthInputs
        {
            Index = index,
            IsLook = r => r.Package == "Hana",
            BundledOriginals = bundled,
            BundleAccepted = accepted,
            Note = note,
            Morphs = morphs,
            Ignored = ignored ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        }, RanAt);

    private static HealthProblem Single(HealthReport report, string type) => Assert.Single(report.Group(type)!.Shown);

    [Fact]
    public async Task Every_problem_type_is_gathered_in_its_own_group_with_the_fix_its_feature_owns()
    {
        var index = await Library();

        var report = Gather(index, Morphs(index),
            bundled: r => r.Package == "Hana" ? 2 : 0,
            note: r => r.PackageId == "Gale.Bob" ? "Check the hair physics\nsecond line" : null);

        Assert.Equal(RanAt, report.RanAt);
        Assert.Equal(HealthProblemTypes.All, report.Groups.Select(g => g.Type));

        var missing = report.Group(HealthProblemTypes.MissingDependency)!.Shown.ToDictionary(p => p.Title);
        Assert.Equal(HealthFixKinds.Restore, missing["Velvet.Noor.2"].FixKind);
        Assert.Equal("Velvet.Noor.2", Assert.Single(missing["Velvet.Noor.2"].FixTargets).FullName);
        Assert.Equal(PackageLocation.Archive, missing["Velvet.Noor.2"].FixTargets[0].Location);
        Assert.Equal(HealthFixKinds.StripDependency, missing["Moss.Gone.latest"].FixKind);
        Assert.IsType<MissingDependency>(missing["Moss.Gone.latest"].Subject);
        Assert.Equal("Kestrel.Hana.1", Assert.Single(missing["Moss.Gone.latest"].Packages).FullName);

        var unreadable = Single(report, HealthProblemTypes.Unreadable);
        Assert.Equal("Broken.Zip.1", unreadable.Title);
        Assert.Equal(HealthFixKinds.MoveToBeDeleted, unreadable.FixKind);
        Assert.Equal("unreadable|AddonPackages/Broken.Zip.1", unreadable.Key);
        Assert.True(unreadable.Size > 0);

        var duplicate = Single(report, HealthProblemTypes.Duplicate);
        Assert.Equal("Lark.Dup.1", duplicate.Title);
        Assert.Equal(HealthFixKinds.RemoveDuplicates, duplicate.FixKind);
        var group = Assert.IsType<DuplicateGroup>(duplicate.Subject);
        Assert.Contains("Sorted", group.Keep!.Path);

        var old = Single(report, HealthProblemTypes.OldVersion);
        Assert.Equal("Gale.Bob.1", old.Title);
        Assert.Equal(HealthFixKinds.Disable, old.FixKind);

        var security = Single(report, HealthProblemTypes.Security);
        Assert.Equal("Synth.Risky.1", security.Title);
        Assert.Equal(HealthFixKinds.StripCode, security.FixKind);
        Assert.Contains("P.cs", security.Detail);

        var bloat = Single(report, HealthProblemTypes.Bloat);
        Assert.Equal("Kestrel.Hana.1", bloat.Title);
        Assert.Equal("Bundles 2 items whose original package is installed", bloat.Detail);
        Assert.Equal(HealthFixKinds.Debloat, bloat.FixKind);

        var morph = Single(report, HealthProblemTypes.DuplicateMorph);
        Assert.Equal("Thin Neck", morph.Title);
        Assert.Equal("duplicate-morph|female/Thin Neck|800", morph.Key);
        Assert.StartsWith("female · 800 bytes · 2 copies in 2 packages", morph.Detail);
        Assert.Equal(HealthFixKinds.Debloat, morph.FixKind);
        Assert.Single(morph.FixTargets);
        Assert.Equal(2, morph.Packages.Count);

        var preload = Single(report, HealthProblemTypes.PreloadMorphs);
        Assert.Equal("Lark.Faces.1", preload.Title);
        Assert.False(preload.CanFix);

        var note = Single(report, HealthProblemTypes.Note);
        Assert.Equal("Gale.Bob.2", note.Title);
        Assert.Equal("Check the hair physics", note.Detail);
        Assert.Equal("note|Gale.Bob", note.Key);
    }

    [Fact]
    public async Task The_per_package_check_gathers_only_the_cheap_types_and_names_the_packages_they_are_about()
    {
        var index = await Library();

        var report = HealthCheck.Gather(new HealthInputs { Index = index }, RanAt, HealthProblemTypes.PerPackage);
        Assert.Equal([HealthProblemTypes.MissingDependency, HealthProblemTypes.Unreadable, HealthProblemTypes.Duplicate, HealthProblemTypes.Security],
            report.Groups.Select(g => g.Type));

        var paths = HealthCheck.PackagesNeedingReview(new HealthInputs { Index = index, Graph = new DependencyGraph(index) });
        var names = index.Records.Where(r => paths.ContainsKey(r.Path)).Select(r => r.FullName ?? Path.GetFileName(r.Path)).Order().ToList();
        // Hana needs two missing packages; both Dup copies; the broken zip; the flagged plugin. Old versions, morphs and notes aren't counted.
        Assert.Equal(["Broken.Zip.1", "Kestrel.Hana.1", "Lark.Dup.1", "Lark.Dup.1", "Synth.Risky.1"], names);
        // Each package says why.
        Assert.Equal([HealthProblemTypes.MissingDependency], paths[index.Records.Single(r => r.FullName == "Kestrel.Hana.1").Path]);
        Assert.Equal([HealthProblemTypes.Security], paths[index.Records.Single(r => r.FullName == "Synth.Risky.1").Path]);
        Assert.All(index.Records.Where(r => r.FullName == "Lark.Dup.1"), r => Assert.Equal([HealthProblemTypes.Duplicate], paths[r.Path]));
    }

    [Fact]
    public async Task Ignored_problems_leave_their_packages_out_of_the_per_package_check()
    {
        var index = await Library();
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            HealthCheck.KeyOf(HealthProblemTypes.Duplicate, "Lark.Dup.1"),
            HealthCheck.KeyOf(HealthProblemTypes.MissingDependency, "Moss.Gone.latest"),
        };

        var paths = HealthCheck.PackagesNeedingReview(new HealthInputs { Index = index, Ignored = ignored });
        var names = index.Records.Where(r => paths.ContainsKey(r.Path)).Select(r => r.FullName ?? Path.GetFileName(r.Path)).Order().ToList();

        // Hana still needs Velvet.Noor.2, which isn't ignored.
        Assert.Equal(["Broken.Zip.1", "Kestrel.Hana.1", "Synth.Risky.1"], names);

        ignored.Add(HealthCheck.KeyOf(HealthProblemTypes.MissingDependency, "Velvet.Noor.2"));
        paths = HealthCheck.PackagesNeedingReview(new HealthInputs { Index = index, Ignored = ignored });
        Assert.False(paths.ContainsKey(index.Records.Single(r => r.FullName == "Kestrel.Hana.1").Path));
    }

    [Fact]
    public async Task Groups_count_their_problems_and_total_size_where_it_matters()
    {
        var index = await Library();

        var report = Gather(index, Morphs(index));

        var old = report.Group(HealthProblemTypes.OldVersion)!;
        Assert.Equal(1, old.Count);
        Assert.Equal(index.Records.Single(r => r.FullName == "Gale.Bob.1").Size, old.TotalSize);
        var duplicate = report.Group(HealthProblemTypes.Duplicate)!;
        Assert.Equal(((DuplicateGroup)duplicate.Shown[0].Subject!).ExtraSize, duplicate.TotalSize);
        Assert.Null(report.Group(HealthProblemTypes.MissingDependency)!.TotalSize);
        Assert.Equal(2, report.Group(HealthProblemTypes.MissingDependency)!.Count);
        Assert.Equal(report.Groups.Sum(g => g.Count), report.Total);
        Assert.Equal(7, report.GroupsWithProblems);
    }

    [Fact]
    public async Task Ignored_problems_are_hidden_and_counted_and_come_back_when_no_longer_ignored()
    {
        var index = await Library();
        var ignored = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "OLD-VERSION|gale.bob.1", "missing-dependency|Moss.Gone.latest" };

        var report = Gather(index, ignored: ignored);

        Assert.Empty(report.Group(HealthProblemTypes.OldVersion)!.Shown);
        Assert.Equal(1, report.Group(HealthProblemTypes.OldVersion)!.IgnoredCount);
        Assert.Equal("Velvet.Noor.2", Single(report, HealthProblemTypes.MissingDependency).Title);
        Assert.Equal(2, report.IgnoredTotal);
        Assert.Equal(0, report.Group(HealthProblemTypes.OldVersion)!.TotalSize);

        var shown = report.WithIgnored(new HashSet<string>());
        Assert.Equal(0, shown.IgnoredTotal);
        Assert.Equal("Gale.Bob.1", Single(shown, HealthProblemTypes.OldVersion).Title);
    }

    [Fact]
    public async Task Without_the_morph_report_the_morph_groups_say_not_checked()
    {
        var report = Gather(await Library());

        Assert.False(report.Group(HealthProblemTypes.DuplicateMorph)!.WasChecked);
        Assert.False(report.Group(HealthProblemTypes.PreloadMorphs)!.WasChecked);
        Assert.True(report.Group(HealthProblemTypes.OldVersion)!.WasChecked);
        Assert.Empty(report.Group(HealthProblemTypes.DuplicateMorph)!.All);
        // Before the D14-8 background check has finished, bloat isn't "none" but not checked yet.
        Assert.False(report.Group(HealthProblemTypes.Bloat)!.WasChecked);
    }

    [Fact]
    public async Task A_look_whose_de_bloat_badge_is_switched_off_is_left_out()
    {
        var index = await Library();

        var report = Gather(index, bundled: r => r.Package == "Hana" ? 2 : 0, accepted: r => r.Package == "Hana");

        Assert.Empty(report.Group(HealthProblemTypes.Bloat)!.All);
    }

    [Fact]
    public void A_duplicate_whose_copy_to_keep_is_yours_to_pick_has_no_fix()
    {
        IndexRecord Copy(string folder) => new()
        {
            Path = Path.Combine(@"C:\VaM\AddonPackages", folder, "Lark.Dup.1.var"),
            Location = PackageLocation.AddonPackages,
            FullName = "Lark.Dup.1", Creator = "Lark", Package = "Dup", Version = 1, Size = 100,
        };
        var index = new PackageIndex([Copy("A"), Copy("B")]);

        var problem = Single(Gather(index), HealthProblemTypes.Duplicate);

        Assert.False(problem.CanFix);
        Assert.Equal(100, problem.Size);
        Assert.Contains("pick", problem.FixNote);
    }

    [Fact]
    public void A_missing_dependency_only_nested_under_another_has_no_fix()
    {
        var index = new PackageIndex(
        [
            new IndexRecord
            {
                Path = @"C:\VaM\AddonPackages\Kestrel.Hana.1.var", Location = PackageLocation.AddonPackages,
                FullName = "Kestrel.Hana.1", Creator = "Kestrel", Package = "Hana", Version = 1,
                Dependencies = ["Gale.Bob.1"], AllDependencies = ["Gale.Bob.1", "Moss.Gone.3"],
            },
            new IndexRecord
            {
                Path = @"C:\VaM\AddonPackages\Gale.Bob.1.var", Location = PackageLocation.AddonPackages,
                FullName = "Gale.Bob.1", Creator = "Gale", Package = "Bob", Version = 1,
            },
        ]);

        var problem = Single(Gather(index), HealthProblemTypes.MissingDependency);

        Assert.Equal("Moss.Gone.3", problem.Title);
        Assert.False(problem.CanFix);
    }

    private static IndexRecord Record(string fullName, PackageLocation location = PackageLocation.AddonPackages, bool unreadable = false,
        Core.Security.SecurityReport? security = null)
    {
        var parts = fullName.Split('.');
        var folder = location switch
        {
            PackageLocation.Archive => @"D:\Archive",
            PackageLocation.Keep => @"D:\Keep",
            _ => @"C:\VaM\AddonPackages",
        };
        return new IndexRecord
        {
            Path = Path.Combine(folder, fullName + ".var"), Location = location, FullName = fullName,
            Creator = parts[0], Package = parts[1], Version = int.Parse(parts[2]), Size = 10, Unreadable = unreadable, Security = security,
        };
    }

    [Fact]
    public void Unreadable_packages_in_the_archive_or_Keep_are_listed_without_a_fix()
    {
        var index = new PackageIndex([Record("Broken.Old.1", PackageLocation.Archive, unreadable: true), Record("Broken.Kept.1", PackageLocation.Keep, unreadable: true)]);

        var problems = Gather(index).Group(HealthProblemTypes.Unreadable)!.Shown;

        Assert.Equal(["unreadable|Archive/Broken.Old.1", "unreadable|Keep folder/Broken.Kept.1"], problems.Select(p => p.Key));
        Assert.All(problems, p => Assert.False(p.CanFix));
    }

    [Fact]
    public void Security_lists_installed_packages_only_and_offers_no_strip_for_an_unreadable_one()
    {
        var flagged = new Core.Security.SecurityReport
        {
            Verdict = Core.Security.SecurityVerdict.Suspicious,
            Flags = [new Core.Security.SecurityFlag("Custom/Scripts/P.cs", 3, "open-url", "opens a web address", Core.Security.SecurityVerdict.Suspicious)],
        };
        var index = new PackageIndex(
        [
            Record("Synth.Archived.1", PackageLocation.Archive, security: flagged),
            Record("Synth.Kept.1", PackageLocation.Keep, security: flagged),
            Record("Synth.Broken.1", unreadable: true, security: flagged),
        ]);

        var problem = Single(Gather(index), HealthProblemTypes.Security);

        Assert.Equal("Synth.Broken.1", problem.Title);
        Assert.False(problem.CanFix);
    }
}
