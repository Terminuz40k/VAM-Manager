using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Fixtures;

/// <summary>Checks the fixture generator itself, so later tests can rely on what it builds.</summary>
[Collection(PerformanceCollection.Name)]
public class FixtureGeneratorTests : IDisposable
{
    private static readonly JsonDocumentOptions Lenient = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Builds_a_var_named_after_creator_package_and_version_with_meta_json()
    {
        var path = new VarBuilder("Northlight", "Mira_Look", 4).Build(_temp.Path);

        Assert.Equal("Northlight.Mira_Look.4.var", Path.GetFileName(path));
        using var zip = ZipFile.OpenRead(path);
        var meta = ReadJson(zip, "meta.json");
        Assert.Equal("Northlight", meta["creatorName"]!.GetValue<string>());
        Assert.Equal("Mira_Look", meta["packageName"]!.GetValue<string>());
    }

    [Fact]
    public void Writes_nested_dependencies_in_all_reference_forms()
    {
        var path = new VarBuilder("A", "Look", 1)
            .DependsOn("Kestrel.HairPack_02.7", "Kestrel.Base.3")
            .DependsOn("Moonward.SkinTextures.latest")
            .DependsOn("Saltmarsh.Morphs.min12")
            .Build(_temp.Path);

        using var zip = ZipFile.OpenRead(path);
        var deps = ReadJson(zip, "meta.json")["dependencies"]!.AsObject();
        Assert.Equal(["Kestrel.HairPack_02.7", "Moonward.SkinTextures.latest", "Saltmarsh.Morphs.min12"], deps.Select(d => d.Key));
        Assert.True(deps["Kestrel.HairPack_02.7"]!["dependencies"]!.AsObject().ContainsKey("Kestrel.Base.3"));
    }

