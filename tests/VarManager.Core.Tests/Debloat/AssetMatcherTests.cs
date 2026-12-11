using System.Text;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Debloat;

/// <summary>D12-2: bundled items matched against the installed packages by content.</summary>
public class AssetMatcherTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _addon;
    private readonly string _data;

    public AssetMatcherTests()
    {
        _addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        _data = _temp.Combine("VarManagerData");
    }

    public void Dispose() => _temp.Dispose();

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>A hair item with fixed contents under <paramref name="folder"/>, named <paramref name="name"/>.</summary>
    private static VarBuilder Hair(VarBuilder builder, string folder, string name, string vaj = "{ \"storables\" : [] }") => builder
        .AddFile($"{folder}/{name}.vam", Bytes("{ \"itemType\" : \"Hair\", \"uid\" : \"Gale:Bob\" }"))
        .AddFile($"{folder}/{name}.vab", Bytes(new string('b', 3000)))
        .AddFile($"{folder}/{name}.vaj", Bytes(vaj))
        .AddFile($"{folder}/{name}_D.jpg", Bytes(new string('t', 1500)));

    private async Task<PackageIndex> Index()
    {
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, null, null));
        return service.Current;
    }

    private async Task<IReadOnlyList<ItemMatch>> MatchLook(string lookPath)
    {
        var index = await Index();
        return new AssetMatcher(new AssetHashCache(_data)).Match(index.ByPath(lookPath)!, index);
    }

    [Fact]
    public async Task An_item_with_every_file_in_one_package_is_matched()
    {
        Hair(new VarBuilder("Gale", "Bob", 3), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);
        var look = Hair(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana"), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);

        var match = Assert.Single(await MatchLook(look));

        Assert.Equal(MatchStatus.Matched, match.Status);
        Assert.Equal("Gale.Bob.3", match.Target!.FullName);
        Assert.Equal("Gale.Bob.3:/Custom/Hair/Female/Gale/Bob/Bob.vab", match.TargetReference("Custom/Hair/Female/Gale/Bob/Bob.vab"));
        var expected = Bytes("{ \"itemType\" : \"Hair\", \"uid\" : \"Gale:Bob\" }").Length + 3000 + Bytes("{ \"storables\" : [] }").Length + 1500;
        Assert.Equal(expected, match.Size);
    }

    [Fact]
    public async Task An_original_only_in_the_archive_is_found_when_asked_for_but_never_by_default()
    {
        var archive = Directory.CreateDirectory(_temp.Combine("Archive", "Gale")).FullName;
        Hair(new VarBuilder("Gale", "Bob", 3), "Custom/Hair/Female/Gale/Bob", "Bob").Build(archive);
        var look = Hair(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana"), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);
        var service = new LibraryService(new IndexStore(_data));
        await service.RefreshAsync(new ScanLocations(_addon, Path.GetDirectoryName(archive), null));
        var index = service.Current;
        var matcher = new AssetMatcher(new AssetHashCache(_data));

        Assert.Equal(MatchStatus.Unmatched, Assert.Single(matcher.Match(index.ByPath(look)!, index)).Status);
        var archived = Assert.Single(matcher.Match(index.ByPath(look)!, index, location: PackageLocation.Archive));

        Assert.Equal(MatchStatus.Matched, archived.Status);
        Assert.Equal(PackageLocation.Archive, archived.Target!.Location);
        Assert.Equal("Gale.Bob.3", archived.Target.FullName);
    }

    [Fact]
    public async Task Matching_ignores_paths()
    {
        // The original package keeps the hair somewhere else, under another name.
        Hair(new VarBuilder("Gale", "Bob", 3), "Custom/Hair/Female/Gale/Hairstyles/BobCut", "BobCut").Build(_addon);
        var look = Hair(new VarBuilder("Kestrel", "Hana", 1), "Custom/Hair/Female/Kestrel/MyBob", "MyBob").Build(_addon);

        var match = Assert.Single(await MatchLook(look));

        Assert.Equal(MatchStatus.Matched, match.Status);
        Assert.Equal("Custom/Hair/Female/Gale/Hairstyles/BobCut/BobCut.vam", match.FileMap["Custom/Hair/Female/Kestrel/MyBob/MyBob.vam"]);
        Assert.Equal("Custom/Hair/Female/Gale/Hairstyles/BobCut/BobCut.vaj", match.FileMap["Custom/Hair/Female/Kestrel/MyBob/MyBob.vaj"]);
    }

    [Fact]
    public async Task An_item_counts_as_matched_only_if_all_its_files_match()
    {
        Hair(new VarBuilder("Gale", "Bob", 3), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);
        // The look changed the hair's default settings.
        var look = Hair(new VarBuilder("Kestrel", "Hana", 1), "Custom/Hair/Female/Gale/Bob", "Bob", vaj: "{ \"storables\" : [ { \"id\" : \"changed\" } ] }").Build(_addon);

        var match = Assert.Single(await MatchLook(look));

        Assert.Equal(MatchStatus.Modified, match.Status);
        Assert.Null(match.Target);
        Assert.Null(match.TargetReference("Custom/Hair/Female/Gale/Bob/Bob.vam"));
    }

    [Fact]
    public async Task Files_spread_over_two_packages_do_not_make_a_match()
    {
        new VarBuilder("Gale", "Geometry", 1)
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vam", Bytes("{ \"itemType\" : \"Hair\", \"uid\" : \"Gale:Bob\" }"))
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vab", Bytes(new string('b', 3000)))
            .Build(_addon);
        new VarBuilder("Gale", "Settings", 1)
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vaj", Bytes("{ \"storables\" : [] }"))
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob_D.jpg", Bytes(new string('t', 1500)))
            .Build(_addon);
        var look = Hair(new VarBuilder("Kestrel", "Hana", 1), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);

        Assert.Equal(MatchStatus.Modified, Assert.Single(await MatchLook(look)).Status);
    }

    [Fact]
    public async Task A_vam_and_vab_must_keep_one_name_in_the_target()
    {
        // Same bytes, but the .vab sits under another name than the .vam: VaM wouldn't find it.
        new VarBuilder("Gale", "Bob", 3)
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vam", Bytes("{ \"itemType\" : \"Hair\", \"uid\" : \"Gale:Bob\" }"))
            .AddFile("Custom/Hair/Female/Gale/Bob/Other.vab", Bytes(new string('b', 3000)))
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vaj", Bytes("{ \"storables\" : [] }"))
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob_D.jpg", Bytes(new string('t', 1500)))
            .Build(_addon);
        var look = Hair(new VarBuilder("Kestrel", "Hana", 1), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);

        Assert.Equal(MatchStatus.Modified, Assert.Single(await MatchLook(look)).Status);
    }

    [Fact]
    public async Task Unique_items_are_unmatched_and_morphs_match_too()
    {
        new VarBuilder("Gale", "Morphs", 1)
            .AddFile("Custom/Atom/Person/Morphs/female/Gale/Nose.vmi", Bytes("{ \"id\" : \"Nose\" }"))
            .AddFile("Custom/Atom/Person/Morphs/female/Gale/Nose.vmb", Bytes(new string('m', 800)))
            .Build(_addon);
        var look = new VarBuilder("Kestrel", "Hana", 1)
            .AddFile("Custom/Atom/Person/Morphs/female/Kestrel/Nose.vmi", Bytes("{ \"id\" : \"Nose\" }"))
            .AddFile("Custom/Atom/Person/Morphs/female/Kestrel/Nose.vmb", Bytes(new string('m', 800)))
            .AddFile("Custom/Atom/Person/Textures/Kestrel/Skin.jpg", Bytes(new string('s', 900)))
            .Build(_addon);

        var matches = await MatchLook(look);

        Assert.Equal(MatchStatus.Matched, matches.Single(m => m.Item.Kind == AssetKind.Morph).Status);
        Assert.Equal(MatchStatus.Unmatched, matches.Single(m => m.Item.Kind == AssetKind.Texture).Status);
    }

    private static VarBuilder Nose(VarBuilder builder, string figure, string folder) => builder
        .AddFile($"Custom/Atom/Person/Morphs/{figure}/{folder}/Nose.vmi", Bytes("{ \"id\" : \"Nose\" }"))
        .AddFile($"Custom/Atom/Person/Morphs/{figure}/{folder}/Nose.vmb", Bytes(new string('m', 800)));

    [Theory]
    [InlineData("male", "Gale")]
    [InlineData("male", "Kestrel")]
    [InlineData("female", "Kestrel")]
    [InlineData("male_genitalia", "Kestrel")]
    public async Task A_morph_is_pointed_at_the_copy_for_its_own_figure(string figure, string folder)
    {
        var pack = new VarBuilder("Gale", "Morphs", 1);
        foreach (var f in new[] { "female", "female_genitalia", "male", "male_genitalia" })
            Nose(pack, f, "Gale");
        pack.Build(_addon);
        var look = Nose(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana"), figure, folder).Build(_addon);

        var match = Assert.Single(await MatchLook(look));

        Assert.Equal(MatchStatus.Matched, match.Status);
        // What the repack writes into the look's scenes and presets.
        var spec = ReferenceRewriter.Spec([match]);
        Assert.Equal($"Gale.Morphs.1:/Custom/Atom/Person/Morphs/{figure}/Gale/Nose.vmi", spec.References[$"Custom/Atom/Person/Morphs/{figure}/{folder}/Nose.vmi"]);
        Assert.Equal($"Gale.Morphs.1:/Custom/Atom/Person/Morphs/{figure}/Gale/Nose.vmb", spec.References[$"Custom/Atom/Person/Morphs/{figure}/{folder}/Nose.vmb"]);
    }

    [Fact]
    public async Task A_male_morph_stays_when_only_the_female_copy_is_installed()
    {
        Nose(new VarBuilder("Gale", "Morphs", 1), "female", "Gale").Build(_addon);
        var lookPath = Nose(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana"), "male", "Gale").Build(_addon);

        Assert.Equal(MatchStatus.Unmatched, Assert.Single(await MatchLook(lookPath)).Status);

        var index = await Index();
        var counts = new AssetMatcher(new AssetHashCache(_data)).CountMatches([index.ByPath(lookPath)!], index);
        Assert.Equal(0, counts[index.ByPath(lookPath)!.Path]);
    }

    [Fact]
    public async Task The_copy_at_the_same_path_is_used_when_a_package_holds_several()
    {
        Nose(Nose(new VarBuilder("Gale", "Morphs", 1), "female", "Alt"), "female", "Gale").Build(_addon);
        var look = Nose(new VarBuilder("Kestrel", "Hana", 1), "female", "Gale").Build(_addon);

        var match = Assert.Single(await MatchLook(look));

        Assert.All(match.FileMap, f => Assert.Equal(f.Key, f.Value));
    }

    [Fact]
    public async Task Another_version_of_the_look_itself_is_never_a_target()
    {
        Hair(new VarBuilder("Kestrel", "Hana", 1), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);
        var look = Hair(new VarBuilder("Kestrel", "Hana", 2), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);

        Assert.Equal(MatchStatus.Unmatched, Assert.Single(await MatchLook(look)).Status);
    }

    [Fact]
    public async Task Other_looks_can_be_kept_out_of_the_targets()
    {
        // Two looks bundle the same skin; neither is the original, so neither may point at the other.
        var skin = Bytes(new string('s', 900));
        var other = new VarBuilder("Velvet", "Noor", 1).AddAppearancePreset("Noor").AddFile("Custom/Atom/Person/Textures/Velvet/Skin.jpg", skin).Build(_addon);
        var look = new VarBuilder("Kestrel", "Hana", 1).AddAppearancePreset("Hana").AddFile("Custom/Atom/Person/Textures/Kestrel/Skin.jpg", skin).Build(_addon);
        var index = await Index();
        var matcher = new AssetMatcher(new AssetHashCache(_data));

        var anyTarget = matcher.Match(index.ByPath(look)!, index);
        var notLooks = matcher.Match(index.ByPath(look)!, index, canBeTarget: r => !LookDetection.For(r).IsLook);

        Assert.Equal(MatchStatus.Matched, Assert.Single(anyTarget).Status);
        Assert.Equal(MatchStatus.Unmatched, Assert.Single(notLooks).Status);
        Assert.True(File.Exists(other));
    }

    [Fact]
    public async Task Hashes_are_cached_in_assethashes_json()
    {
        Hair(new VarBuilder("Gale", "Bob", 3), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);
        var look = Hair(new VarBuilder("Kestrel", "Hana", 1), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);
        await MatchLook(look);

        var index = await Index();
        var cache = new AssetHashCache(_data);
        var entries = cache.Entries(index.ByFullName("Gale.Bob.3").Single());

        Assert.True(File.Exists(Path.Combine(_data, AssetHashCache.FileName)));
        Assert.All(entries, e => Assert.NotNull(e.Sha256));
    }

    [Fact]
    public async Task Counting_many_looks_finds_what_matching_each_one_finds()
    {
        Hair(new VarBuilder("Gale", "Bob", 3), "Custom/Hair/Female/Gale/Bob", "Bob").Build(_addon);
        Hair(new VarBuilder("Gale", "Pixie", 1), "Custom/Hair/Female/Gale/Pixie", "Pixie", vaj: "{ \"pixie\" : true }").Build(_addon);
        var both = Hair(Hair(new VarBuilder("Kestrel", "Hana", 1), "Custom/Hair/Female/Gale/Bob", "Bob"),
            "Custom/Hair/Female/Gale/Pixie", "Pixie", vaj: "{ \"pixie\" : true }").Build(_addon);
        var changed = Hair(new VarBuilder("Velvet", "Noor", 1), "Custom/Hair/Female/Gale/Bob", "Bob", vaj: "{ \"changed\" : 1 }").Build(_addon);
        var plain = new VarBuilder("Wren", "Ivy", 1).AddScene("Ivy").Build(_addon);
        var index = await Index();
        var looks = new[] { both, changed, plain }.Select(p => index.ByPath(p)!).ToList();
        var lookPaths = looks.Select(l => l.Path).ToHashSet();

        var counts = new AssetMatcher(new AssetHashCache(_data)).CountMatches(looks, index, target => !lookPaths.Contains(target.Path));

        Assert.Equal(2, counts[both]);
        Assert.Equal(0, counts[changed]);
        Assert.Equal(0, counts[plain]);
        var matcher = new AssetMatcher(new AssetHashCache(_data));
        Assert.Equal(2, matcher.Match(index.ByPath(both)!, index, target => !lookPaths.Contains(target.Path)).Count(m => m.Status == MatchStatus.Matched));
    }
}
