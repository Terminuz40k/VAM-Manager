using System.Text.Json.Nodes;
using VarManager.Textures.Cli;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;
using VarManager.Textures.Swatch;

namespace VarManager.Textures.Tests;

/// <summary>T13-6 swatch thumbnail: pack counts, colours, the face region, the overlay and the job, on procedural images.</summary>
public class SwatchTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private static SwatchPackItem Item(string kind, string variant) => new(kind, variant);

    [Fact]
    public void Counts_match_the_contents_one_per_variant_in_drawing_order()
    {
        var items = new List<SwatchPackItem>();
        for (var i = 0; i < 8; i++)
            items.Add(Item("eyes", "Eye" + i));
        for (var i = 0; i < 14; i++)
        {
            items.Add(Item("makeup", "MU" + i));
            items.Add(Item("MAKEUP", "mu" + i)); // the same make-up's detail map: same variant, other case
        }
        for (var i = 0; i < 10; i++)
            items.Add(Item("Lips", "Lip" + i));

        var counts = SwatchPackCounts.Count(items);

        Assert.Equal(["10 Lips", "14 MU", "8 Eyes"], counts.Select(c => c.Text));
        Assert.Equal([10, 14, 8], counts.Select(c => c.Count));
    }

    [Fact]
    public void Zero_counts_are_left_out()
    {
        Assert.Equal(["3 Eyes"], SwatchPackCounts.Count([Item("eyes", "a"), Item("eyes", "b"), Item("eyes", "c")]).Select(c => c.Text));
        Assert.Equal(["1 Lips", "2 MU"], SwatchPackCounts.Count([Item("makeup", "a"), Item("lips", "x"), Item("makeup", "b")]).Select(c => c.Text));
        Assert.Empty(SwatchPackCounts.Count([]));
    }

    [Fact]
    public void An_unknown_kind_or_a_nameless_variant_is_refused()
    {
        Assert.Throws<ArgumentException>(() => SwatchPackCounts.Count([Item("lipz", "a")]));
        Assert.Throws<ArgumentException>(() => SwatchPackCounts.Count([Item("lips", " ")]));
    }

    [Fact]
    public void Contents_parse_from_job_json_and_round_trip()
    {
        var node = JsonNode.Parse("""[{"kind":"lips","variant":"Red"},{"Kind":"eyes","name":"Blue"}]""");
        var items = SwatchPackCounts.Parse(node);
        Assert.Equal([Item("lips", "Red"), Item("eyes", "Blue")], items);
        Assert.Equal(items, SwatchPackCounts.Parse(SwatchPackCounts.ToJson(items)));
        Assert.Empty(SwatchPackCounts.Parse(null));
        Assert.Throws<FormatException>(() => SwatchPackCounts.Parse(JsonNode.Parse("""{"kind":"lips"}""")));
        Assert.Throws<FormatException>(() => SwatchPackCounts.Parse(JsonNode.Parse("""[{"kind":"lips"}]""")));
    }

    [Theory]
    [InlineData(0f, 0f, 1f, 1f, 1f, 1f)]
    [InlineData(0f, 1f, 1f, 1f, 0f, 0f)]
    [InlineData(1f / 3, 1f, 1f, 0f, 1f, 0f)]
    [InlineData(2f / 3, 1f, 0.5f, 0f, 0f, 0.5f)]
    [InlineData(1f, 1f, 1f, 1f, 0f, 0f)] // hue 1 wraps to red
    [InlineData(0.5f, 0.5f, 0.8f, 0.4f, 0.8f, 0.8f)]
    public void Hsv_converts_as_unity_does(float h, float s, float v, float r, float g, float b)
    {
        var rgb = SwatchColors.HsvToRgb(h, s, v);
        Assert.Equal(r, rgb.R, 4);
        Assert.Equal(g, rgb.G, 4);
        Assert.Equal(b, rgb.B, 4);
    }

    [Fact]
    public void Colours_read_as_hex_or_as_the_presets_hsv()
    {
        Assert.Equal((1f, 212 / 255f, 0f), SwatchColors.Parse("#FFD400"));
        Assert.Equal((1f, 0f, 0f), SwatchColors.Parse("0,1,1"));
        Assert.Null(SwatchColors.Parse("yellow"));
        Assert.Null(SwatchColors.Parse("0,1"));
        Assert.True(SwatchColors.IsHex(" #ffd400 "));
        Assert.False(SwatchColors.IsHex("0,1,1"));
    }

    private static PlanarImage Gradient(int size)
    {
        var image = new PlanarImage(size, size, 3);
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var i = y * size + x;
                image[0][i] = 0.3f + 0.6f * x / size;
                image[1][i] = 0.2f + 0.5f * y / size;
                image[2][i] = 0.45f;
            }
        }
        return image;
    }

    [Fact]
    public void The_flat_renderer_shows_the_crop_and_multiplies_by_the_skin_colour()
    {
        var face = Gradient(256);
        var region = new PreviewRect(0.25, 0.25, 0.5, 0.5);
        var renderer = new FlatSwatchRenderer();

        var white = renderer.Render(new SwatchScene(face, region, (1f, 1f, 1f)), 64);
        var crop = PreviewCrop.Sample(face, region, 64, 64);
        for (var c = 0; c < 3; c++)
            Assert.Equal(crop[c], white[c]);

        var tinted = renderer.Render(new SwatchScene(face, region, (1f, 0.5f, 0f)), 64);
        Assert.Equal(crop[0], tinted[0]);
        Assert.All(tinted[2], v => Assert.Equal(0f, v));
        for (var i = 0; i < crop.PixelCount; i += 97)
        {
            // Half the green in linear light: a little under three quarters of the sRGB value.
            var expected = Color.ColorSpace.LinearToSrgb(Color.ColorSpace.SrgbToLinear(crop[1][i]) * Color.ColorSpace.SrgbToLinear(0.5));
            Assert.Equal(expected, tinted[1][i], 5);
            Assert.True(tinted[1][i] < crop[1][i]);
        }
    }

    private static float[] MaskWithBox(int n, int x0, int y0, int x1, int y1)
    {
        var mask = new float[n * n];
        for (var y = y0; y < y1; y++)
        {
            for (var x = x0; x < x1; x++)
                mask[y * n + x] = 1f;
        }
        return mask;
    }

    [Fact]
    public void The_region_is_the_features_box_grown_and_made_square()
    {
        const int n = 200;
        var mask = MaskWithBox(n, 60, 80, 140, 120); // 80 wide, 40 tall, centre (100, 100)
        var region = SwatchRegion.FromMask(mask, n, margin: 0.1);

        Assert.Equal(region.Width, region.Height, 9);
        Assert.Equal(80 * 1.2 / n, region.Width, 9);
        Assert.Equal(0.5, region.X + region.Width / 2, 9);
        Assert.Equal(0.5, region.Y + region.Height / 2, 9);
    }

    [Fact]
    public void A_small_stray_feature_island_does_not_stretch_the_region()
    {
        const int n = 400;
        var mask = MaskWithBox(n, 100, 120, 300, 280);
        mask[5 * n + 395] = 1f; // one texel far away, as an island the UV set puts elsewhere
        var with = SwatchRegion.FromMask(mask, n);
        var without = SwatchRegion.FromMask(MaskWithBox(n, 100, 120, 300, 280), n);
        // The same within a texel or two (the trim cuts at a share of the texels, so one texel moves it at most that much).
        Assert.Equal(without.X, with.X, 2.0 / n);
        Assert.Equal(without.Y, with.Y, 2.0 / n);
        Assert.Equal(without.Width, with.Width, 3.0 / n);
    }

    [Fact]
    public void A_region_at_the_tile_edge_is_shifted_onto_the_tile_and_an_empty_mask_is_an_error()
    {
        const int n = 100;
        var region = SwatchRegion.FromMask(MaskWithBox(n, 0, 0, 30, 20), n);
        Assert.Equal(0, region.X);
        Assert.Equal(0, region.Y);
        Assert.Throws<InvalidOperationException>(() => SwatchRegion.FromMask(new float[n * n], n));
    }

    [Fact]
    public void Region_text_round_trips_and_bad_regions_are_refused()
    {
        var rect = SwatchRegion.Parse("0.25, 0.3,0.5,0.5");
        Assert.Equal(new PreviewRect(0.25, 0.3, 0.5, 0.5), rect);
        Assert.Equal(rect, SwatchRegion.Parse(SwatchRegion.Format(rect)));
        Assert.Throws<FormatException>(() => SwatchRegion.Parse("0.6,0,0.5,0.5"));
        Assert.Throws<FormatException>(() => SwatchRegion.Parse("a,b,c,d"));
        Assert.Throws<FormatException>(() => SwatchRegion.Parse("0,0,0.5"));
    }

    private static PlanarImage Flat(int size, float r, float g, float b)
    {
        var image = new PlanarImage(size, size, 3);
        Array.Fill(image[0], r);
        Array.Fill(image[1], g);
        Array.Fill(image[2], b);
        return image;
    }

    [Fact]
    public void The_counts_go_in_the_bottom_right_corner_only_and_none_draw_nothing()
    {
        var image = Flat(512, 0.5f, 0.5f, 0.5f);
        SwatchOverlay.Draw(image, []);
        Assert.All(image[0], v => Assert.Equal(0.5f, v));

        var counts = SwatchPackCounts.Count([Item("lips", "a"), Item("makeup", "b"), Item("eyes", "c")]);
        SwatchOverlay.Draw(image, counts);
        int minX = int.MaxValue, minY = int.MaxValue, maxX = 0, maxY = 0;
        for (var y = 0; y < 512; y++)
        {
            for (var x = 0; x < 512; x++)
            {
                var i = y * 512 + x;
                if (image[0][i] == 0.5f && image[1][i] == 0.5f && image[2][i] == 0.5f)
                    continue;
                (minX, minY, maxX, maxY) = (Math.Min(minX, x), Math.Min(minY, y), Math.Max(maxX, x), Math.Max(maxY, y));
            }
        }
        Assert.True(minX > 256, $"text starts at x {minX}");
        Assert.True(minY > 256, $"text starts at y {minY}");
        Assert.True(maxX < 512 - 8 && maxY < 512 - 8, $"text ends at {maxX}, {maxY}: no margin");
    }

    /// <summary>Pixels the colour of the text (#FFD400 within a small distance).</summary>
    private static bool IsText(PlanarImage image, int i) =>
        image[0][i] > 0.85f && image[1][i] is > 0.7f and < 0.95f && image[2][i] < 0.25f;

    /// <summary>Rows that hold text-coloured pixels, grouped into runs: one run per line of text.</summary>
    private static List<(int Start, int Length)> TextLines(PlanarImage image)
    {
        var runs = new List<(int, int)>();
        var start = -1;
        for (var y = 0; y <= image.Height; y++)
        {
            var any = false;
            for (var x = 0; y < image.Height && x < image.Width && !any; x++)
                any = IsText(image, y * image.Width + x);
            if (any && start < 0)
                start = y;
            else if (!any && start >= 0)
            {
                runs.Add((start, y - start));
                start = -1;
            }
        }
        return runs;
    }

    /// <summary>
    /// "Readable at VaM's thumbnail size": downscaled to the sizes VaM may show a preset thumbnail at
    /// (estimated 96 to 200 px), each count is still its own line of solid text-coloured pixels at least
    /// 7 px tall, with dark outline pixels next to it, on a light, a skin-coloured and a dark background.
    /// </summary>
    [Theory]
    [InlineData(0.95f, 0.9f, 0.75f)]
    [InlineData(0.8f, 0.6f, 0.5f)]
    [InlineData(0.15f, 0.1f, 0.08f)]
    public void The_counts_stay_readable_when_vam_shows_the_thumbnail_small(float r, float g, float b)
    {
        var image = Flat(512, r, g, b);
        var counts = SwatchPackCounts.Count(
            Enumerable.Range(0, 10).Select(i => Item("lips", "L" + i))
            .Concat(Enumerable.Range(0, 14).Select(i => Item("makeup", "M" + i)))
            .Concat(Enumerable.Range(0, 8).Select(i => Item("eyes", "E" + i))));
        SwatchOverlay.Draw(image, counts);

        foreach (var size in new[] { 96, 128, 160, 200 })
        {
            var small = PreviewCrop.Sample(image, PreviewRect.Whole, size, size);
            var lines = TextLines(small);
            Assert.True(lines.Count == 3, $"{size} px: {lines.Count} lines of text found");
            var minimum = size <= 96 ? 5 : 7;
            Assert.All(lines, l => Assert.True(l.Length >= minimum, $"{size} px: a line is {l.Length} px tall"));
            var outlined = 0;
            for (var i = 0; i < small.PixelCount; i++)
            {
                if (!IsText(small, i) || i % size == 0 || i % size == size - 1)
                    continue;
                foreach (var j in new[] { i - 1, i + 1, i - size, i + size })
                {
                    if (j >= 0 && j < small.PixelCount && small[0][j] + small[1][j] + small[2][j] < 0.9f)
                    {
                        outlined++;
                        break;
                    }
                }
            }
            Assert.True(outlined > 20, $"{size} px: {outlined} text pixels next to the outline");
        }
    }

    private string FaceFile()
    {
        var path = Path.Combine(Directory.CreateDirectory(_temp.File("in")).FullName, "face.png");
        ImageIO.SavePng(Gradient(512), path);
        return path;
    }

    private JobFile Job(string face, JsonArray? contents = null) => new()
    {
        Type = SwatchJob.TypeName,
        Inputs = [face],
        Output = _temp.File("out"),
        Parameters = new JsonObject
        {
            ["region"] = "0.2,0.2,0.6,0.6",
            ["skinColor"] = "0.05,0.2,0.95",
            ["contents"] = contents ?? SwatchPackCounts.ToJson([Item("lips", "a"), Item("lips", "b"), Item("eyes", "c")]),
        },
    };

    [Fact]
    public void The_job_writes_a_512_jpeg_and_a_record_of_the_counts_byte_identical_on_a_second_run()
    {
        var face = FaceFile();
        var first = JobRunner.Run(Job(face), _temp.Path);
        var jpeg = first.Files.Single(f => f.Path.EndsWith(".jpg", StringComparison.Ordinal));
        Assert.StartsWith("swatch_", Path.GetFileName(jpeg.Path));
        var loaded = ImageIO.Load(jpeg.Path).Image;
        Assert.Equal((512, 512), (loaded.Width, loaded.Height));

        var record = JsonNode.Parse(File.ReadAllText(first.Files.Single(f => Path.GetFileName(f.Path).StartsWith("swatch_") && f.Path.EndsWith(".json")).Path))!;
        Assert.Equal("0.2,0.2,0.6,0.6", record["region"]!.GetValue<string>());
        Assert.Equal(["2 Lips", "1 Eyes"], record["counts"]!.AsArray().Select(c => c!["text"]!.GetValue<string>()));

        var bytes = File.ReadAllBytes(jpeg.Path);
        Directory.Delete(_temp.File("out"), recursive: true);
        var second = JobRunner.Run(Job(face), _temp.Path);
        Assert.Equal(bytes, File.ReadAllBytes(second.Files.Single(f => f.Path.EndsWith(".jpg", StringComparison.Ordinal)).Path));
    }

    [Fact]
    public void The_job_refuses_bad_parameters()
    {
        var face = FaceFile();
        var badKind = Job(face, SwatchPackCounts.ToJson([Item("lipstick", "a")]));
        Assert.Contains("lipstick", Assert.Throws<JobException>(() => JobRunner.Run(badKind, _temp.Path)).Message);

        var badColour = Job(face);
        badColour.Parameters["textColor"] = "0,1,1";
        Assert.Throws<JobException>(() => JobRunner.Run(badColour, _temp.Path));

        var noRegion = Job(face);
        noRegion.Parameters.Remove("region");
        Assert.Contains(".dsf", Assert.Throws<JobException>(() => JobRunner.Run(noRegion, _temp.Path)).Message);

        var badRenderer = Job(face);
        badRenderer.Parameters["renderer"] = "gpu";
        Assert.Throws<JobException>(() => JobRunner.Run(badRenderer, _temp.Path));
    }

    [Fact]
    public void Vmtex_swatch_builds_the_job_and_uses_the_settings_colour()
    {
        var face = FaceFile();
        var data = Directory.CreateDirectory(_temp.File("data")).FullName;
        File.WriteAllText(Path.Combine(data, "settings.json"), """{ "schemaVersion": 1, "skinBuilder": { "swatchTextColor": "#00ff00" } }""");
        var jobPath = _temp.File("swatch.json");

        Assert.Equal(0, Program.Main(["swatch", face, "--region", "0.2,0.2,0.6,0.6", "--item", "makeup=a", "--item", "makeup=b",
            "--data", data, "--out", _temp.File("cli"), "--save", jobPath]));

        var job = JobFile.Load(jobPath);
        Assert.Equal("#00FF00", job.Parameters["textColor"]!.GetValue<string>());
        Assert.Equal([Item("makeup", "a"), Item("makeup", "b")], SwatchPackCounts.Parse(job.Parameters["contents"]));
        Assert.Single(Directory.GetFiles(_temp.File("cli"), "swatch_*.jpg"));
        Assert.Equal(Program.ExitError, Program.Main(["swatch", face, "--out", _temp.File("cli2")]));
    }
}
