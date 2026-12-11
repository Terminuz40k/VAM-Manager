using System.Text;
using System.Text.Json.Nodes;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Core.Morphs;
using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Morphs;

/// <summary>D18-2: morphs grouped by the name VaM shows, identical copies, and preload at startup.</summary>
public class DuplicateMorphFinderTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _data;

    public DuplicateMorphFinderTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private static byte[] Shape(string seed, int size = 800) =>
        Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat(seed, size / seed.Length + 1))[..size]);

    /// <summary>A morph under Custom/Atom/Person/Morphs/&lt;figure&gt;/&lt;folder&gt;/&lt;file&gt;.vmi + .vmb.</summary>
    private static VarBuilder Morph(VarBuilder builder, string folder, string file, string? displayName, byte[] shape, string figure = "female")
    {
        var vmi = new JsonObject { ["id"] = file, ["group"] = "Morph", ["region"] = "Neck" };
        if (displayName is not null)
            vmi["displayName"] = displayName;
        return builder
            .AddFile($"Custom/Atom/Person/Morphs/{figure}/{folder}/{file}.vmi", vmi.ToJsonString())
            .AddFile($"Custom/Atom/Person/Morphs/{figure}/{folder}/{file}.vmb", shape);
    }

    private async Task<PackageIndex> Index(string? data = null, string? archive = null)
    {
        var service = new LibraryService(new IndexStore(data ?? _data));
        await service.RefreshAsync(new ScanLocations(_addon, archive, null));
        return service.Current;
    }

    private DuplicateMorphReport Find(PackageIndex index, MorphScanner? scanner = null, Func<IndexRecord, bool>? isLook = null) =>
        new DuplicateMorphFinder(scanner ?? new MorphScanner(), new AssetHashCache(_data)).Find(index, isLook);

    private static void Age(string path, int daysOld) => File.SetLastWriteTimeUtc(path, new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(-daysOld));

    [Fact]
    public async Task Byte_identical_copies_are_one_group_with_the_original_first_and_the_others_for_de_bloat()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana"), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);

        var report = Find(await Index());

        var group = Assert.Single(report.SameName);
        Assert.Equal("Thin Neck", group.DisplayName);
        Assert.Equal("female", group.Figure);
        Assert.True(group.AllIdentical);
        Assert.Equal(2, group.Packages);
        Assert.Equal(["Gale.NeckPack.1", "Kestrel.Hana.1"], group.Copies.Select(c => c.Package.FullName));
        Assert.True(group.Copies[0].IsOriginal);
        Assert.False(group.Copies[0].IsIdenticalCopy);
        Assert.False(group.Copies[1].IsOriginal);
        Assert.True(group.Copies[1].IsIdenticalCopy);
        Assert.All(group.Copies, c => Assert.Equal("Custom/Atom/Person/Morphs/female/Gale/ThinNeck.vmi", c.Path));
        Assert.Empty(report.SameContent);
        Assert.Equal(1, report.IdenticalGroups);
        Assert.Equal(1, report.ExtraCopies);
        Assert.Equal("Kestrel.Hana.1", Assert.Single(report.DebloatCandidates()).FullName);
    }

    [Fact]
    public async Task Versions_of_one_package_are_not_duplicates_of_each_other()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Gale", "NeckPack", 2), "Gale", "ThinNeck", "Thin Neck", Shape("neck2")).Build(_addon);

        var report = Find(await Index());

        Assert.Empty(report.SameName);
        Assert.Empty(report.SameContent);
        Assert.Equal("Gale.NeckPack.1", Assert.Single(report.OlderVersions).FullName);
        // Both still count for what VaM loads.
        Assert.Equal(2, report.Packages.Count);
        Assert.Equal(0, report.ExtraCopies);
    }

    [Fact]
    public async Task Different_packages_are_compared_by_their_newest_installed_version()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Gale", "NeckPack", 3), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana"), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Kestrel", "Hana", 2).AddScene("Hana"), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);

        var report = Find(await Index());

        var group = Assert.Single(report.SameName);
        Assert.Equal(["Gale.NeckPack.3", "Kestrel.Hana.2"], group.Copies.Select(c => c.Package.FullName).Order(StringComparer.Ordinal));
        Assert.Equal(["Gale.NeckPack.1", "Kestrel.Hana.1"], report.OlderVersions.Select(r => r.FullName));
        Assert.Equal(1, report.ExtraCopies);
    }

    [Fact]
    public async Task A_morph_only_an_older_version_has_is_still_compared()
    {
        // D18-7 review: VaM still loads the older version, so a morph the newest version dropped is a real copy.
        Morph(Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")),
            "Gale", "LongNeck", "Long Neck", Shape("long", 700)).Build(_addon);
        Morph(new VarBuilder("Gale", "NeckPack", 2), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Necks", 1), "Moss", "LongNeck", "Long Neck", Shape("long", 700)).Build(_addon);

        var report = Find(await Index());

        var group = Assert.Single(report.SameName);
        Assert.Equal("Long Neck", group.DisplayName);
        Assert.Equal(["Gale.NeckPack.1", "Moss.Necks.1"], group.Copies.Select(c => c.Package.FullName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Same_name_with_different_content_is_detected_and_each_content_keeps_its_own_original()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Necks", 2), "Moss", "Thin_Neck", "thin neck", Shape("other")).Build(_addon);

        var report = Find(await Index());

        var group = Assert.Single(report.SameName);
        Assert.False(group.AllIdentical);
        Assert.Equal(2, group.Variants);
        Assert.All(group.Copies, c => Assert.True(c.IsOriginal));
        Assert.All(group.Copies, c => Assert.False(c.IsIdenticalCopy));
        Assert.Equal([1, 2], group.Copies.Select(c => c.Variant));
        Assert.Equal(1, report.DifferentContentGroups);
        Assert.Empty(report.SameContent);
        Assert.Empty(report.DebloatCandidates());
    }

    [Fact]
    public async Task Same_content_under_a_different_name_is_detected()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Shapes", 1), "Moss", "SlimNeck", "Slim Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Other", 1), "Moss", "Unrelated", "Unrelated", Shape("zzz", 900)).Build(_addon);

        var report = Find(await Index());

        Assert.Empty(report.SameName);
        var group = Assert.Single(report.SameContent);
        Assert.Equal(["Thin Neck", "Slim Neck"], group.Names);
        Assert.Equal("Gale.NeckPack.1", group.Copies[0].Package.FullName);
    }

    [Fact]
    public async Task Only_morphs_that_could_match_are_hashed()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Other", 1), "Moss", "Unrelated", "Unrelated", Shape("zzz", 900)).Build(_addon);
        var index = await Index();
        var cache = new AssetHashCache(_data);

        new DuplicateMorphFinder(new MorphScanner(), cache).Find(index);

        var gale = index.ByFullName("Gale.NeckPack.1")[0];
        Assert.All(cache.Entries(gale), e => Assert.Null(e.Sha256));
    }

    [Fact]
    public async Task A_female_and_a_male_morph_of_the_same_name_are_not_duplicates()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Gale", "MaleNeck", 1), "Gale", "ThinNeck", "Thin Neck", Shape("male neck"), figure: "male").Build(_addon);

        Assert.Empty(Find(await Index()).SameName);
    }

    [Fact]
    public async Task Same_named_morphs_inside_one_package_are_not_reported()
    {
        var pack = new VarBuilder("Gale", "NeckPack", 1);
        Morph(pack, "Gale", "ThinNeck", "Thin Neck", Shape("neck"));
        Morph(pack, "Gale", "ThinNeck", "Thin Neck", Shape("neck"), figure: "male");
        Morph(pack, "Other", "ThinNeck2", "Thin Neck", Shape("neck"));
        pack.Build(_addon);

        var report = Find(await Index());

        Assert.Empty(report.SameName);
        Assert.Equal(0, Assert.Single(report.Packages).DuplicateNames);
    }

    [Fact]
    public async Task Female_and_male_morphs_are_kept_apart_across_packages()
    {
        foreach (var (creator, name) in new[] { ("Gale", "Thin Neck"), ("Moss", "Slim Neck") })
        {
            var figure = creator == "Gale" ? "female" : "male";
            Morph(new VarBuilder(creator, "Shared", 1), creator, "ThinNeck", "Thin Neck", Shape("neck"), figure).Build(_addon);
            Morph(new VarBuilder(creator, "Shape", 1), creator, "Same", name, Shape("same", 700), figure).Build(_addon);
        }

        var report = Find(await Index());

        Assert.Empty(report.SameName);
        Assert.Empty(report.SameContent); // the same bytes, but one is for the female and one for the male figure
        Assert.Empty(report.DebloatCandidates());
    }

    [Fact]
    public async Task The_same_name_with_another_file_size_is_another_morph()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Necks", 1), "Moss", "ThinNeck", "Thin Neck", Shape("neck", 900)).Build(_addon);

        Assert.Empty(Find(await Index()).SameName);
    }

    [Fact]
    public async Task Each_size_of_a_name_is_its_own_group_with_its_own_key()
    {
        foreach (var n in new[] { "A", "B", "C" })
            Morph(new VarBuilder("Gale", n, 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        foreach (var n in new[] { "A", "B" })
            Morph(new VarBuilder("Moss", n, 1), "Moss", "ThinNeck", "Thin Neck", Shape("long", 700)).Build(_addon);

        var report = Find(await Index());

        Assert.Equal([(800L, 3), (700L, 2)], report.SameName.Select(g => (g.ShapeSize, g.Copies.Count)));
        Assert.Equal(["female/Thin Neck|800", "female/Thin Neck|700"], report.SameName.Select(g => g.Key));
        Assert.All(report.SameName, g => Assert.Equal("female/Thin Neck", g.NameKey));
    }

    [Fact]
    public async Task Versions_of_one_package_never_make_a_group()
    {
        // The newest version dropped the morph, so versions 1 and 2 are both still compared; version 2 also renamed a shape.
        Morph(Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")), "Gale", "Jaw", "Jaw", Shape("jaw", 600)).Build(_addon);
        Morph(Morph(new VarBuilder("Gale", "NeckPack", 2), "Gale", "ThinNeck", "Thin Neck", Shape("neck")), "Gale", "WideJaw", "Wide Jaw", Shape("jaw", 600)).Build(_addon);
        Morph(new VarBuilder("Gale", "NeckPack", 3), "Gale", "Chin", "Chin", Shape("chin", 900)).Build(_addon);

        var report = Find(await Index());

        Assert.Empty(report.SameName);
        Assert.Empty(report.SameContent);
        Assert.All(report.Packages, p => Assert.Equal(0, p.DuplicateNames));

        // With another package the group is real, and the versions count as one package.
        Morph(new VarBuilder("Moss", "Necks", 1), "Moss", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        var group = Assert.Single(Find(await Index()).SameName);
        Assert.Equal(3, group.Copies.Count);
        Assert.Equal(2, group.Packages);
    }

    [Fact]
    public async Task One_version_in_two_folders_is_not_a_morph_duplicate()
    {
        foreach (var folder in new[] { _addon, Directory.CreateDirectory(Path.Combine(_addon, "Sorted")).FullName })
            Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(folder);

        Assert.Empty(Find(await Index()).SameName);
    }

    [Fact]
    public async Task Two_names_for_one_shape_inside_one_package_are_still_listed()
    {
        Morph(Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")), "Gale", "SlimNeck", "Slim Neck", Shape("neck")).Build(_addon);

        Assert.Equal(1, Assert.Single(Find(await Index()).SameContent).Packages);
    }

    [Fact]
    public async Task Two_copies_in_one_package_follow_the_original_in_another()
    {
        var two = new VarBuilder("Gale", "NeckPack", 1);
        Morph(two, "Moss", "ThinNeck", "Thin Neck", Shape("neck"));
        Morph(two, "Zed", "ThinNeck", "Thin Neck", Shape("neck"));
        two.Build(_addon);
        Morph(new VarBuilder("Moss", "Necks", 1), "Moss", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);

        var report = Find(await Index());

        var group = Assert.Single(report.SameName);
        Assert.Equal("Moss.Necks.1", group.Copies.Single(c => c.IsOriginal).Package.FullName);
        Assert.Equal(2, group.Copies.Count(c => c.IsIdenticalCopy));
        Assert.Equal(["Gale.NeckPack.1"], report.DebloatCandidates().Select(p => p.FullName));
    }

    [Theory]
    [InlineData("Custom/Atom/Person/Morphs/female/Neck.vmi", "female")]
    [InlineData("Custom/Atom/Person/Morphs/Male/Gale/Deep/Neck.vmi", "male")]
    [InlineData("Custom/Atom/Person/Morphs/female_genitalia/Neck.vmi", "female_genitalia")]
    [InlineData("custom/atom/person/morphs/male_genitalia/Gale/Neck.vmi", "male_genitalia")]
    [InlineData("Custom/Atom/Person/Morphs/Neck.vmi", "")]
    [InlineData("Custom/Hair/Female/Gale/Bob.vam", "")]
    public void The_folder_decides_the_figure(string path, string figure) => Assert.Equal(figure, AssetGrouper.MorphFigure(path));

    [Fact]
    public async Task The_display_name_falls_back_to_the_file_name()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "Thin Neck", null, Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Necks", 1), "Moss", "X", "Thin Neck", Shape("neck")).Build(_addon);

        var group = Assert.Single(Find(await Index()).SameName);

        Assert.False(group.AllIdentical); // the .vmi files differ (one has no displayName), the shape doesn't
        Assert.Equal(2, group.Copies.Count);
        Assert.Equal(group.Copies[0].ContentHash, group.Copies[1].ContentHash);
    }

    [Fact]
    public async Task The_original_is_the_package_others_depend_on_before_the_creator_folder_and_the_date()
    {
        var neck = Morph(new VarBuilder("Moss", "Necks", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        var gale = Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana").DependsOn("Moss.Necks.latest").Build(_addon);
        Age(neck, 0);
        Age(gale, 10);

        var group = Assert.Single(Find(await Index()).SameName);

        Assert.Equal("Moss.Necks.1", group.Copies.Single(c => c.IsOriginal).Package.FullName);
    }

    [Fact]
    public async Task Without_dependents_the_creator_folder_decides_then_a_non_look_then_the_oldest_file()
    {
        // Creator folder "Gale" matches Gale.NeckPack even though it's the newer file.
        var gale = Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        var moss = Morph(new VarBuilder("Moss", "Necks", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        // Nobody's folder: a look loses to a non-look, and then the oldest wins.
        var lookA = Morph(new VarBuilder("Ann", "Look", 1).AddScene("A"), "Shared", "Wide", "Wide Jaw", Shape("jaw")).Build(_addon);
        var packB = Morph(new VarBuilder("Bea", "Pack", 1), "Shared", "Wide", "Wide Jaw", Shape("jaw")).Build(_addon);
        var packC = Morph(new VarBuilder("Cid", "Pack", 1), "Shared", "Wide", "Wide Jaw", Shape("jaw")).Build(_addon);
        Age(gale, 0);
        Age(moss, 30);
        Age(lookA, 90);
        Age(packB, 10);
        Age(packC, 20);
        var index = await Index();

        var report = Find(index, isLook: r => r.Package == "Look");

        Assert.Equal("Gale.NeckPack.1", report.SameName.Single(g => g.DisplayName == "Thin Neck").Copies.Single(c => c.IsOriginal).Package.FullName);
        var jaw = report.SameName.Single(g => g.DisplayName == "Wide Jaw");
        Assert.Equal(["Cid.Pack.1", "Bea.Pack.1", "Ann.Look.1"], jaw.Copies.Select(c => c.Package.FullName));
        Assert.Equal(["Ann.Look.1", "Bea.Pack.1", "Moss.Necks.1"], report.DebloatCandidates().Select(r => r.FullName));
    }

    [Fact]
    public async Task An_original_is_never_sent_to_de_bloat_even_when_it_holds_a_copy_of_another_morph()
    {
        // Gale.Pack is the original of Thin Neck and holds a copy of Moss's Wide Jaw.
        Morph(Morph(new VarBuilder("Gale", "Pack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")), "Moss", "Wide", "Wide Jaw", Shape("jaw")).Build(_addon);
        Morph(new VarBuilder("Moss", "Pack", 1), "Moss", "Wide", "Wide Jaw", Shape("jaw")).Build(_addon);
        Morph(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana"), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);

        var report = Find(await Index());

        Assert.Equal(["Kestrel.Hana.1"], report.DebloatCandidates().Select(r => r.FullName));
        // Narrowed to the Wide Jaw group, Gale.Pack still isn't sent: it is the original of Thin Neck.
        var jaw = report.SameName.Single(g => g.DisplayName == "Wide Jaw");
        Assert.True(jaw.Copies.Single(c => c.Package.FullName == "Gale.Pack.1").IsIdenticalCopy);
        Assert.Empty(report.DebloatCandidates([jaw]));
    }

    [Fact]
    public async Task The_original_of_a_same_shape_group_is_never_sent_to_de_bloat()
    {
        // Moss.Shapes is the original of the shape under "Slim Neck" / "Thin Neck" (its own creator
        // folder), and holds an identical copy of Ann's Wide Jaw.
        Morph(Morph(new VarBuilder("Moss", "Shapes", 1), "Moss", "SlimNeck", "Slim Neck", Shape("neck")), "Ann", "Wide", "Wide Jaw", Shape("jaw")).Build(_addon);
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Other", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Ann", "Jaw", 1), "Ann", "Wide", "Wide Jaw", Shape("jaw")).Build(_addon);

        var report = Find(await Index());

        Assert.Equal("Moss.Shapes.1", Assert.Single(report.SameContent).Copies[0].Package.FullName);
        Assert.True(report.SameName.Single().Copies.Single(c => c.Package.FullName == "Moss.Shapes.1").IsIdenticalCopy);
        Assert.Empty(report.DebloatCandidates());
    }

    [Fact]
    public async Task A_package_other_packages_depend_on_is_not_sent_to_de_bloat_and_is_counted()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana"), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Look", 1).AddScene("Look"), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        new VarBuilder("Ann", "Scene", 1).AddScene("S").DependsOn("Kestrel.Hana.1").DependsOn("Gale.NeckPack.1").Build(_addon);
        new VarBuilder("Bea", "Scene", 1).AddScene("S").DependsOn("Gale.NeckPack.latest").Build(_addon);

        var report = Find(await Index());

        Assert.Equal("Gale.NeckPack.1", report.SameName.Single().Copies[0].Package.FullName);
        Assert.Equal(["Moss.Look.1"], report.DebloatCandidates().Select(r => r.FullName));
        Assert.Equal(["Kestrel.Hana.1"], report.UsedByOthers().Select(r => r.FullName));
    }

    [Fact]
    public async Task Packages_with_preload_on_are_ranked_by_the_morphs_they_load_at_startup()
    {
        var big = new VarBuilder("Gale", "Big", 1).WithPreloadMorphs(true);
        foreach (var n in new[] { "A", "B", "C" })
            Morph(big, "Gale", n, n, Shape(n + "x"));
        big.Build(_addon);
        Morph(new VarBuilder("Gale", "Small", 1).WithPreloadMorphs(true), "Gale", "D", "D", Shape("dx")).Build(_addon);
        var off = new VarBuilder("Moss", "Off", 1).WithPreloadMorphs(false);
        foreach (var n in new[] { "E", "F", "G", "H", "I" })
            Morph(off, "Moss", n, n, Shape(n + "y"));
        off.Build(_addon);
        Morph(new VarBuilder("Moss", "Unset", 1), "Moss", "J", "J", Shape("jy")).Build(_addon);
        new VarBuilder("Moss", "NoMorphs", 1).AddScene("S").WithPreloadMorphs(true).Build(_addon);

        var report = Find(await Index());

        Assert.Equal(["Gale.Big.1", "Gale.Small.1", "Moss.Off.1", "Moss.Unset.1"], report.Packages.Select(p => p.Package.FullName));
        Assert.Equal([true, true, false, false], report.Packages.Select(p => p.Preload));
        Assert.Equal([3, 1, 0, 0], report.Packages.Select(p => p.StartupMorphs));
        Assert.Equal(2, report.PreloadPackages);
        Assert.Equal(4, report.PreloadMorphs);
        Assert.Equal(10, report.TotalMorphs);
        Assert.False(report.Packages.Single(p => p.Package.FullName == "Moss.Off.1").Info.PreloadMorphs);
        Assert.Null(report.Packages.Single(p => p.Package.FullName == "Moss.Unset.1").Info.PreloadMorphs);
    }

    [Fact]
    public async Task A_copy_in_a_preloading_package_is_marked()
    {
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Kestrel", "Hana", 1).WithPreloadMorphs(true), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);

        var group = Assert.Single(Find(await Index()).SameName);

        Assert.Equal([false, true], group.Copies.Select(c => c.Preload));
    }

    [Fact]
    public async Task Archived_packages_are_not_counted()
    {
        var archive = Directory.CreateDirectory(_temp.Combine("Archive", "Gale")).FullName;
        Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(archive);
        Morph(new VarBuilder("Kestrel", "Hana", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);

        var report = Find(await Index(archive: Path.GetDirectoryName(archive)));

        Assert.Empty(report.SameName);
        Assert.Equal("Kestrel.Hana.1", Assert.Single(report.Packages).Package.FullName);
    }

    [Fact]
    public async Task Counts_match_the_index_and_a_rescan_and_a_second_run_reads_nothing_again()
    {
        Morph(Morph(new VarBuilder("Gale", "NeckPack", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")), "Gale", "Wide", "Wide Jaw", Shape("jaw")).Build(_addon);
        Morph(new VarBuilder("Kestrel", "Hana", 1).WithPreloadMorphs(true), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        Morph(new VarBuilder("Moss", "Necks", 1), "Moss", "Thin_Neck", "Thin Neck", Shape("other")).Build(_addon);
        new VarBuilder("Moss", "Dsf", 1).AddFile("Custom/Atom/Person/Morphs/female/Moss/Old.dsf", Shape("dsf", 600)).Build(_addon);
        var scanner = new MorphScanner();
        var index = await Index();

        var first = Find(index, scanner);
        var readsAfterFirst = scanner.Reads;
        var again = Find(index, scanner);
        var rescanned = Find(await Index(_temp.Combine("OtherData")));

        Assert.Equal(readsAfterFirst, scanner.Reads);
        foreach (var package in first.Packages)
            Assert.Equal(package.Package.Content!.Morphs, package.Morphs);
        foreach (var report in new[] { again, rescanned })
        {
            Assert.Equal(first.TotalMorphs, report.TotalMorphs);
            Assert.Equal(first.SameName.Count, report.SameName.Count);
            Assert.Equal(first.ExtraCopies, report.ExtraCopies);
            Assert.Equal(first.IdenticalGroups, report.IdenticalGroups);
            Assert.Equal(first.DifferentContentGroups, report.DifferentContentGroups);
            Assert.Equal(first.SameContent.Count, report.SameContent.Count);
            Assert.Equal(first.PreloadMorphs, report.PreloadMorphs);
            Assert.Equal(first.Packages.Select(p => (p.Package.FullName, p.Morphs, p.DuplicateNames, p.IdenticalCopies)),
                report.Packages.Select(p => (p.Package.FullName, p.Morphs, p.DuplicateNames, p.IdenticalCopies)));
        }
        Assert.Equal(5, first.TotalMorphs);
        Assert.Equal(3, Assert.Single(first.SameName).Copies.Count);
    }

    [Fact]
    public async Task A_cancelled_check_still_saves_the_hashes_it_learned()
    {
        for (var i = 0; i < 30; i++)
            Morph(new VarBuilder("Gale", $"Pack{i:00}", 1), "Gale", "ThinNeck", "Thin Neck", Shape("neck")).Build(_addon);
        var index = await Index();
        using var cancel = new CancellationTokenSource();
        var progress = new SyncProgress(p =>
        {
            if (p.Phase == MorphScanProgress.Comparing && p.Done > 0)
                cancel.Cancel();
        });

        Assert.ThrowsAny<OperationCanceledException>(() =>
            new DuplicateMorphFinder(new MorphScanner(), new AssetHashCache(_data)).Find(index, progress: progress, cancellationToken: cancel.Token));

        var saved = new AssetHashCache(_data);
        Assert.Contains(index.In(PackageLocation.AddonPackages), r => saved.Entries(r).Any(e => e.Sha256 is not null));
    }

    private sealed class SyncProgress(Action<MorphScanProgress> report) : IProgress<MorphScanProgress>
    {
        public void Report(MorphScanProgress value) => report(value);
    }

    [Fact]
    public void Meta_json_preload_flag_is_read_leniently()
    {
        Assert.True(VarReader.ParseMeta("{ \"customOptions\": { \"preloadMorphs\": \"true\" } }").PreloadMorphs);
        Assert.True(VarReader.ParseMeta("{ \"customOptions\": { \"PreloadMorphs\": true } }").PreloadMorphs);
        Assert.False(VarReader.ParseMeta("{ \"customOptions\": { \"preloadMorphs\": \"false\" } }").PreloadMorphs);
        Assert.Null(VarReader.ParseMeta("{ \"customOptions\": { \"disableMorphPreload\": \"true\" } }").PreloadMorphs);
        Assert.Null(VarReader.ParseMeta("{ }").PreloadMorphs);
    }
}
