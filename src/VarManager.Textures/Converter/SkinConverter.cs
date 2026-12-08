using System.Diagnostics;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>How a conversion runs (docs/phase2/SPEC.md 15.8).</summary>
public sealed class ConversionOptions
{
    /// <summary>The smallest and largest output tile size accepted.</summary>
    public const int MinResolution = 64, MaxResolution = 8192;

    /// <summary>Output tile size in texels: default 4096, 8192 optional (SPEC 15.8 step 5).</summary>
    public int Resolution { get; init; } = 4096;

    /// <summary>The VaM tiles to build; null for every figure tile (face, torso, limbs).</summary>
    public IReadOnlyList<VamTile>? Tiles { get; init; }

    /// <summary>Pad each source map inside its own islands before sampling (SPEC 15.8 step 1). Off only to show what it prevents.</summary>
    public bool PadSource { get; init; } = true;

    /// <summary>The figure tiles of the default tile table.</summary>
    public static IReadOnlyList<VamTile> FigureTiles =>
        VamTileTable.Default.Tiles.Where(t => string.Equals(t.Mesh, VamTile.FigureMesh, StringComparison.OrdinalIgnoreCase)).ToList();

    internal void Validate()
    {
        if (Resolution is < MinResolution or > MaxResolution)
            throw new ArgumentOutOfRangeException(nameof(Resolution), Resolution, $"The output resolution must be {MinResolution} to {MaxResolution}.");
    }
}

/// <summary>
/// Which texels of one output tile found a source (SPEC 15.8 step 4). Texels with none are filled
/// by padding; more than <see cref="FlagPercent"/> of the islands flags the conversion.
/// </summary>
/// <param name="IslandTexels">Texels inside the tile's islands (with or without a source).</param>
/// <param name="NoSourceTexels">Island texels that read no source map (they are filled by padding).</param>
public sealed record TileCoverage(string Tile, int IslandTexels, int NoSourceTexels, GraftProjectionStats Projection)
{
    /// <summary>SPEC 15.8: more than this share of texels without a source flags the job.</summary>
    public const double FlagPercent = 0.01;

    public double NoSourcePercent => IslandTexels == 0 ? 0 : 100.0 * NoSourceTexels / IslandTexels;

    public bool Flagged => NoSourcePercent > FlagPercent;

    public override string ToString() => FormattableString.Invariant(
        $"{Tile}: {IslandTexels} island texels, {NoSourceTexels} without a source ({NoSourcePercent:0.0000} %){(Flagged ? " - FLAGGED, over 0.01 %" : "")}; {Projection}");
}

/// <summary>One converted VaM tile, handed to the caller as soon as it is done.</summary>
/// <param name="Image">The diffuse tile: 3 sRGB planes, 0..1, islands sampled and gutters padded.</param>
/// <param name="Map">Per texel: the source map read, or −1 (gutter, or no source).</param>
/// <param name="Graft">Per texel: the graft it was read through, or −1; indexes <paramref name="Grafts"/>.</param>
public sealed record ConvertedTile(VamTile Tile, PlanarImage Image, sbyte[] Map, sbyte[] Graft, IReadOnlyList<string> Grafts,
    IReadOnlyList<string> Maps, TileCoverage Coverage);

/// <summary>What a conversion did besides the tiles: coverage per tile and warnings for the user.</summary>
public sealed record ConversionSummary(string RouteId, int Resolution, IReadOnlyList<TileCoverage> Coverage, IReadOnlyList<string> Warnings)
{
    public bool Flagged => Coverage.Any(c => c.Flagged);
}

/// <summary>
/// The legacy skin converter's sampling stage (T11-4, docs/phase2/SPEC.md 15.7 diffuse, 15.8): pads
/// each source map inside its own islands, reads it once per output texel with bicubic filtering
/// through the route's correspondence, pads the output islands, and reports coverage.
/// </summary>
/// <remarks>
/// Never looks at image content to decide anything (texture rule 10): which map a texel reads comes
/// from the correspondence. Float32 throughout; every texel is computed on its own, so the same
/// inputs give the same output whatever the thread timing.
/// </remarks>
public static class SkinConverter
{
    /// <summary>A source map smaller than the output by more than this factor gets a warning (SPEC 15.8 step 5).</summary>
    public const double SmallSourceFactor = 1.5;

    /// <summary>Darkening of gutter texels in review sheets.</summary>
    internal const float GutterShade = 0.3f;

