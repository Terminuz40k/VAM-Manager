using System.IO.Compression;
using System.Text;
using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Packages;

public class ContentSummaryTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Counts_scenes_persons_presets_and_assets()
    {
        var builder = new VarBuilder("Velvetbox", "Ines_Portrait", 6)
            .AddHair("Bob", out var hair).AddHair("Bun")
            .AddClothing("Dress", out var dress)
            .AddMorph("Cheeks", out var morph).AddMorph("Nose").AddMorph("Lips")
            .AddTexture("SkinD").AddTexture("SkinS")
            .AddAppearancePreset("Ines", hair, dress, morph);
        builder.AddScene("Ines", persons: 2, hair, dress, morph);
        builder.AddScene("Duo", persons: 3);

        var content = VarReader.Read(builder.Build(_temp.Path)).Content!;

        Assert.Equal(2, content.Scenes.Count);
        Assert.Equal(2, content.Scenes.Single(s => s.Path == "Saves/scene/Ines.json").PersonAtoms);
        Assert.Equal(3, content.Scenes.Single(s => s.Path == "Saves/scene/Duo.json").PersonAtoms);
        Assert.Equal(5, content.PersonAtoms);
        Assert.Equal(1, content.AppearancePresets);
        Assert.Equal(2, content.Hair);
        Assert.Equal(1, content.Clothing);
        Assert.Equal(3, content.Morphs);
        Assert.Equal(2, content.Textures);
        Assert.Equal(0, content.UnreadableScenes);
    }

    [Fact]
    public void Legacy_look_presets_under_Saves_Person_appearance_count_as_presets()
    {
        // Seen in real packages: the look ships only as a legacy preset next to its scene.
        var path = new VarBuilder("Dnaddr", "Yuki", 1)
            .AddFile("Saves/Person/appearance/Yuki.json", """{ "atoms": [] }""")
            .AddFile("Saves/Person/appearance/Yuki.jpg", VarBuilder.TinyJpeg)
            .AddFile("Saves/Person/pose/Stand.json", "{}")
            .Build(_temp.Path);

        Assert.Equal(1, VarReader.Read(path).Content!.AppearancePresets);
    }

    [Fact]
    public void Morphs_in_dsf_format_count_and_a_morph_in_both_formats_counts_once()
    {
        // Seen in real packages: some ship DAZ .dsf morphs, some ship .dsf next to .vmi/.vmb.
        const string folder = "Custom/Atom/Person/Morphs/female/Creator/";
        var path = new VarBuilder("A", "B", 1)
            .AddFile(folder + "Both.vmi", "{}").AddFile(folder + "Both.vmb", [1]).AddFile(folder + "Both.dsf", "{}")
            .AddFile(folder + "VmiOnly.vmi", "{}").AddFile(folder + "VmiOnly.vmb", [1])
            .AddFile(folder + "DsfOnly.dsf", "{}")
            .AddFile("Custom/Scripts/Creator/Plugin/Morph.dsf", "{}")
            .Build(_temp.Path);

        Assert.Equal(3, VarReader.Read(path).Content!.Morphs);
    }

    [Fact]
    public void Total_size_is_the_sum_of_uncompressed_entries()
    {
        var path = new VarBuilder("A", "B", 1).AddTexture("t", 5000).AddFile("readme.txt", "hello").Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(r.Entries.Sum(e => e.Length), r.Content!.TotalSize);
        Assert.True(r.Content.TotalSize > 5000);
    }

    [Fact]
    public void Persons_are_found_by_atom_type_not_by_id()
    {
        var scene = """
            {
              "atoms": [
                { "id": "Person", "type": "Empty" },
                { "id": "Mira", "on": "true", "type": "Person", "storables": [ { "id": "geometry", "type": "Person" } ] },
                { "id": "Anna", "storables": [], "type": "Person" },
                { "id": "Cam", "type": "WindowCamera" }
              ],
              "type": "Person"
            }
            """;

        Assert.Equal(2, Count(scene));
    }

    [Theory]
    [InlineData("""{ "atoms": [] }""", 0)]
    [InlineData("""{ "version": "1.22" }""", 0)]
    [InlineData("""{ "atoms": [ { "type": "person" } ] }""", 0)]
    [InlineData("""{ "other": { "atoms": [ { "type": "Person" } ] }, "atoms": [ { "type": "Person" } ] }""", 1)]
    [InlineData("""{ "atoms": [ { "type": "Person", }, ], }""", 1)]
    [InlineData("// comment\n{ \"atoms\": [ /* x */ { \"type\": \"Person\" } ] }", 1)]
    [InlineData("﻿{ \"atoms\": [ { \"type\": \"Person\" } ] }", 1)]
    public void Scene_edge_cases(string json, int persons)
    {
        Assert.Equal(persons, Count(json));
    }

    [Fact]
    public void A_broken_scene_is_reported_without_failing_the_package()
    {
        var path = new VarBuilder("A", "B", 1)
            .AddFile("Saves/scene/Broken.json", """{ "atoms": [ { "type": "Person" """)
            .AddScene("Fine", persons: 1)
            .Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Ok, r.Status);
        Assert.Null(r.Content!.Scenes.Single(s => s.Path.EndsWith("Broken.json")).PersonAtoms);
        Assert.Equal(1, r.Content.UnreadableScenes);
        Assert.Equal(1, r.Content.PersonAtoms);
    }

    [Fact]
    public void Content_is_kept_when_meta_json_is_broken()
    {
        var path = new VarBuilder("A", "B", 1).WithMetaStyle(MetaStyle.Broken).AddScene("S", persons: 2).Build(_temp.Path);

        var r = VarReader.Read(path);

        Assert.Equal(VarStatus.Unreadable, r.Status);
        Assert.Equal(2, r.Content!.PersonAtoms);
    }

    [Fact]
    public void Tokens_longer_than_the_read_buffer_are_handled()
    {
        var huge = new string('x', 300_000);
        var json = $$"""{ "atoms": [ { "id": "{{huge}}", "type": "Person" }, { "type": "Person" } ] }""";

        Assert.Equal(2, Count(json));
    }

    [Fact]
    public void A_large_scene_is_streamed_not_loaded_whole()
    {
        // ~30 MB scene: 600 Person atoms, each with ~50 KB of storable data.
        var sb = new StringBuilder("{ \"version\": \"1.22\", \"atoms\": [");
        var filler = new string('9', 50_000);
        for (var i = 0; i < 600; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append($$"""{ "id": "P{{i}}", "storables": [ { "id": "geometry", "blob": "{{filler}}" } ], "type": "Person" }""");
        }
        sb.Append("] }");
        var scene = Encoding.UTF8.GetBytes(sb.ToString());
        var path = new VarBuilder("Big", "Scene", 1).AddFile("Saves/scene/Big.json", scene).Build(_temp.Path);
        sb.Clear();

        using var zip = ZipFile.OpenRead(path);
        GC.Collect();
        var before = GC.GetAllocatedBytesForCurrentThread();

        var content = ContentSummarizer.Summarize(zip);

        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(600, content.PersonAtoms);
        Assert.True(scene.Length > 29_000_000);
        Assert.True(allocated < scene.Length / 10, $"allocated {allocated:N0} bytes for a {scene.Length:N0}-byte scene");
    }

    private static int Count(string json)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));
        return SceneScanner.CountPersonAtoms(stream);
    }
}
