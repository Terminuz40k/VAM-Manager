using VarManager.Textures.Cleanup;
using VarManager.Textures.Color;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Genitals;

/// <summary>
/// What cleaning needs to know about the genitals tile (T7-8, docs/phase2/SPEC.md 8.6): its islands and
/// the named regions, all derived from the T11-8a masks (<see cref="GenitalMaskSet"/>) at run time. The
/// tile has no UV table, so this takes the place of the UV maps and region masks of the other tiles.
/// </summary>
/// <remarks>
/// Regions (0 or 1 planes):
/// <list type="bullet">
/// <item><c>genital_mucosa</c>: the inner islands (inner labia, canal).</item>
/// <item><c>vulva</c>: the labia on the ring: everything within <see cref="VulvaMarginPx"/> of the ring's
/// vulva opening, and the clitoral hood above it, a rounded point <see cref="HoodPx"/> high.</item>
/// <item><c>anus</c>: the part of that ring island below the opening (perineum and anus).</item>
/// <item><c>pubic_search</c>: the rest of that island (mons and outer sides), where hair is looked for. The hip-crease patches aren't in it.</item>
/// </list>
/// "Above" is towards row 0: VaM's layout has the mons over the opening and the anus under it.
/// </remarks>
public sealed class GenitalCleanLayout
{
    public const string TileName = "genitals";

    public const string Search = "pubic_search";
    public const string Vulva = "vulva";
    public const string Anus = "anus";
    public const string Mucosa = "genital_mucosa";

    /// <summary>How far the labia reach round the vulva opening, px at 4096.</summary>
    public const float VulvaMarginPx = 48f;

    /// <summary>How far the clitoral hood and the cleft's folds reach above the opening, px at 4096.</summary>
    public const float HoodPx = 80f;

    /// <summary>The region names, as a job (or the Cleanup tab's region picker) names them.</summary>
    public static readonly IReadOnlyList<string> RegionNames = [Anus, Mucosa, Search, Vulva];

    /// <summary>The regions kept out of detection and fill unless the user paints over them.</summary>
    public static readonly IReadOnlyList<string> DefaultKeep = [Mucosa, Vulva, Anus];

    private readonly Dictionary<string, float[]> _regions = new(StringComparer.OrdinalIgnoreCase);

    public GenitalCleanLayout(GenitalMaskSet masks)
    {
        Masks = masks;
        int n = Resolution = masks.Resolution, count = n * n;
        var s = n / (float)GenitalMaskBuilder.ReferenceResolution;
        Island = new float[count];
        var ring = new float[count];
        var inner = new float[count];
        for (var i = 0; i < count; i++)
        {
            Island[i] = masks.Graft[i] > 0.5f ? 1f : 0f;
            inner[i] = Island[i] > 0 && masks.Inner[i] > 0.5f ? 1f : 0f;
            ring[i] = Island[i] > 0 && inner[i] == 0 ? 1f : 0f;
        }
        var labels = Morphology.Label(Island, n, n);
        Islands = new int[count];
        for (var i = 0; i < count; i++)
            Islands[i] = labels.Labels[i] - 1;

        // The vulva opening: the largest hole of the ring.
        var filled = Morphology.FillHoles(ring, n, n);
        var gap = new float[count];
        for (var i = 0; i < count; i++)
            gap[i] = filled[i] > 0.5f && ring[i] == 0 && inner[i] == 0 ? 1f : 0f;
        var holes = Morphology.Label(gap, n, n);
        Opening = new bool[count];
        var vulva = new float[count];
        var anus = new float[count];
        if (holes.Count == 0)
            throw masks.Holes > 0 ? new GenitalLayoutException(GenitalLayoutFile.VamMaps, "the skin round the template's vulva opening differs between VaM's two maps")
                : new GenitalLayoutException(GenitalLayoutFile.Template, "it has no vulva opening");
        var largest = Enumerable.Range(1, holes.Count).MaxBy(l => holes.Sizes[l]);
        int x0 = n, x1 = -1, y0 = n, y1 = -1;
        for (var i = 0; i < count; i++)
        {
            if (holes.Labels[i] != largest)
                continue;
            Opening[i] = true;
            x0 = Math.Min(x0, i % n);
            x1 = Math.Max(x1, i % n);
            y0 = Math.Min(y0, i / n);
            y1 = Math.Max(y1, i / n);
        }
        var distance = DistanceTransform.Compute(Opening, n, n).Distance;
        var pieces = Morphology.Label(filled, n, n);
        var piece = pieces.Labels[Array.IndexOf(Opening, true)];
        // Hair is looked for on the fan round the opening only: the hip-crease patches have none, and their
        // shaded crease reads as some. The hair brush still works there.
        var search = new float[count];
        float margin = VulvaMarginPx * s, hood = HoodPx * s, middle = (x0 + x1) / 2f;
        int above = 0, below = 0;
        for (var i = 0; i < count; i++)
        {
            if (ring[i] == 0 || pieces.Labels[i] != piece)
                continue;
            int x = i % n, y = i / n;
            above += y < y0 ? 1 : 0;
            below += y > y1 ? 1 : 0;
            // The hood: as wide as the labia at the opening, narrowing to a rounded tip.
            var up = (y - (y0 - hood)) / hood;
            var inHood = up is >= 0 and <= 1 && MathF.Abs(x - middle) <= margin * MathF.Pow(up, 0.4f);
            if (distance[i] <= margin || inHood)
                vulva[i] = 1f;
            else if (y > y1)
                anus[i] = 1f;
            else
                search[i] = 1f;
        }
        // Another template, or a damaged one, would put the protected zones in the wrong place.
        if (MathF.Abs(middle - (n - 1) / 2f) > 0.05f * n)
            throw new GenitalLayoutException(GenitalLayoutFile.Template, "its vulva opening isn't in the middle");
        if (y1 - y0 < x1 - x0)
            throw new GenitalLayoutException(GenitalLayoutFile.Template, "its vulva opening is wider than it is high");
        if (above == 0 || below == 0)
            throw new GenitalLayoutException(GenitalLayoutFile.Template, $"it has no skin {(above == 0 ? "above" : "below")} the vulva opening");
        if (inner.All(v => v == 0))
            throw new GenitalLayoutException(GenitalLayoutFile.VamMaps, "VaM's maps show no labia where the template has them");
        _regions[Mucosa] = inner;
        _regions[Vulva] = vulva;
        _regions[Anus] = anus;
        _regions[Search] = search;
    }

