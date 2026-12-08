using VarManager.Textures.Imaging;

namespace VarManager.Textures.Masks;

/// <summary>How a hand-painted mask changes a generated one (docs/phase2/SPEC.md 4.3).</summary>
public enum ManualMaskOp
{
    /// <summary>Generated or painted: max of the two.</summary>
    Add,

    /// <summary>Generated where not painted: generated × (1 − painted).</summary>
    Subtract,

    /// <summary>The painted mask instead of the generated one.</summary>
    Replace,
}

/// <summary>
/// Hand-painted masks: PNGs from the CLI now, the brush in T9-2 later. Painted masks are the
/// user's data, kept by <see cref="ManualMaskStore"/>; this class reads and applies them.
/// </summary>
public static class ManualMasks
{
    public static ManualMaskOp ParseOp(string text) => text.ToLowerInvariant() switch
    {
        "add" => ManualMaskOp.Add,
        "subtract" => ManualMaskOp.Subtract,
        "replace" => ManualMaskOp.Replace,
        _ => throw new ArgumentException($"A painted mask adds, subtracts or replaces, not '{text}'."),
    };

    public static string Name(ManualMaskOp op) => op.ToString().ToLowerInvariant();

    /// <summary>Applies a painted mask to a mask of the same size; returns a new array.</summary>
    public static float[] Apply(float[] mask, float[] painted, ManualMaskOp op)
    {
        if (mask.Length != painted.Length)
            throw new ArgumentException($"The painted mask has {painted.Length} texels; the mask has {mask.Length}.");
        var result = new float[mask.Length];
        for (var i = 0; i < result.Length; i++)
        {
            var p = Math.Clamp(painted[i], 0f, 1f);
            result[i] = op switch
            {
                ManualMaskOp.Add => Math.Max(mask[i], p),
                ManualMaskOp.Subtract => mask[i] * (1f - p),
                _ => p,
            };
        }
        return result;
    }

    /// <summary>
    /// A loaded image as a mask plane at <paramref name="resolution"/>: grey as is, colour as the mean
    /// of red, green and blue, and an image with real transparency by its alpha (painted strokes on a
    /// clear layer). A painting at another size is resampled bilinearly, so one painted at 2048 works
    /// on a 4096 tile.
    /// </summary>
    public static float[] ToPlane(PlanarImage image, int resolution)
    {
        var n = image.PixelCount;
        float[] plane;
        if (image.Channels == 1)
        {
            plane = image[0];
        }
        else if (image.Channels == 4 && image[3].Any(a => a < 1f))
        {
            plane = image[3];
        }
        else
        {
            plane = new float[n];
            var rgb = Math.Min(3, image.Channels);
            for (var i = 0; i < n; i++)
            {
                float sum = 0;
                for (var c = 0; c < rgb; c++)
                    sum += image[c][i];
                plane[i] = sum / rgb;
            }
        }
        return image.Width == resolution && image.Height == resolution
            ? (float[])plane.Clone()
            : Resample(plane, image.Width, image.Height, resolution);
    }

    private static float[] Resample(float[] source, int width, int height, int resolution)
    {
        var result = new float[resolution * resolution];
        Parallel.For(0, resolution, y =>
        {
            var fy = Math.Clamp((y + 0.5f) * height / resolution - 0.5f, 0, height - 1);
            var y0 = (int)fy;
            var y1 = Math.Min(y0 + 1, height - 1);
            var ty = fy - y0;
            for (var x = 0; x < resolution; x++)
            {
                var fx = Math.Clamp((x + 0.5f) * width / resolution - 0.5f, 0, width - 1);
                var x0 = (int)fx;
                var x1 = Math.Min(x0 + 1, width - 1);
                var tx = fx - x0;
                var top = source[y0 * width + x0] * (1 - tx) + source[y0 * width + x1] * tx;
                var bottom = source[y1 * width + x0] * (1 - tx) + source[y1 * width + x1] * tx;
                result[y * resolution + x] = top * (1 - ty) + bottom * ty;
            }
        });
        return result;
    }
}

/// <summary>A painted mask kept in the store.</summary>
/// <param name="Look">The look it belongs to, or null when it's for every look on the UV set.</param>
public sealed record StoredMask(string UvSet, string? Look, string Tile, string Mask, ManualMaskOp Op, string Path);

