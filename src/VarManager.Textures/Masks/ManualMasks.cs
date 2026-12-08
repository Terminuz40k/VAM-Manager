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
/// A painting as it was applied: the file actually read (the painting, or its .bak when the
/// painting couldn't be decoded) and that file's SHA-256, so a job record names exactly what went in.
/// </summary>
public sealed record AppliedPainting(StoredMask Mask, string File, string Sha256, bool FromBackup);

/// <summary>
/// Keeps hand-painted masks in a folder the caller owns (app data in the app; SPEC 4.3): per UV set,
/// or per look when a mask belongs to one character (a scar). Never in git, never next to DAZ or
/// texture files. One painting per (scope, tile, mask); painting again replaces it and keeps the
/// previous file as .bak, since these are the user's work.
/// </summary>
/// <remarks>
/// Layout: <c>uvsets/&lt;uv set&gt;/&lt;tile&gt;/&lt;mask&gt;.&lt;op&gt;.png</c> and
/// <c>looks/&lt;look&gt;/&lt;uv set&gt;/&lt;tile&gt;/&lt;mask&gt;.&lt;op&gt;.png</c>. Each folder name is the
/// name made file-safe plus a short hash of the name itself (case-insensitive), so names that
/// differ only in punctuation or non-ASCII letters never share a folder, and no name can climb out
/// of the store. Applying runs the UV set's painting first and the look's on top of it.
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
        var path = System.IO.Path.Combine(directory, $"{MaskFileName(mask)}.{ManualMasks.Name(op)}.png");

        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            ImageIO.SavePng(painted, temp);
            var old = Find(directory, mask);
            foreach (var file in old)
                File.Copy(file, file + ".bak", overwrite: true);
            // The new painting goes into place first; only then does a painting under another op go.
            File.Move(temp, path, overwrite: true);
            foreach (var file in old)
            {
                if (!string.Equals(file, path, StringComparison.OrdinalIgnoreCase))
                    File.Delete(file);
            }
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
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
    public float[] Apply(float[] generated, int resolution, string uvSet, string? look, string tile, string mask) =>
        Apply(generated, resolution, uvSet, look, tile, mask, out _);

    /// <summary>
    /// Applies the stored paintings and says which files went in. A painting that can't be decoded
    /// falls back to its .bak (the previous painting); when that fails too, throws
    /// <see cref="InvalidDataException"/> naming the file.
    /// </summary>
    public float[] Apply(float[] generated, int resolution, string uvSet, string? look, string tile, string mask,
        out IReadOnlyList<AppliedPainting> applied)
    {
        var used = new List<AppliedPainting>();
        var result = generated;
        foreach (var stored in For(uvSet, look, tile, mask))
        {
            var (image, file, hash) = LoadPainting(stored.Path);
            used.Add(new AppliedPainting(stored, file, hash, !string.Equals(file, stored.Path, StringComparison.OrdinalIgnoreCase)));
            result = ManualMasks.Apply(result, ManualMasks.ToPlane(image, resolution), stored.Op);
        }
        applied = used;
        return ReferenceEquals(result, generated) ? (float[])generated.Clone() : result;
    }

    private static (PlanarImage Image, string File, string Sha256) LoadPainting(string path)
    {
        Exception? first = null;
        foreach (var file in new[] { path, path + ".bak" })
        {
            if (!File.Exists(file))
                continue;
            try
            {
                var bytes = File.ReadAllBytes(file);
                var image = ImageIO.Load(new MemoryStream(bytes)).Image;
                return (image, file, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant());
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // A damaged PNG can fail in many ways (I/O, format, codec errors): any of them means "try the backup".
                first ??= e;
            }
        }
        throw new InvalidDataException($"The painted mask {path} can't be read ({first?.Message ?? "it is gone"}), and it has no readable .bak backup.", first);
    }

    private string Directory(string uvSet, string? look, string tile) => look is null
        ? System.IO.Path.Combine(Folder, "uvsets", SafeName(uvSet), SafeName(tile))
        : System.IO.Path.Combine(Folder, "looks", SafeName(look), SafeName(uvSet), SafeName(tile));

    private static IEnumerable<string> Find(string directory, string mask)
    {
        if (!System.IO.Directory.Exists(directory))
            return [];
        var prefix = MaskFileName(mask) + ".";
        return System.IO.Directory.EnumerateFiles(directory, prefix + "*.png")
            .Where(p =>
            {
                var op = System.IO.Path.GetFileNameWithoutExtension(p)[prefix.Length..];
                return op is "add" or "subtract" or "replace";
            })
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>A mask name as a file name: mask names are letters, digits and _ only (as in the rule file).</summary>
    private static string MaskFileName(string mask)
    {
        if (string.IsNullOrEmpty(mask) || mask.Any(c => !(char.IsAsciiLetterOrDigit(c) || c == '_')))
            throw new ArgumentException($"Mask name '{mask}': letters, digits and _ only.");
        return mask;
    }

    /// <summary>
    /// A name as a folder name: letters, digits, - and _ kept, the rest _, then "-" and 8 hex digits
    /// of the SHA-256 of the name (upper-cased, so the folder is the same whatever the case, as on
    /// Windows). "Base Female" and "Base_Female" get different folders; ".." can't climb out.
    /// </summary>
    internal static string SafeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A mask store name can't be empty.");
        var safe = string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        if (safe.Length > 40)
            safe = safe[..40];
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(name.ToUpperInvariant())))[..8].ToLowerInvariant();
        return $"{safe}-{hash}";
    }
}