    /// <summary>
    /// The layout from its files. Throws <see cref="InvalidDataException"/> with the file to replace in the
    /// message when one can't be read or isn't what it should be.
    /// </summary>
    /// <param name="names">The template, torsoD and genitalsD as the message names them (their paths).</param>
    public static GenitalCleanLayout Open(GenitalMaskSources sources, (string Template, string Torso, string Genitals) names, int resolution, string? cacheFolder)
    {
        var badTemplate = $"The genitals UV template ({names.Template}) can't be used: ";
        var replaceTemplate = $". Replace it with {GenitalTemplate.FileName} from the DAZ to VaM genitals UV templates.";
        static PlanarImage Read(Func<PlanarImage> load, string what, string path, string replace, bool colour)
        {
            PlanarImage image;
            try
            {
                image = load();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                throw new InvalidDataException($"{what} ({path}) can't be read: {e.Message.TrimEnd('.')}{replace}", e);
            }
            return !colour || image.Channels >= 3 ? image
                : throw new InvalidDataException($"{what} ({path}) has no colour{replace}");
        }
        const string fromVam = ". Replace it with the one that comes with VaM.";
        var named = new GenitalMaskSources(sources.TemplateHash, sources.TorsoHash, sources.GenitalsHash,
            () => Read(sources.LoadTemplate, "The genitals UV template", names.Template, replaceTemplate, false),
            () => Read(sources.LoadTorso, "VaM's " + Path.GetFileName(names.Torso), names.Torso, fromVam, true),
            () => Read(sources.LoadGenitals, "VaM's " + Path.GetFileName(names.Genitals), names.Genitals, fromVam, true));
        try
        {
            return new GenitalCleanLayout(cacheFolder is null
                ? GenitalMaskBuilder.Build(named.LoadTemplate(), named.LoadTorso(), named.LoadGenitals()).Resample(resolution)
                : new GenitalMaskCache(cacheFolder).GetOrBuild(named, resolution));
        }
        catch (GenitalLayoutException e) when (e.File == GenitalLayoutFile.VamMaps)
        {
            throw new InvalidDataException($"The genitals UV template ({names.Template}) and VaM's own maps ({names.Torso}, {names.Genitals}) don't fit together: {e.Message}. Replace the damaged one: the template with {GenitalTemplate.FileName} from the DAZ to VaM genitals UV templates, the maps with the ones that come with VaM.", e);
        }
        catch (ArgumentException e)
        {
            throw new InvalidDataException(badTemplate + e.Message.TrimEnd('.') + replaceTemplate, e);
        }
    }

    public GenitalMaskSet Masks { get; }

    public int Resolution { get; }

    /// <summary>The graft: 1 on the mesh, 0 on the gutter (the vulva opening among it).</summary>
    public float[] Island { get; }

    /// <summary>The island of each texel, −1 on the gutter.</summary>
    public int[] Islands { get; }