    [Theory]
    [InlineData(MetaStyle.WithBom)]
    [InlineData(MetaStyle.TrailingCommas)]
    [InlineData(MetaStyle.WithComments)]
    public void Messy_meta_styles_are_messy_but_leniently_parseable(MetaStyle style)
    {
        var builder = new VarBuilder("A", "B", 1).DependsOn("X.Y.1").WithMetaStyle(style);

        using var zip = new ZipArchive(new MemoryStream(builder.BuildBytes()));
        var bytes = ReadBytes(zip, "meta.json");

        Assert.ThrowsAny<JsonException>(() => JsonDocument.Parse(bytes));
        var withoutBom = style == MetaStyle.WithBom ? bytes[3..] : bytes;
        Assert.Equal("A", JsonNode.Parse(withoutBom, documentOptions: Lenient)!["creatorName"]!.GetValue<string>());
        if (style == MetaStyle.WithBom)
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes[..3]);
    }

    [Fact]
    public void Broken_meta_does_not_parse_even_leniently()
    {
        using var zip = new ZipArchive(new MemoryStream(new VarBuilder("A", "B", 1).WithMetaStyle(MetaStyle.Broken).BuildBytes()));

        Assert.ThrowsAny<JsonException>(() => JsonNode.Parse(ReadBytes(zip, "meta.json"), documentOptions: Lenient));
    }

    [Fact]
    public void Missing_meta_leaves_it_out()
    {
        using var zip = new ZipArchive(new MemoryStream(new VarBuilder("A", "B", 1).WithMetaStyle(MetaStyle.Missing).AddTexture("t").BuildBytes()));

        Assert.Null(zip.GetEntry("meta.json"));
    }

    [Fact]
    public void Broken_zip_does_not_open()
    {
        var path = new VarBuilder("A", "B", 1).AddTexture("t", 4096).AsBrokenZip().Build(_temp.Path);

        Assert.ThrowsAny<InvalidDataException>(() => ZipFile.OpenRead(path).Dispose());
    }

    [Fact]
    public void Scene_has_the_requested_Person_atoms_with_string_values_and_references()
    {
        var builder = new VarBuilder("Velvetbox", "Ines_Portrait", 6)
            .AddHair("Bob", out var hair)
            .AddClothing("Dress", out var dress)
            .AddMorph("Cheeks", out var morph);
        builder.AddScene("Ines", persons: 3, hair, dress, morph, "Kestrel.HairPack_02.7:/Custom/Hair/Female/Kestrel/Long/Long.vam");

        using var zip = new ZipArchive(new MemoryStream(builder.BuildBytes()));
        var atoms = ReadJson(zip, "Saves/scene/Ines.json")["atoms"]!.AsArray();
        var persons = atoms.Where(a => a!["type"]!.GetValue<string>() == "Person").ToList();
        var geometry = persons[0]!["storables"]!.AsArray().First(s => s!["id"]!.GetValue<string>() == "geometry")!;

        Assert.Equal(3, persons.Count);
        Assert.Equal(4, atoms.Count);
        Assert.Equal("0.65", geometry["morphs"]![0]!["value"]!.GetValue<string>());
        Assert.Equal(dress, geometry["clothing"]![0]!["id"]!.GetValue<string>());
        Assert.Equal(2, geometry["hair"]!.AsArray().Count);
        Assert.StartsWith("SELF:/Custom/Hair/Female/Velvetbox/Bob/", hair);
        Assert.NotNull(zip.GetEntry("Saves/scene/Ines.jpg"));
    }

    [Fact]
    public void Assets_follow_VaMs_folder_layout()
    {
        var builder = new VarBuilder("Kestrel", "Hana", 3)
            .AddHair("Bob").AddClothing("Dress").AddMorph("Cheeks").AddTexture("Skin")
            .AddAppearancePreset("Hana");

        using var zip = new ZipArchive(new MemoryStream(builder.BuildBytes()));
        var names = zip.Entries.Select(e => e.FullName).ToList();

        Assert.Contains("Custom/Hair/Female/Kestrel/Bob/Bob.vam", names);
        Assert.Contains("Custom/Hair/Female/Kestrel/Bob/Bob.vab", names);
        Assert.Contains("Custom/Hair/Female/Kestrel/Bob/Bob.vaj", names);
        Assert.Contains("Custom/Clothing/Female/Kestrel/Dress/Dress.vam", names);
        Assert.Contains("Custom/Atom/Person/Morphs/female/Kestrel/Cheeks.vmi", names);
        Assert.Contains("Custom/Atom/Person/Morphs/female/Kestrel/Cheeks.vmb", names);
        Assert.Contains("Custom/Atom/Person/Textures/Kestrel/Skin.jpg", names);
        Assert.Contains("Custom/Atom/Person/Appearance/Kestrel/Hana/Preset_Hana.vap", names);
        Assert.Contains("Custom/Atom/Person/Appearance/Kestrel/Hana/Preset_Hana.jpg", names);
    }

    [Fact]
    public void Same_asset_bytes_in_two_packages_are_identical()
    {
        // De-bloat (D12) matches bundled copies by hash, so equal inputs must give equal bytes.
        using var a = new ZipArchive(new MemoryStream(new VarBuilder("Kestrel", "Hair", 1).AddHair("Bob").BuildBytes()));
        using var b = new ZipArchive(new MemoryStream(new VarBuilder("Kestrel", "Look", 1).AddHair("Bob").BuildBytes()));

        Assert.Equal(ReadBytes(a, "Custom/Hair/Female/Kestrel/Bob/Bob.vab"), ReadBytes(b, "Custom/Hair/Female/Kestrel/Bob/Bob.vab"));
    }

    [Fact]
    public void Library_is_deterministic_and_has_the_expected_mix()
    {
        var info = FixtureLibrary.Generate(_temp.Combine("lib"), 200, seed: 7);
        var again = FixtureLibrary.Generate(_temp.Combine("lib2"), 200, seed: 7);

        Assert.Equal(200, info.Files.Count);
        Assert.Equal(200, Directory.GetFiles(info.Folder, "*.var", SearchOption.AllDirectories).Length);
        Assert.Equal(50, info.Looks);
        Assert.Equal(8, info.Unreadable);
        Assert.Equal(
            info.Files.Select(f => new FileInfo(f).Length),
            again.Files.Select(f => new FileInfo(f).Length));
    }

    [Fact]
    public void Generates_10000_packages_in_under_a_minute()
    {
        var watch = Stopwatch.StartNew();

        var info = FixtureLibrary.Generate(_temp.Combine("big"), 10_000);

        watch.Stop();
        Assert.Equal(10_000, Directory.GetFiles(info.Folder, "*.var", SearchOption.AllDirectories).Length);
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(watch.Elapsed < TimeSpan.FromMinutes(1), $"took {watch.Elapsed}");
    }

    private static JsonNode ReadJson(ZipArchive zip, string entry) =>
        JsonNode.Parse(ReadBytes(zip, entry), documentOptions: Lenient)!;

    private static byte[] ReadBytes(ZipArchive zip, string entry)
    {
        using var stream = zip.GetEntry(entry)!.Open();
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
