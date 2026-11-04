using System.IO.Compression;
using System.Text;
using VarManager.Core.Debloat;
using VarManager.Core.Files;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Packages;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Debloat;

/// <summary>D12-3: repointing SELF:/ references to the original packages.</summary>
public class ReferenceRewriterTests : IDisposable
{
    private const string Bob = "Custom/Hair/Female/Gale/Bob/Bob.vam";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static readonly Dictionary<string, string> BobToGale = new() { [Bob] = "Gale.Bob.3:/" + Bob };

    [Fact]
    public void Global_replace_covers_storable_ids_and_morph_uids()
    {
        const string scene = """
            { "storables" : [
              { "id" : "hair", "url" : "SELF:/Custom/Hair/Female/Gale/Bob/Bob.vam" },
              { "id" : "SELF:/Custom/Hair/Female/Gale/Bob/Bob.vam:Bob", "color" : "0.5" },
              { "id" : "geometry", "morphs" : [ { "uid" : "SELF:/Custom/Atom/Person/Morphs/female/Gale/Nose.vmi", "value" : "0.3" } ] }
            ] }
            """;
        var references = new Dictionary<string, string>(BobToGale)
        {
            ["Custom/Atom/Person/Morphs/female/Gale/Nose.vmi"] = "Gale.Morphs.1:/Custom/Atom/Person/Morphs/female/Gale/Nose.vmi",
        };

        var result = ReferenceRewriter.Rewrite(scene, references, out var count);

        Assert.Equal(3, count);
        Assert.Contains("\"url\" : \"Gale.Bob.3:/Custom/Hair/Female/Gale/Bob/Bob.vam\"", result);
        Assert.Contains("\"id\" : \"Gale.Bob.3:/Custom/Hair/Female/Gale/Bob/Bob.vam:Bob\"", result);
        Assert.Contains("\"uid\" : \"Gale.Morphs.1:/Custom/Atom/Person/Morphs/female/Gale/Nose.vmi\"", result);
        Assert.DoesNotContain("SELF:/", result);
    }

    [Theory]
    [InlineData("SELF:/Custom/Hair/Female/Gale/Bob/Bob.vam2")]
    [InlineData("SELF:/Custom/Hair/Female/Gale/Bob/Bob.vam.bak")]
    [InlineData("SELF:/Custom/Hair/Female/Gale/Bob/Bob.vam copy.vam")]
    [InlineData("SELF:/Custom/Hair/Female/Gale/Bob/Bob.vam/inner.jpg")]
    public void A_longer_path_that_starts_with_a_matched_one_is_left_alone(string other)
    {
        var text = $"{{ \"a\" : \"{other}\" }}";

        Assert.Equal(text, ReferenceRewriter.Rewrite(text, BobToGale, out var count));
        Assert.Equal(0, count);
    }

    [Fact]
    public void When_one_matched_path_is_a_prefix_of_another_each_gets_its_own_reference()
    {
        var references = new Dictionary<string, string>
        {
            ["Custom/Tex/a.jpg"] = "Gale.Short.1:/a.jpg",
            ["Custom/Tex/a.jpg.png"] = "Gale.Long.1:/b.png",
        };

        var result = ReferenceRewriter.Rewrite("""{ "x" : "SELF:/Custom/Tex/a.jpg", "y" : "SELF:/Custom/Tex/a.jpg.png" }""", references, out var count);

        Assert.Equal("""{ "x" : "Gale.Short.1:/a.jpg", "y" : "Gale.Long.1:/b.png" }""", result);
        Assert.Equal(2, count);
    }

    [Fact]
    public void Paths_match_without_regard_to_case() =>
        Assert.Equal("""{ "a" : "Gale.Bob.3:/Custom/Hair/Female/Gale/Bob/Bob.vam" }""",
            ReferenceRewriter.Rewrite("""{ "a" : "self:/custom/hair/female/gale/bob/BOB.vam" }""", BobToGale, out _));

