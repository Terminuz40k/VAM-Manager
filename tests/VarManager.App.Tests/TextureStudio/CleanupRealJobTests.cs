using System.Text.Json.Nodes;
using VarManager.App.TextureStudio;
using VarManager.Textures.Imaging;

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
