using System.Diagnostics;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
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

    /// <summary>
    /// Turn normal maps into the target's tangent frames (SPEC 15.7). Off only for a control that
    /// shows the lighting flips it prevents.
    /// </summary>
    public bool RotateNormals { get; init; } = true;

    /// <summary>
    /// The source normal maps' convention. DAZ skins come either way, so this is a parameter; it
    /// defaults to VaM's (<see cref="NormalDefaults.VaM"/>, green = −V) like every other normal input.
    /// </summary>
    public NormalConvention SourceNormalConvention { get; init; } = NormalDefaults.VaM;

    /// <summary>The written normal maps' convention: VaM's (<see cref="NormalDefaults.VaM"/>, SPEC O5).</summary>
    public NormalConvention OutputNormalConvention { get; init; } = NormalDefaults.VaM;

    /// <summary>The bump height in mm that a full 0 → 1 step of a bump map stands for (SPEC 15.7 strength).</summary>
    public float BumpStrengthMm { get; init; } = MapSampler.DefaultBumpStrengthMm;

    /// <summary>
    /// The fingernail fix (T11-7, SPEC 15.9): the target's nail islands read the source's fingertip
    /// nail area instead of what the route's correspondence gives them. Null (the default) leaves
    /// them as converted; the G9 route needs it.
    /// </summary>
    public NailFixOptions? NailFix { get; init; }

    /// <summary>Stops the conversion between steps (T9-4); never changes a finished result.</summary>
    public CancellationToken Cancellation { get; init; }

    /// <summary>The figure tiles of the default tile table.</summary>
    public static IReadOnlyList<VamTile> FigureTiles =>
        VamTileTable.Default.Tiles.Where(t => string.Equals(t.Mesh, VamTile.FigureMesh, StringComparison.OrdinalIgnoreCase)).ToList();

    internal void Validate()
    {
        if (Resolution is < MinResolution or > MaxResolution)
            throw new ArgumentOutOfRangeException(nameof(Resolution), Resolution, $"The output resolution must be {MinResolution} to {MaxResolution}.");
        if (!float.IsFinite(BumpStrengthMm) || BumpStrengthMm <= 0 || BumpStrengthMm > MapSampler.MaxBumpStrengthMm)
            throw new ArgumentOutOfRangeException(nameof(BumpStrengthMm), BumpStrengthMm, $"The bump strength must be above 0 and at most {MapSampler.MaxBumpStrengthMm} mm.");
        if (!Enum.IsDefined(SourceNormalConvention) || !Enum.IsDefined(OutputNormalConvention))
            throw new ArgumentOutOfRangeException(nameof(SourceNormalConvention), "Unknown normal map convention.");
        NailFix?.Validate();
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
    IReadOnlyList<string> Maps, TileCoverage Coverage)
{
    /// <summary>
    /// The tile's other maps, converted through the same correspondence (SPEC 15.7): specular,
    /// gloss and roughness as sampled; <see cref="MapType.Normal"/> the normal map (from the skin's
    /// normal maps, its bump maps, or both added as slopes), encoded and padded.
    /// </summary>
    public IReadOnlyDictionary<MapType, PlanarImage> Layers { get; init; } = new Dictionary<MapType, PlanarImage>();

    /// <summary>How the normal maps were turned, when the skin has any.</summary>
    public FrameTransformStats? Frames { get; init; }

    /// <summary>
    /// The correspondence the tile was sampled through (only referenced, not copied): where each texel
    /// read its source map. T11-15 uses it to find where a lip map's rectangle lands. Null on a tile
    /// made otherwise.
    /// </summary>
    public TileCorrespondence? Correspondence { get; init; }

    /// <summary>Per map of <see cref="Maps"/>: the UDIM tile offset taken off its UVs before sampling its image.</summary>
    public IReadOnlyList<(int U, int V)>? SourceOffsets { get; init; }

    /// <summary>
    /// Where texel <paramref name="i"/> read its source image, in pixels of an image of
    /// <paramref name="width"/> × <paramref name="height"/> (x right, y down, pixel centres at +0.5);
    /// false where the texel reads no map or the tile has no <see cref="Correspondence"/>.
    /// </summary>
    public bool TrySourcePixel(int i, int width, int height, out double x, out double y)
    {
        x = y = double.NaN;
        if (Correspondence is not { } c || Map[i] < 0)
            return false;
        double u = c.U[i], v = c.V[i];
        if (!double.IsFinite(u) || !double.IsFinite(v))
            return false;
        var (tu, tv) = SourceOffsets is { } offsets ? offsets[Map[i]] : (0, 0);
        x = (u - tu) * width;
        y = (1 - (v - tv)) * height;
        return true;
    }
}