    [Fact]
    public async Task The_plan_removes_bundled_files_repoints_scenes_and_adds_the_dependency()
    {
        var (look, index) = await BloatedLook();
        using var zip = ZipFile.OpenRead(look);
        var matches = new AssetMatcher(new AssetHashCache()).Match(index.ByPath(look)!, index);

        var edit = ReferenceRewriter.Plan(zip, matches);

        Assert.Equal(["Gale.Bob.3"], edit.AddedDependencies);
        Assert.Equal(4, edit.RemovedFiles.Count);
        Assert.All(edit.RemovedFiles, f => Assert.Null(edit.Changes[f]));
        Assert.True(edit.ReferencesRewritten >= 2);
        Assert.True(edit.BytesRemoved > 3000);
        var scene = Encoding.UTF8.GetString(edit.Changes["Saves/scene/Hana.json"]!);
        Assert.Contains("Gale.Bob.3:/Custom/Hair/Female/Gale/Bob/Bob.vam", scene);
        var meta = Encoding.UTF8.GetString(edit.Changes["meta.json"]!);
        Assert.Contains("\"Gale.Bob.3\"", meta);
        Assert.DoesNotContain("Bob.vab", meta);
    }

    [Fact]
    public async Task Applied_with_the_repacker_the_look_needs_the_original_and_bundles_nothing()
    {
        var (look, index) = await BloatedLook();
        var archive = Directory.CreateDirectory(_temp.Combine("Archive", "Kestrel")).FullName;
        var archived = Path.Combine(archive, Path.GetFileName(look));
        File.Copy(look, archived);
        DebloatEdit edit;
        using (var zip = ZipFile.OpenRead(look))
            edit = ReferenceRewriter.Plan(zip, new AssetMatcher(new AssetHashCache()).Match(index.ByPath(look)!, index));
        var ops = new FileOps(() => new FileOpsLocations(_temp.Combine("VaM", "AddonPackages"), _temp.Combine("Archive")), new NotRunning(), new NoBin());

        var result = VarRepacker.Repack(ops, look, edit.Changes, archived, FileOpOptions.Default);

        Assert.Equal(FileOpOutcome.Done, result.Outcome);
        var read = VarReader.Read(look);
        Assert.True(read.IsReadable);
        Assert.Contains("Gale.Bob.3", read.Meta!.DirectDependencies);
        Assert.Equal(0, read.Content!.Hair);
        using var after = ZipFile.OpenRead(look);
        using var reader = new StreamReader(after.GetEntry("Saves/scene/Hana.json")!.Open());
        Assert.DoesNotContain("SELF:/Custom/Hair", reader.ReadToEnd());
    }

    /// <summary>An installed hair package and a look that bundles an identical copy and uses it in its scene.</summary>
    private async Task<(string Look, PackageIndex Index)> BloatedLook()
    {
        var addon = Directory.CreateDirectory(_temp.Combine("VaM", "AddonPackages")).FullName;
        static VarBuilder WithBob(VarBuilder b) => b
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vam", Encoding.UTF8.GetBytes("{ \"itemType\" : \"Hair\", \"uid\" : \"Gale:Bob\" }"))
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vab", Encoding.UTF8.GetBytes(new string('b', 3000)))
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob.vaj", Encoding.UTF8.GetBytes("{ \"storables\" : [] }"))
            .AddFile("Custom/Hair/Female/Gale/Bob/Bob_D.jpg", Encoding.UTF8.GetBytes(new string('t', 1500)));
        WithBob(new VarBuilder("Gale", "Bob", 3)).Build(addon);
        var look = WithBob(new VarBuilder("Kestrel", "Hana", 1).AddScene("Hana", 1, "SELF:/Custom/Hair/Female/Gale/Bob/Bob.vam")).Build(addon);
        var service = new LibraryService(new IndexStore(_temp.Combine("VarManagerData")));
        await service.RefreshAsync(new ScanLocations(addon, null, null));
        return (look, service.Current);
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException();
    }
}
