using System.IO.Compression;
using VarManager.Core.Builder;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Builder;

/// <summary>D17-2: adding a scene, look or preset offers the local files it uses.</summary>
public sealed class LocalFilesTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _vam;

    public LocalFilesTests()
    {
        _vam = _temp.Combine("VaM");
        Directory.CreateDirectory(_vam);
    }

    public void Dispose() => _temp.Dispose();

    private void Write(string relative, string text = "x")
    {
        var path = Path.Combine(_vam, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>A fixture package's files, unpacked as loose files in the VaM folder (as a creator has them before packaging).</summary>
    private void Unpack(VarBuilder builder)
    {
        using var zip = new ZipArchive(new MemoryStream(builder.BuildBytes()), ZipArchiveMode.Read);
        foreach (var entry in zip.Entries.Where(e => e.FullName != "meta.json"))
        {
            var path = Path.Combine(_vam, entry.FullName.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            entry.ExtractToFile(path, overwrite: true);
        }
    }

    [Fact]
    public void A_scene_offers_its_hair_clothing_and_morphs_with_the_files_that_go_with_them()
    {
        // A scene that uses loose items by their VaM-relative paths, plus one from a package and a built-in one.
        Unpack(new VarBuilder("Wren", "Beach", 1)
            .AddHair("Bob")
            .AddClothing("Dress")
            .AddMorph("Smile")
            .AddScene("Wren/Beach", 1,
                "Custom/Hair/Female/Wren/Bob/Bob.vam",
                "Custom/Clothing/Female/Wren/Dress/Dress.vam",
                "Custom/Atom/Person/Morphs/female/Wren/Smile.vmi",
                "Other.Pack.3:/Custom/Atom/Person/Morphs/female/Other/Frown.vmi",
                "Custom/Atom/Person/Morphs/female/BuiltIn/NotHere.vmi"));

        var offered = LocalFiles.Find(_vam, "Saves/scene/Wren/Beach.json");

        Assert.Equal(
        [
            "Custom/Hair/Female/Wren/Bob/Bob.vab", "Custom/Hair/Female/Wren/Bob/Bob.vaj", "Custom/Hair/Female/Wren/Bob/Bob.vam", "Custom/Hair/Female/Wren/Bob/Bob_D.jpg",
            "Custom/Clothing/Female/Wren/Dress/Dress.vab", "Custom/Clothing/Female/Wren/Dress/Dress.vaj", "Custom/Clothing/Female/Wren/Dress/Dress.vam", "Custom/Clothing/Female/Wren/Dress/Dress_D.jpg",
            "Custom/Atom/Person/Morphs/female/Wren/Smile.vmb", "Custom/Atom/Person/Morphs/female/Wren/Smile.vmi",
            "Saves/scene/Wren/Beach.jpg",
        ], offered.Select(f => f.Path));
        Assert.Equal(LocalFileKinds.Hair, offered.Single(f => f.Path.EndsWith("Bob.vam")).Kind);
        Assert.Equal(LocalFileKinds.Morph, offered.Single(f => f.Path.EndsWith("Smile.vmb")).Kind);
        Assert.Equal(LocalFileKinds.Thumbnail, offered.Single(f => f.Path.EndsWith("Beach.jpg")).Kind);
        Assert.Equal("Saves/scene/Wren/Beach.json", offered.Single(f => f.Path.EndsWith("Smile.vmi")).UsedBy);
        Assert.Equal("Custom/Atom/Person/Morphs/female/Wren/Smile.vmi", offered.Single(f => f.Path.EndsWith("Smile.vmb")).UsedBy);
    }

    [Fact]
    public void Textures_audio_and_files_named_from_a_clothing_items_settings_are_offered()
    {
        Write("Saves/scene/Wren/Night.json", """
            {
              "version": "1.20",
              "atoms": [
                { "id": "Person", "type": "Person", "storables": [
                  { "id": "textures", "faceDiffuseUrl": "Custom/Atom/Person/Textures/Wren/faceD.png",
                    "bodyDiffuseUrl": "SELF:/Custom/Atom/Person/Textures/Wren/torsoD.png",
                    "limbsDiffuseUrl": "Other.Pack.latest:/Custom/Atom/Person/Textures/limbsD.png" },
                  { "id": "geometry", "clothing": [ { "id": "Custom/Clothing/Female/Wren/Coat/Coat.vam:Coat", "enabled": "true" } ] }
                ] },
                { "id": "Sound", "type": "AudioSource", "storables": [ { "id": "clip", "url": "./audio/waves.mp3" } ] },
                { "id": "Note", "type": "UIText", "storables": [ { "id": "Text", "text": "Hello. This is not a path.png really" } ] }
              ],
            }
            """);
        Write("Saves/scene/Wren/audio/waves.mp3");
        Write("Custom/Atom/Person/Textures/Wren/faceD.png");
        Write("Custom/Atom/Person/Textures/Wren/torsoD.png");
        Write("Custom/Clothing/Female/Wren/Coat/Coat.vam", "{ \"itemType\": \"ClothingFemale\" }");
        // The settings name a texture kept elsewhere: read in turn.
        Write("Custom/Clothing/Female/Wren/Coat/Coat.vaj", "{ \"storables\": [ { \"id\": \"Mat\", \"_MainTex\": \"Custom/Atom/Person/Textures/Wren/Shared/coatD.png\" } ] }");
        Write("Custom/Atom/Person/Textures/Wren/Shared/coatD.png");

        var offered = LocalFiles.Find(_vam, "Saves/scene/Wren/Night.json").Select(f => (f.Path, f.Kind)).ToList();

        Assert.Equal(
        [
            ("Custom/Clothing/Female/Wren/Coat/Coat.vaj", LocalFileKinds.Clothing),
            ("Custom/Clothing/Female/Wren/Coat/Coat.vam", LocalFileKinds.Clothing),
            ("Custom/Atom/Person/Textures/Wren/faceD.png", LocalFileKinds.Texture),
            ("Custom/Atom/Person/Textures/Wren/Shared/coatD.png", LocalFileKinds.Texture),
            ("Saves/scene/Wren/audio/waves.mp3", LocalFileKinds.Audio),
        ], offered);
    }

    [Fact]
    public void An_appearance_preset_offers_its_morphs_and_thumbnail()
    {
        Unpack(new VarBuilder("Wren", "Look", 1)
            .AddMorph("Nose")
            .AddAppearancePreset("Mira", "Custom/Atom/Person/Morphs/female/Wren/Nose.vmi"));

        var preset = "Custom/Atom/Person/Appearance/Wren/Mira/Preset_Mira.vap";
        Assert.True(LocalFiles.HasUses(preset));
        Assert.Equal(
            ["Custom/Atom/Person/Morphs/female/Wren/Nose.vmb", "Custom/Atom/Person/Morphs/female/Wren/Nose.vmi", "Custom/Atom/Person/Appearance/Wren/Mira/Preset_Mira.jpg"],
            LocalFiles.Find(_vam, preset).Select(f => f.Path));
    }

    [Fact]
    public void A_broken_scene_offers_only_its_thumbnail_and_a_file_that_isnt_a_scene_offers_nothing()
    {
        Write("Saves/scene/Broken.json", "{ \"atoms\": [ ");
        Write("Saves/scene/Broken.jpg");

        Assert.Equal(["Saves/scene/Broken.jpg"], LocalFiles.Find(_vam, "Saves/scene/Broken.json").Select(f => f.Path));
        Assert.False(LocalFiles.HasUses("Custom/Atom/Person/Textures/Wren/faceD.png"));
        Assert.True(LocalFiles.HasUses("Saves/scene/Broken.json"));
    }

    [Fact]
    public void Paths_outside_Custom_and_Saves_and_drive_paths_are_never_offered()
    {
        Write("AddonPackages/x.png");
        Write("Saves/scene/Out.json", """{ "a": "../AddonPackages/x.png", "b": "C:/Windows/win.ini", "c": "AddonPackages/x.png" }""");

        Assert.Empty(LocalFiles.Find(_vam, "Saves/scene/Out.json"));
    }
}
