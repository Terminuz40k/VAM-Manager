using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using Xunit.Abstractions;

namespace VarManager.Textures.Tests;

/// <summary>
/// Review sheets for T1-3 (CLAUDE.md "Visual review"): runs the normal codec on real sample maps and
/// writes sheets to out/review/T1-3/. Only when samples/ is present and VM_REVIEW is set, so normal
/// test runs never write files.
/// </summary>
[Collection(LargeImages.Name)]
public class NormalMapReview(ITestOutputHelper output) : IClassFixture<ReleaseAfterClass<NormalMapReview>>
{
    private const int Tile = 512;

    [ReviewFact(NeedsSamples = true)]
    public void Write_review_sheets()
    {
        var outDir = Path.Combine(RepoRoot(), "out", "review", "T1-3");
        Directory.CreateDirectory(outDir);

        // The samples hold no tangent-space normal map yet, so the sheets use a real displacement map
        // and a real diffuse (luminance as pseudo-height) turned into 8-bit normal maps first.
        if (Samples.Find("Genesis8female", "*BrowDisp*.jpg") is { } disp)
            Sheet(disp, "displacement", strength: 6f, outDir);
        if (Samples.Find(Path.Combine("Genesis2female", "Diffuse"), "FaceD.jpg") is { } face)
            Sheet(face, "diffuse-luminance", strength: 3f, outDir);
    }

    private void Sheet(string path, string name, float strength, string outDir)
    {
        var loaded = ImageIO.Load(path).Image;
        int w = loaded.Width, h = loaded.Height;
        var heightPlane = loaded.Channels == 1
            ? loaded[0]
            : Enumerable.Range(0, loaded.PixelCount).Select(i => 0.2126f * loaded[0][i] + 0.7152f * loaded[1][i] + 0.0722f * loaded[2][i]).ToArray();

        // Real 8-bit normal map, as a set would ship it.
        var normalRgb = Quantize(NormalSlopes.Encode(NormalSlopes.FromHeight(heightPlane, w, h, strength)));
        var bytes = ImageIO.EncodePng(normalRgb);
        var source = ImageIO.Load(new MemoryStream(bytes)).Image;

        var map = NormalMap.Decode(source);
        var slopes = map.Slopes();
        var roundTrip = ImageIO.EncodePng(map.Encode(map.Slopes())).AsSpan().SequenceEqual(bytes);
        var layers = NormalSlopes.Split(slopes, null, NormalSlopes.ShapeSigma(w));
        var recombined = FrequencySeparation.Recombine(layers);
        var splitError = NormalSlopes.AngleDegrees(slopes, recombined).Max();
        var kappa = NormalSlopes.Curvature(slopes, sigma: 1.5f * w / 4096f);

        var (cx, cy) = Busiest(layers.Detail, w, h);
        int x0 = Math.Clamp(cx - Tile / 2, 0, w - Tile), y0 = Math.Clamp(cy - Tile / 2, 0, h - Tile);
        PlanarImage Crop(PlanarImage img) => CropImage(img, x0, y0);
        float[] CropPlane(float[] plane) => CropImage(PlanarImage.FromPlanes(w, h, plane), x0, y0)[0];

        // Rotated detail: turn the crop's detail 90 degrees counterclockwise in the image and rotate its
        // slopes by +90 degrees. It must light exactly like the turned height field's own normals.
        var detailCrop = Crop(layers.Detail);
        var turnedDetail = NormalSlopes.Rotate(Turn(detailCrop), MathF.PI / 2);
        var turnedUnrotated = Turn(detailCrop);
        var reference = NormalSlopes.Split(NormalSlopes.FromHeight(Turn(PlanarImage.FromPlanes(Tile, Tile, CropPlane(heightPlane)))[0], Tile, Tile, strength), null, NormalSlopes.ShapeSigma(w));

        var kCrop = CropPlane(kappa);
        var kScale = Percentile(kCrop.Select(MathF.Abs), 0.99f);
        var pScale = Percentile(Crop(slopes)[0].Concat(Crop(slopes)[1]).Select(MathF.Abs), 0.99f);
        var dScale = Percentile(detailCrop[0].Concat(detailCrop[1]).Select(MathF.Abs), 0.99f);

        var panels = new[]
        {
            Crop(source),                                   // 1 input normal map
            Grey(Crop(slopes)[0], pScale),                  // 2 p
            Grey(Crop(slopes)[1], pScale),                  // 3 q
            Diverging(kCrop, kScale),                       // 4 curvature: blue raised, red sunken
            NormalSlopes.Encode(Crop(layers.Base)),         // 5 base (shape)
            NormalSlopes.Encode(Scale(detailCrop, 0.5f / dScale)), // 6 detail, gained
            Relit(Crop(slopes)),                            // 7 relit full
            Relit(Crop(layers.Base)),                       // 8 relit base
            Relit(Scale(detailCrop, 0.5f / dScale)),        // 9 relit detail
            Relit(Scale(turnedDetail, 0.5f / dScale)),      // 10 relit detail, turned 90 ccw with slopes rotated
            Relit(Scale(CropImage(reference.Detail, 0, 0), 0.5f / dScale)), // 11 relit detail of the turned height (reference)
            Relit(Scale(turnedUnrotated, 0.5f / dScale)),   // 12 wrong: turned without rotating slopes
        };
        var sheet = Grid(panels, columns: 6);
        var file = Path.Combine(outDir, $"{name}.png");
        ImageIO.SavePng(sheet, file);

        var turnError = NormalSlopes.AngleDegrees(turnedDetail, reference.Detail);
        var interior = Enumerable.Range(0, Tile * Tile).Where(i => i % Tile is > 128 and < Tile - 128 && i / Tile is > 128 and < Tile - 128).Max(i => turnError[i]);
        var notes = $"""
            {name}: crop at ({x0}, {y0}) of {w}x{h}, strength {strength}
            round trip bit-identical: {roundTrip}
            split/recombine max angle error: {splitError:0.000000} deg (sigma_shape {NormalSlopes.ShapeSigma(w)})
            turned detail vs reference detail, interior max angle: {interior:0.000} deg
            Row 1: input normal | p | q | curvature (blue raised, red sunken) | base (shape) | detail (gained)
            Row 2: relit | relit base | relit detail | relit detail turned 90 ccw + slopes rotated | relit detail of turned height (reference) | turned WITHOUT slope rotation (wrong)
            """;
        File.WriteAllText(Path.Combine(outDir, $"{name}.txt"), notes);
        output.WriteLine(notes);
    }

