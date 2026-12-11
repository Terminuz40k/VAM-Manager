using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Packages;
using VarManager.Core.Settings;
using VarManager.Core.TextureSets;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.TextureSets;

/// <summary>T11-8b: genitals donors found from the texture-set index and added files, their keys, and the stored choices.</summary>
public class GenitalDonorSourceTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _vam;
    private readonly string _addon;
    private readonly LibraryScanner _scanner;

    public GenitalDonorSourceTests()
    {
        _vam = Directory.CreateDirectory(_temp.Combine("VaM")).FullName;
        _addon = Directory.CreateDirectory(Path.Combine(_vam, "AddonPackages")).FullName;
        _scanner = new LibraryScanner(VarReader.Read, checkTextures: PackageTextureScan.ScanFile);
    }

    public void Dispose() => _temp.Dispose();

    private PackageIndex Scan() => _scanner.FullScan(new ScanLocations(_addon, Directory.CreateDirectory(_temp.Combine("Archive")).FullName, null)).Index!;

    private IReadOnlyList<GenitalDonorSource> FromLibrary(PackageIndex index, OwnContentIndex? own = null) =>
        GenitalDonorFinder.FromLibrary(TextureSetCatalog.Build(index, own, _vam), index, own, _vam);

    [Fact]
    public void A_preset_with_a_genitals_diffuse_is_a_donor_with_its_other_genitals_maps()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 3);
        builder.AddTextureImage("Skin", "torsoD.jpg", 4096, 4096, out var torso);
        builder.AddTextureImage("Skin", "genitalsD.jpg", 4096, 4096, out var d);
        builder.AddTextureImage("Skin", "genitalsN.png", 2048, 2048, out var normal);
        builder.AddTexturedPreset("Skin", new Dictionary<string, string> { ["torsoDiffuseUrl"] = torso, ["genitalsDiffuseUrl"] = d, ["genitalsNormalUrl"] = normal });
        var path = builder.Build(_addon);

        var donor = Assert.Single(FromLibrary(Scan()));

        Assert.Equal("Kestrel.Hana:/Custom/Atom/Person/Textures/Kestrel/Skin/genitalsD.jpg", donor.Key);
        Assert.Equal("Skin", donor.Name);
        Assert.Equal(GenitalDonorOrigin.Library, donor.Origin);
        Assert.Equal("Kestrel.Hana.3", donor.Location);
        Assert.Equal(path + ":/Custom/Atom/Person/Textures/Kestrel/Skin/genitalsD.jpg", donor.Diffuse);
        Assert.Equal(path + ":/Custom/Atom/Person/Textures/Kestrel/Skin/genitalsN.png", donor.Normal);
        Assert.Null(donor.Specular);
        Assert.Equal((4096, 4096), donor.Sizes[TextureSlots.Diffuse]);
        Assert.Equal((2048, 2048), donor.Sizes[TextureSlots.Normal]);
        Assert.Null(donor.Problem);
    }

    [Fact]
    public void Two_presets_on_one_genitals_map_give_one_donor_and_sets_without_one_give_none()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 1);
        builder.AddTextureImage("Skin", "genitalsD.jpg", 1024, 1024, out var d);
        builder.AddTextureImage("Skin", "faceD.jpg", 1024, 1024, out var face);
        builder.AddTexturedPreset("Light", new Dictionary<string, string> { ["genitalsDiffuseUrl"] = d });
        builder.AddTexturedPreset("Dark", new Dictionary<string, string> { ["genitalsDiffuseUrl"] = d });
        builder.AddTexturedPreset("FaceOnly", new Dictionary<string, string> { ["faceDiffuseUrl"] = face });
        builder.Build(_addon);

        var donor = Assert.Single(FromLibrary(Scan()));

        Assert.Equal("Dark", donor.Name); // the first set in the index's order
    }

    [Fact]
    public void A_lone_genitals_map_in_a_package_is_a_donor_with_its_folder_mates()
    {
        new VarBuilder("Moss", "Gens", 2)
            .AddTextureImage("Pack/Rosy", "GenitalsD.png", 2048, 2048)
            .AddTextureImage("Pack/Rosy", "GenitalsS.png", 2048, 2048)
            .AddTextureImage("Pack/Rosy", "GenitalsD_backup.png", 2048, 2048)
            .AddTextureImage("Pack/Other", "notes.png", 16, 16)
            .Build(_addon);

        var donor = Assert.Single(FromLibrary(Scan()));

        Assert.Equal("Moss.Gens:/Custom/Atom/Person/Textures/Moss/Pack/Rosy/GenitalsD.png", donor.Key);
        Assert.Equal("Rosy", donor.Name);
        Assert.EndsWith(":/Custom/Atom/Person/Textures/Moss/Pack/Rosy/GenitalsS.png", donor.Specular);
        Assert.Equal((2048, 2048), donor.Sizes[TextureSlots.Specular]);
    }

    [Fact]
    public void Only_the_newest_version_of_a_package_gives_donors_and_the_key_has_no_version()
    {
        new VarBuilder("Moss", "Gens", 1).AddTextureImage("Rosy", "genitalsD.png", 512, 512).Build(_addon);
        var newest = new VarBuilder("Moss", "Gens", 4).AddTextureImage("Rosy", "genitalsD.png", 1024, 1024).Build(_addon);

        var donor = Assert.Single(FromLibrary(Scan()));

        Assert.Equal("Moss.Gens:/Custom/Atom/Person/Textures/Moss/Rosy/genitalsD.png", donor.Key);
        Assert.StartsWith(newest + ":/", donor.Diffuse);
    }

    [Fact]
    public void An_older_versions_map_isnt_offered_when_the_newest_version_dropped_it()
    {
        new VarBuilder("Moss", "Gens", 1).AddTextureImage("Rosy", "genitalsD.png", 512, 512).Build(_addon);
        new VarBuilder("Moss", "Gens", 2).AddTextureImage("Rosy", "torsoD.png", 512, 512).Build(_addon);

        Assert.Empty(FromLibrary(Scan()));
    }

    [Fact]
    public void Loose_genitals_maps_are_donors_but_VaMs_FemaleBase_folder_is_left_to_the_fallback()
    {
        var mine = Directory.CreateDirectory(Path.Combine(_vam, "Custom", "Atom", "Person", "Textures", "Me", "Gens")).FullName;
        var femaleBase = Directory.CreateDirectory(GenitalDonorFinder.FemaleBaseFolder(_vam)).FullName;
        var own = new OwnContentIndex([], [
            new LooseTextureImage { Path = Path.Combine(mine, "genitalsD.png"), Width = 4096, Height = 4096 },
            new LooseTextureImage { Path = Path.Combine(femaleBase, "genitalsD.png"), Width = 4096, Height = 4096 },
        ]);

        var donor = Assert.Single(FromLibrary(new PackageIndex(), own));

        Assert.Equal("Custom/Atom/Person/Textures/Me/Gens/genitalsD.png", donor.Key);
        Assert.Equal(Path.Combine(mine, "genitalsD.png"), donor.Diffuse);
        Assert.Null(donor.Package);
    }

    [Fact]
    public void Added_files_and_folders_give_donors_and_say_what_is_wrong_with_the_rest()
    {
        var root = _temp.Combine("Donors");
        var a = Directory.CreateDirectory(Path.Combine(root, "A")).FullName;
        File.WriteAllBytes(Path.Combine(a, "genitalsD.png"), Images.Png(8, 8));
        File.WriteAllBytes(Path.Combine(a, "genitalsG.png"), Images.Png(8, 8));
        var b = Directory.CreateDirectory(Path.Combine(root, "nested", "B")).FullName;
        File.WriteAllBytes(Path.Combine(b, "Gens_D.jpg"), Images.JpegHeader(8, 8));
        var single = _temp.Combine("loose map.png");
        File.WriteAllBytes(single, Images.Png(8, 8));
        var empty = Directory.CreateDirectory(_temp.Combine("Empty")).FullName;
        var gone = _temp.Combine("Gone");

        var donors = GenitalDonorFinder.FromAdded([root, single, empty, gone, "  "], _vam);

        Assert.Equal(5, donors.Count);
        var first = donors[0];
        Assert.Equal("A", first.Name);
        Assert.Equal(GenitalDonorOrigin.Added, first.Origin);
        Assert.Equal(Path.Combine(a, "genitalsD.png"), first.Diffuse);
        Assert.Equal(Path.Combine(a, "genitalsG.png"), first.Gloss);
        Assert.Equal(Path.Combine(a, "genitalsD.png"), first.Key);
        Assert.Equal(Path.Combine(b, "Gens_D.jpg"), donors[1].Diffuse);
        Assert.Equal("loose map", donors[2].Name);
        Assert.Equal(single, donors[2].Diffuse);
        Assert.Contains("No genitals diffuse map", donors[3].Problem);
        Assert.Contains("isn't there any more", donors[4].Problem);
        Assert.Null(donors[4].Diffuse);
    }

    [Fact]
    public void FemaleBase_reads_VaMs_png_maps_in_place_and_says_when_it_cant()
    {
        Assert.Contains("VaM folder isn't set", GenitalDonorFinder.FemaleBase(null).Problem);
        Assert.Contains("genitalsD.png isn't in", GenitalDonorFinder.FemaleBase(_vam).Problem);

        var folder = Directory.CreateDirectory(GenitalDonorFinder.FemaleBaseFolder(_vam)).FullName;
        foreach (var name in new[] { "genitalsD.png", "genitalsD.jpg", "genitalsS.png", "genitalsN.tif" })
            File.WriteAllBytes(Path.Combine(folder, name), [1]);

        var donor = GenitalDonorFinder.FemaleBase(_vam);

        Assert.Null(donor.Problem);
        Assert.True(donor.IsFallback);
        Assert.Equal(GenitalDonorKeys.FemaleBase, donor.Key);
        Assert.Equal(Path.Combine(folder, "genitalsD.png"), donor.Diffuse);
        Assert.Equal(Path.Combine(folder, "genitalsS.png"), donor.Specular);
        Assert.Equal(Path.Combine(folder, "genitalsN.tif"), donor.Normal);
        Assert.Null(donor.Gloss);
    }

    [Fact]
    public void The_job_wins_over_the_look_which_wins_over_the_default_then_FemaleBase()
    {
        Assert.Equal("job", GenitalDonorKeys.Resolve("job", "look", "default"));
        Assert.Equal("look", GenitalDonorKeys.Resolve(" ", "look", "default"));
        Assert.Equal("default", GenitalDonorKeys.Resolve(null, null, "default"));
        Assert.Equal(GenitalDonorKeys.FemaleBase, GenitalDonorKeys.Resolve(null, "", null));
        Assert.True(GenitalDonorKeys.Same(@"C:\Donors\A\genitalsD.png", "c:/donors/a/genitalsD.png"));
        Assert.True(GenitalDonorKeys.Same("VAM:femalebase", GenitalDonorKeys.FemaleBase));
        Assert.True(GenitalDonorKeys.Same("Moss.Gens:/Custom/x.png", @"moss.gens:/Custom\x.png"));
        Assert.False(GenitalDonorKeys.Same("Moss.Gens:/a.png", "Moss.Gens:/b.png"));
    }

    [Fact]
    public void A_looks_donor_is_saved_in_user_json_and_blank_forgets_it()
    {
        var data = Directory.CreateDirectory(_temp.Combine("Data")).FullName;
        var user = new UserStore(data);
        user.Load();
        const string look = "Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap";

        user.SetGenitalDonor(look, "Moss.Gens:/Custom/Atom/Person/Textures/Moss/Rosy/genitalsD.png");
        user.SetGenitalDonor("Velvet.Noor:/Custom/x.vap", GenitalDonorKeys.FemaleBase);

        var reloaded = new UserStore(data);
        reloaded.Load();
        Assert.Equal("Moss.Gens:/Custom/Atom/Person/Textures/Moss/Rosy/genitalsD.png", reloaded.GenitalDonor(look.ToUpperInvariant()));
        Assert.Equal(GenitalDonorKeys.FemaleBase, reloaded.GenitalDonor("Velvet.Noor:/Custom/x.vap"));
        Assert.Null(reloaded.GenitalDonor("Gale.Bob:/Custom/y.vap"));

        reloaded.SetGenitalDonor(look, " ");
        reloaded.SetGenitalDonor("Velvet.Noor:/Custom/x.vap", null);
        Assert.DoesNotContain("genitalDonors", File.ReadAllText(Path.Combine(data, UserStore.FileName)));
    }

    [Fact]
    public void Donor_settings_default_to_none_and_round_trip()
    {
        var data = Directory.CreateDirectory(_temp.Combine("Settings")).FullName;
        var store = new SettingsStore(data);
        var settings = store.Load().Value;
        Assert.Null(settings.Genitals.DefaultDonor);
        Assert.Null(settings.Genitals.AddedDonors);

        settings.Genitals.DefaultDonor = "Moss.Gens:/Custom/x.png";
        settings.Genitals.AddedDonors = [@"D:\Donors"];
        store.Save(settings);

        var reloaded = new SettingsStore(data).Load().Value;
        Assert.Equal("Moss.Gens:/Custom/x.png", reloaded.Genitals.DefaultDonor);
        Assert.Equal([@"D:\Donors"], reloaded.Genitals.AddedDonors);

        File.WriteAllText(store.FilePath, """{ "schemaVersion": 1, "genitals": null }""");
        Assert.NotNull(new SettingsStore(data).Load().Value.Genitals);
    }
}
