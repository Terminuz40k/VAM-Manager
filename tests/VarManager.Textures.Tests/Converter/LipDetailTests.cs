using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-15 lip detail maps: the rectangle found in a lip map, the alpha (the Lips surface grown and
/// feathered, or the rectangle) fading out before the rectangle's edge, the colour carried under low
/// alpha, and the set job writing the map as an RGBA PNG (procedural images and the synthetic V4 library;
/// no DAZ content, no skins).
/// </summary>
public class LipDetailTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    // ---- the rectangle ----

    [Fact]
    public void The_rectangle_is_the_bounding_box_of_the_painted_area_and_JPEG_noise_doesnt_count()
    {
        const int size = 512;
        var image = new PlanarImage(size, size, 3);
        var random = new Random(7);
        for (var i = 0; i < image.PixelCount; i++)
        {
            // Dark noise, as in a JPEG's black ground.
            for (var c = 0; c < 3; c++)
                image[c][i] = (float)(random.NextDouble() * 0.04);
        }
        for (var y = 200; y < 260; y++)
        {
            for (var x = 100; x < 300; x++)
            {
                var i = y * size + x;
                image[0][i] = 0.7f;
                image[1][i] = 0.3f;
                image[2][i] = 0.35f;
            }
        }
        // Single bright specks far from it.
        foreach (var (x, y) in new[] { (10, 10), (500, 40), (30, 480) })
            image[0][y * size + x] = 0.9f;

        Assert.Equal(new SourceRectangle(100, 200, 300, 260), LipDetail.FindRectangle(image));
        Assert.Null(LipDetail.FindRectangle(new PlanarImage(size, size, 3)));
    }

    // ---- the map ----

    private const int Size = 1024;

    /// <summary>
    /// A procedural face tile: one island (64..960), lips an ellipse round (512, 512), the rectangle
    /// landing on 400..624 × 470..560, so the lips' corners and top reach past it.
    /// </summary>
    private sealed class Scene
    {
        public readonly bool[] Known = new bool[Size * Size];
        public readonly bool[] Landed = new bool[Size * Size];
        public readonly bool[] Lips = new bool[Size * Size];
        public readonly PlanarImage LipTile = new(Size, Size, 3);

        public Scene(int lipsHalfWidth = 140, int lipsHalfHeight = 50)
        {
            for (var y = 0; y < Size; y++)
            {
                for (var x = 0; x < Size; x++)
                {
                    var i = y * Size + x;
                    Known[i] = x is >= 64 and < 960 && y is >= 64 and < 960;
                    Landed[i] = x is >= 400 and < 624 && y is >= 470 and < 560;
                    var dx = (x - 512.0) / lipsHalfWidth;
                    var dy = (y - 512.0) / lipsHalfHeight;
                    Lips[i] = dx * dx + dy * dy <= 1;
                    // The converted lip map: lip colour where the rectangle lands (with a little texture), black elsewhere.
                    if (Landed[i])
                    {
                        LipTile[0][i] = 0.75f + 0.05f * MathF.Sin(x * 0.3f);
                        LipTile[1][i] = 0.25f;
                        LipTile[2][i] = 0.3f;
                    }
                }
            }
        }

        public LipDetailResult Build(LipDetailOptions options, bool withLips = true) =>
            LipDetail.Build(LipTile, Known, Known, Landed, withLips ? Lips : null, options);

        /// <summary>Island texels that read the map but aren't landed, and the landed texels next to one.</summary>
        public bool OutsideOrOnTheEdge(int i)
        {
            if (!Known[i])
                return false;
            if (!Landed[i])
                return true;
            int x = i % Size, y = i / Size;
            return !Landed[i - 1] || !Landed[i + 1] || !Landed[i - Size] || !Landed[i + Size] || x == 0 || y == 0;
        }
    }

    [Fact]
    public void The_alpha_is_1_on_the_lips_and_0_before_the_rectangle_ends()
    {
        var scene = new Scene();
        var result = scene.Build(new LipDetailOptions());
        var alpha = result.Detail[3];
        Assert.True(result.UsedLipsSurface);
        Assert.Equal(4, result.Detail.Channels);

        // The default feather is 8 texels at 4096, 2 at 1024, and full strength ends 4 (1 at 1024) inside the
        // Lips surface's edge. Lips texels 2 or more in from the rectangle's edge and from the lips' edge are opaque.
        var skin = new bool[Size * Size];
        for (var i = 0; i < skin.Length; i++)
            skin[i] = scene.Known[i] && !scene.Lips[i];
        var inLips = VarManager.Textures.Filters.DistanceTransform.Compute(skin, Size, Size).Distance;
        var opaqueChecked = 0;
        for (var y = 472; y < 558; y++)
        {
            for (var x = 402; x < 622; x++)
            {
                var i = y * Size + x;
                if (scene.Lips[i] && inLips[i] >= 2f)
                {
                    Assert.Equal(1f, alpha[i]);
                    opaqueChecked++;
                }
            }
        }
        Assert.True(opaqueChecked > 10000, $"{opaqueChecked}");
        // Outside where the rectangle lands, and on its last texel, nothing.
        for (var i = 0; i < alpha.Length; i++)
        {
            if (scene.OutsideOrOnTheEdge(i))
                Assert.Equal(0f, alpha[i]);
        }
        // The fade straddles the lips' edge: it ends 1 texel (4 at 4096) outside, so past 2 texels from the lips nothing
        // of the lip map's skin is carried; there are such texels inside the rectangle.
        var fromLips = VarManager.Textures.Filters.DistanceTransform.Compute(scene.Lips, Size, Size).Distance;
        var far = 0;
        for (var i = 0; i < alpha.Length; i++)
        {
            if (fromLips[i] < 2f)
                continue;
            Assert.Equal(0f, alpha[i]);
            if (scene.Landed[i])
                far++;
        }
        Assert.True(far > 200, $"{far}");
        Assert.True(result.LipsCoveredPercent is > 40 and < 100, $"{result.LipsCoveredPercent}");
    }

    [Fact]
    public void The_fade_straddles_the_lips_edge_by_default_and_a_positive_dilate_grows_past_it()
    {
        // A smaller ellipse whose top edge lies inside where the rectangle lands (470..560): lips where
        // |y - 512| <= 30 at x = 512, so the lips' last texel is y = 482 and the first skin texel y = 481.
        var small = new Scene(lipsHalfWidth: 80, lipsHalfHeight: 30);
        var col = 512;
        var alpha = small.Build(new LipDetailOptions()).Detail[3];
        Assert.Equal(1f, alpha[490 * Size + col]);                  // well inside the lips
        Assert.InRange(alpha[482 * Size + col], 0.05f, 0.95f);      // the lips' last texel: part of the fade
        Assert.InRange(alpha[481 * Size + col], 0.0f, 0.5f);        // the first skin texel: under half
        Assert.Equal(0f, alpha[479 * Size + col]);                  // 2 texels out (8 at 4096): nothing carried
        // The plan's 16 px grown (4 at 1024): full strength 4 texels out.
        var grown = small.Build(new LipDetailOptions { DilatePx = 16 }).Detail[3];
        Assert.Equal(1f, grown[478 * Size + col]);
        Assert.Equal(0f, grown[474 * Size + col]);
    }

    [Theory]
    [InlineData(LipAlphaSource.Lips)]
    [InlineData(LipAlphaSource.Rectangle)]
    public void The_alpha_has_no_hard_edge(LipAlphaSource source)
    {
        // A wider feather to measure the slope on: 32 texels at 4096, 8 at 1024. A smoothstep over 8 texels rises at most 1.5 / 8 per texel
        // (the Euclidean distance changes by at most 1 per texel).
        var scene = new Scene();
        var alpha = scene.Build(new LipDetailOptions { Alpha = source, FeatherPx = 32 }).Detail[3];
        var steepest = 0f;
        for (var y = 64; y < 960; y++)
        {
            for (var x = 64; x < 959; x++)
            {
                var i = y * Size + x;
                steepest = Math.Max(steepest, Math.Max(Math.Abs(alpha[i + 1] - alpha[i]), Math.Abs(alpha[i + Size] - alpha[i])));
            }
        }
        // In the Lips mode two such ramps can overlap (the lips' fade and the rectangle's), so at most twice that.
        Assert.InRange(steepest, 0.05f, (source == LipAlphaSource.Lips ? 2 : 1) * 1.5f / 8 + 0.01f);
    }

    [Fact]
    public void Over_two_different_faces_the_rectangle_edge_doesnt_show()
    {
        var scene = new Scene();
        var detail = scene.Build(new LipDetailOptions()).Detail;
        foreach (var (r, g, b) in new[] { (0.85f, 0.65f, 0.55f), (0.45f, 0.3f, 0.25f) })
        {
            var face = new PlanarImage(Size, Size, 3);
            for (var i = 0; i < face.PixelCount; i++)
            {
                var t = (float)(i % Size) / Size;
                face[0][i] = r * (0.9f + 0.1f * t);
                face[1][i] = g;
                face[2][i] = b;
            }
            var over = MakeupDetail.Composite(detail, face);
            for (var i = 0; i < over.PixelCount; i++)
            {
                if (!scene.OutsideOrOnTheEdge(i))
                    continue;
                for (var c = 0; c < 3; c++)
                    Assert.Equal(face[c][i], over[c][i]);
            }
            // On the lips, away from the rectangle's edge, the layer is the lip map.
            var lip = 512 * Size + 512;
            for (var c = 0; c < 3; c++)
                Assert.Equal(scene.LipTile[c][lip], over[c][lip], 5);
        }
    }

    [Fact]
    public void Under_low_and_zero_alpha_the_colour_is_the_lips_not_the_black_ground()
    {
        var scene = new Scene();
        var detail = scene.Build(new LipDetailOptions()).Detail;
        // Just outside the rectangle (black in the lip map) and in the gutter: lip colour carried outwards.
        foreach (var (x, y) in new[] { (398, 512), (626, 512), (512, 468), (512, 562), (20, 20) })
        {
            var i = y * Size + x;
            Assert.True(detail[0][i] > 0.6f && detail[1][i] is > 0.2f and < 0.3f, $"({x},{y}): {detail[0][i]}, {detail[1][i]}, {detail[2][i]}");
        }
    }

    [Fact]
    public void The_rectangle_option_covers_all_of_where_the_rectangle_lands_feathered()
    {
        var scene = new Scene();
        var result = scene.Build(new LipDetailOptions { Alpha = LipAlphaSource.Rectangle });
        var alpha = result.Detail[3];
        Assert.False(result.UsedLipsSurface);
        Assert.Equal(1f, alpha[475 * Size + 405]);
        Assert.Equal(1f, alpha[512 * Size + 512]);
        for (var i = 0; i < alpha.Length; i++)
        {
            if (scene.OutsideOrOnTheEdge(i))
                Assert.Equal(0f, alpha[i]);
        }
        Assert.Equal(result.OpaqueTexels, alpha.Count(a => a >= 1f));
    }

    [Fact]
    public void Without_a_Lips_surface_the_rectangle_gives_the_alpha()
    {
        var scene = new Scene();
        var a = scene.Build(new LipDetailOptions(), withLips: false);
        var b = scene.Build(new LipDetailOptions { Alpha = LipAlphaSource.Rectangle });
        Assert.False(a.UsedLipsSurface);
        Assert.Equal(b.Detail[3], a.Detail[3]);
    }

    [Fact]
    public void Same_inputs_same_map()
    {
        var a = new Scene().Build(new LipDetailOptions());
        var b = new Scene().Build(new LipDetailOptions());
        for (var c = 0; c < 4; c++)
            Assert.Equal(a.Detail[c], b.Detail[c]);
    }

    [Theory]
    [InlineData(-65, 8, "lipDilate")]
    [InlineData(129, 8, "lipDilate")]
    [InlineData(16, 200, "lipFeather")]
    [InlineData(double.NaN, 8, "lipDilate")]
    public void Bad_settings_name_their_parameter(double dilate, double feather, string parameter)
    {
        var problem = new LipDetailOptions { DilatePx = dilate, FeatherPx = feather }.Problem();
        Assert.NotNull(problem);
        Assert.Contains(parameter, problem);
    }

    // ---- the set job ----

    private const int JobSize = 256;

    private (SyntheticSkinLibrary Library, List<string> Set) LipSet()
    {
        var library = new SyntheticSkinLibrary(_temp.File("daz"), lips: true);
        var set = SyntheticSkinLibrary.WriteSkin(_temp.File("set"), JobSize).ToList();
        var face = ImageIO.Load(set[0]).Image;
        var path = _temp.File(Path.Combine("set", "skin_LIPS_Red.png"));
        ImageIO.SavePng(SetSyntheticExtras.Lips(face, 0), path, 16);
        set.Add(path);
        return (library, set);
    }

    private JobFile Job(SyntheticSkinLibrary library, IReadOnlyList<string> inputs, string output, Action<JsonObject>? edit = null)
    {
        var job = new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. inputs],
            Output = output,
            Parameters = new JsonObject
            {
                ["route"] = "v4",
                ["daz"] = library.Root,
                ["resolution"] = JobSize,
                ["cache"] = "cache",
                ["tiles"] = "face",
                ["classes"] = new string(',', inputs.Count - 1),
            },
        };
        edit?.Invoke(job.Parameters);
        return job;
    }

    private static Dictionary<string, string> ByStem(JobResult result) =>
        result.Files.ToDictionary(f => { var n = Path.GetFileNameWithoutExtension(f.Path); return n[..n.LastIndexOf('_')] + Path.GetExtension(f.Path); }, f => f.Path);

    /// <summary>The texel at (u, v) of the tile (row 0 is v = 1).</summary>
    private static int Texel(double u, double v) => (int)((1 - v) * JobSize) * JobSize + (int)(u * JobSize);

    [Fact]
    public void A_set_job_writes_the_lip_map_as_an_RGBA_PNG_with_alpha_on_the_lips()
    {
        var (library, set) = LipSet();
        var files = ByStem(JobRunner.Run(Job(library, set, _temp.File("out")), _temp.Path));

        Assert.True(files.ContainsKey("skin_LIPS_Red_face_detail.png"), string.Join(", ", files.Keys.Order()));
        Assert.True(files.ContainsKey("skin_LIPS_Red_face_detail_review.png"));
        var loaded = ImageIO.Load(files["skin_LIPS_Red_face_detail.png"]);
        Assert.True(loaded.HasAlpha);
        Assert.Equal(JobSize, loaded.Image.Width);
        var alpha = loaded.Image[3];
        // The Lips quad is opaque; the Face quad, where the rectangle also lands, is far from the lips: transparent.
        var lips = SyntheticSkinLibrary.LipsBase;
        Assert.Equal(1f, alpha[Texel(lips.U + lips.SpanU / 2, lips.V + lips.SpanV / 2)]);
        Assert.Equal(0f, alpha[Texel(0.5, 0.19)]);

        var log = File.ReadAllText(files["skin_set.txt"], Encoding.UTF8);
        Assert.Contains("lip detail map skin_LIPS_Red_face_detail", log);
        Assert.Contains("alpha from the Lips surface", log);
        Assert.Contains("the rectangle covers 100.0 % of the Lips surface", log);

        // Same job, same bytes.
        var again = ByStem(JobRunner.Run(Job(library, set, _temp.File("again")), _temp.Path));
        Assert.Equal(File.ReadAllBytes(files["skin_LIPS_Red_face_detail.png"]), File.ReadAllBytes(again["skin_LIPS_Red_face_detail.png"]));
    }

    [Fact]
    public void The_rectangle_option_and_the_decal_slot_are_job_parameters()
    {
        var (library, set) = LipSet();
        var files = ByStem(JobRunner.Run(Job(library, set, _temp.File("out"), p => { p["lipAlpha"] = "rectangle"; p["lipSlot"] = "decal"; }), _temp.Path));

        Assert.False(files.ContainsKey("skin_LIPS_Red_face_detail.png"));
        var alpha = ImageIO.Load(files["skin_LIPS_Red_face_decal.png"]).Image[3];
        // Now the Face quad's landed area is opaque in its middle too.
        Assert.Equal(1f, alpha[Texel(0.5, 0.19)]);
        Assert.Contains("alpha from the rectangle", File.ReadAllText(files["skin_set.txt"], Encoding.UTF8));
    }

    [Fact]
    public void Without_lip_detail_the_converted_maps_are_the_same_bytes()
    {
        var (library, set) = LipSet();
        var on = ByStem(JobRunner.Run(Job(library, set, _temp.File("on")), _temp.Path));
        var off = ByStem(JobRunner.Run(Job(library, set, _temp.File("off"), p => p["lipDetail"] = false), _temp.Path));

        Assert.DoesNotContain(off.Keys, k => k.Contains("_detail", StringComparison.Ordinal));
        foreach (var stem in new[] { "skin_face_D.png", "skin_LIPS_Red_face_D.png" })
            Assert.Equal(File.ReadAllBytes(on[stem]), File.ReadAllBytes(off[stem]));
    }

    [Theory]
    [InlineData("lipAlpha", "edges", "lipAlpha is lips or rectangle")]
    [InlineData("lipSlot", "diffuse", "lipSlot is detail or decal")]
    [InlineData("lipFeather", "500", "lipFeather")]
    public void Bad_lip_parameters_are_refused(string parameter, string value, string message)
    {
        var (library, set) = LipSet();
        var job = Job(library, set, _temp.File("out"), p => p[parameter] = parameter == "lipFeather" ? JsonValue.Create(double.Parse(value, System.Globalization.CultureInfo.InvariantCulture)) : value);
        var e = Assert.Throws<JobException>(() => JobRunner.Run(job, _temp.Path));
        Assert.Contains(message, e.Message);
        Assert.False(Directory.Exists(_temp.File("out")) && Directory.EnumerateFiles(_temp.File("out")).Any());
    }
}
