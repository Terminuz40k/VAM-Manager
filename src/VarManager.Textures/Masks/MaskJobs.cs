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
    /// The genitals tile has no masks yet (open check O7). Throws with that reason for it, and
    /// for any tile that isn't built from the figure.
    /// </summary>
    public static VamTile FigureTile(string tileName)
    {
        var tile = VamTileTable.Default[tileName];
        if (tile.Mesh != VamTile.FigureMesh)
        {
            throw new InvalidOperationException(
                $"Region masks on the {tile.Name} tile wait for open check O7 (which genitalia mesh and UV layout VaM uses), so its masks " +
                "(genital_mucosa and the genitals part of pubic_search) are skipped. Use face, torso or limbs.");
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
                yield return $"{rule.Name}: only the {string.Join(", ", rule.Tiles.Where(t => !string.Equals(t, tileName, StringComparison.OrdinalIgnoreCase)))} part is skipped (open check O7: no genitalia masks yet).";
        }
    }
}

/// <summary>Shared input and parameter handling of the mask jobs: inputs 0 and 1 are the figure and UV set .dsf files.</summary>
internal static class MaskJobInputs
{
    public const int MinResolution = 16;
    public const int MaxResolution = 16384;

    public static int Resolution(JobContext context, string job, int fallback)
    {
        var resolution = context.Parameters.GetInt("resolution", fallback);
        if (resolution is < MinResolution or > MaxResolution)
            throw new JobException($"{job}: resolution {resolution} is out of range ({MinResolution} to {MaxResolution}).");
        return resolution;
    }

    public static UvMapSource Source(JobContext context, string job)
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
        try
        {
            return MaskSourceFiles.Open(figure, uvSet);
        }
        catch (FileNotFoundException e)
        {
            throw new JobException($"{job}: {e.Message}", e);
        }
    }

    public static VamTile Tile(JobContext context, string job)
    {
        var name = context.Parameters.GetString("tile", null)
            ?? throw new JobException($"{job}: give the tile (face, torso or limbs) as parameter \"tile\".");
        try
        {
            return MaskSourceFiles.FigureTile(name);
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException)
        {
            throw new JobException($"{job}: {e.Message}", e);
        }
    }

    /// <summary>
    /// A folder parameter (cache, store) as a full path against the job's folder. It may not overlap
    /// any input's folder (the DAZ library, texture rule 1) in either direction.
    /// </summary>
    public static string? Folder(JobContext context, string job, string parameter)
    {
        if (context.Parameters.GetString(parameter, null) is not { } value)
            return null;
        if (string.IsNullOrWhiteSpace(value))
            throw new JobException($"{job}: parameter \"{parameter}\" is empty.");
        var folder = Path.GetFullPath(value, context.BaseFolder);
        foreach (var input in context.Inputs.SelectMany(i => i.ProtectedFolders).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (OutputGuard.IsInside(folder, input) || OutputGuard.IsInside(input, folder))
                throw new JobRefusedException($"{job}: the {parameter} folder {folder} overlaps the input folder {input}; derived data and painted masks never go next to the inputs (texture rule 1).");
        }
        return folder;
    }

    public static UvTileMaps Maps(UvMapSource source, VamTile tile, int resolution, string? cache, string job)
    {
        try
        {
            return cache is null
                ? UvTileMapBuilder.Build(source.Geometry, source.UvSet, tile, resolution)
                : new UvMapCache(cache).GetOrBuild(source, tile, resolution);
        }
        catch (Daz.DsfFormatException e)
        {
            throw new JobException($"{job}: {e.Message}", e);
        }
    }
}