    /// <summary>
    /// Converts the diffuse maps in <paramref name="diffuse"/> (route map name → image; padded in
    /// place) into VaM's tiles. Each finished tile goes to <paramref name="onTile"/> and isn't kept,
    /// so only one tile's correspondence and image are in memory at a time.
    /// </summary>
    public static ConversionSummary Convert(ConverterSource source, IReadOnlyDictionary<string, PlanarImage> diffuse, ConversionOptions options,
        Action<ConvertedTile> onTile, CorrespondenceCache? cache = null, UvMapCache? uvMaps = null, Action<string>? log = null)
    {
        options.Validate();
        var tiles = options.Tiles ?? ConversionOptions.FigureTiles;
        var resolution = options.Resolution;
        var watch = Stopwatch.StartNew();

        var islands = source.Islands(cache, log);
        var images = new PlanarImage[islands.Maps.Count];
        var warnings = new List<string>();
        for (var m = 0; m < islands.Maps.Count; m++)
        {
            var name = islands.Maps[m];
            var image = diffuse.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value
                ?? throw new ArgumentException($"Route {source.RouteId} needs a diffuse image for its {name} map.", nameof(diffuse));
            if (image.Channels is not (1 or 3 or 4))
                throw new ArgumentException($"The {name} map has {image.Channels} channels; a diffuse map has 1, 3 or 4.", nameof(diffuse));
            if (Math.Max(image.Width, image.Height) * SmallSourceFactor < resolution)
                warnings.Add($"The {name} map is {image.Width}x{image.Height}, much smaller than the {resolution} output: the result is no sharper than the source. A smaller resolution is enough.");
            images[m] = image;
        }
        foreach (var extra in diffuse.Keys.Where(k => islands.IndexOf(k) < 0))
            throw new ArgumentException($"Route {source.RouteId} has no {extra} map; its maps are {string.Join(", ", islands.Maps)}.", nameof(diffuse));

        if (options.PadSource)
        {
            for (var m = 0; m < images.Length; m++)
                PadSource(images[m], islands, m);
            log?.Invoke($"convert {source.RouteId}: source maps padded inside their islands ({watch.ElapsedMilliseconds} ms)");
        }

        var coverage = new List<TileCoverage>();
        foreach (var tile in tiles)
        {
            var c = source.Correspondence(tile, resolution, cache, uvMaps, log: log);
            var converted = SampleTile(c, tile, images, islands);
            coverage.Add(converted.Coverage);
            log?.Invoke($"convert {source.RouteId} {converted.Coverage} ({watch.ElapsedMilliseconds} ms)");
            onTile(converted);
        }
        return new ConversionSummary(source.RouteId, resolution, coverage, warnings);
    }

    /// <summary>
    /// SPEC 15.8 step 1: rasterize the map's own islands at the image's size (grown by one texel),
    /// then push-pull fill everything outside them. The island texels are left as they are.
    /// </summary>
    public static void PadSource(PlanarImage image, SourceIslands islands, int map)
    {
        var mask = islands.Mask(map, image.Width, image.Height);
        PushPull.Fill(image, mask);
    }

    /// <summary>
    /// SPEC 15.8 steps 2–4 for one tile: one bicubic read per texel from the map and UV the
    /// correspondence names (the map's UDIM offset removed), then the output padding, and the count
    /// of island texels that found no source.
    /// </summary>
    public static ConvertedTile SampleTile(TileCorrespondence c, VamTile tile, IReadOnlyList<PlanarImage> images, SourceIslands islands)
    {
        var n = c.Resolution;
        // Correspondence maps → source images, by name (the tables agree, but never by position alone).
        var imageOf = new int[c.Maps.Count];
        for (var m = 0; m < c.Maps.Count; m++)
        {
            imageOf[m] = islands.IndexOf(c.Maps[m]);
            if (imageOf[m] < 0)
                throw new InvalidDataException($"The {c.RouteId} correspondence reads map {c.Maps[m]}, which the route's islands don't have.");
        }
        var output = new PlanarImage(n, n, 3);
        var map = (sbyte[])c.Map.Clone();
        var rowBad = new int[n];
        Parallel.For(0, n, y =>
        {
            Span<float> rgb = stackalloc float[3];
            for (int i = y * n, end = i + n; i < end; i++)
            {
                var m = map[i];
                if (m < 0)
                    continue;
                var u = c.U[i];
                var v = c.V[i];
                if (!float.IsFinite(u) || !float.IsFinite(v))
                {
                    // A damaged correspondence never reaches the image: the texel is padded like a gap.
                    map[i] = -1;
                    rowBad[y]++;
                    continue;
                }
                var k = imageOf[m];
                var (tu, tv) = islands.TileOffset(k);
                Bicubic.SampleUv(images[k], (double)u - tu, (double)v - tv, rgb);
                output[0][i] = Math.Clamp(rgb[0], 0f, 1f);
                output[1][i] = Math.Clamp(rgb[1], 0f, 1f);
                output[2][i] = Math.Clamp(rgb[2], 0f, 1f);
            }
        });

        var known = new bool[map.Length];
        var mapped = 0;
        for (var i = 0; i < map.Length; i++)
        {
            known[i] = map[i] >= 0;
            if (known[i])
                mapped++;
        }
        PadOutput(output, known);
        var noSource = c.UnmappedTexels + rowBad.Sum();
        var coverage = new TileCoverage(tile.Name, mapped + noSource, noSource, c.Projection);
        return new ConvertedTile(tile, output, map, c.Graft, c.Grafts, c.Maps, coverage);
    }

    /// <summary>
    /// SPEC 15.8 step 3: edge padding (4.2) grows the islands into the gutter by 8 texels at 4096;
    /// the rest of the gutter is push-pull filled, so mip levels don't darken island edges either.
    /// Texels without a source inside an island are filled the same way. Known texels are kept.
    /// </summary>
    public static void PadOutput(PlanarImage image, bool[] known)
    {
        var radius = EdgePadding.RadiusFor(image.Width);
        var island = new int[known.Length];
        for (var i = 0; i < island.Length; i++)
            island[i] = known[i] ? 0 : -1;
        EdgePadding.Apply(image, island, radius);
        // The rings reach exactly the texels within the radius (8-connected steps through the gutter).
        PushPull.Fill(image, TriangleRaster.Dilate(known, image.Width, image.Height, radius));
    }

    /// <summary>A copy of <paramref name="image"/> with gutter texels (map −1) darkened, for review sheets.</summary>
    public static PlanarImage ShadeGutter(PlanarImage image, sbyte[] map)
    {
        var shaded = image.Clone();
        foreach (var plane in shaded.Planes)
        {
            for (var i = 0; i < plane.Length; i++)
            {
                if (map[i] < 0)
                    plane[i] *= GutterShade;
            }
        }
        return shaded;
    }
}
