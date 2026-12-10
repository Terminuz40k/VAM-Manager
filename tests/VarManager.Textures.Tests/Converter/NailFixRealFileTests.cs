using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests.Converter;

/// <summary>
/// T11-7 on the user's own files in samples/ (git-ignored; skipped without them): the G9 sample
/// skin through the g9 route with and without the fingernail fix. Numbers only, never file names;
/// review sheets with VM_REVIEW set (out/review/T11-7/).
/// </summary>
[Collection(LargeImages.Name)]
public class NailFixRealFileTests(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<NailFixRealFileTests>>
{
    /// <summary>Shared with the T11-4 tests: the correspondences take a while to build.</summary>
    private static string CacheFolder => Path.Combine(Path.GetTempPath(), "vmtex-test-cache", "T11-4");

    private static VamTile Limbs => VamTileTable.Default["limbs"];

    private (ConvertedTile Off, ConvertedTile On, ConversionSummary Summary, UvTileMaps Maps) ConvertBoth(int resolution)
    {
        var source = ConvertRealFileTests.Source("g9");
        var uvMaps = new UvMapCache(CacheFolder);
        var cache = new CorrespondenceCache(CacheFolder);
        ConvertedTile? off = null, on = null;
        SkinConverter.Convert(source, ConvertRealFileTests.Skin("Genesis9", "g9").Maps,
            new ConversionOptions { Resolution = resolution, Tiles = [Limbs] }, t => off = t, cache, uvMaps);
        var summary = SkinConverter.Convert(source, ConvertRealFileTests.Skin("Genesis9", "g9").Maps,
            new ConversionOptions { Resolution = resolution, Tiles = [Limbs], NailFix = new NailFixOptions() }, t => on = t, cache, uvMaps, output.WriteLine);
        return (off!, on!, summary, uvMaps.GetOrBuild(source.Target, Limbs, resolution));
    }

    private static bool[] Nails(UvTileMaps maps)
    {
        var surface = Array.FindIndex(maps.SurfaceNames, s => s == NailFixOptions.DefaultNailSurface);
        return maps.Surface.Select(s => s == surface).ToArray();
    }

    /// <summary>
    /// How streaky a nail is: the mean luminance step between neighbouring texels well inside the
    /// nail islands, in 8-bit levels. The smeared reads of the empty source area show as streaks.
    /// </summary>
    private static double MeanStep(PlanarImage image, bool[] nails, int inset)
    {
        var n = image.Width;
        var edge = TriangleRaster.Dilate(nails.Select(b => !b).ToArray(), n, n, inset);
        double sum = 0;
        long count = 0;
        for (var i = 0; i < nails.Length; i++)
        {
            if (!nails[i] || edge[i] || i % n == n - 1 || i / n == n - 1)
                continue;
            double l(int j) => 0.2126 * image[0][j] + 0.7152 * image[1][j] + 0.0722 * image[2][j];
            sum += Math.Abs(l(i + 1) - l(i)) + Math.Abs(l(i + n) - l(i));
            count += 2;
        }
        return 255 * sum / count;
    }

    [SamplesFact]
    public void G9_nails_are_filled_from_the_fingertip_and_nothing_else_changes()
    {
        const int resolution = 2048;
        var (off, on, summary, maps) = ConvertBoth(resolution);
        var nails = Nails(maps);

        Assert.Equal(10, summary.Nails.Count);
        Assert.All(summary.Nails, r =>
        {
            Assert.Null(r.Skipped);
            Assert.Equal("arms", r.Map);
        });
        Assert.Equal(nails.Count(b => b), summary.Nails.Sum(r => r.Texels));

        // Bit-identical outside the nails and the gutter padded again (and blended) round them.
        var padded = TriangleRaster.Dilate(nails, resolution, resolution, 2 * EdgePadding.RadiusFor(resolution));
        for (var c = 0; c < 3; c++)
        {
            for (var i = 0; i < nails.Length; i++)
            {
                if (!padded[i])
                    Assert.Equal(BitConverter.SingleToInt32Bits(off.Image[c][i]), BitConverter.SingleToInt32Bits(on.Image[c][i]));
            }
        }

        // No longer smeared: the streaks of the empty area are gone.
        var before = MeanStep(off.Image, nails, 4);
        var after = MeanStep(on.Image, nails, 4);
        output.WriteLine($"mean luminance step inside the nails: {before:0.000} levels as converted, {after:0.000} with the fix");
        Assert.True(after < 0.5 * before, $"{after:0.000} vs {before:0.000}");
    }

    /// <summary>
    /// The review sheets (CLAUDE.md Visual review): every nail before and after the fix at 1:1, two
    /// nails and a nail's edge at 4×, at 4096 like a real conversion.
    /// </summary>
    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        const int resolution = 4096;
        var dir = Path.Combine(RepoRoot(), "out", "review", "T11-7");
        Directory.CreateDirectory(dir);
        var (off, on, summary, maps) = ConvertBoth(resolution);
        var nails = Nails(maps);
        var n = resolution;
        var boxes = summary.Nails.Select(r =>
        {
            int x0 = n, y0 = n, x1 = 0, y1 = 0;
            for (var i = 0; i < maps.TexelCount; i++)
            {
                if (maps.Island[i] != r.Island || !nails[i])
                    continue;
                x0 = Math.Min(x0, i % n);
                x1 = Math.Max(x1, i % n);
                y0 = Math.Min(y0, i / n);
                y1 = Math.Max(y1, i / n);
            }
            return (r.Island, X: (x0 + x1) / 2, Y: (y0 + y1) / 2, Size: Math.Max(x1 - x0, y1 - y0));
        }).ToList();

        const int cell = 288;
        var sheet = new ReviewSheet("T11-7 G9 sample, limbs 4096: every nail at 1:1, as converted (left) and with the fingernail fix (right); gutter darkened", 4, cell);
        foreach (var b in boxes)
        {
            sheet.Add($"nail island {b.Island}: as converted", Crop(off, b.X, b.Y, cell));
            sheet.Add($"nail island {b.Island}: fixed", Crop(on, b.X, b.Y, cell));
        }
        ImageIO.SavePng(sheet.Render(), Path.Combine(dir, "g9_nails_1to1.png"));

        var zoom = new ReviewSheet("T11-7 G9 sample, limbs 4096: at 4x, as converted (left) and fixed (right): nail middles and a nail edge with its padding", 2, 4 * 96);
        foreach (var b in new[] { boxes[0], boxes[3] })
        {
            zoom.Add($"nail {b.Island} middle: as converted", Crop(off, b.X, b.Y, 96));
            zoom.Add($"nail {b.Island} middle: fixed", Crop(on, b.X, b.Y, 96));
        }
        var e = boxes[1];
        zoom.Add($"nail {e.Island} left edge: as converted", Crop(off, e.X - e.Size / 2, e.Y, 96));
        zoom.Add($"nail {e.Island} left edge: fixed", Crop(on, e.X - e.Size / 2, e.Y, 96));
        ImageIO.SavePng(zoom.Render(), Path.Combine(dir, "g9_nails_4x.png"));

        foreach (var line in summary.Nails)
            output.WriteLine(line.ToString());
    }

    private static PlanarImage Crop(ConvertedTile tile, int cx, int cy, int size)
    {
        var n = tile.Image.Width;
        int x = Math.Clamp(cx - size / 2, 0, n - size), y = Math.Clamp(cy - size / 2, 0, n - size);
        var map = new sbyte[size * size];
        for (var row = 0; row < size; row++)
            Array.Copy(tile.Map, (y + row) * n + x, map, row * size, size);
        return SkinConverter.ShadeGutter(SheetImages.Crop(tile.Image, x, y, size, size), map);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("Repo root not found.");
    }
}
