using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Masks;

/// <summary>
/// The mesh files region masks are built from. Checked before any work, so a missing DAZ file
/// fails with its name and what it is, not a parse error later.
/// </summary>
public static class MaskSourceFiles
{
    public const string FigureDescription = "the Genesis 2 Female figure file (data/DAZ 3D/Genesis 2/Female/Genesis2Female.dsf in the DAZ library)";

    public const string UvSetDescription = "the UV set file (for VaM's base layout: data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf)";

    /// <summary>Throws <see cref="FileNotFoundException"/> naming the file and what it is when it's missing.</summary>
    public static void Require(string path, string description)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"Missing DAZ file: {path} is not there. It should be {description}.", path);
    }

    /// <summary>The figure and UV set, both checked.</summary>
    public static UvMapSource Open(string figurePath, string uvSetPath)
    {
        Require(figurePath, FigureDescription);
        Require(uvSetPath, UvSetDescription);
        return new UvMapSource(figurePath, uvSetPath);
    }

    /// <summary>
    /// The genitals tile has no geometry yet (open check O7). Throws with that reason for it, and
    /// for any tile that isn't built from the figure.
    /// </summary>
    public static VamTile FigureTile(string tileName)
    {
        var tile = VamTileTable.Default[tileName];
        if (tile.Mesh != VamTile.FigureMesh)
        {
            throw new InvalidOperationException(
                $"The {tile.Name} tile has no mesh yet (open check O7: which genitalia mesh and UV layout VaM uses), so its masks " +
                "(genital_mucosa and the genitals part of pubic_search) are skipped.");
        }
        return tile;
    }

    /// <summary>Notes for a tile's generated masks: which ones, or which parts, are skipped and why.</summary>
    public static IEnumerable<string> Notes(string tileName, MaskRuleSet? rules = null)
    {
        rules ??= MaskRuleSet.Default;
        foreach (var rule in rules.Masks)
        {
            if (!rule.Tiles.Contains(tileName, StringComparer.OrdinalIgnoreCase))
                continue;
            if (rule.Skip is { } why)
                yield return $"{rule.Name}: skipped, {why}.";
            else if (rule.Tiles.Any(t => !VamTileTable.Default.Tiles.Any(v => string.Equals(v.Name, t, StringComparison.OrdinalIgnoreCase) && v.Mesh == VamTile.FigureMesh)))
                yield return $"{rule.Name}: only the {string.Join(", ", rule.Tiles.Where(t => !string.Equals(t, tileName, StringComparison.OrdinalIgnoreCase)))} part is skipped (open check O7: no genitalia mesh yet).";
        }
    }
}

/// <summary>Shared input handling of the mask jobs: inputs 0 and 1 are the figure and UV set .dsf files.</summary>
internal static class MaskJobInputs
{
    public static UvTileMaps Maps(JobContext context, string job, int resolution, out UvMapSource source)
    {
        if (context.Inputs.Count < 2)
            throw new JobException($"{job}: inputs are the figure .dsf, the UV set .dsf{(job == MirrorMaskJob.TypeName ? " and the mask PNG" : "")}.");
        var figure = context.Inputs[0].FilePath ?? throw new JobException($"{job}: the figure must be a plain .dsf file.");
        var uvSet = context.Inputs[1].FilePath ?? throw new JobException($"{job}: the UV set must be a plain .dsf file.");
        foreach (var path in new[] { figure, uvSet })
        {
            if (!path.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase))
                throw new JobException($"{job}: \"{path}\" isn't a .dsf file (inputs are the figure .dsf, then the UV set .dsf).");
        }
        source = MaskSourceFiles.Open(figure, uvSet);
        var tile = MaskSourceFiles.FigureTile(context.Parameters.GetString("tile", null)
            ?? throw new JobException($"{job}: give the tile (face, torso or limbs) as parameter \"tile\"."));
        var cache = context.Parameters.GetString("cache", null);
        return cache is null
            ? UvTileMapBuilder.Build(source.Geometry, source.UvSet, tile, resolution)
            : new UvMapCache(cache).GetOrBuild(source, tile, resolution);
    }
}

/// <summary>
/// "mask-generate": generates region masks for one tile (SPEC 4.3). Inputs: figure .dsf, UV set .dsf.
/// Parameters: <c>tile</c>; <c>masks</c> (comma-separated, default every mask of the tile);
/// <c>resolution</c> (4096); <c>rules</c> (a rule file instead of the built-in one); <c>cache</c>
/// (a folder for the UV map and mask caches; it doesn't change the result). Writes <c>&lt;tile&gt;_&lt;mask&gt;</c> PNGs.
/// </summary>
public sealed class GenerateMaskJob : IJobHandler
{
    public const string TypeName = "mask-generate";

    public string Type => TypeName;