    /// <summary>The ring's vulva opening (gutter).</summary>
    public bool[] Opening { get; }

    public float[] Region(string name) => _regions.TryGetValue(name, out var region)
        ? region
        : throw new KeyNotFoundException($"The genitals tile has no region mask {name}; it has {string.Join(", ", RegionNames)}.");

    /// <summary>The union of the named regions, a new plane.</summary>
    public float[] Union(IEnumerable<string> names)
    {
        var union = new float[Island.Length];
        foreach (var name in names)
        {
            var region = Region(name);
            for (var i = 0; i < union.Length; i++)
                union[i] = MathF.Max(union[i], region[i]);
        }
        return union;
    }
}

/// <summary>Which file makes a layout unusable.</summary>
public enum GenitalLayoutFile
{
    Template,
    VamMaps,
}

/// <summary>The masks don't give a usable layout: the message says what is wrong with <see cref="File"/>.</summary>
public sealed class GenitalLayoutException(GenitalLayoutFile file, string message) : ArgumentException(message)
{
    public GenitalLayoutFile File { get; } = file;
}

/// <summary>
/// The torso|genitals border (T7-8). The ring lies on the torso's own layout, so a texel just inside the
/// graft meets the torso texel just outside it: no seam table is needed. Gives the hair detection its
/// links across the border and measures the colour step there.
/// </summary>
/// <remarks>Where the torso has no skin outside the graft (gutter between the legs, placeholder paint) there is no partner and that stretch is left out.</remarks>
public sealed class GenitalBorder
{
    /// <summary>How far into the torso the hair search goes, px at 4096.</summary>
    public const float TorsoReachPx = 160f;

    /// <summary>The depth of the band on each side whose colour is compared, px at 4096.</summary>
    public const float BandPx = 12f;

    /// <summary>The length of border one step is measured over, px at 4096.</summary>
    public const float StretchPx = 48f;

    private readonly int _n;
    private readonly List<(int Ring, int Torso)> _pairs = [];
    private readonly List<(int[] Ring, int[] Torso)> _stretches = [];

    private GenitalBorder(int n) => _n = n;

    /// <summary>The torso's skin outside the graft within <see cref="TorsoReachPx"/> of the ring: where its hair is looked for.</summary>
    public required float[] TorsoSearch { get; init; }

    /// <summary>The torso's skin outside the graft (0 or 1), a little wider than the search.</summary>
    public required float[] TorsoIsland { get; init; }

    /// <summary>The stretches of border with skin on both sides.</summary>
    public int Stretches => _stretches.Count;

    public static GenitalBorder Build(GenitalCleanLayout layout, PlanarImage torso)
    {
        int n = layout.Resolution, count = n * n;
        if (torso.Width != n || torso.Height != n || torso.Channels < 3)
            throw new ArgumentException($"The torso is {torso.Width}x{torso.Height} with {torso.Channels} channel(s); the genitals tile is {n}x{n} and needs a colour torso of that size.");
        var s = n / (float)GenitalMaskBuilder.ReferenceResolution;
        var inner = layout.Region(GenitalCleanLayout.Mucosa);
        var ring = new bool[count];
        for (var i = 0; i < count; i++)
            ring[i] = layout.Islands[i] >= 0 && inner[i] == 0;
        var field = DistanceTransform.Compute(ring, n, n);
        var reach = TorsoReachPx * s;
        var near = new bool[count];
        for (var i = 0; i < count; i++)
            near[i] = field.Distance[i] <= 2 * reach;
        var skin = Skin(torso, near, n, s);
        var island = new float[count];
        var search = new float[count];
        for (var i = 0; i < count; i++)
        {
            if (!near[i] || ring[i] || layout.Opening[i] || !skin[i])
                continue;
            island[i] = 1f;
            search[i] = field.Distance[i] <= reach ? 1f : 0f;
        }
        var border = new GenitalBorder(n) { TorsoIsland = island, TorsoSearch = search };

        // Pairs: ring texels on the outer edge and the torso texel straight across.
        for (var y = 1; y < n - 1; y++)
        {
            for (var x = 1; x < n - 1; x++)
            {
                var i = y * n + x;
                if (!ring[i])
                    continue;
                foreach (var d in new[] { -n, n, -1, 1 })
                {
                    if (island[i + d] > 0)
                    {
                        border._pairs.Add((i, i + d));
                        break;
                    }
                }
            }
        }

        // Stretches: the bands on both sides, cut into cells along the border.
        var band = BandPx * s;
        var outside = new bool[count];
        for (var i = 0; i < count; i++)
            outside[i] = island[i] > 0;
        var inward = DistanceTransform.Compute(outside, n, n).Distance;
        var cell = Math.Max(4, (int)MathF.Round(StretchPx * s));
        var ringCells = new SortedDictionary<int, List<int>>();
        var torsoCells = new Dictionary<int, List<int>>();
        for (var i = 0; i < count; i++)
        {
            var key = i / n / cell * n + i % n / cell;
            if (ring[i] && inward[i] <= band)
                (ringCells.TryGetValue(key, out var list) ? list : ringCells[key] = []).Add(i);
            else if (outside[i] && field.Distance[i] <= band)
                (torsoCells.TryGetValue(key, out var list) ? list : torsoCells[key] = []).Add(i);
        }
        var least = Math.Max(8, (int)(band * cell / 8));
        foreach (var (key, list) in ringCells)
        {
            if (list.Count >= least && torsoCells.TryGetValue(key, out var other) && other.Count >= least)
                border._stretches.Add((list.ToArray(), other.ToArray()));
        }
        return border;
    }