/// <summary>
/// Keeps hand-painted masks in a folder the caller owns (app data in the app; SPEC 4.3): per UV set,
/// or per look when a mask belongs to one character (a scar). Never in git, never next to DAZ or
/// texture files. One painting per (scope, tile, mask); painting again replaces it and keeps the
/// previous file as .bak, since these are the user's work.
/// </summary>
/// <remarks>
/// Layout: <c>uvsets/&lt;uv set&gt;/&lt;tile&gt;/&lt;mask&gt;.&lt;op&gt;.png</c> and
/// <c>looks/&lt;look&gt;/&lt;uv set&gt;/&lt;tile&gt;/&lt;mask&gt;.&lt;op&gt;.png</c>, names made file-safe. Applying
/// runs the UV set's painting first and the look's on top of it.
/// </remarks>
public sealed class ManualMaskStore(string folder)
{
    public string Folder { get; } = System.IO.Path.GetFullPath(folder);

    /// <summary>Saves a painting (one plane, 0..1) as a lossless 8-bit PNG; replaces the scope's earlier one.</summary>
    public StoredMask Save(string uvSet, string? look, string tile, string mask, ManualMaskOp op, PlanarImage painted)
    {
        if (painted.Channels != 1)
            throw new ArgumentException("A painted mask is one plane.", nameof(painted));
        var directory = Directory(uvSet, look, tile);
        System.IO.Directory.CreateDirectory(directory);
        var path = System.IO.Path.Combine(directory, $"{Safe(mask)}.{ManualMasks.Name(op)}.png");

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        ImageIO.SavePng(painted, temp);
        foreach (var old in Find(directory, mask))
        {
            File.Copy(old, old + ".bak", overwrite: true);
            if (!string.Equals(old, path, StringComparison.OrdinalIgnoreCase))
                File.Delete(old);
        }
        File.Move(temp, path, overwrite: true);
        return new StoredMask(uvSet, look, tile, mask, op, path);
    }

    /// <summary>The paintings that apply to a mask: the UV set's, then the look's.</summary>
    public IReadOnlyList<StoredMask> For(string uvSet, string? look, string tile, string mask)
    {
        var result = new List<StoredMask>();
        foreach (var scope in look is null ? new string?[] { null } : [null, look])
        {
            foreach (var path in Find(Directory(uvSet, scope, tile), mask))
            {
                var op = ManualMasks.ParseOp(System.IO.Path.GetExtension(System.IO.Path.GetFileNameWithoutExtension(path)).TrimStart('.'));
                result.Add(new StoredMask(uvSet, scope, tile, mask, op, path));
            }
        }
        return result;
    }

    /// <summary>Applies the stored paintings to a generated mask (a new array; the input is untouched).</summary>
    public float[] Apply(float[] generated, int resolution, string uvSet, string? look, string tile, string mask)
    {
        var result = generated;
        foreach (var stored in For(uvSet, look, tile, mask))
        {
            var painted = ManualMasks.ToPlane(ImageIO.Load(stored.Path).Image, resolution);
            result = ManualMasks.Apply(result, painted, stored.Op);
        }
        return ReferenceEquals(result, generated) ? (float[])generated.Clone() : result;
    }

    private string Directory(string uvSet, string? look, string tile) => look is null
        ? System.IO.Path.Combine(Folder, "uvsets", Safe(uvSet), Safe(tile))
        : System.IO.Path.Combine(Folder, "looks", Safe(look), Safe(uvSet), Safe(tile));

    private static IEnumerable<string> Find(string directory, string mask)
    {
        if (!System.IO.Directory.Exists(directory))
            return [];
        var prefix = Safe(mask) + ".";
        return System.IO.Directory.EnumerateFiles(directory, prefix + "*.png")
            .Where(p =>
            {
                var op = System.IO.Path.GetFileNameWithoutExtension(p)[prefix.Length..];
                return op is "add" or "subtract" or "replace";
            })
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>A name as a file-safe folder or file name: letters, digits, - and _ kept, the rest _.</summary>
    private static string Safe(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A mask store name can't be empty.");
        return string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
    }
}