/// <summary>
/// "mask-generate": generates region masks for one tile (SPEC 4.3). Inputs: figure .dsf, UV set .dsf.
/// Parameters: <c>tile</c> (face, torso or limbs); <c>masks</c> (comma-separated, default every mask
/// of the tile); <c>resolution</c> (4096); <c>rules</c> (a rule file instead of the built-in one);
/// <c>cache</c> (a folder for the UV map and mask caches; it doesn't change the result);
/// <c>store</c> (the painted mask folder: its paintings for the UV set, and for <c>look</c> when
/// given, are applied on top); <c>uvSet</c> (the UV set's name in the store, default the UV set
/// file's name). Writes <c>&lt;tile&gt;_&lt;mask&gt;</c> PNGs and <c>&lt;tile&gt;_masks.json</c>, the
/// record of the rule file's SHA-256 and every painting applied (file, op, SHA-256).
/// </summary>
public sealed class GenerateMaskJob : IJobHandler
{
    public const string TypeName = "mask-generate";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } = ["tile", "masks", "resolution", "rules", "cache", "store", "look", "uvSet"];

    public void Run(JobContext context)
    {
        var resolution = MaskJobInputs.Resolution(context, TypeName, 4096);
        var tile = MaskJobInputs.Tile(context, TypeName);
        MaskRuleSet rules;
        try
        {
            rules = context.Parameters.GetString("rules", null) is { } path
                ? MaskRuleSet.Load(Path.GetFullPath(path, context.BaseFolder))
                : MaskRuleSet.Default;
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }

        var names = context.Parameters.GetString("masks", null) is { } list
            ? list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            : rules.NamesFor(tile.Name).Where(n => rules.Find(n, out _).Skip is null).ToArray();
        if (names.Length == 0)
            throw new JobException($"{TypeName}: the {tile.Name} tile has no masks to generate.");
        foreach (var name in names)
        {
            MaskRule rule;
            try
            {
                rule = rules.Find(name, out _);
            }
            catch (KeyNotFoundException e)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            if (!rule.Tiles.Contains(tile.Name, StringComparer.OrdinalIgnoreCase))
                throw new JobException($"{TypeName}: mask {name} is on the {string.Join(" and ", rule.Tiles)} tile, not {tile.Name}.");
        }

        var look = context.Parameters.GetString("look", null);
        var storeFolder = MaskJobInputs.Folder(context, TypeName, "store");
        if (storeFolder is null && (look is not null || context.Parameters.Has("uvSet")))
            throw new JobException($"{TypeName}: \"look\" and \"uvSet\" name paintings in a store; give the store folder too.");
        var cacheFolder = MaskJobInputs.Folder(context, TypeName, "cache");

        var source = MaskJobInputs.Source(context, TypeName);
        var uvSetName = context.Parameters.GetString("uvSet", null) ?? Path.GetFileNameWithoutExtension(source.UvSetPath);
        var maps = MaskJobInputs.Maps(source, tile, resolution, cacheFolder, TypeName);
        var cache = cacheFolder is null ? null : new RegionMaskCache(cacheFolder);
        var store = storeFolder is null ? null : new ManualMaskStore(storeFolder);
        RegionMaskGenerator? generator = null;
        var record = new List<(string Name, string Output, IReadOnlyList<AppliedPainting> Paintings)>();
        foreach (var name in names)
        {
            PlanarImage mask;
            IReadOnlyList<AppliedPainting> applied = [];
            try
            {
                mask = cache is not null
                    ? cache.GetOrGenerate(source, tile, maps, name, rules)
                    : (generator ??= new RegionMaskGenerator(source.Geometry, rules)).Generate(maps, name);
                if (store is not null)
                    mask = PlanarImage.FromPlanes(maps.Resolution, maps.Resolution, store.Apply(mask[0], maps.Resolution, uvSetName, look, tile.Name, name, out applied));
            }
            catch (Daz.DsfFormatException e)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or ArgumentException or InvalidDataException)
            {
                throw new JobException($"{TypeName}: {e.Message}", e);
            }
            var written = context.Output.WritePng($"{tile.Name}_{name}", mask);
            record.Add((name, Path.GetFileName(written.Path), applied));
        }
        context.Output.Write($"{tile.Name}_masks", ".json", Record(context, tile, resolution, rules, uvSetName, look, storeFolder, record));
    }

    /// <summary>
    /// What went into the masks beyond job.json (texture rule 5): the rule file by SHA-256, and every
    /// painting applied from the store with its op, the file actually read and that file's SHA-256.
    /// With this record the output is fully described even though the store can change later.
    /// </summary>
    private static byte[] Record(JobContext context, VamTile tile, int resolution, MaskRuleSet rules, string uvSet, string? look,
        string? store, List<(string Name, string Output, IReadOnlyList<AppliedPainting> Paintings)> masks)
    {
        using var buffer = new MemoryStream();
        using (var json = new System.Text.Json.Utf8JsonWriter(buffer, new System.Text.Json.JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", 1);
            json.WriteString("tile", tile.Name);
            json.WriteNumber("resolution", resolution);
            json.WriteStartObject("rules");
            json.WriteString("file", context.Parameters.GetString("rules", null) is { } path ? Path.GetFullPath(path, context.BaseFolder) : "built-in region-masks.json");
            json.WriteString("sha256", rules.Hash);
            json.WriteEndObject();
            if (store is not null)
            {
                json.WriteStartObject("store");
                json.WriteString("folder", store);
                json.WriteString("uvSet", uvSet);
                if (look is not null)
                    json.WriteString("look", look);
                json.WriteEndObject();
            }
            json.WriteStartArray("masks");
            foreach (var (name, output, paintings) in masks)
            {
                json.WriteStartObject();
                json.WriteString("name", name);
                json.WriteString("output", output);
                json.WriteStartArray("paintings");
                foreach (var painting in paintings)
                {
                    json.WriteStartObject();
                    json.WriteString("scope", painting.Mask.Look is null ? "uvSet" : "look");
                    json.WriteString("op", ManualMasks.Name(painting.Mask.Op));
                    json.WriteString("file", painting.File);
                    json.WriteString("sha256", painting.Sha256);
                    json.WriteBoolean("fromBackup", painting.FromBackup);
                    json.WriteEndObject();
                }
                json.WriteEndArray();
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }
}

/// <summary>
/// "mask-mirror": mirrors a mask PNG to the other side of the body through the 3D surface (SPEC 4.3).
/// Inputs: figure .dsf, UV set .dsf, the mask PNG (its size is the tile resolution). Parameters:
/// <c>tile</c>; <c>mode</c> add (default), replace or only; <c>from</c> left, right or auto (replace
/// mode: the side kept); <c>maxDistance</c> in cm (0 to 10, default 0.5); <c>cache</c>. Writes
/// <c>&lt;mask&gt;_mirrored</c>.
/// </summary>
public sealed class MirrorMaskJob : IJobHandler
{
    public const string TypeName = "mask-mirror";

    /// <summary>The farthest a reflected point may be from the surface: more means a different body, not a mirror.</summary>
    public const double MaxDistanceLimit = 10;

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } = ["tile", "mode", "from", "maxDistance", "cache"];

    public void Run(JobContext context)
    {
        if (context.Inputs.Count != 3)
            throw new JobException($"{TypeName}: inputs are the figure .dsf, the UV set .dsf and the mask PNG.");
        var tile = MaskJobInputs.Tile(context, TypeName);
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
        if (from != 0 && mode != MirrorMode.Replace)
            throw new JobException($"{TypeName}: \"from\" picks the side replace mode keeps; it means nothing in {mode.ToString().ToLowerInvariant()} mode.");
        var maxDistance = context.Parameters.GetDouble("maxDistance", MaskMirror.DefaultMaxDistance);
        if (!(maxDistance > 0 && maxDistance <= MaxDistanceLimit))
            throw new JobException($"{TypeName}: maxDistance {maxDistance} cm is out of range (more than 0, at most {MaxDistanceLimit}).");
        var cacheFolder = MaskJobInputs.Folder(context, TypeName, "cache");

        var input = context.Inputs[2];
        var image = input.LoadImage().Image;
        if (image.Width != image.Height)
            throw new JobException($"{TypeName}: the mask is {image.Width}x{image.Height}; a tile mask is square.");
        if (image.Width is < MaskJobInputs.MinResolution or > MaskJobInputs.MaxResolution)
            throw new JobException($"{TypeName}: the mask is {image.Width} px; a tile is {MaskJobInputs.MinResolution} to {MaskJobInputs.MaxResolution}.");
        var source = MaskJobInputs.Source(context, TypeName);
        var maps = MaskJobInputs.Maps(source, tile, image.Width, cacheFolder, TypeName);

        var mask = ManualMasks.ToPlane(image, maps.Resolution);
        var mirrored = MaskMirror.Mirror(maps, mask, mode, from, (float)maxDistance);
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

    public IReadOnlyCollection<string>? ParameterNames { get; } = ["op"];

    public void Run(JobContext context)
    {
        if (context.Inputs.Count < 2)
            throw new JobException($"{TypeName}: inputs are the mask PNG, then the painted PNGs.");
        var opText = context.Parameters.GetString("op", null)
            ?? throw new JobException($"{TypeName}: give op: add, subtract or replace.");
        var ops = opText.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (ops.Length != 1 && ops.Length != context.Inputs.Count - 1)
            throw new JobException($"{TypeName}: give one op, or one per painted mask ({context.Inputs.Count - 1}).");
        var parsed = new ManualMaskOp[ops.Length];
        try
        {
            for (var k = 0; k < ops.Length; k++)
                parsed[k] = ManualMasks.ParseOp(ops[k]);
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }

        var image = context.Inputs[0].LoadImage().Image;
        if (image.Width != image.Height)
            throw new JobException($"{TypeName}: the mask is {image.Width}x{image.Height}; a tile mask is square.");
        var n = image.Width;
        if (n is < MaskJobInputs.MinResolution or > MaskJobInputs.MaxResolution)
            throw new JobException($"{TypeName}: the mask is {n} px; a tile is {MaskJobInputs.MinResolution} to {MaskJobInputs.MaxResolution}.");
        var mask = ManualMasks.ToPlane(image, n);
        for (var k = 1; k < context.Inputs.Count; k++)
            mask = ManualMasks.Apply(mask, ManualMasks.ToPlane(context.Inputs[k].LoadImage().Image, n), parsed.Length == 1 ? parsed[0] : parsed[k - 1]);
        context.Output.WritePng(context.Inputs[0].Name + "_combined", PlanarImage.FromPlanes(n, n, mask));
    }
}
