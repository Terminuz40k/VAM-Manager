using System.Globalization;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Converter;

/// <summary>Where a lip detail map's alpha comes from (T11-15).</summary>
public enum LipAlphaSource
{
    /// <summary>VaM's Lips surface (from the G2F UV data at run time), grown and feathered, inside where the lip map's rectangle lands.</summary>
    Lips,

    /// <summary>The whole of where the lip map's rectangle lands, feathered at its edge.</summary>
    Rectangle,
}

/// <summary>The VaM face slot a lip detail map is meant for (T11-15): it names the file; the pixels are the same.</summary>
public enum LipSlot
{
    Detail,
    Decal,
}

/// <summary>
/// The settings of a lip detail map (T11-15). Distances are in texels at 4096 and scale with the tile
/// size. The plan's 16 px grown + 8 px feather (docs/phase2/CONVERT-EXTRAS-AND-SKIN-BUILDER.md, T11-15)
/// carried a visible band of the source character's skin round the lips onto other faces (review sheet
/// on the G8 sample's lip map over the G3 and V4 faces), so after visual review the fade straddles the
/// Lips surface's edge instead: full strength up to 4 texels inside it, 0 by 4 texels outside.
/// </summary>
public sealed record LipDetailOptions
{
    public const double DefaultDilatePx = -4, DefaultFeatherPx = 8;
    public const double MinDilatePx = -64, MaxDilatePx = 128, MaxFeatherPx = 128;

    public LipAlphaSource Alpha { get; init; } = LipAlphaSource.Lips;

    /// <summary>
    /// How far past the Lips surface's edge the alpha stays at full strength; negative: that far inside
    /// the edge, so the feather straddles it and little of the source's skin round the lips is carried.
    /// </summary>
    public double DilatePx { get; init; } = DefaultDilatePx;

    /// <summary>How far beyond that (and inside the rectangle's edge) the alpha fades to 0.</summary>
    public double FeatherPx { get; init; } = DefaultFeatherPx;

    public LipSlot Slot { get; init; } = LipSlot.Detail;

    /// <summary>
    /// A source pixel at most this bright (largest channel, 0..1) is the lip map's black ground: JPEG
    /// noise in the black stays below it, lip and skin colour lie well above it.
    /// </summary>
    public const float BlackLevel = 0.06f;

    /// <summary>
    /// Source pixels (at a 4096 source) kept clear inside the rectangle's edge: the converter's bicubic
    /// filter and JPEG ringing mix the black ground into the last texels there.
    /// </summary>
    public const double RectangleMarginPx = 4;

    /// <summary>The name of the slot, as the job and the file name write it.</summary>
    public static string Name(LipSlot slot) => slot == LipSlot.Decal ? "decal" : "detail";

    /// <summary>The name of the alpha source, as the job writes it.</summary>
    public static string Name(LipAlphaSource alpha) => alpha == LipAlphaSource.Rectangle ? "rectangle" : "lips";

    /// <summary>What is wrong with the settings, naming the job parameter, or null when they are fine.</summary>
    public string? Problem()
    {
        if (!double.IsFinite(DilatePx) || DilatePx < MinDilatePx || DilatePx > MaxDilatePx)
            return $"lipDilate is in texels at 4096, {MinDilatePx} to {MaxDilatePx}, not {DilatePx.ToString(CultureInfo.InvariantCulture)}.";
        if (!double.IsFinite(FeatherPx) || FeatherPx < 0 || FeatherPx > MaxFeatherPx)
            return $"lipFeather is in texels at 4096, 0 to {MaxFeatherPx}, not {FeatherPx.ToString(CultureInfo.InvariantCulture)}.";
        return null;
    }
}

/// <summary>The lip map's painted rectangle in its source image: pixels x0..x1−1, y0..y1−1 (y down).</summary>
public sealed record SourceRectangle(int X0, int Y0, int X1, int Y1)
{
    public int Width => X1 - X0;

    public int Height => Y1 - Y0;

    public override string ToString() => FormattableString.Invariant($"{Width}x{Height} at ({X0},{Y0})");
}

/// <summary>A lip detail map and what it holds.</summary>
/// <param name="Detail">RGBA, straight (not premultiplied) alpha, as PNG stores it.</param>
/// <param name="OpaqueTexels">Texels with alpha 1.</param>
/// <param name="AlphaTexels">Island texels with alpha above 0.</param>
/// <param name="LipsTexels">Texels of VaM's Lips surface (0 when the alpha didn't use it).</param>
/// <param name="LipsLandedTexels">Of those, the texels inside where the rectangle lands.</param>
/// <param name="UsedLipsSurface">False when the rectangle gave the alpha (asked for, or the tile has no Lips surface).</param>
public sealed record LipDetailResult(PlanarImage Detail, int OpaqueTexels, int AlphaTexels, int LipsTexels, int LipsLandedTexels, bool UsedLipsSurface)
{
    /// <summary>The share of the Lips surface the lip map's rectangle covers, in percent.</summary>
    public double LipsCoveredPercent => LipsTexels == 0 ? 0 : 100.0 * LipsLandedTexels / LipsTexels;
}