/// <summary>What a conversion did besides the tiles: coverage per tile and warnings for the user.</summary>
public sealed record ConversionSummary(string RouteId, int Resolution, IReadOnlyList<TileCoverage> Coverage, IReadOnlyList<string> Warnings)
{
    public bool Flagged => Coverage.Any(c => c.Flagged);

    /// <summary>What the fingernail fix did, per nail island; empty when it was off or no tile has nails.</summary>
    public IReadOnlyList<NailReport> Nails { get; init; } = [];

    /// <summary>
    /// The tiles left out because they read a source map the skin has no diffuse image for (T11-10: a
    /// skin with only some maps, a face only, say, converts the tiles it can), with the maps they lack.
    /// </summary>
    public IReadOnlyList<SkippedTile> Skipped { get; init; } = [];
}

/// <summary>A tile a conversion left out, and the source maps it would read that the skin has no diffuse image for.</summary>
public sealed record SkippedTile(string Tile, IReadOnlyList<string> MissingMaps)
{
    public override string ToString() => $"{Tile}: not converted, no diffuse image for {string.Join(", ", MissingMaps)}";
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
        Action<ConvertedTile> onTile, CorrespondenceCache? cache = null, UvMapCache? uvMaps = null, Action<string>? log = null) =>
        Convert(source, new SkinMaps(diffuse), options, onTile, cache, uvMaps, log);

    /// <summary>
    /// Converts every map of <paramref name="skin"/> (images padded in place) into VaM's tiles: the
    /// diffuse as <see cref="ConvertedTile.Image"/>, the other types in <see cref="ConvertedTile.Layers"/>,
    /// all through one correspondence per tile (SPEC 15.7, texture rule 6). Each finished tile goes
    /// to <paramref name="onTile"/> and isn't kept.
    /// </summary>
    public static ConversionSummary Convert(ConverterSource source, SkinMaps skin, ConversionOptions options,
        Action<ConvertedTile> onTile, CorrespondenceCache? cache = null, UvMapCache? uvMaps = null, Action<string>? log = null)
    {
        options.Validate();
        var tiles = options.Tiles ?? ConversionOptions.FigureTiles;
        var resolution = options.Resolution;
        var watch = Stopwatch.StartNew();

        var islands = source.Islands(cache, log);
        var warnings = new List<string>();
        foreach (var type in skin.Types)
        {
            foreach (var extra in skin.Of(type).Keys.Where(k => islands.IndexOf(k) < 0))
                throw new ArgumentException($"Route {source.RouteId} has no {extra} map; its maps are {string.Join(", ", islands.Maps)}.", nameof(skin));
        }
        var diffuse = skin.Of(MapType.Diffuse);
        // A map without a diffuse image stays null (T11-10): the tiles that read it are left out.
        var images = new PlanarImage[islands.Maps.Count];
        for (var m = 0; m < islands.Maps.Count; m++)
        {
            var name = islands.Maps[m];
            var image = diffuse.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
            if (image is null)
                continue;
            if (image.Channels is not (1 or 3 or 4))
                throw new ArgumentException($"The {name} map has {image.Channels} channels; a diffuse map has 1, 3 or 4.", nameof(skin));
            if (Math.Max(image.Width, image.Height) * SmallSourceFactor < resolution)
                warnings.Add($"The {name} map is {image.Width}x{image.Height}, much smaller than the {resolution} output: the result is no sharper than the source. A smaller resolution is enough.");
            images[m] = image;
        }
        if (images.All(i => i is null))
            throw new ArgumentException($"Route {source.RouteId} needs a diffuse image for at least one of its maps ({string.Join(", ", islands.Maps)}).", nameof(skin));
        var skipped = new List<SkippedTile>();
        // What the tile table says each tile reads (its figure groups' maps); the correspondence confirms it below.
        var (convertible, leftOut) = TilesFor(source.Tiles, islands.Maps.Where((_, k) => images[k] is not null), tiles);
        tiles = convertible;
        skipped.AddRange(leftOut);

        // The other types, indexed like the islands' maps (null: none of that type for that map).
        var others = new Dictionary<MapType, PlanarImage?[]>();
        foreach (var type in skin.Types.Where(t => t != MapType.Diffuse))
        {
            var byMap = new PlanarImage?[islands.Maps.Count];
            foreach (var (name, image) in skin.Of(type))
            {
                var ok = type == MapType.Normal ? image.Channels is 3 or 4 : image.Channels is 1 or 3 or 4;
                if (!ok)
                    throw new ArgumentException($"The {name} {SkinMaps.Name(type)} map has {image.Channels} channels; it needs {(type == MapType.Normal ? "3 or 4" : "1, 3 or 4")}.", nameof(skin));
                byMap[islands.IndexOf(name)] = image;
            }
            var missing = islands.Maps.Where((_, k) => byMap[k] is null && images[k] is not null).ToList();
            if (missing.Count > 0)
            {
                if (SkinMaps.IsScalar(type))
                    throw new ArgumentException($"A {SkinMaps.Name(type)} map is given for some maps but not for {string.Join(", ", missing)}; give one for every map of the route, or none.", nameof(skin));
                warnings.Add($"No {SkinMaps.Name(type)} map for {string.Join(", ", missing)}: read as flat there.");
            }
            others[type] = byMap;
        }

        // The fingernail fix (T11-7) is planned before the source padding: the source's fingertip
        // nail area lies outside the route's source islands (it is where the source figure's own
        // skin is, not the target's), so padding would paint over what the nails must read.
        var cancel = options.Cancellation;
        cancel.ThrowIfCancellationRequested();
        VamTile? nailTile = null;
        TileCorrespondence? nailCorrespondence = null;
        NailPlan? nailPlan = null;
        List<SourcePatch>? nailArea = null;
        if (options.NailFix is { } fix
            && tiles.FirstOrDefault(t => t.MaterialGroups.Contains(fix.NailSurface, StringComparer.OrdinalIgnoreCase)) is { } withNails)
        {
            nailCorrespondence = source.Correspondence(withNails, resolution, cache, uvMaps, log: log);
            if (Lacking(nailCorrespondence, islands, images) is { Count: > 0 } lacking)
            {
                // The tile reads a map the skin hasn't got: it is left out, and with it the nail fix.
                skipped.Add(new SkippedTile(withNails.Name, lacking));
                tiles = tiles.Where(t => t != withNails).ToList();
                nailCorrespondence = null;
            }
            else
            {
                nailTile = withNails;
                var target = uvMaps?.GetOrBuild(source.Target, withNails, resolution)
                    ?? UvTileMapBuilder.Build(source.Target.Geometry, source.Target.UvSet, withNails, resolution);
                nailPlan = NailFix.Plan(nailCorrespondence, target, fix, cancel);
                nailArea = SourcePatch.Save(nailPlan, islands, images, others);
                foreach (var report in nailPlan.Reports)
                    log?.Invoke($"convert {source.RouteId} nail fix: {report}");
            }
        }

        if (options.PadSource)
        {
            for (var m = 0; m < images.Length; m++)
            {
                cancel.ThrowIfCancellationRequested();
                if (images[m] is not null)
                    PadSource(images[m], islands, m);
            }
            foreach (var byMap in others.Values)
            {
                for (var m = 0; m < byMap.Length; m++)
                {
                    cancel.ThrowIfCancellationRequested();
                    if (byMap[m] is { } image && images[m] is not null)
                        PadSource(image, islands, m);
                }
            }
            log?.Invoke($"convert {source.RouteId}: source maps padded inside their islands ({watch.ElapsedMilliseconds} ms)");
        }

        var coverage = new List<TileCoverage>();
        foreach (var tile in tiles)
        {
            cancel.ThrowIfCancellationRequested();
            var c = tile == nailTile ? nailCorrespondence! : source.Correspondence(tile, resolution, cache, uvMaps, log: log);
            if (Lacking(c, islands, images) is { Count: > 0 } lacking)
            {
                // The tile table said it could; a graft (or a UDIM tile) reads a map the skin hasn't got.
                skipped.Add(new SkippedTile(tile.Name, lacking));
                continue;
            }
            var converted = SampleTile(c, tile, images, islands);
            if (others.Count > 0)
                converted = SampleOthers(source, c, converted, others, islands, options, uvMaps);
            if (tile == nailTile && nailPlan!.FilledTexels > 0)
            {
                cancel.ThrowIfCancellationRequested();
                converted = ApplyNails(source, converted, nailPlan, nailArea!, images, others, islands, options, uvMaps);
                log?.Invoke($"convert {source.RouteId} {tile.Name}: nail fix filled {nailPlan.FilledTexels} texels ({watch.ElapsedMilliseconds} ms)");
            }
            coverage.Add(converted.Coverage);
            log?.Invoke($"convert {source.RouteId} {converted.Coverage} ({watch.ElapsedMilliseconds} ms)");
            onTile(converted);
        }
        if (coverage.Count == 0)
            throw new ArgumentException($"No tile could be converted: {string.Join("; ", skipped)}.", nameof(skin));
        return new ConversionSummary(source.RouteId, resolution, coverage, warnings) { Nails = nailPlan?.Reports ?? [], Skipped = skipped };
    }

    /// <summary>The source maps a VaM tile's material groups read on a route, by its tile table.</summary>
    public static IReadOnlyList<string> MapsOf(TileTable table, VamTile tile) =>
        tile.MaterialGroups.Select(table.MapForFigureGroup).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>
    /// The tiles of <paramref name="tiles"/> the tile table lets a skin with diffuse images for
    /// <paramref name="maps"/> convert (T11-10), and the others with the maps they lack. The converter
    /// confirms it from the correspondence, which can leave out a tile more (a graft reading another map).
    /// </summary>
    public static (IReadOnlyList<VamTile> Converted, IReadOnlyList<SkippedTile> Skipped) TilesFor(TileTable table, IEnumerable<string> maps, IReadOnlyList<VamTile> tiles)
    {
        var have = new HashSet<string>(maps, StringComparer.OrdinalIgnoreCase);
        var skipped = new List<SkippedTile>();
        var converted = new List<VamTile>();
        foreach (var tile in tiles)
        {
            var lacking = MapsOf(table, tile).Where(m => !have.Contains(m)).ToList();
            if (lacking.Count > 0)
                skipped.Add(new SkippedTile(tile.Name, lacking));
            else
                converted.Add(tile);
        }
        return (converted, skipped);
    }

    /// <summary>The source maps a correspondence reads that have no diffuse image.</summary>
    private static List<string> Lacking(TileCorrespondence c, SourceIslands islands, PlanarImage[] images)
    {
        var used = new bool[c.Maps.Count];
        foreach (var m in c.Map)
        {
            if (m >= 0)
                used[m] = true;
        }
        return c.Maps.Where((name, k) => used[k] && islands.IndexOf(name) is var i && (i < 0 || images[i] is null)).ToList();
    }

    /// <summary>
    /// The fingernail fix on a converted tile: every map is read again at the nail texels through
    /// the plan's correspondence, from the source as it was before padding (the fingertip nail
    /// area), then the gutter round the nails is padded again. Every other texel stays bit-identical.
    /// </summary>
    private static ConvertedTile ApplyNails(ConverterSource source, ConvertedTile converted, NailPlan plan, List<SourcePatch> nailArea,
        PlanarImage[] images, Dictionary<MapType, PlanarImage?[]> others, SourceIslands islands, ConversionOptions options, UvMapCache? uvMaps)
    {
        ConvertedTile nails;
        var padded = SourcePatch.Swap(nailArea);
        try
        {
            nails = SampleTile(plan.Correspondence, converted.Tile, images, islands);
            if (others.Count > 0)
                nails = SampleOthers(source, plan.Correspondence, nails, others, islands, options, uvMaps);
        }
        finally
        {
            SourcePatch.Swap(padded);
        }

        // Every map smoothed alike (texture rule 6); the normal map as slopes.
        var sigma = options.NailFix!.SmoothingAt(converted.Image.Width);
        NailFix.Smooth(nails.Image, plan, sigma);
        PlanarImage? nailSlopes = null;
        foreach (var (type, layer) in nails.Layers)
        {
            if (type == MapType.Normal)
            {
                nailSlopes = NormalSlopes.Decode(layer, options.OutputNormalConvention);
                NailFix.Smooth(nailSlopes, plan, sigma);
            }
            else
            {
                NailFix.Smooth(layer, plan, sigma);
            }
        }

        var map = (sbyte[])converted.Map.Clone();
        var known = new bool[map.Length];
        for (var i = 0; i < map.Length; i++)
        {
            if (plan.Nails[i])
                map[i] = plan.Correspondence.Map[i];
            known[i] = map[i] >= 0;
        }
        Merge(converted.Image, nails.Image, plan.Nails, known);
        foreach (var (type, layer) in converted.Layers)
        {
            if (type != MapType.Normal)
            {
                Merge(layer, nails.Layers[type], plan.Nails, known);
                continue;
            }
            // The normal map is padded as slopes, as SampleOthers pads it, then encoded again; only
            // the nails and the gutter padded again round them are written back.
            var slopes = NormalSlopes.Decode(layer, options.OutputNormalConvention);
            CopyNails(slopes, nailSlopes!, plan.Nails);
            var written = NailFix.RepadAround(slopes, known, plan.Nails);
            var encoded = NormalSlopes.Encode(slopes, options.OutputNormalConvention);
            for (var ch = 0; ch < layer.Channels; ch++)
            {
                for (var i = 0; i < written.Length; i++)
                {
                    if (written[i] || plan.Nails[i])
                        layer[ch][i] = encoded[ch][i];
                }
            }
        }
        return converted with { Map = map };

        static void CopyNails(PlanarImage into, PlanarImage from, bool[] nails)
        {
            for (var ch = 0; ch < into.Channels; ch++)
            {
                float[] to = into[ch], src = from[ch];
                for (var i = 0; i < nails.Length; i++)
                {
                    if (nails[i])
                        to[i] = src[i];
                }
            }
        }

        static void Merge(PlanarImage into, PlanarImage from, bool[] nails, bool[] known)
        {
            CopyNails(into, from, nails);
            NailFix.RepadAround(into, known, nails);
        }
    }

    /// <summary>
    /// A rectangle of a source image kept aside: the nail fix saves the fingertip nail area of every
    /// map before the source padding and swaps it in only while the nails are read.
    /// </summary>
    private sealed class SourcePatch(PlanarImage image, int x, int y, PlanarImage pixels)
    {
        /// <summary>Margin round the area the nails read: the bicubic footprint plus a texel.</summary>
        private const int Margin = 3;

        private readonly PlanarImage _image = image;
        private readonly int _x = x, _y = y;
        private readonly PlanarImage _pixels = pixels;

        /// <summary>The source area each filled nail reads, of every image of its map (all types).</summary>
        public static List<SourcePatch> Save(NailPlan plan, SourceIslands islands, PlanarImage[] images, Dictionary<MapType, PlanarImage?[]> others)
        {
            var patches = new List<SourcePatch>();
            var imageOf = MapSampler.ImageIndices(plan.Correspondence, islands);
            var maps = plan.Correspondence.Maps;
            foreach (var report in plan.Reports.Where(r => r.Map is not null))
            {
                var m = Enumerable.Range(0, maps.Count).First(j => string.Equals(maps[j], report.Map, StringComparison.OrdinalIgnoreCase));
                var k = imageOf[m];
                var (tu, tv) = islands.TileOffset(k);
                foreach (var image in others.Values.Select(byMap => byMap[k]).Prepend(images[k]))
                {
                    if (image is null)
                        continue;
                    var b = report.SourceBox;
                    var x0 = Math.Clamp((int)Math.Floor((b.U0 - tu) * image.Width - 0.5) - Margin, 0, image.Width - 1);
                    var x1 = Math.Clamp((int)Math.Ceiling((b.U1 - tu) * image.Width - 0.5) + Margin, 0, image.Width - 1);
                    var y0 = Math.Clamp((int)Math.Floor((1 - (b.V1 - tv)) * image.Height - 0.5) - Margin, 0, image.Height - 1);
                    var y1 = Math.Clamp((int)Math.Ceiling((1 - (b.V0 - tv)) * image.Height - 0.5) + Margin, 0, image.Height - 1);
                    patches.Add(new SourcePatch(image, x0, y0, SheetImages.Crop(image, x0, y0, x1 - x0 + 1, y1 - y0 + 1)));
                }
            }
            return patches;
        }

        /// <summary>Writes each patch into its image; returns what was there, in reverse order, so swapping that back undoes it exactly.</summary>
        public static List<SourcePatch> Swap(List<SourcePatch> patches)
        {
            var previous = new List<SourcePatch>(patches.Count);
            foreach (var p in patches)
            {
                previous.Add(new SourcePatch(p._image, p._x, p._y, SheetImages.Crop(p._image, p._x, p._y, p._pixels.Width, p._pixels.Height)));
                for (var ch = 0; ch < p._image.Channels; ch++)
                {
                    for (var row = 0; row < p._pixels.Height; row++)
                        Array.Copy(p._pixels[ch], row * p._pixels.Width, p._image[ch], (p._y + row) * p._image.Width + p._x, p._pixels.Width);
                }
            }
            previous.Reverse();
            return previous;
        }
    }

    /// <summary>
    /// The tile's other maps through the same correspondence, on the texels the diffuse read, each
    /// padded like the diffuse. Normal and bump maps make one normal map, their slopes added.
    /// </summary>
    private static ConvertedTile SampleOthers(ConverterSource source, TileCorrespondence c, ConvertedTile tile,
        Dictionary<MapType, PlanarImage?[]> others, SourceIslands islands, ConversionOptions options, UvMapCache? uvMaps)
    {
        var layers = new Dictionary<MapType, PlanarImage>();
        foreach (var (type, images) in others.Where(kv => SkinMaps.IsScalar(kv.Key)).OrderBy(kv => kv.Key))
            layers[type] = MapSampler.SampleScalar(c, tile.Map, images, islands);

        FrameTransformStats? frames = null;
        var normals = others.GetValueOrDefault(MapType.Normal);
        var bumps = others.GetValueOrDefault(MapType.Bump);
        if (normals is not null || bumps is not null)
        {
            var n = c.Resolution;
            var slopes = new PlanarImage(n, n, 2);
            // The tile's own UV maps: exact tangent frames for both the turn and the bump slopes.
            var target = uvMaps?.GetOrBuild(source.Target, tile.Tile, n)
                ?? UvTileMapBuilder.Build(source.Target.Geometry, source.Target.UvSet, tile.Tile, n);
            if (normals is not null)
            {
                var transform = options.RotateNormals ? FrameTransform.FromCorrespondence(c, tile.Map, target, MapSampler.SeamJumps(c, islands, normals)) : FrameTransform.Identity(n);
                frames = transform.Stats;
                MapSampler.AddNormalSlopes(c, tile.Map, normals, islands, transform, options.SourceNormalConvention, slopes);
            }
            if (bumps is not null)
                MapSampler.AddBumpSlopes(c, tile.Map, bumps, islands, target, options.BumpStrengthMm, slopes);
            var known = new bool[tile.Map.Length];
            for (var i = 0; i < known.Length; i++)
                known[i] = tile.Map[i] >= 0;
            PadOutput(slopes, known);
            layers[MapType.Normal] = NormalSlopes.Encode(slopes, options.OutputNormalConvention);
        }
        return tile with { Layers = layers, Frames = frames };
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
        var imageOf = MapSampler.ImageIndices(c, islands);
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
        return new ConvertedTile(tile, output, map, c.Graft, c.Grafts, c.Maps, coverage)
        {
            Correspondence = c,
            SourceOffsets = imageOf.Select(islands.TileOffset).ToArray(),
        };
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