    public void Run(JobContext context)
    {
        var resolution = context.Parameters.GetInt("resolution", 4096);
        var rules = context.Parameters.GetString("rules", null) is { } path ? MaskRuleSet.Load(path) : MaskRuleSet.Default;
        var maps = MaskJobInputs.Maps(context, TypeName, resolution, out var source);
        var names = context.Parameters.GetString("masks", null) is { Length: > 0 } list
            ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : rules.NamesFor(maps.Tile).Where(n => rules.Find(n, out _).Skip is null).ToArray();
        if (names.Length == 0)
            throw new JobException($"{TypeName}: the {maps.Tile} tile has no masks to generate.");

        var cacheFolder = context.Parameters.GetString("cache", null);
        var cache = cacheFolder is null ? null : new RegionMaskCache(cacheFolder);
        RegionMaskGenerator? generator = null;
        foreach (var name in names)
        {
            PlanarImage mask;
            try
            {
                mask = cache is not null
                    ? cache.GetOrGenerate(source, VamTileTable.Default[maps.Tile], maps, name, rules)
                    : (generator ??= new RegionMaskGenerator(source.Geometry, rules)).Generate(maps, name);
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or ArgumentException)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            context.Output.WritePng($"{maps.Tile}_{name}", mask);
        }
    }
}

/// <summary>
/// "mask-mirror": mirrors a mask PNG to the other side of the body through the 3D surface (SPEC 4.3).
/// Inputs: figure .dsf, UV set .dsf, the mask PNG (its size is the tile resolution). Parameters:
/// <c>tile</c>; <c>mode</c> add (default), replace or only; <c>from</c> left, right or auto (replace
/// mode: the side kept); <c>maxDistance</c> in cm; <c>cache</c>. Writes <c>&lt;mask&gt;_mirrored</c>.
/// </summary>
public sealed class MirrorMaskJob : IJobHandler
{
    public const string TypeName = "mask-mirror";

    public string Type => TypeName;

    public void Run(JobContext context)
    {
        if (context.Inputs.Count != 3)
            throw new JobException($"{TypeName}: inputs are the figure .dsf, the UV set .dsf and the mask PNG.");
        var input = context.Inputs[2];
        var image = input.LoadImage().Image;
        if (image.Width != image.Height)
            throw new JobException($"{TypeName}: the mask is {image.Width}x{image.Height}; a tile mask is square.");
        var maps = MaskJobInputs.Maps(context, TypeName, image.Width, out _);

        MirrorMode mode;
        int from;
        try
        {
            mode = MaskMirror.ParseMode(context.Parameters.GetString("mode", "add")!);
            from = context.Parameters.GetString("from", "auto")!.ToLowerInvariant() switch
            {
                "auto" => 0,
                "left" or "l" => 1,
                "right" or "r" => -1,
                var other => throw new ArgumentException($"from is left, right or auto, not '{other}'."),
            };
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        var maxDistance = (float)context.Parameters.GetDouble("maxDistance", MaskMirror.DefaultMaxDistance);
        var mask = ManualMasks.ToPlane(image, maps.Resolution);
        var mirrored = MaskMirror.Mirror(maps, mask, mode, from, maxDistance);
        context.Output.WritePng(input.Name + "_mirrored", PlanarImage.FromPlanes(maps.Resolution, maps.Resolution, mirrored));
    }
}

/// <summary>
/// "mask-combine": applies painted masks to a mask (SPEC 4.3). Inputs: the mask PNG, then one or more
/// painted PNGs. Parameter <c>op</c>: add, subtract or replace, one for all or comma-separated per
/// painted input. Painted masks at another size are resampled. Writes <c>&lt;mask&gt;_combined</c>.
/// </summary>
public sealed class CombineMaskJob : IJobHandler
{
    public const string TypeName = "mask-combine";

    public string Type => TypeName;

    public void Run(JobContext context)
    {
        if (context.Inputs.Count < 2)
            throw new JobException($"{TypeName}: inputs are the mask PNG, then the painted PNGs.");
        var opText = context.Parameters.GetString("op", null)
            ?? throw new JobException($"{TypeName}: give op: add, subtract or replace.");
        var ops = opText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ops.Length != 1 && ops.Length != context.Inputs.Count - 1)
            throw new JobException($"{TypeName}: give one op, or one per painted mask ({context.Inputs.Count - 1}).");

        var image = context.Inputs[0].LoadImage().Image;
        if (image.Width != image.Height)
            throw new JobException($"{TypeName}: the mask is {image.Width}x{image.Height}; a tile mask is square.");
        var n = image.Width;
        var mask = ManualMasks.ToPlane(image, n);
        for (var k = 1; k < context.Inputs.Count; k++)
        {
            ManualMaskOp op;
            try
            {
                op = ManualMasks.ParseOp(ops.Length == 1 ? ops[0] : ops[k - 1]);
            }
            catch (ArgumentException e)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            mask = ManualMasks.Apply(mask, ManualMasks.ToPlane(context.Inputs[k].LoadImage().Image, n), op);
        }
        context.Output.WritePng(context.Inputs[0].Name + "_combined", PlanarImage.FromPlanes(n, n, mask));
    }
}
