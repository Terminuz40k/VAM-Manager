using System.Text.Json.Nodes;
using VarManager.App.TextureStudio;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-2: the Cleanup tab through the real clean job (T7-4). Dark spots painted on the look's face
/// diffuse at 1024 px; the tab finds them, one is unticked, and the clean run leaves that spot's
/// texels bit-identical on every map (diffuse, normal, specular, gloss) while it cleans the others.
/// The synthetic figure has no eyes, so the face exclusions are switched off for detection.
/// </summary>
public sealed class CleanupRealJobTests : IDisposable
{
    private const int N = 1024;

    /// <summary>Spot centres and radii in texels, inside the face quad's island (UV 0.1 to 0.9) and far apart.</summary>
    private static readonly (int X, int Y, int R)[] Spots = [(300, 300, 5), (700, 360, 5), (480, 700, 6)];

    private readonly StudioFixture _fixture = new(size: N, faceDiffuse: Painted);

    public void Dispose() => _fixture.Dispose();

    private static byte[] Painted(int size)
    {
        var image = ImageIO.Load(new MemoryStream(StudioFixture.Skin(size, 0.86f, 0.68f, 0.58f, 1))).Image;
        foreach (var (cx, cy, r) in Spots)
        {
            for (var y = cy - 2 * r; y <= cy + 2 * r; y++)
            {
                for (var x = cx - 2 * r; x <= cx + 2 * r; x++)
                {
                    var d2 = (double)((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (r * r);
                    var w = (float)Math.Exp(-d2 * 1.5);
                    for (var c = 0; c < 3; c++)
                        image[c][y * size + x] *= 1 - 0.3f * w;
                }
            }
        }
        return ImageIO.EncodePng(image);
    }

    [Fact]
    public async Task An_unticked_spot_is_bit_identical_on_every_map_and_the_others_are_cleaned()
    {
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(_fixture, "cleanup", "face");
        tab.BlemishParameters = new JsonObject { ["exclude"] = "none", ["normalExclude"] = "none" };
        tab.Refresh();
        await tab.Pending.WaitAsync(TextureStudioRunTests.Limit);
        Assert.True(tab.CanBuild, tab.ProblemsText);

        await tab.RunAsync().WaitAsync(TimeSpan.FromMinutes(5));
        Assert.False(tab.RunFailed, tab.RunStatus);
        Assert.True(tab.IsReviewing, tab.ProblemsText);
        var found = Spots.Select(s => tab.Candidates.FirstOrDefault(c => Math.Abs(c.X - s.X) < 3 && Math.Abs(c.Y - s.Y) < 3)).ToList();
        Assert.All(found, Assert.NotNull);

        // Untick the second spot by clicking it on the tile.
        var kept = found[1]!;
        Assert.Same(kept, tab.ToggleAt(kept.X + 0.5, kept.Y + 0.5));
        Assert.False(kept.IsEnabled);
        Assert.Contains(kept.Id, tab.JobJson);

        await tab.RunAsync().WaitAsync(TimeSpan.FromMinutes(5));
        Assert.False(tab.RunFailed, tab.RunStatus);

        var job = VarManager.Textures.Jobs.JobFile.Parse(tab.History[0].Run.Job);
        var roles = job.Parameters["roles"]!.GetValue<string>().Split(',');
        Assert.Equal(["diffuse", "normal", "specular", "gloss"], roles);
        var cleanedSpot = found[0]!;
        var diffuseChanged = false;
        for (var k = 0; k < roles.Length; k++)
        {
            var input = VarManager.Textures.Jobs.JobInput.Resolve(job.Inputs[2 + k], Path.GetTempPath(), null);
            var source = input.LoadImage().Image;
            var output = tab.RunOutputs.Single(o => o.Name.StartsWith(input.Name + "_clean_", StringComparison.Ordinal) && o.Name.EndsWith(".png", StringComparison.Ordinal));
            var result = ImageIO.Load(new MemoryStream(File.ReadAllBytes(output.Path))).Image;
            Assert.Equal(source.Channels, result.Channels);

            // Every texel of the unticked spot's box, grown by its radius, is the source's, on every map.
            var r = (int)Math.Ceiling(kept.Radius) + 4;
            var box = kept.Box;
            for (var y = box.Y - r; y < box.Y + box.Height + r; y++)
            {
                for (var x = box.X - r; x < box.X + box.Width + r; x++)
                {
                    for (var c = 0; c < source.Channels; c++)
                        Assert.True(source[c][y * N + x] == result[c][y * N + x], $"{roles[k]} channel {c} changed at ({x}, {y}) in the unticked spot");
                }
            }
            if (roles[k] == "diffuse")
            {
                var i = (int)cleanedSpot.Y * N + (int)cleanedSpot.X;
                diffuseChanged = Enumerable.Range(0, 3).Any(c => source[c][i] != result[c][i]);
            }
        }
        Assert.True(diffuseChanged, "the ticked spot was not cleaned");
    }
}

/// <summary>
/// T9-2b through the real clean job: a ticked spot in the middle of the face, a generated region
/// (painted over, add) and a fix brush stroke both cover it, and the protect brush covers the spot.
/// Protect wins over all three: its texels are bit-identical on every map, while the rest of the
/// region and fix stroke and the other spots are cleaned. The face quad is centred on x = 0 so the
/// region rule can find its centre.
/// </summary>
public sealed class CleanupBrushRealJobTests : IDisposable
{
    private const int N = 1024;

    private static readonly (int X, int Y, int R)[] Spots = [(300, 300, 5), (512, 512, 5), (700, 700, 5)];

    private readonly VarManager.Fixtures.TempDirectory _daz = new();
    private readonly StudioFixture _fixture;

    public CleanupBrushRealJobTests()
    {
        _fixture = new StudioFixture(dazRoot: SyntheticDaz.Write(_daz.Path, symmetricFace: true), size: N, faceDiffuse: Painted);
    }

    public void Dispose()
    {
        _fixture.Dispose();
        _daz.Dispose();
    }

    private static byte[] Painted(int size)
    {
        var image = ImageIO.Load(new MemoryStream(StudioFixture.Skin(size, 0.86f, 0.68f, 0.58f, 1))).Image;
        foreach (var (cx, cy, r) in Spots)
        {
            for (var y = cy - 2 * r; y <= cy + 2 * r; y++)
            {
                for (var x = cx - 2 * r; x <= cx + 2 * r; x++)
                {
                    var d2 = (double)((x - cx) * (x - cx) + (y - cy) * (y - cy)) / (r * r);
                    var w = (float)Math.Exp(-d2 * 1.5);
                    for (var c = 0; c < 3; c++)
                        image[c][y * size + x] *= 1 - 0.3f * w;
                }
            }
        }
        return ImageIO.EncodePng(image);
    }

    [Fact]
    public async Task A_spot_under_the_protect_brush_is_bit_identical_on_every_map_whatever_else_covers_it()
    {
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(_fixture, "cleanup", "face");
        tab.BlemishParameters = new JsonObject { ["exclude"] = "none", ["normalExclude"] = "none" };
        var rules = _fixture.Combine("rules.json");
        File.WriteAllText(rules, CleanupBrushTests.Rules);
        tab.RegionRules = rules;
        tab.Refresh();
        await tab.Pending.WaitAsync(TextureStudioRunTests.Limit);

        await tab.RunAsync().WaitAsync(TimeSpan.FromMinutes(5));
        Assert.False(tab.RunFailed, tab.RunStatus);
        Assert.True(tab.IsReviewing, tab.ProblemsText);
        var middle = tab.Candidates.FirstOrDefault(c => Math.Abs(c.X - 512) < 3 && Math.Abs(c.Y - 512) < 3);
        Assert.NotNull(middle);
        Assert.True(middle.IsEnabled); // detection says clean it

        // The generated region round the face's centre (add), a fix stroke over the spot, and protect over the spot.
        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.ActiveLayer.Region = "test_patch";
        tab.BrushSize = 90;
        tab.Paint((512.5, 512.5), (530.5, 512.5));
        tab.SelectTool(CleanupTabViewModel.Tools.Protect);
        tab.BrushSize = 60;
        tab.Paint((512.5, 512.5));
        await tab.Pending.WaitAsync(TextureStudioRunTests.Limit);
        Assert.True(tab.CanBuild, tab.ProblemsText);

        await tab.RunAsync().WaitAsync(TimeSpan.FromMinutes(5));
        Assert.False(tab.RunFailed, tab.RunStatus);

        var job = JobFile.Parse(tab.History[0].Run.Job);
        var roles = job.Parameters["roles"]!.GetValue<string>().Split(',');
        Assert.Equal(["diffuse", "normal", "specular", "gloss", "fix", "protect"], roles);
        var fix = ImageIO.Load(job.Inputs[2 + 4]).Image[0];
        Assert.True(fix[512 * N + 512] > 0.5f && fix[440 * N + 580] > 0.5f, "the fix mask holds the stroke and the region");

        var regionChanged = false;
        var otherSpotCleaned = false;
        for (var k = 0; k < 4; k++)
        {
            var input = JobInput.Resolve(job.Inputs[2 + k], Path.GetTempPath(), null);
            var source = input.LoadImage().Image;
            var output = tab.RunOutputs.Single(o => o.Name.StartsWith(input.Name + "_clean_", StringComparison.Ordinal) && o.Name.EndsWith(".png", StringComparison.Ordinal));
            var result = ImageIO.Load(new MemoryStream(File.ReadAllBytes(output.Path))).Image;

            // Every texel under the protect brush (radius 30) is the source's, on every map.
            for (var y = 512 - 30; y <= 512 + 30; y++)
            {
                for (var x = 512 - 30; x <= 512 + 30; x++)
                {
                    var dx = x + 0.5 - 512.5;
                    var dy = y + 0.5 - 512.5;
                    if (dx * dx + dy * dy > 29 * 29)
                        continue;
                    for (var c = 0; c < source.Channels; c++)
                        Assert.True(source[c][y * N + x] == result[c][y * N + x], $"{roles[k]} channel {c} changed at ({x}, {y}) under the protect brush");
                }
            }
            if (roles[k] == "diffuse")
            {
                // The region outside the protect brush, and the spot elsewhere, are cleaned.
                regionChanged = Enumerable.Range(0, 3).Any(c => source[c][440 * N + 580] != result[c][440 * N + 580]);
                var i = 300 * N + 300;
                otherSpotCleaned = Enumerable.Range(0, 3).Any(c => source[c][i] != result[c][i]);
            }
        }
        Assert.True(regionChanged, "the generated region outside the protect brush was not cleaned");
        Assert.True(otherSpotCleaned, "the spot outside the masks was not cleaned");
    }

    /// <summary>
    /// Protect painted over a generated region (add): the region round the face's centre (with the ticked
    /// spot and a fix stroke in it) and a painted disc that a hair stroke runs through are all kept
    /// bit-identical on every map; the hair outside the disc is cleaned.
    /// </summary>
    [Fact]
    public async Task Protect_over_a_region_beats_detection_the_fix_brush_and_the_hair_brush()
    {
        var tab = (CleanupTabViewModel)TextureStudioJobTests.Arrange(_fixture, "cleanup", "face");
        tab.BlemishParameters = new JsonObject { ["exclude"] = "none", ["normalExclude"] = "none" };
        var rules = _fixture.Combine("rules.json");
        File.WriteAllText(rules, CleanupBrushTests.Rules);
        tab.RegionRules = rules;
        tab.Refresh();
        await tab.Pending.WaitAsync(TextureStudioRunTests.Limit);
        await tab.RunAsync().WaitAsync(TimeSpan.FromMinutes(5));
        Assert.True(tab.IsReviewing, tab.ProblemsText);
        Assert.Contains(tab.Candidates, c => Math.Abs(c.X - 512) < 3 && Math.Abs(c.Y - 512) < 3 && c.IsEnabled);

        tab.SelectTool(CleanupTabViewModel.Tools.Fix);
        tab.BrushSize = 60;
        tab.Paint((512.5, 512.5));
        tab.SelectTool(CleanupTabViewModel.Tools.Hair);
        tab.BrushSize = 100;
        tab.Paint((400.5, 750.5), (470.5, 750.5));
        tab.SelectTool(CleanupTabViewModel.Tools.Protect);
        tab.ActiveLayer.Region = "test_patch";
        tab.BrushSize = 60;
        tab.Paint((400.5, 750.5));
        await tab.Pending.WaitAsync(TextureStudioRunTests.Limit);
        Assert.True(tab.CanBuild, tab.ProblemsText);

        await tab.RunAsync().WaitAsync(TimeSpan.FromMinutes(5));
        Assert.False(tab.RunFailed, tab.RunStatus);

        var job = JobFile.Parse(tab.History[0].Run.Job);
        var roles = job.Parameters["roles"]!.GetValue<string>().Split(',');
        Assert.Equal(["diffuse", "normal", "specular", "gloss", "fix", "hair", "protect"], roles);
        var protect = ImageIO.Load(job.Inputs[2 + 6]).Image[0];
        Assert.True(protect[512 * N + 512] > 0.5f && protect[750 * N + 400] > 0.5f, "the protect mask holds the region and the disc");

        // The region (inside its edge) and the disc.
        bool Protected(int x, int y) =>
            (Math.Abs(x - 512) <= 85 && Math.Abs(y - 512) <= 85)
            || (x + 0.5 - 400.5) * (x + 0.5 - 400.5) + (y + 0.5 - 750.5) * (y + 0.5 - 750.5) <= 29 * 29;
        var hairCleaned = false;
        for (var k = 0; k < 4; k++)
        {
            var input = JobInput.Resolve(job.Inputs[2 + k], Path.GetTempPath(), null);
            var source = input.LoadImage().Image;
            var output = tab.RunOutputs.Single(o => o.Name.StartsWith(input.Name + "_clean_", StringComparison.Ordinal) && o.Name.EndsWith(".png", StringComparison.Ordinal));
            var result = ImageIO.Load(new MemoryStream(File.ReadAllBytes(output.Path))).Image;
            for (var y = 360; y <= 790; y++)
            {
                for (var x = 360; x <= 670; x++)
                {
                    if (!Protected(x, y))
                        continue;
                    for (var c = 0; c < source.Channels; c++)
                        Assert.True(source[c][y * N + x] == result[c][y * N + x], $"{roles[k]} channel {c} changed at ({x}, {y}) under the protect mask");
                }
            }
            if (roles[k] == "diffuse")
            {
                // Texels of the hair stroke outside the disc (x 440 to 510 on its centre line).
                var changed = Enumerable.Range(440, 71).Count(x => Enumerable.Range(0, 3).Any(c => source[c][750 * N + x] != result[c][750 * N + x]));
                hairCleaned = changed > 35;
            }
        }
        Assert.True(hairCleaned, "the hair stroke outside the protect mask was not cleaned");
    }
}
