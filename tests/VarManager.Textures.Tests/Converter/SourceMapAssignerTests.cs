using System.IO.Compression;
using System.Text;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;

namespace VarManager.Textures.Tests.Converter;

/// <summary>T11-5: which image is which source map and map type (SPEC 15.6, 15.7).</summary>
public class SourceMapAssignerTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static TileTable Route(string id) => RouteRegistry.TilesFor(id)!;

    [Theory]
    [InlineData("Skin_Head_D", "Skin|Head|D")]
    [InlineData("X3D-Name1Head-Color", "X|3|D|Name|1|Head|Color")]
    [InlineData("3XY_NameArms00", "3|XY|Name|Arms|00")]
    [InlineData("name_FACE", "name|FACE")]
    [InlineData("name_EYEBump", "name|EYE|Bump")]
    [InlineData("G8FBaseFaceMapD_1001", "G|8|F|Base|Face|Map|D|1001")]
    public void File_names_split_into_words(string name, string words) =>
        Assert.Equal(words.Split('|'), SourceMapKeywords.Words(name));

    [Fact]
    public void Every_route_has_words_for_exactly_its_maps()
    {
        foreach (var table in RouteRegistry.TileTables)
        {
            var maps = table.Maps.Select(m => m.Map).Concat(table.Udim.Select(u => u.Map)).Distinct().Order();
            Assert.Equal(maps, SourceMapKeywords.Default.MapWords(table.RouteId).Values.Distinct().Order());
        }
    }

    [Fact]
    public void Map_types_come_from_the_last_type_word_and_codes_count_only_at_the_end()
    {
        var k = SourceMapKeywords.Default;
        Assert.Equal(MapType.Diffuse, k.TypeOf(SourceMapKeywords.Words("X3D-Name1Head-Color"), out _));
        Assert.Equal(MapType.Normal, k.TypeOf(SourceMapKeywords.Words("X3D-Name1Head-Normal"), out _));
        Assert.Equal(MapType.Normal, k.TypeOf(SourceMapKeywords.Words("Skin_Head_N_1001"), out _));
        Assert.Equal(MapType.Gloss, k.TypeOf(SourceMapKeywords.Words("Skin_Torso_G"), out _));
        Assert.Equal(MapType.Roughness, k.TypeOf(SourceMapKeywords.Words("SkinLegsRoughness"), out _));
        Assert.Equal(MapType.Specular, k.TypeOf(SourceMapKeywords.Words("Skin_Arms_Spec"), out _));
        Assert.Equal(MapType.Bump, k.TypeOf(SourceMapKeywords.Words("Skin_Face_Bump"), out _));
        Assert.Null(k.TypeOf(SourceMapKeywords.Words("Skin_Arms00"), out var other));
        Assert.False(other);
        Assert.Null(k.TypeOf(SourceMapKeywords.Words("Skin_TorsoSSS"), out other));
        Assert.True(other);
        Assert.Equal(MapType.Diffuse, k.TypeOf(SourceMapKeywords.Words("AlphaSkin_Head_D"), out other));
        Assert.False(other);
    }

    [Fact]
    public void Heuristics_assign_maps_and_types_and_leave_the_rest_out()
    {
        var files = Files("S_Head_D.jpg", "S_Body_D.jpg", "S_Arms_D.jpg", "S_Legs_D.jpg",
            "S_Head_N.png", "S_Body_N.png", "S_Eyes_D.jpg", "S_Head_SSS.jpg", "S_Gens_D.jpg", "readme.txt");

        var result = SourceMapAssigner.Assign(Route("g9"), files);

        Assert.True(result.Ready, result.Describe());
        Assert.Equal(["head", "body", "arms", "legs"], result.Maps);
        Assert.Equal(File("S_Head_D.jpg"), result.FileFor("head", MapType.Diffuse));
        Assert.Equal(File("S_Legs_D.jpg"), result.FileFor("Legs", MapType.Diffuse));
        Assert.Equal(File("S_Body_N.png"), result.FileFor("body", MapType.Normal));
        Assert.All(result.Assigned, a => Assert.Equal(AssignmentSource.Heuristic, a.Source));
        var partial = Assert.Single(result.Issues);
        Assert.Equal(AssignmentIssueKind.PartialType, partial.Kind);
        Assert.Contains("arms, legs", partial.Message);
        Assert.Equal(["S_Eyes_D.jpg", "S_Gens_D.jpg", "S_Head_SSS.jpg"], result.Unused.Select(u => Path.GetFileName(u.File)));
    }

    [Fact]
    public void Udim_numbers_beat_words_and_ignored_tiles_are_left_out()
    {
        var files = Files("Skin_Head_1001.png", "Skin_Head_1002.png", "Skin_Body_1003.png", "Skin_Legs_1004.png",
            "Skin_Arms_1005.png", "Skin_Mouth_1006.png", "Skin_Head_N_1001.png");

        var result = SourceMapAssigner.Assign(Route("g81"), files);

        Assert.True(result.Ready, result.Describe());
        Assert.Equal(File("Skin_Head_1001.png"), result.FileFor("face", MapType.Diffuse));
        Assert.Equal(File("Skin_Head_1002.png"), result.FileFor("head", MapType.Diffuse));
        Assert.Equal(File("Skin_Head_N_1001.png"), result.FileFor("face", MapType.Normal));
        Assert.Contains(result.Unused, u => u.File == File("Skin_Mouth_1006.png") && u.Reason.Contains("1006"));
    }

    [Fact]
    public void A_stated_type_beats_an_assumed_one_and_a_tie_is_ambiguous_until_overridden()
    {
        var files = Files("V_FACE.jpg", "V_Face_D.jpg", "V_TORSO.jpg", "V_LIMBS_A.jpg", "V_LIMBS_B2.jpg", "V_Limbs.jpg", "V_Limbs01.jpg");

        var result = SourceMapAssigner.Assign(Route("v4"), files);

        Assert.Equal(File("V_Face_D.jpg"), result.FileFor("face", MapType.Diffuse));
        Assert.Equal(File("V_TORSO.jpg"), result.FileFor("torso", MapType.Diffuse));
        Assert.False(result.Ready);
        var ambiguous = Assert.Single(result.Issues, i => i.Kind == AssignmentIssueKind.Ambiguous);
        Assert.Equal(("limbs", MapType.Diffuse), (ambiguous.Map, ambiguous.Type));
        Assert.Equal([File("V_Limbs.jpg"), File("V_Limbs01.jpg"), File("V_LIMBS_A.jpg")], ambiguous.Candidates.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Null(result.FileFor("limbs", MapType.Diffuse));

        var fixedUp = SourceMapAssigner.Assign(Route("v4"), files, new SourceMapOptions
        {
            Overrides = [SourceMapOverride.Parse($"limbs={File("V_Limbs01.jpg")}")],
        });
        Assert.True(fixedUp.Ready, fixedUp.Describe());
        var limbs = fixedUp.Assigned.Single(a => a.Map == "limbs" && a.Type == MapType.Diffuse);
        Assert.Equal((File("V_Limbs01.jpg"), AssignmentSource.Override), (limbs.File, limbs.Source));
    }

    [Fact]
    public void Missing_maps_and_bad_overrides_block()
    {
        var files = Files("S_Head_D.jpg", "S_Body_D.jpg", "S_Arms_D.jpg");

        var result = SourceMapAssigner.Assign(Route("g3"), files, new SourceMapOptions
        {
            Overrides = [new SourceMapOverride("tail", MapType.Diffuse, File("S_Arms_D.jpg")), SourceMapOverride.Parse("head:normal=" + File("nope.png"))],
        });

        Assert.False(result.Ready);
        Assert.Contains(result.Issues, i => i.Kind == AssignmentIssueKind.MissingDiffuse && i.Map == "legs");
        Assert.Equal(2, result.Issues.Count(i => i.Kind == AssignmentIssueKind.BadOverride));
        Assert.Contains("ERROR: No diffuse image for the legs map.", result.Describe());
    }

    [Fact]
    public void Overrides_parse_map_type_and_file()
    {
        Assert.Equal(new SourceMapOverride("head", MapType.Normal, @"C:\x\a b.png"), SourceMapOverride.Parse(@"head:Normal=""C:\x\a b.png"""));
        Assert.Equal(new SourceMapOverride("legs", MapType.Diffuse, "l.jpg"), SourceMapOverride.Parse("legs=l.jpg"));
        Assert.Equal(new SourceMapOverride("legs", MapType.Bump, null), SourceMapOverride.Parse("legs:bump="));
        Assert.Throws<FormatException>(() => SourceMapOverride.Parse("legs"));
        Assert.Contains("roughness", Assert.Throws<FormatException>(() => SourceMapOverride.Parse("legs:shiny=x")).Message);
    }

    [Fact]
    public void A_preset_overrides_the_heuristics()
    {
        // Heuristics alone would take the *_D files. The preset (gzip, like a real .duf) says otherwise:
        // a 3Delight library material for Face/Lips/Ears, an Iray extra channel for the normal map, an image
        // found under a library root, and one surface with a different image that the majority outvotes.
        var files = Files("S_Head_D.jpg", "S_Body_D.jpg", "S_Arms_D.jpg", "S_Legs_D.jpg", "picked_face.jpg", "lips_only.jpg");
        var library = Path.Combine(_temp.Path, "lib");
        Directory.CreateDirectory(Path.Combine(library, "Runtime", "Textures", "Some Vendor"));
        System.IO.File.WriteAllText(Path.Combine(library, "Runtime", "Textures", "Some Vendor", "torso normal.png"), "");

        var preset = DufMaterialPreset.Read(Gzip(PresetJson));
        var result = SourceMapAssigner.Assign(Route("g3"), files, new SourceMapOptions { Preset = preset, LibraryRoots = [library] });

        Assert.True(result.Ready, result.Describe());
        var head = result.Assigned.Single(a => a.Map == "head" && a.Type == MapType.Diffuse);
        Assert.Equal((File("picked_face.jpg"), AssignmentSource.Preset), (head.File, head.Source));
        Assert.Equal(Path.Combine(library, "Runtime", "Textures", "Some Vendor", "torso normal.png"), result.FileFor("body", MapType.Normal));
        Assert.Equal(File("S_Body_D.jpg"), result.FileFor("body", MapType.Diffuse));
        Assert.Equal(AssignmentSource.Heuristic, result.Assigned.Single(a => a.Map == "body" && a.Type == MapType.Diffuse).Source);
        Assert.Contains(result.Issues, i => i.Kind == AssignmentIssueKind.Note && i.Candidates.Contains(File("lips_only.jpg")));
        Assert.Contains(result.Issues, i => i.Kind == AssignmentIssueKind.PresetImageNotFound && i.Map == "legs");
        Assert.Equal(File("S_Legs_D.jpg"), result.FileFor("legs", MapType.Diffuse));
        Assert.Contains(result.Unused, u => u.File == File("S_Head_D.jpg"));
    }

    [Fact]
    public void A_preset_reads_surfaces_channels_and_images()
    {
        var preset = DufMaterialPreset.Parse(PresetJson);

        Assert.Contains(preset.Images, i => i.Surface == "Lips" && i.ImagePath == "/Runtime/Textures/Some Vendor/picked_face.jpg");
        Assert.Contains(preset.Images, i => i.Surface == "Lips" && i.Channels.Contains("Bump Strength") && i.ImagePath.EndsWith("lips_only.jpg"));
        Assert.Contains(preset.Images, i => i.Surface == "Torso" && i.Channels.Contains("Normal Map"));
        Assert.Contains(preset.Images, i => i.Surface == "Forearms" && i.Layered);
        Assert.DoesNotContain(preset.Images, i => i.Surface == "Ears" && i.Channels.Contains("diffuse"));
        Assert.Throws<InvalidDataException>(() => DufMaterialPreset.Parse("{ not json"));
    }

    [Fact]
    public void A_preset_tie_is_ambiguous()
    {
        const string json = """
            { "scene": { "materials": [
              { "groups": [ "Face" ], "diffuse": { "channel": { "id": "diffuse", "image_file": "/a/one.jpg" } } },
              { "groups": [ "Lips" ], "diffuse": { "channel": { "id": "diffuse", "image_file": "/a/two.jpg" } } } ] } }
            """;
        var files = Files("one.jpg", "two.jpg", "S_Head_D.jpg");

        var result = SourceMapAssigner.Assign(Route("g3"), files, new SourceMapOptions { Preset = DufMaterialPreset.Parse(json) });

        var tie = Assert.Single(result.Issues, i => i.Kind == AssignmentIssueKind.Ambiguous);
        Assert.Equal([File("one.jpg"), File("two.jpg")], tie.Candidates.Order());
        Assert.Null(result.FileFor("head", MapType.Diffuse));
    }

    /// <summary>
    /// A 3Delight-style material library entry (Face, Lips and Ears share it; Ears clears its diffuse
    /// with a null image), an Iray-style inline material with an extra channel list, and an
    /// image_library entry with two layers.
    /// </summary>
    private const string PresetJson = """
        {
          "file_version": "0.6.0.0",
          "asset_info": { "id": "/test.duf", "type": "preset_material" },
          "image_library": [
            { "id": "face%20img", "name": "face", "map": [ { "url": "/Runtime/Textures/Some%20Vendor/picked_face.jpg" } ] },
            { "id": "arm-layers", "name": "arms", "map": [ { "url": "/Runtime/Textures/Some Vendor/S_Arms_D.jpg" }, { "url": "/Runtime/Textures/Some Vendor/tattoo.png" } ] }
          ],
          "material_library": [
            { "id": "Skin", "diffuse": { "channel": { "id": "diffuse", "type": "color", "value": [ 1, 1, 1 ], "image": "#face%20img" } } }
          ],
          "scene": { "materials": [
            { "url": "#Skin", "groups": [ "Face" ] },
            { "url": "#Skin", "groups": [ "Ears" ], "diffuse": { "channel": { "id": "diffuse", "image": null } } },
            { "url": "#Skin", "groups": [ "Lips" ],
              "extra": [ { "type": "studio_material_channels", "channels": [
                { "channel": { "id": "Bump Strength", "type": "float", "image_file": "/Runtime/Textures/Some Vendor/lips_only.jpg" } } ] } ] },
            { "id": "Lips-2", "groups": [ "Nostrils" ], "diffuse": { "channel": { "id": "diffuse", "image_file": "/Runtime/Textures/Some Vendor/lips_only.jpg" } } },
            { "url": "/data/x/PBRSkin.dsf#PBRSkin", "groups": [ "Torso" ],
              "extra": [ { "type": "studio_material_channels", "channels": [
                { "channel": { "id": "Normal Map", "type": "float", "image_file": "/Runtime/Textures/Some%20Vendor/torso%20normal.png" } },
                { "channel": { "id": "Translucency Color", "type": "float_color", "image_file": "/Runtime/Textures/Some Vendor/sss.jpg" } } ] } ] },
            { "groups": [ "Forearms" ], "diffuse": { "channel": { "id": "diffuse", "label": "Base Color", "image": "#arm-layers" } } },
            { "groups": [ "Legs" ], "diffuse": { "channel": { "id": "diffuse", "image_file": "/Runtime/Textures/Some Vendor/not_here.jpg" } } },
            { "groups": [ "Pupils" ], "diffuse": { "channel": { "id": "diffuse", "image_file": "/Runtime/Textures/Some Vendor/eye.jpg" } } }
          ] }
        }
        """;

    /// <summary>
    /// The real sample skins (samples/, git-ignored) assign by heuristics alone: every route map gets
    /// exactly one diffuse image and nothing blocks. Asserts on the shape only, never on file names.
    /// </summary>
    [Theory]
    [InlineData("Victoria4", "v4")]
    [InlineData("Genesis3female", "g3")]
    [InlineData("Genesis8female", "g3")]
    [InlineData("Genesis9", "g9")]
    public void Sample_skins_assign_by_heuristics(string folder, string route)
    {
        if (Samples.Root is not { } root || !Directory.Exists(Path.Combine(root, folder)))
            return;
        var images = Directory.EnumerateFiles(Path.Combine(root, folder), "*", SearchOption.AllDirectories).ToList();

        var result = SourceMapAssigner.Assign(Route(route), images);

        Assert.True(result.Ready, $"{folder}: {result.Issues.Count(i => i.Blocking)} blocking issue(s)");
        Assert.Empty(result.Issues);
        foreach (var map in result.Maps)
            Assert.Single(result.Assigned, a => a.Map == map && a.Type == MapType.Diffuse);
        Assert.Equal(result.Maps.Count, result.Assigned.Select(a => a.File).Distinct().Count());
        Assert.All(result.Assigned, a => Assert.Equal(AssignmentSource.Heuristic, a.Source));
    }

    /// <summary>The real material presets in the sample product zips parse (gzip and plain), read in memory.</summary>
    [Fact]
    public void Sample_presets_parse()
    {
        if (Samples.Root is not { } root)
            return;

        foreach (var zipPath in Directory.EnumerateFiles(root, "*.zip", SearchOption.AllDirectories))
        {
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".duf", StringComparison.OrdinalIgnoreCase)))
            {
                using var stream = entry.Open();
                var preset = DufMaterialPreset.Read(stream);
                Assert.All(preset.Images, i => Assert.False(string.IsNullOrEmpty(i.ImagePath)));
            }
        }
    }

    private string File(string name) => _temp.File(name);

    private List<string> Files(params string[] names)
    {
        foreach (var name in names)
            System.IO.File.WriteAllText(File(name), "");
        return names.Select(File).ToList();
    }

    private static MemoryStream Gzip(string text)
    {
        var output = new MemoryStream();
        using (var gzip = new GZipStream(output, CompressionLevel.Fastest, leaveOpen: true))
            gzip.Write(Encoding.UTF8.GetBytes(text));
        output.Position = 0;
        return output;
    }
}
