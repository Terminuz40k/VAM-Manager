using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Packages;
using VarManager.Core.TextureSets;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.TextureSets;

/// <summary>T8-1: texture sets found in packages and loose files, and favorites that survive rescans.</summary>
public class TextureSetIndexTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _vam;
    private readonly string _addon;
    private readonly string _archive;
    private readonly List<string> _reads = [];
    private readonly List<string> _textureChecks = [];
    private readonly LibraryScanner _scanner;

    public TextureSetIndexTests()
    {
        _vam = Directory.CreateDirectory(_temp.Combine("VaM")).FullName;
        _addon = Directory.CreateDirectory(Path.Combine(_vam, "AddonPackages")).FullName;
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _scanner = new LibraryScanner(
            path =>
            {
                lock (_reads)
                    _reads.Add(Path.GetFileName(path));
                return VarReader.Read(path);
            },
            checkTextures: path =>
            {
                lock (_textureChecks)
                    _textureChecks.Add(Path.GetFileName(path));
                return PackageTextureScan.ScanFile(path);
            });
    }

    public void Dispose() => _temp.Dispose();

    private ScanLocations Locations => new(_addon, _archive, null);

    private static Dictionary<string, string> Slots(params (string Key, string Path)[] slots) => slots.ToDictionary(s => s.Key, s => s.Path);

    /// <summary>A skin package: four diffuse maps and a face normal at 4096, plus a preset pointing at them.</summary>
    private static VarBuilder SkinPackage(string creator, string package, int version, int size = 4096)
    {
        var builder = new VarBuilder(creator, package, version);
        var slots = new Dictionary<string, string>();
        foreach (var zone in new[] { "face", "torso", "limbs", "genitals" })
        {
            builder.AddTextureImage("Skin", $"{zone}D.jpg", size, size, out var path);
            slots[zone + "DiffuseUrl"] = path;
        }
        builder.AddTextureImage("Skin", "faceN.png", 64, 64, out var normal);
        slots["faceNormalUrl"] = normal;
        return builder.AddTexturedPreset("Skin", slots, character: "Female 1");
    }

    private PackageIndex Scan() => _scanner.FullScan(Locations).Index!;

    private IReadOnlyList<TextureSetEntry> Catalog(PackageIndex index, OwnContentIndex? own = null, UserStore? user = null) =>
        TextureSetCatalog.Build(index, own, _vam, user is null ? null : user.IsTextureSetFavorite);

    [Fact]
    public void A_preset_set_has_its_zones_maps_sizes_and_character()
    {
        var path = SkinPackage("Kestrel", "Hana", 1).Build(_addon);

        var record = Scan().ByPath(path)!;

        var set = Assert.Single(record.Content!.TextureSets!);
        Assert.Equal("Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap", set.Source);
        Assert.Null(set.Atom);
        Assert.Equal("Female 1", set.Character);
        Assert.Equal(
            ["face/diffuse", "face/normal", "torso/diffuse", "limbs/diffuse", "genitals/diffuse"],
            set.Maps.Select(m => m.Zone + "/" + m.Map));
        Assert.All(set.Maps.Where(m => m.Map == "diffuse"), m => Assert.Equal((4096, 4096), (m.Width, m.Height)));
        Assert.Equal((64, 64), (set.Maps[1].Width, set.Maps[1].Height));
        Assert.Equal(5, record.Content.TextureImages!.Count);
        Assert.False(record.NeedsTextureCheck);
    }

    [Fact]
    public void The_catalog_lists_it_with_inputs_jobs_can_read()
    {
        var path = SkinPackage("Kestrel", "Hana", 1).Build(_addon);

        var entry = Assert.Single(Catalog(Scan()));

        Assert.Equal("Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap", entry.Key);
        Assert.Equal(TextureSetKind.Preset, entry.Kind);
        Assert.Equal("Skin", entry.Label);
        Assert.Equal(["face", "torso", "limbs", "genitals"], entry.Zones);
        Assert.Equal(4096, entry.Resolution);
        var face = entry.Maps.First(m => m.Zone == "face" && m.Map == "diffuse");
        Assert.Equal(path + ":/Custom/Atom/Person/Textures/Kestrel/Skin/faceD.jpg", face.Input);
        Assert.True(PackageEntryReader.TryParse(face.Input!, out var parsed));
        Assert.Equal(path, parsed!.VarPath);
        Assert.Equal(face, entry.PreviewMap);
        Assert.Equal(entry.Source, entry.ThumbnailItem);
    }

    [Fact]
    public void Skin_presets_and_legacy_person_presets_count_too()
    {
        var slots = Slots(("torsoDiffuseUrl", "Moss.Base.latest:/Custom/Atom/Person/Textures/Moss/T.jpg"));
        var builder = new VarBuilder("Velvet", "Noor", 1)
            .AddTexturedPreset("Tan", slots, kind: "Skin")
            .AddFile("Saves/Person/appearance/Old.json", """{ "atoms" : [ { "id" : "Person", "type" : "Person", "storables" : [ { "id" : "textures", "limbsDiffuseUrl" : "SELF:/x.jpg" } ] } ] }""");
        var path = builder.Build(_addon);

        var sets = Scan().ByPath(path)!.Content!.TextureSets!;

        Assert.Equal(["Custom/Atom/Person/Skin/Velvet/Preset_Tan.vap", "Saves/Person/appearance/Old.json"], sets.Select(s => s.Source).Order(StringComparer.Ordinal));
        Assert.Equal("torso", Assert.Single(sets.Single(s => s.Source.EndsWith(".vap")).Maps).Zone);
        // A legacy preset is a preset: no atom, a preset key and label.
        Assert.Null(sets.Single(s => s.Source.EndsWith(".json")).Atom);
        var legacy = Catalog(Scan()).Single(e => e.Source.EndsWith(".json"));
        Assert.Equal((TextureSetKind.Preset, "Old", "Velvet.Noor:/Saves/Person/appearance/Old.json"), (legacy.Kind, legacy.Label, legacy.Key));
    }

    [Fact]
    public void A_scene_gives_one_set_per_Person_atom_and_ignores_other_atoms()
    {
        var builder = new VarBuilder("Moss", "Duo", 1);
        builder.AddFile("Saves/scene/torsoD.jpg", Images.JpegHeader(2048, 2048));
        builder.AddTextureImage("Duo", "faceD.png", 32, 32, out var face);
        var path = builder.AddTexturedScene(
                "Duo",
                ("Person", "Lexi", Slots(("faceDiffuseUrl", face), ("torsoDiffuseUrl", "torsoD.jpg"))),
                ("Person#2", null, Slots(("limbsNormalUrl", "Other.Pack.3:/Custom/Atom/Person/Textures/O/limbsN.jpg"))),
                ("Person#3", null, Slots()))
            .Build(_addon);

        var sets = Scan().ByPath(path)!.Content!.TextureSets!;

        Assert.Equal(["Person", "Person#2"], sets.Select(s => s.Atom));
        var first = sets[0];
        Assert.Equal("Lexi", first.Character);
        Assert.Equal("Female 1", sets[1].Character);
        // A bare file name is next to the scene; its size is read even outside the Textures folder.
        var torso = first.Maps.Single(m => m.Zone == "torso");
        Assert.Equal(("torsoD.jpg", 2048), (torso.Path, torso.Width));
        Assert.Equal(32, first.Maps.Single(m => m.Zone == "face").Width);
        Assert.Null(Assert.Single(sets[1].Maps).Width);

        var entries = Catalog(Scan());
        Assert.Equal(["Duo (Person#2)", "Duo (Person)"], entries.Where(e => e.Kind == TextureSetKind.Scene).Select(e => e.Label).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(entries, e => e.Kind == TextureSetKind.Folder);
        Assert.Equal("Moss.Duo:/Saves/scene/Duo.json#Person#2", entries.Single(e => e.Atom == "Person#2").Key);
        // The other package isn't in the library: the map stays, with nothing to read.
        Assert.Null(entries.Single(e => e.Atom == "Person#2").Maps.Single().Input);
    }

    [Fact]
    public void Maps_in_another_package_resolve_like_VaM_and_take_its_sizes()
    {
        SkinPackage("Moss", "Base", 1, size: 1024).Build(_addon);
        var newest = SkinPackage("Moss", "Base", 2, size: 2048).Build(_archive);
        var slots = Slots(
            ("faceDiffuseUrl", "Moss.Base.latest:/Custom/Atom/Person/Textures/Moss/Skin/faceD.jpg"),
            ("torsoDiffuseUrl", "Moss.Base.1:/Custom/Atom/Person/Textures/Moss/Skin/torsoD.jpg"));
        new VarBuilder("Kestrel", "Look", 1).AddTexturedPreset("Look", slots).Build(_addon);

        var entry = Catalog(Scan()).Single(e => e.Package!.PackageId == "Kestrel.Look");

        var face = entry.Maps.Single(m => m.Zone == "face");
        Assert.Equal(newest, face.Package!.Path);
        Assert.Equal(2048, face.Width);
        var torso = entry.Maps.Single(m => m.Zone == "torso");
        Assert.Equal(1, torso.Package!.Version);
        Assert.Equal(1024, torso.Width);
        Assert.Equal(2048, entry.Resolution);
    }

    [Fact]
    public void A_package_appears_once_from_its_newest_installed_copy()
    {
        var installed = SkinPackage("Kestrel", "Hana", 2).Build(_addon);
        SkinPackage("Kestrel", "Hana", 2).Build(_archive);
        SkinPackage("Kestrel", "Hana", 1).Build(_archive);

        var entry = Assert.Single(Catalog(Scan()));

        Assert.Equal(installed, entry.Package!.Path);
    }

    [Fact]
    public void A_texture_folder_no_preset_uses_becomes_a_folder_set_with_zones_from_file_names()
    {
        var builder = SkinPackage("Kestrel", "Hana", 1);
        foreach (var name in new[] { "FaceD.jpg", "Torso.png", "TorsoD.jpg", "Limbs_N.jpg", "GenitalsG.jpg", "Makeup_face.png", "random.jpg" })
            builder.AddTextureImage("Extra", name, 512, 512);
        builder.AddTextureImage("Decals", "lipstick.png", 64, 64);
        builder.Build(_addon);

        var entries = Catalog(Scan());

        // The preset's own folder isn't listed again; the folder with only an overlay has no skin maps.
        var folder = Assert.Single(entries, e => e.Kind == TextureSetKind.Folder);
        Assert.Equal("Kestrel.Hana:/Custom/Atom/Person/Textures/Kestrel/Extra/", folder.Key);
        Assert.Equal("Extra", folder.Label);
        Assert.Equal(
            ["face/diffuse FaceD.jpg", "torso/diffuse TorsoD.jpg", "limbs/normal Limbs_N.jpg", "genitals/gloss GenitalsG.jpg"],
            folder.Maps.Select(m => $"{m.Zone}/{m.Map} {Path.GetFileName(m.Path)}"));
        Assert.Null(folder.ThumbnailItem);
        Assert.Equal("face", folder.PreviewMap!.Zone);
    }

    [Fact]
    public void A_broken_preset_never_stops_the_scan_and_other_sets_are_kept()
    {
        var path = SkinPackage("Kestrel", "Hana", 1)
            .AddFile("Custom/Atom/Person/Appearance/Kestrel/Broken.vap", """{ "storables" : [ { "id" : "textures", "faceDiffuseUrl" : "SELF:/x.jpg" """)
            .Build(_addon);

        var record = Scan().ByPath(path)!;

        Assert.False(record.Unreadable);
        Assert.Equal("Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap", Assert.Single(record.Content!.TextureSets!).Source);
    }

    /// <summary>A scene whose atom id holds a Latin-1 byte (not valid UTF-8), as hand-edited files do.</summary>
    private static byte[] Latin1Scene()
    {
        var text = System.Text.Encoding.UTF8.GetBytes(
            """{ "atoms" : [ { "id" : "Ren#", "type" : "Person", "storables" : [ { "id" : "textures", "faceDiffuseUrl" : "SELF:/f.jpg" } ] }, """ +
            """{ "id" : "Person", "type" : "Person", "storables" : [ { "id" : "textures", "torsoDiffuseUrl" : "SELF:/t.jpg" } ] } ] }""");
        var at = Array.IndexOf(text, (byte)'#');
        text[at] = 0xE9; // 'é' in Latin-1
        return text;
    }

    [Fact]
    public void A_scene_with_a_Latin1_byte_still_scans_as_readable()
    {
        var path = new VarBuilder("Moss", "Odd", 1).AddFile("Saves/scene/Odd.json", Latin1Scene()).Build(_addon);

        var record = Scan().ByPath(path)!;

        Assert.False(record.Unreadable, record.Reason);
        Assert.Equal("Saves/scene/Odd.json", Assert.Single(record.Content!.Scenes).Path);
        Assert.NotNull(record.Content.TextureSets);
    }

    [Fact]
    public void The_one_time_texture_pass_completes_over_a_Latin1_scene()
    {
        var path = new VarBuilder("Moss", "Odd", 1).AddFile("Saves/scene/Odd.json", Latin1Scene()).Build(_addon);
        SkinPackage("Kestrel", "Hana", 1).Build(_addon);
        var first = Scan();
        var old = new PackageIndex(first.Records.Select(r => r with { Content = r.Content! with { TextureSets = null, TextureImages = null } }));

        var result = new LibraryScanner().Refresh(old, Locations);

        Assert.False(result.Cancelled);
        Assert.Equal(2, result.TexturesChecked);
        Assert.All(result.Index!.Records, r => Assert.False(r.NeedsTextureCheck));
        Assert.NotNull(result.Index.ByPath(path)!.Content!.TextureSets);
    }

    [Fact]
    public void A_texture_check_that_crashes_marks_the_file_checked_and_the_refresh_goes_on()
    {
        SkinPackage("Kestrel", "Hana", 1).Build(_addon);
        var first = Scan();
        var old = new PackageIndex(first.Records.Select(r => r with { Content = r.Content! with { TextureSets = null } }));
        var crashing = new LibraryScanner(checkTextures: _ => throw new InvalidOperationException("bad data"));

        var result = crashing.Refresh(old, Locations);

        var record = Assert.Single(result.Index!.Records);
        Assert.False(record.NeedsTextureCheck);
        Assert.Empty(record.Content!.TextureSets!);
        // Checked: the next refresh doesn't try again.
        Assert.Equal(0, crashing.Refresh(result.Index, Locations).TexturesChecked);
    }

    [Fact]
    public void A_hostile_BMP_texture_never_stops_the_scan()
    {
        var bmp = new byte[54];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.GetBytes(16).CopyTo(bmp, 18);
        BitConverter.GetBytes(int.MinValue).CopyTo(bmp, 22);
        var path = new VarBuilder("Moss", "Bmp", 1).AddFile("Custom/Atom/Person/Textures/Moss/faceD.bmp", bmp).Build(_addon);
        var loose = Directory.CreateDirectory(Path.Combine(_vam, "Custom", "Atom", "Person", "Textures", "Me")).FullName;
        File.WriteAllBytes(Path.Combine(loose, "faceD.bmp"), bmp);

        var record = Scan().ByPath(path)!;
        var images = OwnContentScanner.RefreshTextureImages([], loose);

        Assert.False(record.Unreadable, record.Reason);
        Assert.Null(Assert.Single(record.Content!.TextureImages!).Width);
        Assert.Null(Assert.Single(images).Width);
    }

    [Fact]
    public void A_slot_path_with_a_bad_character_is_left_unresolved()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_vam, "Custom", "Atom", "Person", "Appearance", "Me")).FullName;
        File.WriteAllText(Path.Combine(folder, "Bad.vap"),
            """{ "storables" : [ { "id" : "textures", "faceDiffuseUrl" : "fa\u0000ce.jpg", "torsoDiffuseUrl" : "Custom/Atom/Person/Textures/t\u0000.jpg" } ] }""");
        var own = OwnContentScanner.Refresh(new OwnContentIndex(), [Path.Combine(_vam, "Custom")]);

        var entry = Assert.Single(Catalog(new PackageIndex(), own));

        Assert.Equal(2, entry.Maps.Count);
        Assert.All(entry.Maps, m => Assert.Null(m.Input));
    }

    [Fact]
    public void The_sets_are_kept_in_index_json()
    {
        SkinPackage("Kestrel", "Hana", 1).Build(_addon);
        var store = new IndexStore(_temp.Combine("VarManagerData"));
        store.Save(Scan());

        var loaded = store.Load().Index;

        var set = Assert.Single(Assert.Single(loaded.Records).Content!.TextureSets!);
        Assert.Equal(5, set.Maps.Count);
        Assert.Equal(4096, set.Maps[0].Width);
        Assert.False(loaded.Records.Single().NeedsTextureCheck);
    }

    [Fact]
    public void Records_from_before_texture_sets_are_scanned_once_without_a_reread()
    {
        var path = SkinPackage("Kestrel", "Hana", 1).Build(_addon);
        new VarBuilder("Gale", "Hair", 1).AddHair("Bob").Build(_archive);
        var first = Scan();
        // As an older version wrote them: no texture fields.
        var old = new PackageIndex(first.Records.Select(r => r with { Content = r.Content! with { TextureSets = null, TextureImages = null } }));
        Assert.All(old.Records, r => Assert.True(r.NeedsTextureCheck));
        Assert.All(old.Records, r => Assert.False(r.NeedsReread));
        _reads.Clear();

        var second = _scanner.Refresh(old, Locations);

        Assert.Empty(_reads);
        Assert.Equal(2, second.TexturesChecked);
        Assert.Equal(0, second.SecurityChecked);
        Assert.Equal(2, second.Unchanged);
        Assert.Single(second.Index!.ByPath(path)!.Content!.TextureSets!);
        Assert.Empty(second.Index.Records.Single(r => r.PackageId == "Gale.Hair").Content!.TextureSets!);

        _textureChecks.Clear();
        var third = _scanner.Refresh(second.Index, Locations);
        Assert.Empty(_textureChecks);
        Assert.Empty(_reads);
        Assert.Equal(0, third.TexturesChecked);
    }

    [Fact]
    public void A_file_that_cant_be_read_now_keeps_its_record_and_is_tried_again()
    {
        SkinPackage("Kestrel", "Hana", 1).Build(_addon);
        var first = Scan();
        var old = new PackageIndex(first.Records.Select(r => r with { Content = r.Content! with { TextureSets = null } }));
        var locked = new LibraryScanner(checkTextures: _ => throw new IOException("locked"));

        var result = locked.Refresh(old, Locations);

        var record = Assert.Single(result.Index!.Records);
        Assert.True(record.NeedsTextureCheck);
        Assert.Equal(first.Records.Single().Content!.TextureImages!.Count, record.Content!.TextureImages!.Count);
    }

    [Fact]
    public void Favorites_persist_across_rescans_and_package_updates()
    {
        var v1 = SkinPackage("Kestrel", "Hana", 1).Build(_addon);
        SkinPackage("Ash", "Base", 1).Build(_addon);
        var data = _temp.Combine("VarManagerData");
        var user = new UserStore(data);
        user.Load();
        var index = Scan();
        var hana = Catalog(index, user: user).Single(e => e.Package!.PackageId == "Kestrel.Hana");
        // Same label: by key until a favorite comes first.
        Assert.Equal("Ash.Base", Catalog(index, user: user)[0].Package!.PackageId);

        user.SetTextureSetFavorite([hana.Key], true);

        // A rescan with no changes, then an update to version 2 (v1 gone) and a restart.
        var rescanned = _scanner.Refresh(index, Locations).Index!;
        Assert.True(Catalog(rescanned, user: user).Single(e => e.Key == hana.Key).IsFavorite);
        File.Delete(v1);
        SkinPackage("Kestrel", "Hana", 2).Build(_addon);
        var updated = _scanner.Refresh(rescanned, Locations).Index!;
        var reloaded = new UserStore(data);
        reloaded.Load();

        var entries = Catalog(updated, user: reloaded);
        Assert.Equal(hana.Key, entries[0].Key);
        Assert.True(entries[0].IsFavorite);
        Assert.Equal(2, entries[0].Package!.Version);
        Assert.False(entries[1].IsFavorite);
    }

    [Fact]
    public void Your_own_presets_and_texture_folders_are_sets_keyed_by_their_VaM_path()
    {
        var textures = Path.Combine(_vam, "Custom", "Atom", "Person", "Textures");
        Directory.CreateDirectory(Path.Combine(textures, "Me", "Look"));
        Directory.CreateDirectory(Path.Combine(textures, "Me", "Spare"));
        File.WriteAllBytes(Path.Combine(textures, "Me", "Look", "faceD.png"), Images.Png(128, 128));
        File.WriteAllBytes(Path.Combine(textures, "Me", "Spare", "torsoN.jpg"), Images.JpegHeader(256, 256));
        File.WriteAllBytes(Path.Combine(textures, "Me", "Spare", "limbsN.jpg"), Images.JpegHeader(256, 256));
        var presetFolder = Directory.CreateDirectory(Path.Combine(_vam, "Custom", "Atom", "Person", "Appearance", "Me")).FullName;
        File.WriteAllText(Path.Combine(presetFolder, "Look.vap"),
            """{ "storables" : [ { "id" : "textures", "faceDiffuseUrl" : "Custom/Atom/Person/Textures/Me/Look/faceD.png", "torsoDiffuseUrl" : "Moss.Base.latest:/Custom/Atom/Person/Textures/Moss/Skin/torsoD.jpg" } ] }""");
        SkinPackage("Moss", "Base", 1, size: 1024).Build(_addon);
        var own = OwnContentScanner.Refresh(new OwnContentIndex(), [Path.Combine(_vam, "Saves"), Path.Combine(_vam, "Custom")], texturesRoot: textures);

        var entries = Catalog(Scan(), own).Where(e => e.Package is null || e.Maps.Any(m => m.Package is null)).ToList();

        var preset = entries.Single(e => e.Kind == TextureSetKind.Preset);
        Assert.Equal("Custom/Atom/Person/Appearance/Me/Look.vap", preset.Key);
        var face = preset.Maps.Single(m => m.Zone == "face");
        Assert.Equal(Path.Combine(textures, "Me", "Look", "faceD.png"), face.Input);
        Assert.Equal(128, face.Width);
        Assert.Equal(1024, preset.Maps.Single(m => m.Zone == "torso").Width);
        // The folder the preset uses isn't listed again; the spare one is.
        var folder = entries.Single(e => e.Kind == TextureSetKind.Folder);
        Assert.Equal("Custom/Atom/Person/Textures/Me/Spare/", folder.Key);
        Assert.Equal(("torso", "normal", 256), (folder.Maps[0].Zone, folder.Maps[0].Map, folder.Maps[0].Width));
    }

    [Fact]
    public void Loose_images_are_only_read_again_when_they_change()
    {
        var textures = Directory.CreateDirectory(Path.Combine(_vam, "Custom", "Atom", "Person", "Textures", "Me")).FullName;
        var file = Path.Combine(textures, "faceD.png");
        File.WriteAllBytes(file, Images.Png(16, 16));
        var first = OwnContentScanner.RefreshTextureImages([], textures);

        var second = OwnContentScanner.RefreshTextureImages(first, textures);
        Assert.Same(first[0], second[0]);

        File.WriteAllBytes(file, Images.Png(32, 16));
        File.SetLastWriteTimeUtc(file, first[0].ModifiedUtc.AddMinutes(1));
        Assert.Equal(32, OwnContentScanner.RefreshTextureImages(second, textures)[0].Width);
    }

    [Fact]
    public void Loose_files_cached_before_texture_sets_are_read_again_once()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_vam, "Custom", "Atom", "Person", "Appearance", "Me")).FullName;
        var preset = Path.Combine(folder, "Look.vap");
        File.WriteAllText(preset, """{ "storables" : [ { "id" : "textures", "faceDiffuseUrl" : "x.jpg" } ] }""");
        string[] roots = [Path.Combine(_vam, "Custom")];
        var first = OwnContentScanner.Refresh(new OwnContentIndex(), roots);
        Assert.Equal(preset, Assert.Single(first.TextureSets).Source);

        var old = new OwnContentIndex([first.ByPath(preset)! with { TextureSets = null }]);
        var second = OwnContentScanner.Refresh(old, roots);
        var third = OwnContentScanner.Refresh(second, roots);

        Assert.Single(second.TextureSets);
        Assert.Same(second.ByPath(preset), third.ByPath(preset));
    }

    [Fact]
    public async Task The_own_content_service_keeps_loose_images_in_its_cache()
    {
        var textures = Directory.CreateDirectory(Path.Combine(_vam, "Custom", "Atom", "Person", "Textures", "Me")).FullName;
        File.WriteAllBytes(Path.Combine(textures, "faceD.png"), Images.Png(16, 8));
        var data = _temp.Combine("VarManagerData");
        await new OwnContentService(data).RefreshAsync(_vam);

        var reloaded = new OwnContentService(data);

        var image = Assert.Single(reloaded.Current.TextureImages);
        Assert.Equal((16, 8), (image.Width, image.Height));
    }
}