    private static PlanarImage Quantize(PlanarImage image)
    {
        foreach (var plane in image.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
                plane[i] = ImageIO.Quantize8(plane[i]) / 255f;
        }
        return image;
    }

    /// <summary>The centre of the Tile-sized window with the most detail energy, on a coarse grid.</summary>
    private static (int X, int Y) Busiest(PlanarImage detail, int w, int h)
    {
        var best = (X: w / 2, Y: h / 2);
        var bestEnergy = -1.0;
        var step = Tile / 4;
        for (var y = 0; y + Tile <= h; y += step)
        {
            for (var x = 0; x + Tile <= w; x += step)
            {
                double e = 0;
                for (var yy = y; yy < y + Tile; yy += 4)
                {
                    for (var xx = x; xx < x + Tile; xx += 4)
                        e += Math.Abs(detail[0][yy * w + xx]) + Math.Abs(detail[1][yy * w + xx]);
                }
                if (e > bestEnergy)
                    (bestEnergy, best) = (e, (x + Tile / 2, y + Tile / 2));
            }
        }
        return best;
    }

    private static PlanarImage CropImage(PlanarImage image, int x0, int y0)
    {
        var crop = new PlanarImage(Tile, Tile, image.Channels);
        for (var c = 0; c < image.Channels; c++)
        {
            for (var y = 0; y < Tile; y++)
                Array.Copy(image[c], (y0 + y) * image.Width + x0, crop[c], y * Tile, Tile);
        }
        return crop;
    }

    /// <summary>Turns a square image 90° counterclockwise as viewed: (x, y) goes to (y, S − 1 − x).</summary>
    private static PlanarImage Turn(PlanarImage image)
    {
        var s = image.Width;
        var turned = image.CreateLike();
        for (var c = 0; c < image.Channels; c++)
        {
            for (var y = 0; y < s; y++)
            {
                for (var x = 0; x < s; x++)
                    turned[c][(s - 1 - x) * s + y] = image[c][y * s + x];
            }
        }
        return turned;
    }

    private static PlanarImage Scale(PlanarImage slopes, float gain) =>
        PlanarImage.FromPlanes(slopes.Width, slopes.Height, slopes.Planes.Select(p => p.Select(v => v * gain).ToArray()).ToArray());

    private static float Percentile(IEnumerable<float> values, float fraction)
    {
        var sorted = values.Order().ToArray();
        return Math.Max(1e-6f, sorted[(int)(fraction * (sorted.Length - 1))]);
    }

