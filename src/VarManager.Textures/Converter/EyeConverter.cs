using System.Globalization;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>What fills the sclera half of an eye map when the sclera isn't converted (T11-11).</summary>
public enum ScleraFill
{
    /// <summary>A plain neutral sclera colour (<see cref="EyeOptions.ScleraColor"/>), padded like any island.</summary>
    Neutral,

    /// <summary>Transparent: the image gets an alpha channel, opaque only on the iris half and its padding.</summary>
    Transparent,
}

/// <summary>How an eye map converts (T11-11).</summary>
public sealed class EyeOptions
{
    /// <summary>The eye map's default size: VaM's own eye textures are 2048 px.</summary>
    public const int DefaultResolution = 2048;

    /// <summary>The neutral sclera colour's default, sRGB #D9D2CC: a plain, slightly warm white, no veins.</summary>
    public const string DefaultScleraColor = "#D9D2CC";

    /// <summary>Output size in texels: 2048 by default, 4096 optional (any size the converter takes).</summary>
    public int Resolution { get; init; } = DefaultResolution;

    /// <summary>Convert the sclera half too (default); false keeps the iris half only (C2 "convert sclera").</summary>
    public bool ConvertSclera { get; init; } = true;

    /// <summary>What the sclera half is when it isn't converted.</summary>
    public ScleraFill ScleraFill { get; init; } = ScleraFill.Neutral;

    /// <summary>The neutral sclera colour (sRGB, 0..1) for <see cref="ScleraFill.Neutral"/>.</summary>
    public (float R, float G, float B) ScleraColor { get; init; } = UvWire.ParseColor(DefaultScleraColor)!.Value;

    /// <summary>Pad each source image inside its own islands before sampling (SPEC 15.8 step 1).</summary>
    public bool PadSource { get; init; } = true;

    public CancellationToken Cancellation { get; init; }

    internal void Validate()
    {
        if (Resolution is < ConversionOptions.MinResolution or > ConversionOptions.MaxResolution)
            throw new ArgumentOutOfRangeException(nameof(Resolution), Resolution, $"The eye map size must be {ConversionOptions.MinResolution} to {ConversionOptions.MaxResolution}.");
        if (!Enum.IsDefined(ScleraFill))
            throw new ArgumentOutOfRangeException(nameof(ScleraFill), ScleraFill, "Unknown sclera fill.");
        foreach (var c in new[] { ScleraColor.R, ScleraColor.G, ScleraColor.B })
        {
            if (!float.IsFinite(c) || c is < 0 or > 1)
                throw new ArgumentOutOfRangeException(nameof(ScleraColor), "The sclera colour's channels are 0 to 1.");
        }
    }

    /// <summary>"neutral" or "transparent".</summary>
    public static string Name(ScleraFill fill) => fill.ToString().ToLowerInvariant();
}

/// <summary>A converted eye map.</summary>
/// <param name="Image">3 sRGB planes, 0..1 (4 with alpha when the sclera half is transparent), islands sampled and gutters padded.</param>
/// <param name="Map">Per texel: the source map read (indexes <paramref name="Maps"/>), or −1 (gutter, no source, or a half that isn't converted).</param>
/// <param name="Notes">What the user should know: a skin map the eye socket reads that wasn't given, the sclera half not converted.</param>
public sealed record ConvertedEyes(VamTile Tile, PlanarImage Image, sbyte[] Map, IReadOnlyList<string> Maps, TileCoverage Coverage, IReadOnlyList<string> Notes);