/// <summary>
/// T11-15: a converted lip map as a layer for VaM's face Detail (or Decal) slot. A DAZ lip map is black
/// but for a rectangle round the mouth, which holds the lips and some of the source character's skin;
/// the layer keeps the lips and fades out before the rectangle's edge, so over any converted face no
/// rectangle (and no hard edge) shows.
/// </summary>
/// <remarks>
/// <para><b>Rectangle.</b> The bounding box of the source's non-black pixels (<see cref="FindRectangle"/>);
/// on the tile, the texels whose source position lies inside it, a few source pixels in from its edge
/// (<see cref="Landed"/>).</para>
/// <para><b>Alpha.</b> By default VaM's Lips surface, at full strength out to <see cref="LipDetailOptions.DilatePx"/>
/// past it, then a smoothstep down to 0 over <see cref="LipDetailOptions.FeatherPx"/>; times a smoothstep
/// of the distance in from the landed rectangle's edge, so the alpha is 0 before the rectangle ends wherever
/// the grown surface would cross it. The option: the landed rectangle alone, with the same feather in from
/// its edge. Only texels that read the lip map's map have alpha; it is then padded into the gutter (texture
/// rule 4).</para>
/// <para><b>Colour.</b> Straight alpha: the converted lip map inside the landed rectangle, carried outwards
/// (push-pull) under low and zero alpha and in the gutter, so filtering in VaM brings no black from the
/// lip map's ground.</para>
/// <para>Every step is a fixed per-texel formula or a deterministic filter: same inputs, same map.</para>
/// </remarks>
public static class LipDetail
{
    /// <summary>
    /// The bounding box of the non-black pixels of a lip map (largest channel above <see cref="LipDetailOptions.BlackLevel"/>);
    /// rows and columns with fewer than a few such pixels (JPEG specks) don't count. Null when the map is black throughout.
    /// </summary>
    public static SourceRectangle? FindRectangle(PlanarImage source)
    {
        int w = source.Width, h = source.Height;
        var rows = new int[h];
        var bright = new bool[w * h];
        var channels = Math.Min(3, source.Channels);
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                var max = 0f;
                for (var c = 0; c < channels; c++)
                    max = Math.Max(max, source[c][i]);
                if (max > LipDetailOptions.BlackLevel)
                {
                    bright[i] = true;
                    rows[y]++;
                }
            }
        });
        var column = new int[w];
        Parallel.For(0, w, x =>
        {
            for (var y = 0; y < h; y++)
            {
                if (bright[y * w + x])
                    column[x]++;
            }
        });
        int minRow = Math.Max(2, w / 512), minColumn = Math.Max(2, h / 512);
        int y0 = Array.FindIndex(rows, r => r >= minRow), y1 = Array.FindLastIndex(rows, r => r >= minRow);
        int x0 = Array.FindIndex(column, c => c >= minColumn), x1 = Array.FindLastIndex(column, c => c >= minColumn);
        if (y0 < 0 || x0 < 0)
            return null;
        return new SourceRectangle(x0, y0, x1 + 1, y1 + 1);
    }

    /// <summary>
    /// The texels of <paramref name="tile"/> that read <paramref name="map"/> at a source position inside
    /// <paramref name="rectangle"/> (of a <paramref name="sourceWidth"/> × <paramref name="sourceHeight"/>
    /// image), at least <see cref="LipDetailOptions.RectangleMarginPx"/> (scaled to the source) in from its edge.
    /// </summary>
    public static bool[] Landed(ConvertedTile tile, int map, SourceRectangle rectangle, int sourceWidth, int sourceHeight)
    {
        var margin = Math.Max(1.0, LipDetailOptions.RectangleMarginPx * sourceWidth / 4096.0);
        double x0 = rectangle.X0 + margin, x1 = rectangle.X1 - margin, y0 = rectangle.Y0 + margin, y1 = rectangle.Y1 - margin;
        var landed = new bool[tile.Map.Length];
        var w = tile.Image.Width;
        Parallel.For(0, tile.Image.Height, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                if (tile.Map[i] != map || !tile.TrySourcePixel(i, sourceWidth, sourceHeight, out var sx, out var sy))
                    continue;
                landed[i] = sx >= x0 && sx < x1 && sy >= y0 && sy < y1;
            }
        });
        return landed;
    }

    /// <summary>
    /// The lip detail map of <paramref name="lipTile"/> (the converted lip map, sRGB, 3 channels).
    /// <paramref name="region"/>: the texels that read the lip map's map; <paramref name="known"/>: every
    /// island texel (the rest is gutter); <paramref name="landed"/>: where the rectangle lands
    /// (<see cref="Landed"/>); <paramref name="lips"/>: VaM's Lips surface, or null when the tile has none
    /// (the rectangle then gives the alpha).
    /// </summary>
    public static LipDetailResult Build(PlanarImage lipTile, bool[] region, bool[] known, bool[] landed, bool[]? lips, LipDetailOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Problem() is { } problem)
            throw new ArgumentOutOfRangeException(nameof(options), problem);
        if (lipTile.Channels < 3)
            throw new ArgumentException("The lip map needs 3 colour channels.", nameof(lipTile));
        var n = lipTile.PixelCount;
        if (region.Length != n || known.Length != n || landed.Length != n || (lips is not null && lips.Length != n))
            throw new ArgumentException("The masks don't match the image size.");

        int w = lipTile.Width, h = lipTile.Height;
        var scale = w / 4096.0;
        var feather = (float)(options.FeatherPx * scale);
        var dilate = (float)(options.DilatePx * scale);

        // Inside the landed rectangle: a smoothstep of the distance in from its edge (the texels that
        // read the lip map outside it), 0 on its last texel, so the alpha is 0 before the rectangle ends.
        var landedCount = 0;
        var outside = new bool[n];
        var anyOutside = false;
        for (var i = 0; i < n; i++)
        {
            if (landed[i])
                landedCount++;
            outside[i] = region[i] && !landed[i];
            anyOutside |= outside[i];
        }
        var inward = anyOutside ? DistanceTransform.Compute(outside, w, h).Distance : null;

        var useLips = options.Alpha == LipAlphaSource.Lips && lips is not null && Array.IndexOf(lips, true) >= 0;
        var fromLips = useLips ? DistanceTransform.Compute(lips!, w, h).Distance : null;
        // Inside the Lips surface: the distance to the nearest island texel that isn't lips (not the
        // gutter, so the lips don't fade where their island ends, at the mouth's inner edge).
        float[]? inLips = null;
        if (useLips)
        {
            var skin = new bool[n];
            for (var i = 0; i < n; i++)
                skin[i] = known[i] && !lips![i];
            inLips = DistanceTransform.Compute(skin, w, h).Distance;
        }

        var alpha = new float[n];
        Parallel.For(0, h, y =>
        {
            for (int i = y * w, end = i + w; i < end; i++)
            {
                if (!region[i] || !landed[i])
                    continue;
                var a = 1f;
                if (inward is not null)
                    a = feather < 0.5f ? (inward[i] > 1f ? 1f : 0f) : Smooth((inward[i] - 1f) / feather);
                if (fromLips is not null)
                {
                    // Signed distance from the Lips surface's edge (between the last lips texel and the
                    // first other one): negative inside, positive outside.
                    var d = lips![i] ? 0.5f - inLips![i] : fromLips[i] - 0.5f;
                    a *= d <= dilate ? 1f : feather < 0.5f ? 0f : 1f - Smooth((d - dilate) / feather);
                }
                alpha[i] = a;
            }
        });

        // Colour: the converted lip map where the rectangle lands, carried outwards everywhere else.
        var colour = new PlanarImage(w, h, 3);
        for (var c = 0; c < 3; c++)
            Array.Copy(lipTile[c], colour[c], n);
        if (landedCount > 0)
            PushPull.Fill(colour, landed);
        else
            SkinConverter.PadOutput(colour, known);

        // Texture rule 4: the alpha of the islands' edges carried into the gutter.
        var alphaImage = PlanarImage.FromPlanes(w, h, alpha);
        SkinConverter.PadOutput(alphaImage, known);

        int opaque = 0, any = 0, lipsTexels = 0, lipsLanded = 0;
        for (var i = 0; i < n; i++)
        {
            if (known[i] && alpha[i] > 0f)
                any++;
            if (known[i] && alpha[i] >= 1f)
                opaque++;
            if (useLips && lips![i])
            {
                lipsTexels++;
                if (landed[i])
                    lipsLanded++;
            }
        }
        var detail = PlanarImage.FromPlanes(w, h, colour[0], colour[1], colour[2], alphaImage[0]);
        return new LipDetailResult(detail, opaque, any, lipsTexels, lipsLanded, useLips);
    }

    /// <summary>The smoothstep of <paramref name="t"/> clamped to 0..1: 0 at 0, 1 at 1, flat at both ends.</summary>
    private static float Smooth(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return t * t * (3f - 2f * t);
    }
}