    private static PlanarImage Grey(float[] plane, float scale) =>
        PlanarImage.FromPlanes(Tile, Tile, plane.Select(v => 0.5f + 0.5f * v / scale).ToArray());

    private static PlanarImage Diverging(float[] plane, float scale)
    {
        var rgb = new PlanarImage(Tile, Tile, 3);
        for (var i = 0; i < plane.Length; i++)
        {
            var t = Math.Clamp(plane[i] / scale, -1f, 1f);
            rgb[0][i] = t > 0 ? 1f : 1f + t;
            rgb[1][i] = 1f - Math.Abs(t);
            rgb[2][i] = t < 0 ? 1f : 1f - t;
        }
        return rgb;
    }

    /// <summary>Lambert shading with light from the upper left (−u, +v) and in front.</summary>
    private static PlanarImage Relit(PlanarImage slopes)
    {
        var (lx, ly, lz) = (-0.5f, 0.5f, 0.7071f);
        var grey = new float[slopes.PixelCount];
        for (var i = 0; i < grey.Length; i++)
        {
            var (nx, ny, nz) = NormalSlopes.ToVector(slopes[0][i], slopes[1][i]);
            grey[i] = Math.Max(0f, nx * lx + ny * ly + nz * lz);
        }
        return PlanarImage.FromPlanes(slopes.Width, slopes.Height, grey);
    }

    private static PlanarImage Grid(PlanarImage[] panels, int columns)
    {
        const int gap = 8;
        var rows = (panels.Length + columns - 1) / columns;
        var sheet = new PlanarImage(columns * (Tile + gap) - gap, rows * (Tile + gap) - gap, 3);
        for (var c = 0; c < 3; c++)
            Array.Fill(sheet[c], 0.15f);
        for (var k = 0; k < panels.Length; k++)
        {
            int ox = k % columns * (Tile + gap), oy = k / columns * (Tile + gap);
            var panel = panels[k];
            for (var c = 0; c < 3; c++)
            {
                var plane = panel[Math.Min(c, panel.Channels - 1)];
                for (var y = 0; y < Tile; y++)
                    Array.Copy(plane, y * Tile, sheet[c], (oy + y) * sheet.Width + ox, Tile);
            }
        }
        return sheet;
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

    /// <summary>
    /// Open check O5 (SPEC 13): test maps for VaM. A 4096 px grid of raised domes, encoded once as
    /// OpenGL (green = +v) and once as DirectX. In VaM the right convention shows the domes raised.
    /// </summary>
    [ReviewFact]
    public void Write_O5_convention_test_maps()
    {
        const int size = 4096, cells = 8, cell = size / cells;
        var height = new float[size * size];
        Parallel.For(0, size, y =>
        {
            for (var x = 0; x < size; x++)
            {
                float dx = (x % cell - cell / 2f) / (cell * 0.35f), dy = (y % cell - cell / 2f) / (cell * 0.35f);
                var r2 = dx * dx + dy * dy;
                height[y * size + x] = r2 < 1f ? (1f - r2) * (1f - r2) : 0f;
            }
        });
        var slopes = NormalSlopes.FromHeight(height, size, size, strength: 60f);
        var outDir = Path.Combine(RepoRoot(), "out", "review", "T1-3");
        Directory.CreateDirectory(outDir);
        ImageIO.SavePng(NormalSlopes.Encode(slopes, NormalConvention.OpenGL), Path.Combine(outDir, "o5-domes-opengl.png"));
        ImageIO.SavePng(NormalSlopes.Encode(slopes, NormalConvention.DirectX), Path.Combine(outDir, "o5-domes-directx.png"));
    }
}

/// <summary>Writes review output only when VM_REVIEW is set (and, if asked, samples/ is there); otherwise skipped.</summary>
internal sealed class ReviewFactAttribute : FactAttribute
{
    public ReviewFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
            Skip = "Review output: set VM_REVIEW=1 to write it.";
    }

    public bool NeedsSamples
    {
        get => false;
        set
        {
            if (value && Skip is null && Samples.Root is null)
                Skip = "samples/ not found (set VM_SAMPLES to point at it).";
        }
    }
}

/// <summary>A theory that writes review output: skipped unless VM_REVIEW is set (and, if asked, samples/ is there).</summary>
internal sealed class ReviewTheoryAttribute : TheoryAttribute
{
    public ReviewTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
            Skip = "Review output: set VM_REVIEW=1 to write it.";
    }

    public bool NeedsSamples
    {
        get => false;
        set
        {
            if (value && Skip is null && Samples.Root is null)
                Skip = "samples/ not found (set VM_SAMPLES to point at it).";
        }
    }
}
