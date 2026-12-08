using System.Text;
using VarManager.Textures.Cli;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Tests;

/// <summary>
/// The mask jobs and vmtex mask commands on the synthetic body: inputs, parameter checks, the cache
/// standard and the painted mask store. No DAZ files needed.
/// </summary>
[Collection(nameof(CliTests))] // Main writes to the shared Console.
public class RegionMaskJobTests : IDisposable
{
    private const int Resolution = 128;

    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private (string Figure, string UvSet) Dsf() => SyntheticBody.Write(_temp.File("daz"));

    private static MaskRuleSet Rules() =>
        MaskRuleSet.Load(new MemoryStream(Encoding.UTF8.GetBytes(SyntheticBody.Rules)), "synthetic-rules.json", ["body"]);

    private static JobFile Job(string type, string output, IEnumerable<string> inputs, params (string Name, object Value)[] parameters)
    {
        var job = new JobFile { Type = type, Output = output, Inputs = [.. inputs] };
        foreach (var (name, value) in parameters)
        {
            job.Parameters[name] = value switch
            {
                int i => i,
                double d => d,
                _ => value.ToString(),
            };
        }
        return job;
    }

    /// <summary>A torso-tile mask PNG of the synthetic body with the left brow painted.</summary>
    private string LeftBrowPng()
    {
        var (figure, uv) = Dsf();
        var source = new UvMapSource(figure, uv);
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, VamTileTable.Default["torso"], Resolution);
        var brow = new RegionMaskGenerator(source.Geometry, Rules(), SyntheticBody.SkinGroups).Generate(maps, "brow_L");
        var path = _temp.File(Path.Combine("painted", "brow.png"));
        ImageIO.SavePng(brow, path);
        return path;
    }

    private static float At(PlanarImage mask, float x, float y)
    {
        var (tx, ty) = SyntheticBody.Texel(x, y, mask.Width);
        return mask[0][ty * mask.Width + tx];
    }

    [Fact]
    public void MirrorJob_CopiesTheLeftBrowOntoTheRight_AndIsRepeatable()
    {
        var (figure, uv) = Dsf();
        var painted = LeftBrowPng();
        var job = Job(MirrorMaskJob.TypeName, _temp.File("out"), [figure, uv, painted], ("tile", "torso"));
        var first = JobRunner.Run(job, _temp.Path);
        var png = Assert.Single(first.Files, f => f.Path.EndsWith(".png", StringComparison.Ordinal)).Path;
        Assert.StartsWith("brow_mirrored", Path.GetFileName(png));
        var mirrored = ImageIO.Load(png).Image;
        Assert.True(At(mirrored, SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f) > 0.99f);
        Assert.True(At(mirrored, -SyntheticBody.EyeX, SyntheticBody.EyeY + 1.8f) > 0.99f);

        job.Output = _temp.File("out2");
        var second = JobRunner.Run(job, _temp.Path);
        Assert.Equal(File.ReadAllBytes(png), File.ReadAllBytes(Assert.Single(second.Files, f => f.Path.EndsWith(".png", StringComparison.Ordinal)).Path));
    }

    [Theory]
    [InlineData("maxDistance", 0.0, "maxDistance")]
    [InlineData("maxDistance", 50.0, "maxDistance")]
    [InlineData("mode", "flip", "add, replace or only")]
    [InlineData("from", "up", "left, right or auto")]
    [InlineData("from", "left", "replace mode")]
    [InlineData("tile", "genitals", "O7")]
    [InlineData("tile", "back", "back")]
    [InlineData("colour", "red", "colour")]
    public void MirrorJob_RejectsBadParameters(string name, object value, string message)
    {
        var (figure, uv) = Dsf();
        var parameters = new List<(string, object)> { (name, value) };
        if (name != "tile")
            parameters.Add(("tile", "torso"));
        var job = Job(MirrorMaskJob.TypeName, _temp.File("out"), [figure, uv, LeftBrowPng()], [.. parameters]);
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains(message, e.Message);
        Assert.False(Directory.Exists(_temp.File("out")) && Directory.EnumerateFiles(_temp.File("out"), "*.png").Any());
    }

    [Fact]
    public void GenerateJob_RejectsBadParameters()
    {
        var (figure, uv) = Dsf();
        void Fails(string message, params (string, object)[] parameters)
        {
            var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(GenerateMaskJob.TypeName, _temp.File("out"), [figure, uv], parameters), _temp.Path));
            Assert.Contains(message, e.Message);
        }
        Fails("resolution 8", ("tile", "face"), ("resolution", 8));
        Fails("resolution 32768", ("tile", "face"), ("resolution", 32768));
        Fails("tattoo", ("tile", "face"), ("masks", "tattoo"));
        Fails("not face", ("tile", "face"), ("masks", "areola"));
        Fails("give the store", ("tile", "face"), ("look", "A"));
        Fails("\"tile\"");
        Fails("overlaps", ("tile", "face"), ("cache", _temp.File("daz")));
        Fails("overlaps", ("tile", "face"), ("cache", _temp.Path));
        Fails("overlaps", ("tile", "face"), ("store", Path.Combine(_temp.File("daz"), "masks")));
        Fails("not a valid mask rule file", ("tile", "face"), ("rules", WriteText("bad-rules.json", "{ }")));
    }

    [Fact]
    public void GenerateJob_MissingDazFile_NamesTheFile()
    {
        var (figure, uv) = Dsf();
        var job = Job(GenerateMaskJob.TypeName, _temp.File("out"), [figure, uv], ("tile", "face"));
        File.Delete(uv);
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains("SyntheticUv.dsf", e.Message);
    }

    [Fact]
    public void Cli_MaskGenerate_MissingDazFile_SaysWhichFileAndWhatItIs()
    {
        var (figure, _) = Dsf();
        var missing = _temp.File(Path.Combine("daz", "Base Female.dsf"));
        var error = new StringWriter();
        var old = Console.Error;
        Console.SetError(error);
        try
        {
            Assert.Equal(Program.ExitError, Program.Main(["mask", "generate", "--figure", figure, "--uv", missing, "--tile", "face", "--out", _temp.File("out")]));
        }
        finally
        {
            Console.SetError(old);
        }
        Assert.Contains("Missing DAZ file", error.ToString());
        Assert.Contains(missing, error.ToString());
        Assert.Contains("UV set", error.ToString());
        Assert.False(Directory.Exists(_temp.File("out")));
    }

    [Fact]
    public void CombineJob_AddsSubtractsReplaces()
    {
        var n = 16;
        var mask = _temp.File(Path.Combine("in", "mask.png"));
        var paint = _temp.File(Path.Combine("paint", "stroke.png"));
        ImageIO.SavePng(PlanarImage.FromPlanes(n, n, Enumerable.Range(0, n * n).Select(i => i < n * n / 2 ? 1f : 0f).ToArray()), mask);
        ImageIO.SavePng(PlanarImage.FromPlanes(8, 8, Enumerable.Range(0, 64).Select(i => i % 8 < 4 ? 1f : 0f).ToArray()), paint);

        var added = Run("add");
        Assert.Equal(1f, added[0][0]);
        Assert.Equal(1f, added[0][n * n - n]); // painted half of the bottom row
        Assert.Equal(0f, added[0][n * n - 1]);
        var subtracted = Run("subtract");
        Assert.Equal(0f, subtracted[0][0]);
        Assert.Equal(1f, subtracted[0][n - 1]);
        var replaced = Run("replace");
        Assert.Equal(0f, replaced[0][n - 1]);
        Assert.Equal(1f, replaced[0][n * n - n]);

        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(CombineMaskJob.TypeName, _temp.File("x"), [mask, paint], ("op", "multiply")), _temp.Path));
        Assert.Contains("multiply", e.Message);

        PlanarImage Run(string op)
        {
            var result = JobRunner.Run(Job(CombineMaskJob.TypeName, _temp.File("out-" + op), [mask, paint], ("op", op)), _temp.Path);
            return ImageIO.Load(Assert.Single(result.Files, f => f.Path.EndsWith(".png", StringComparison.Ordinal)).Path).Image;
        }
    }

    [Fact]
    public void Cli_MaskSave_KeepsThePaintingInTheStore()
    {
        var painting = _temp.File(Path.Combine("paint", "scar.png"));
        ImageIO.SavePng(PlanarImage.FromPlanes(16, 16, Enumerable.Repeat(1f, 256).ToArray()), painting);
        var store = _temp.File("appdata-masks");

        Assert.Equal(0, Program.Main(["mask", "save", painting, "--store", store, "--uvset", "Base Female", "--look", "Look A",
            "--tile", "face", "--mask", "face_features", "--op", "add"]));
        var stored = Assert.Single(new ManualMaskStore(store).For("Base Female", "Look A", "face", "face_features"));
        Assert.Equal(ManualMaskOp.Add, stored.Op);
        Assert.Equal("Look A", stored.Look);

        // A sided mask needs its side; a mask on another tile is refused; the store can't sit with the painting.
        Assert.Equal(Program.ExitError, Program.Main(["mask", "save", painting, "--store", store, "--uvset", "B", "--tile", "face", "--mask", "brow_search", "--op", "add"]));
        Assert.Equal(Program.ExitError, Program.Main(["mask", "save", painting, "--store", store, "--uvset", "B", "--tile", "face", "--mask", "areola", "--op", "add"]));
        Assert.Equal(Program.ExitRefused, Program.Main(["mask", "save", painting, "--store", _temp.File(Path.Combine("paint", "s")), "--uvset", "B", "--tile", "face", "--mask", "lips", "--op", "add"]));
    }

    [Fact]
    public void MaskCache_DamagedFileIsRebuilt_AndFolderMayNotContainTheDsf()
    {
        var (figure, uv) = Dsf();
        var source = new UvMapSource(figure, uv);
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, SyntheticBody.Tile, 64);
        var rules = Rules();
        var cache = new RegionMaskCache(_temp.File("cache"));
        var generated = cache.GetOrGenerate(source, SyntheticBody.Tile, maps, "areola", rules);
        var file = Assert.Single(Directory.GetFiles(cache.Folder));

        var bytes = File.ReadAllBytes(file);
        bytes[^5] ^= 0x40; // damage the payload: the SHA-256 no longer matches
        File.WriteAllBytes(file, bytes);
        var fresh = new UvMapSource(figure, uv);
        Assert.False(cache.Contains(fresh, SyntheticBody.Tile, 64, "areola", rules));
        Assert.Equal(generated[0], cache.GetOrGenerate(fresh, SyntheticBody.Tile, maps, "areola", rules)[0]);
        Assert.True(cache.Contains(fresh, SyntheticBody.Tile, 64, "areola", rules));

        File.WriteAllBytes(file, [1, 2, 3]);
        Assert.False(cache.Contains(fresh, SyntheticBody.Tile, 64, "areola", rules));

        // A tuned rule file is a miss.
        var tuned = MaskRuleSet.Load(new MemoryStream(Encoding.UTF8.GetBytes(SyntheticBody.Rules.Replace("\"grow\": 0.5", "\"grow\": 0.6"))), "tuned.json", ["body"]);
        Assert.NotEqual(rules.Hash, tuned.Hash);
        cache.GetOrGenerate(fresh, SyntheticBody.Tile, maps, "areola", rules);
        Assert.False(cache.Contains(fresh, SyntheticBody.Tile, 64, "areola", tuned));

        // The folder of the .dsf files, a folder inside it, or one containing it: all refused.
        foreach (var folder in new[] { _temp.File("daz"), _temp.File(Path.Combine("daz", "cache")), _temp.Path })
            Assert.Throws<InvalidOperationException>(() => new RegionMaskCache(folder).Contains(fresh, SyntheticBody.Tile, 64, "areola", rules));
    }

    [Fact]
    public void GenerateJob_RecordsTheRulesAndEveryPaintingApplied_AndNamesADamagedOne()
    {
        var (figure, uv) = Dsf();
        var rulesPath = WriteText("torso-rules.json", SyntheticBody.Rules.Replace("\"body\"", "\"torso\""));
        var store = new ManualMaskStore(_temp.File("appdata-masks"));
        var painting = store.Save("SyntheticUv", null, "torso", "areola", ManualMaskOp.Add,
            PlanarImage.FromPlanes(16, 16, Enumerable.Range(0, 256).Select(i => i < 16 ? 1f : 0f).ToArray()));
        JobFile Generate(string output) => Job(GenerateMaskJob.TypeName, output, [figure, uv],
            ("tile", "torso"), ("masks", "areola"), ("resolution", Resolution), ("rules", rulesPath), ("store", store.Folder));

        var result = JobRunner.Run(Generate(_temp.File("out")), _temp.Path);
        var record = Assert.Single(result.Files, f => Path.GetFileName(f.Path).StartsWith("torso_masks_", StringComparison.Ordinal)).Path;
        using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(record)))
        {
            var root = json.RootElement;
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(rulesPath))).ToLowerInvariant(),
                root.GetProperty("rules").GetProperty("sha256").GetString());
            Assert.Equal(rulesPath, root.GetProperty("rules").GetProperty("file").GetString());
            var mask = Assert.Single(root.GetProperty("masks").EnumerateArray().ToList());
            Assert.Equal("areola", mask.GetProperty("name").GetString());
            Assert.Contains(result.Files, f => Path.GetFileName(f.Path) == mask.GetProperty("output").GetString());
            var applied = Assert.Single(mask.GetProperty("paintings").EnumerateArray().ToList());
            Assert.Equal("add", applied.GetProperty("op").GetString());
            Assert.Equal(painting.Path, applied.GetProperty("file").GetString());
            Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(painting.Path))).ToLowerInvariant(),
                applied.GetProperty("sha256").GetString());
            Assert.False(applied.GetProperty("fromBackup").GetBoolean());
        }

        // The painting went in: its painted top row is on in the output (an add over the generated mask).
        var png = Assert.Single(result.Files, f => Path.GetFileName(f.Path).StartsWith("torso_areola_", StringComparison.Ordinal)).Path;
        Assert.Equal(1f, ImageIO.Load(png).Image[0][Resolution / 2], 2);

        // A damaged painting with no backup fails the job, naming the file.
        File.WriteAllBytes(painting.Path, [1, 2, 3]);
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(Generate(_temp.File("out2")), _temp.Path));
        Assert.Contains(painting.Path, e.Message);
    }

    [Fact]
    public void CombineJob_RejectsATooSmallMask()
    {
        var mask = _temp.File(Path.Combine("in", "tiny.png"));
        ImageIO.SavePng(PlanarImage.FromPlanes(8, 8, new float[64]), mask);
        var e = Assert.ThrowsAny<JobException>(() => JobRunner.Run(Job(CombineMaskJob.TypeName, _temp.File("x"), [mask, mask], ("op", "add")), _temp.Path));
        Assert.Contains("8 px", e.Message);
    }

    private string WriteText(string name, string text)
    {
        var path = _temp.File(Path.Combine("rules", name));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }
}