/// <summary>
/// Converts an eye map into VaM's eye layout (T11-11, docs/phase2/CONVERT-EXTRAS-AND-SKIN-BUILDER.md
/// section 2): the same converter as the skin (hop A, and hop B on G8.1 and G9, SPEC 15.4), with the
/// route's eye table (<c>tile-tables.json</c>, <see cref="EyeSurfaces"/>) and VaM's eye map as the
/// target (<see cref="VamTileTable.Eyes"/>: G2F's base eye layout, iris discs in the bottom half,
/// sclera discs in the top half).
/// </summary>
/// <remarks>
/// Which source image each surface reads comes from the table, never from the image (texture rules
/// 7 and 10). G2F's lacrimals read the eye socket, which G3, G8, G8.1 and G9 skins paint on their
/// head or face map: given that map they read it, otherwise they are filled from round them like
/// texels without a source. Float32 throughout; every texel is computed on its own, so the same
/// inputs give the same output.
/// </remarks>
public static class EyeConverter
{
    /// <summary>
    /// Converts <paramref name="eyes"/> (the source's eye map) on <paramref name="source"/>'s route.
    /// <paramref name="skin"/> holds the skin's diffuse maps by route map name (only the eye socket's
    /// map is read; none is needed). Neither image is changed.
    /// </summary>
    public static ConvertedEyes Convert(ConverterSource source, PlanarImage eyes, IReadOnlyDictionary<string, PlanarImage>? skin, EyeOptions options,
        CorrespondenceCache? cache = null, UvMapCache? uvMaps = null, Action<string>? log = null)
    {
        options.Validate();
        if (eyes.Channels is not (1 or 3 or 4))
            throw new ArgumentException($"The eye map has {eyes.Channels} channels; an eye map has 1, 3 or 4.", nameof(eyes));
        var surfaces = source.EyeSurfaces ?? throw new InvalidDataException($"Route {source.RouteId}'s tile table has no eye section (tile-tables.json).");
        var tile = VamTileTable.Default.Eyes ?? throw new InvalidDataException("vam-tiles.json has no eye tile.");
        var resolution = options.Resolution;
        var cancel = options.Cancellation;
        var notes = new List<string>();
        if (Math.Max(eyes.Width, eyes.Height) * SkinConverter.SmallSourceFactor < resolution)
            notes.Add($"The eye map is {eyes.Width}x{eyes.Height}, much smaller than the {resolution} output: the result is no sharper than the source.");

        var eyeSource = source.ForEyes();
        var islands = eyeSource.Islands(cache, log);
        // One copy per map: padding works in place and each map pads outside its own islands.
        var images = new PlanarImage?[islands.Maps.Count];
        for (var m = 0; m < images.Length; m++)
        {
            var name = islands.Maps[m];
            if (surfaces.ReadsEyeImage(name))
                images[m] = eyes.Clone();
            else if (skin?.FirstOrDefault(kv => string.Equals(kv.Key, name, StringComparison.OrdinalIgnoreCase)).Value is { } image)
                images[m] = image.Clone();
        }
        cancel.ThrowIfCancellationRequested();
        if (options.PadSource)
        {
            for (var m = 0; m < images.Length; m++)
            {
                cancel.ThrowIfCancellationRequested();
                if (images[m] is { } image)
                    SkinConverter.PadSource(image, islands, m);
            }
        }

        cancel.ThrowIfCancellationRequested();
        var c = eyeSource.Correspondence(tile, resolution, cache, uvMaps, log: log);
        var target = uvMaps?.GetOrBuild(source.Target, tile, resolution)
            ?? UvTileMapBuilder.Build(source.Target.Geometry, source.Target.UvSet, tile, resolution);
        var iris = IrisTexels(target);

        // Texels that read a skin map the caller didn't give (the eye socket) have no source; they are
        // filled from round them and named in a note, not counted against the coverage (the flag is
        // for texels the conversion couldn't place). With the sclera off, the texels outside the iris
        // half aren't read at all.
        var map = (sbyte[])c.Map.Clone();
        var imageOf = MapSampler.ImageIndices(c, islands);
        var lacking = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < map.Length; i++)
        {
            if (map[i] < 0)
                continue;
            if (!options.ConvertSclera && !iris[i])
            {
                map[i] = -1;
                continue;
            }
            if (images[imageOf[map[i]]] is null)
            {
                lacking.Add(c.Maps[map[i]]);
                map[i] = -1;
            }
        }
        foreach (var name in lacking)
            notes.Add($"No {name} image: the eye map's {string.Join(" and ", SurfacesReading(surfaces, name))} texels, which read the source's eye socket on its {name} map, are filled from round them.");
        var read = new TileCorrespondence(c.RouteId, c.Tile, resolution, c.Maps, map, c.U, c.V, c.Grafts, c.Graft,
            c.UnmappedTexels, c.Projection, c.Jacobian);
        cancel.ThrowIfCancellationRequested();
        var converted = SkinConverter.SampleTile(read, tile, images!, islands);
        var output = converted.Image;
        if (!options.ConvertSclera)
        {
            output = FillSclera(output, converted.Map, iris, target, options);
            notes.Add(options.ScleraFill == ScleraFill.Neutral
                ? string.Create(CultureInfo.InvariantCulture, $"The sclera isn't converted: the iris half only, the sclera half a plain neutral sclera ({Hex(options.ScleraColor)}).")
                : "The sclera isn't converted: the iris half only, the rest transparent.");
        }
        log?.Invoke($"convert {source.RouteId} {converted.Coverage}");
        return new ConvertedEyes(tile, output, converted.Map, converted.Maps, converted.Coverage, notes);
    }

    /// <summary>Per texel: inside an island of the iris half (<see cref="VamTileTable.IrisGroups"/>).</summary>
    public static bool[] IrisTexels(UvTileMaps target)
    {
        var groups = VamTileTable.Default.IrisGroups;
        var isIris = target.SurfaceNames.Select(n => groups.Contains(n, StringComparer.OrdinalIgnoreCase)).ToArray();
        var result = new bool[target.TexelCount];
        for (var i = 0; i < result.Length; i++)
            result[i] = target.Triangle[i] >= 0 && isIris[target.Surface[i]];
        return result;
    }

    /// <summary>
    /// The sclera half when it isn't converted: the island texels outside the iris half a neutral
    /// sclera (then the gutter padded again, texture rule 4), or transparent: an alpha channel opaque
    /// on the iris half and the gutter padding round it.
    /// </summary>
    private static PlanarImage FillSclera(PlanarImage image, sbyte[] map, bool[] iris, UvTileMaps target, EyeOptions options)
    {
        var n = image.PixelCount;
        if (options.ScleraFill == ScleraFill.Neutral)
        {
            var known = new bool[n];
            Span<float> color = [options.ScleraColor.R, options.ScleraColor.G, options.ScleraColor.B];
            for (var i = 0; i < n; i++)
            {
                if (iris[i])
                {
                    known[i] = map[i] >= 0;
                    continue;
                }
                if (target.Triangle[i] < 0)
                    continue;
                known[i] = true;
                for (var ch = 0; ch < 3; ch++)
                    image[ch][i] = color[ch];
            }
            SkinConverter.PadOutput(image, known);
            return image;
        }
        var alpha = TriangleRaster.Dilate(iris, image.Width, image.Height, EdgePadding.RadiusFor(image.Width));
        var withAlpha = new PlanarImage(image.Width, image.Height, 4);
        for (var ch = 0; ch < 3; ch++)
            Array.Copy(image[ch], withAlpha[ch], n);
        for (var i = 0; i < n; i++)
            withAlpha[3][i] = alpha[i] ? 1f : 0f;
        return withAlpha;
    }

    /// <summary>The target surfaces that read <paramref name="map"/> (for notes): the eye table's groups of that map.</summary>
    private static IEnumerable<string> SurfacesReading(EyeSurfaces surfaces, string map)
    {
        var groups = surfaces.Table.Maps.Where(m => string.Equals(m.Map, map, StringComparison.OrdinalIgnoreCase)).SelectMany(m => m.FigureGroups).ToList();
        // On a UDIM route (G8.1) the table names tiles, not groups: the surface is the eye socket.
        return groups.Count > 0 ? groups.Select(Words) : ["eye socket"];

        // "EyeSocket" -> "eye socket".
        static string Words(string group) => string.Concat(group.Select((ch, k) => k > 0 && char.IsUpper(ch) ? " " + char.ToLowerInvariant(ch) : char.ToLowerInvariant(ch).ToString()));
    }

    private static string Hex((float R, float G, float B) c) =>
        $"#{ImageIO.Quantize8(c.R):X2}{ImageIO.Quantize8(c.G):X2}{ImageIO.Quantize8(c.B):X2}";

    /// <summary>
    /// The review picture: the converted eye map with VaM's eye wireframe over it (the target layout's
    /// polygon edges and island outlines), at most <paramref name="size"/> px.
    /// </summary>
    public static PlanarImage Overlay(ConverterSource source, PlanarImage converted, int size, UvMapCache? uvMaps = null)
    {
        var tile = VamTileTable.Default.Eyes ?? throw new InvalidDataException("vam-tiles.json has no eye tile.");
        var picture = SheetImages.ToRgb(SheetImages.Fit(converted, size, size));
        var maps = uvMaps?.GetOrBuild(source.Target, tile, picture.Width)
            ?? UvTileMapBuilder.Build(source.Target.Geometry, source.Target.UvSet, tile, picture.Width);
        return UvWire.Render(maps, null, picture, new UvWireStyle { WireColor = (0.2f, 0.9f, 0.3f), OutlineColor = (1f, 0.85f, 0.1f) });
    }
}