    /// <summary>Links for <see cref="PubicHairDetector"/>: <paramref name="genitals"/> and <paramref name="torso"/> are the tiles' places in its list.</summary>
    public List<PubicHairSeamLink> Links(int genitals, int torso) =>
        _pairs.Select(p => new PubicHairSeamLink(genitals, p.Ring % _n + 0.5f, p.Ring / _n + 0.5f, torso, p.Torso % _n + 0.5f, p.Torso / _n + 0.5f)).ToList();

    /// <summary>
    /// The colour step (CIE76 ΔE) of every stretch: the median L*, a* and b* of the band on each side,
    /// so thin strands of hair in a band don't count as the skin's colour.
    /// </summary>
    public double[] Steps(PlanarImage genitals, PlanarImage torso)
    {
        var steps = new double[_stretches.Count];
        for (var k = 0; k < steps.Length; k++)
        {
            var a = Median(genitals, _stretches[k].Ring);
            var b = Median(torso, _stretches[k].Torso);
            steps[k] = ColorSpace.DeltaE76(a, b);
        }
        return steps;
    }

    private static Lab Median(PlanarImage image, int[] texels)
    {
        var l = new float[texels.Length];
        var a = new float[texels.Length];
        var b = new float[texels.Length];
        for (var k = 0; k < texels.Length; k++)
        {
            var i = texels[k];
            var lab = ColorSpace.SrgbToLab(image[0][i], image[1][i], image[2][i]);
            (l[k], a[k], b[k]) = ((float)lab.L, (float)lab.A, (float)lab.B);
        }
        Array.Sort(l);
        Array.Sort(a);
        Array.Sort(b);
        return new Lab(l[l.Length / 2], a[a.Length / 2], b[b.Length / 2]);
    }

    /// <summary>
    /// Skin-coloured texels, judged on a blur so a strand of hair on skin is still skin, less flat paint
    /// (a creator's placeholder block or the gutter's fill).
    /// </summary>
    private static bool[] Skin(PlanarImage torso, bool[] near, int n, float s)
    {
        var result = new bool[n * n];
        int x0 = n, x1 = -1, y0 = n, y1 = -1;
        for (var i = 0; i < near.Length; i++)
        {
            if (!near[i])
                continue;
            x0 = Math.Min(x0, i % n);
            x1 = Math.Max(x1, i % n);
            y0 = Math.Min(y0, i / n);
            y1 = Math.Max(y1, i / n);
        }
        if (x1 < 0)
            return result;
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        var planes = new float[3][];
        var square = new float[w * h];
        for (var c = 0; c < 3; c++)
        {
            var crop = new float[w * h];
            for (var y = 0; y < h; y++)
                Array.Copy(torso[c], (y0 + y) * n + x0, crop, y * w, w);
            for (var i = 0; i < crop.Length; i++)
            {
                crop[i] = float.IsFinite(crop[i]) ? Math.Clamp(crop[i], 0f, 1f) : 0f;
                if (c == 1)
                    square[i] = crop[i] * crop[i];
            }
            planes[c] = Gaussian.Blur(crop, w, h, MathF.Max(1f, 6f * s));
        }
        square = Gaussian.Blur(square, w, h, MathF.Max(1f, 6f * s));
        for (var i = 0; i < square.Length; i++)
        {
            var lab = ColorSpace.SrgbToLab(planes[0][i], planes[1][i], planes[2][i]);
            var variance = square[i] - planes[1][i] * planes[1][i];
            result[(y0 + i / w) * n + x0 + i % w] = GenitalTileBuilder.IsTorsoSkin(lab) && variance > MinVariance;
        }
        return result;
    }

    /// <summary>Less variance than this (green, 0..1, over 6 px) is flat paint: a third of an 8-bit step.</summary>
    private const float MinVariance = 1.5e-6f;
}
