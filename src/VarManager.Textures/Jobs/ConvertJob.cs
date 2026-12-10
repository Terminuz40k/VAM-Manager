using System.Globalization;
using System.Text;
using System.Text.Json;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "convert": a legacy DAZ skin's maps into VaM's G2F tiles (T11-4, T11-6, docs/phase2/SPEC.md 15).
/// Writes <c>&lt;name&gt;_&lt;tile&gt;_D_&lt;hash&gt;.png</c> per tile, and <c>_N</c> (normal, from
/// normal and/or bump maps), <c>_S</c>, <c>_G</c>, <c>_R</c> (specular, gloss, roughness) when the
/// skin has them; a review sheet <c>&lt;name&gt;_review_&lt;hash&gt;.png</c>, a relit sheet of the
/// normal map <c>&lt;name&gt;_review_N_&lt;hash&gt;.png</c>, and a coverage report
/// <c>&lt;name&gt;_report_&lt;hash&gt;.txt</c>.
/// </summary>
/// <remarks>
/// Inputs: the skin's images; <c>maps</c> and <c>types</c> say which route map and map type each
/// is, in order. Every route map needs a diffuse image. The job holds the confirmed assignment
/// (vmtex convert builds it from the heuristics, a preset and the user's flags), so the same job
/// always reads the same files. All maps of a tile go through one correspondence (texture rule 6).
/// <para>Parameters:</para>
/// <list type="bullet">
/// <item><c>route</c> (required): g2f, v4, g3 (also G8 skins), g81, g9.</item>
/// <item><c>maps</c> (required): the route map each input is, comma-separated (for example head,body,arms,legs).</item>
/// <item><c>types</c>: the map type of each input, comma-separated: diffuse (default for every
/// input), normal, bump, specular, gloss, roughness. Specular, gloss and roughness need an image
/// for every map or none; normal and bump maps may cover some maps (the rest read as flat).</item>
/// <item><c>daz</c> (required): the folders holding the DAZ files (the app's drop-in folder, the DAZ
/// library), separated by ';' or as a JSON array. Only read, never written.</item>
/// <item><c>uvSet</c>: the character's UV set for the g2f route: a .dsf path, or its name as the scan lists it.</item>
/// <item><c>tiles</c>: comma-separated VaM tiles (default face,torso,limbs).</item>
/// <item><c>resolution</c>: output tile size, 64 to 8192 (default 4096).</item>
/// <item><c>cache</c>: a folder for the correspondence, UV map and island caches (app data). Never
/// in or around an input or DAZ folder. Leaves the output unchanged; without it everything is rebuilt.</item>
/// <item><c>name</c>: the output name stem (default "converted").</item>
/// <item><c>bitDepth</c>: 8 (default) or 16.</item>
/// <item><c>padSource</c>: pad source maps inside their islands (default true; false only to show the bleed it prevents).</item>
/// <item><c>review</c>: write the review sheets (default true).</item>
/// <item><c>bumpStrength</c>: the height in mm a full 0 to 1 step of a bump map stands for (default 1; above 0, at most 100).</item>
/// <item><c>normalConvention</c>: the source normal maps' convention: auto (default), directx (VaM's, green = −V)
/// or opengl. DAZ skins come either way; auto reads it from the maps (<see cref="NormalConventionDetector"/>)
/// and falls back to directx when they don't tell, and the report says which it used and why.</item>
/// <item><c>outputNormalConvention</c>: the written normal map's convention, directx (default, VaM's, SPEC O5) or opengl.</item>
/// <item><c>rotateNormals</c>: turn normal maps into the target's tangent frames (default true; false only to show the lighting flips it prevents).</item>
/// <item><c>nailFix</c>: the fingernail fix (T11-7, <see cref="NailFix"/>): the nail islands read the
/// source's fingertip nail area. Default true on the g9 route, false on the others; false leaves
/// the nails as the route converts them.</item>
/// <item><c>nailSmoothing</c>: σ in texels at 4096 of the blur over each fixed nail (default 16; 0 to
/// 256; 0 reads the source's nail area as it is).</item>
/// </list>
/// </remarks>
public sealed class ConvertJob : IJobHandler
{
    public const string TypeName = "convert";

    /// <summary>The start of the report line that flags coverage (vmtex convert exits with its own code then).</summary>
    public const string FlaggedLine = "FLAGGED:";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["route", "maps", "types", "daz", "uvSet", "tiles", "resolution", "cache", "name", "bitDepth", "padSource", "review",
            "bumpStrength", "normalConvention", "outputNormalConvention", "rotateNormals", "nailFix", "nailSmoothing"];

    /// <summary>The route whose skins need the fingernail fix by default (SPEC 15.9).</summary>
    public const string NailFixRoute = "g9";

    /// <summary>Whether a route's conversions run the fingernail fix when the job doesn't say: only g9's.</summary>
    public static bool NailFixByDefault(string routeId) => string.Equals(routeId, NailFixRoute, StringComparison.OrdinalIgnoreCase);

    public void Run(JobContext context)
    {
        try
        {
            RunChecked(context);
        }
        catch (DazFilesMissingException e)
        {
            throw new JobException("convert: " + e.Message, e);
        }
        catch (DsfFormatException e)
        {
            throw new JobException("convert: " + e.Message, e);
        }
        catch (FileNotFoundException e)
        {
            throw new JobException("convert: " + e.Message, e);
        }
        catch (InvalidDataException e)
        {
            throw new JobException("convert: " + e.Message, e);
        }
        catch (ArgumentException e)
        {
            throw new JobException("convert: " + e.Message, e);
        }
        catch (InvalidOperationException e)
        {
            // Wrong .dsf files for a tile, a route the scan can't assemble. (A cache folder in the
            // DAZ library is refused before anything runs.)
            throw new JobException("convert: " + e.Message, e);
        }
    }

    private static void RunChecked(JobContext context)
    {
        var p = context.Parameters;
        var routeId = p.GetString("route", null) ?? throw new JobException("convert: set \"route\" (g2f, v4, g3 for G3 and G8 skins, g81, g9).");
        var table = RouteRegistry.TilesFor(routeId)
            ?? throw new JobException($"convert: unknown route \"{routeId}\". Routes: {string.Join(", ", RouteRegistry.TileTables.Select(t => t.RouteId))} (G8 skins use g3).");
        var routeMaps = table.MapNames;

        var maps = Names(p.GetString("maps", null) ?? throw new JobException($"convert: set \"maps\", the route map of each input ({string.Join(",", routeMaps)})."));
        if (maps.Count != context.Inputs.Count)
            throw new JobException($"convert: {context.Inputs.Count} input(s) but \"maps\" names {maps.Count}.");
        foreach (var map in maps)
        {
            if (!routeMaps.Contains(map, StringComparer.OrdinalIgnoreCase))
                throw new JobException($"convert: route {routeId} has no {map} map; its maps are {string.Join(", ", routeMaps)}.");
        }
        var types = Types(p.GetString("types", null), maps.Count);
        var twice = maps.Zip(types).GroupBy(mt => (mt.First.ToLowerInvariant(), mt.Second)).FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
            throw new JobException(twice.Key.Second == MapType.Diffuse
                ? $"convert: \"maps\" names {twice.Key.Item1} twice."
                : $"convert: \"maps\" and \"types\" name the {twice.Key.Item1} {SkinMaps.Name(twice.Key.Second)} map twice.");
        var missing = routeMaps.Where(m => !maps.Where((_, i) => types[i] == MapType.Diffuse).Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
        if (missing.Count > 0)
            throw new JobException($"convert: route {routeId} needs a diffuse image for each map; missing: {string.Join(", ", missing)}.");
        foreach (var scalar in types.Distinct().Where(SkinMaps.IsScalar))
        {
            var given = maps.Where((_, i) => types[i] == scalar).ToList();
            var lacking = routeMaps.Where(m => !given.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
            if (lacking.Count > 0)
                throw new JobException($"convert: a {SkinMaps.Name(scalar)} map is given for {string.Join(", ", given)} but not for {string.Join(", ", lacking)}; give one for every map, or none.");
        }
        var bumpStrength = p.GetDouble("bumpStrength", MapSampler.DefaultBumpStrengthMm);
        if (!double.IsFinite(bumpStrength) || bumpStrength <= 0 || bumpStrength > MapSampler.MaxBumpStrengthMm)
            throw new JobException($"convert: bumpStrength is in mm, above 0 and at most {MapSampler.MaxBumpStrengthMm}, not {bumpStrength.ToString(CultureInfo.InvariantCulture)}.");
        var sourceText = p.GetString("normalConvention", null)?.Trim().ToLowerInvariant();
        NormalConvention? sourceConvention = sourceText is null or "auto" ? null : Convention(sourceText, "normalConvention");
        var outputConvention = Convention(p.GetString("outputNormalConvention", null), "outputNormalConvention");
        var rotateNormals = p.GetBool("rotateNormals", true);
        var nailFix = p.GetBool("nailFix", NailFixByDefault(table.RouteId));
        var nailSmoothing = p.GetDouble("nailSmoothing", NailFixOptions.DefaultSmoothingPx);
        if (!double.IsFinite(nailSmoothing) || nailSmoothing < 0 || nailSmoothing > NailFixOptions.MaxSmoothingPx)
            throw new JobException($"convert: nailSmoothing is in texels at 4096, 0 to {NailFixOptions.MaxSmoothingPx}, not {nailSmoothing.ToString(CultureInfo.InvariantCulture)}.");

        var tiles = Tiles(p.GetString("tiles", null));
        var resolution = p.GetInt("resolution", 4096);
        if (resolution is < ConversionOptions.MinResolution or > ConversionOptions.MaxResolution)
            throw new JobException($"convert: resolution {resolution} is out of range ({ConversionOptions.MinResolution} to {ConversionOptions.MaxResolution}).");
        var bitDepth = p.GetInt("bitDepth", 8);
        if (bitDepth is not (8 or 16))
            throw new JobException($"convert: bitDepth is 8 or 16, not {bitDepth}.");
        var name = p.GetString("name", "converted")!;
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or "..")
            throw new JobException($"convert: \"{name}\" can't be an output name.");
        var padSource = p.GetBool("padSource", true);
        var review = p.GetBool("review", true);

        // DAZ folders: only read. The outputs and caches stay out of them (texture rule 1).
        var dazRoots = Paths(p.GetString("daz", null), context.BaseFolder);
        if (dazRoots.Count == 0)
            throw new JobException("convert: set \"daz\", the folder(s) holding the DAZ files (the drop-in folder, the DAZ library).");
        foreach (var root in dazRoots)
        {
            if (!Directory.Exists(root))
                throw new JobException($"convert: the DAZ folder \"{root}\" doesn't exist.");
        }
        OutputRules.CheckFolder(context.Job.Output, dazRoots);
        var protectedFolders = context.Inputs.SelectMany(i => i.ProtectedFolders).Concat(dazRoots).ToList();

        string? cacheFolder = null;
        if (p.GetString("cache", null) is { Length: > 0 } cache)
        {
            cacheFolder = Path.GetFullPath(cache, context.BaseFolder);
            OutputRules.CheckFolder(cacheFolder, protectedFolders);
            foreach (var root in dazRoots)
            {
                if (OutputGuard.IsInside(root, cacheFolder))
                    throw new JobRefusedException($"convert: the cache folder \"{cacheFolder}\" contains the DAZ folder \"{root}\"; keep caches in app data.");
            }
        }

        // A DAZ files folder is scanned whole, as the studio's scan did, so the job finds the same files.
        var scan = DazLibraryScanner.Scan(dazRoots, wholeRoots: dazRoots.Where(DazDropFolder.IsDropFolder).ToList());
        string? uvSet = null;
        if (p.GetString("uvSet", null) is { Length: > 0 } uvSetText)
        {
            if (!string.Equals(table.RouteId, "g2f", StringComparison.OrdinalIgnoreCase))
                throw new JobException($"convert: \"uvSet\" is for the g2f route; route {routeId} brings its own UV set.");
            uvSet = ResolveUvSet(uvSetText, scan, context.BaseFolder);
        }
        else if (string.Equals(table.RouteId, "g2f", StringComparison.OrdinalIgnoreCase))
        {
            throw new JobException("convert: the g2f route needs \"uvSet\", the character's UV set (a .dsf path or its name). "
                + (scan.G2fUvSets.Count == 0 ? "No G2F UV sets were found in the DAZ folders." : $"Found: {string.Join(", ", scan.G2fUvSets.Select(u => u.Name))}."));
        }
        var source = ConverterSource.FromScan(scan, table.RouteId, uvSet);
        // Texture rule 1: the outputs stay out of every .dsf's folder too, including a character UV
        // set given by path outside the DAZ folders.
        var dsfFolders = source.AllPaths.Select(d => Path.GetDirectoryName(Path.GetFullPath(d))!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        OutputRules.CheckFolder(context.Job.Output, dsfFolders);
        if (cacheFolder is not null)
        {
            // Texture rule 1: derived data never goes into, or around, a folder of the .dsf files.
            foreach (var folder in dsfFolders)
            {
                if (OutputGuard.IsInside(cacheFolder, folder) || OutputGuard.IsInside(folder, cacheFolder))
                    throw new JobRefusedException($"convert: the cache folder \"{cacheFolder}\" overlaps the DAZ file folder \"{folder}\"; keep caches in app data.");
            }
        }

        var skin = new SkinMaps();
        var report = new StringBuilder();
        var route = scan.Route(table.RouteId)!;
        report.AppendLine(Invariant($"vmtex convert: route {route.Route.Id} ({route.Route.Name}), {resolution} px, {bitDepth}-bit"));
        foreach (var type in types.Distinct().Order())
        {
            report.AppendLine($"source maps ({SkinMaps.Name(type)}):");
            for (var i = 0; i < maps.Count; i++)
            {
                if (types[i] != type)
                    continue;
                context.Report($"Reading {Path.GetFileName(context.Inputs[i].Source)}");
                var image = context.Inputs[i].LoadImage().Image;
                skin.Add(type, maps[i], image);
                report.AppendLine(Invariant($"  {maps[i],-6} {Path.GetFileName(context.Inputs[i].Source)}  ({image.Width}x{image.Height})"));
            }
        }
        var hasNormal = types.Contains(MapType.Normal) || types.Contains(MapType.Bump);
        if (types.Contains(MapType.Normal) && sourceConvention is null)
        {
            var detection = NormalConventionDetector.DetectEach(skin.Of(MapType.Normal)
                .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => (kv.Key, (PlanarImage?)kv.Value)));
            foreach (var (mapName, each) in detection.Maps)
                report.AppendLine($"  normal map {mapName,-6} convention check: {each}");
            var vote = detection.Pooled;
            sourceConvention = vote.Convention ?? NormalDefaults.VaM;
            report.AppendLine(vote.Convention is { } found
                ? $"normal maps: convention detected as {Name(found)}, all maps pooled ({vote})."
                : $"normal maps: convention UNCERTAIN, {vote.Doubt} (all maps pooled: {vote}); read as VaM's {Name(NormalDefaults.VaM)}, a fallback, not a finding. Set normalConvention if that is wrong.");
        }
        if (types.Contains(MapType.Normal))
            report.AppendLine(Invariant($"normal maps: read as {Name(sourceConvention!.Value)}, turned into the target's tangent frames: {(rotateNormals ? "yes" : "NO (control)")}"));
        if (types.Contains(MapType.Bump))
            report.AppendLine(Invariant($"bump maps: converted to normals in the target layout, a full step = {bumpStrength:0.###} mm"));
        if (types.Contains(MapType.Normal) && types.Contains(MapType.Bump))
            report.AppendLine("normal and bump maps are combined into one normal map (slopes added).");
        if (hasNormal)
            report.AppendLine($"normal map written as {Name(outputConvention)}.");

        var correspondences = cacheFolder is null ? null : new CorrespondenceCache(cacheFolder);
        var uvMaps = cacheFolder is null ? null : new UvMapCache(cacheFolder);
        var sheet = review ? new ConversionSheet($"convert {route.Route.Id} ({route.Route.Name}), {resolution} px: {name}") : null;
        var normalSheet = review && hasNormal
            ? new ConversionSheet($"convert {route.Route.Id} ({route.Route.Name}), {resolution} px: {name}, normal map relit on grey, {Relight.Describe(Relight.CompareAzimuth)}")
            : null;
        var options = new ConversionOptions
        {
            Resolution = resolution,
            Tiles = tiles,
            PadSource = padSource,
            RotateNormals = rotateNormals,
            SourceNormalConvention = sourceConvention ?? NormalDefaults.VaM,
            OutputNormalConvention = outputConvention,
            BumpStrengthMm = (float)bumpStrength,
            NailFix = nailFix ? new NailFixOptions { SmoothingPx = (float)nailSmoothing } : null,
            Cancellation = context.Cancellation,
        };
        // Tiles are encoded as they finish but written only once every tile has succeeded, so a
        // failing tile (a kit check, a damaged file) never leaves a partial set on disk.
        var encoded = new List<(string Name, byte[] Png)>();
        var frameLines = new List<string>();
        context.Report("Converting the tiles");
        var summary = SkinConverter.Convert(source, skin, options, tile =>
        {
            context.Report($"Converted {tile.Tile.Name}");
            encoded.Add(($"{name}_{tile.Tile.Name}_D", ImageIO.EncodePng(tile.Image, bitDepth)));
            foreach (var (type, layer) in tile.Layers.OrderBy(kv => kv.Key))
                encoded.Add(($"{name}_{tile.Tile.Name}_{SkinMaps.Suffix(type)}", ImageIO.EncodePng(layer, bitDepth)));
            if (tile.Frames is { } frames)
                frameLines.Add($"  {tile.Tile.Name}: {frames}");
            if (sheet is not null)
            {
                var tileMaps = uvMaps?.GetOrBuild(source.Target, tile.Tile, resolution)
                    ?? UvTileMapBuilder.Build(source.Target.Geometry, source.Target.UvSet, tile.Tile, resolution);
                sheet.Add(tile, tileMaps);
                if (normalSheet is not null && tile.Layers.TryGetValue(MapType.Normal, out var normal))
                {
                    var relit = Relight.Render(NormalSlopes.Decode(normal, outputConvention), Relight.CompareAzimuth);
                    normalSheet.Add(tile, tileMaps, relit);
                }
            }
        }, correspondences, uvMaps);

        if (frameLines.Count > 0)
        {
            report.AppendLine("normal map frames (how far the source frames turn into the target's):");
            frameLines.ForEach(line => report.AppendLine(line));
        }
        if (nailFix)
        {
            report.AppendLine(Invariant($"fingernail fix: on, nails read the source's fingertip nail area, smoothed with sigma {nailSmoothing:0.##} px at 4096:"));
            if (summary.Nails.Count == 0)
                report.AppendLine("  no tile with nails was converted.");
            foreach (var nail in summary.Nails)
                report.AppendLine("  " + nail);
        }
        else if (string.Equals(table.RouteId, NailFixRoute, StringComparison.OrdinalIgnoreCase))
        {
            report.AppendLine("fingernail fix: OFF (nailFix false), the nails are as the route converts them: soft, read from an empty area of the source.");
        }
        report.AppendLine("coverage (texels that found no source are filled by padding):");
        foreach (var c in summary.Coverage)
            report.AppendLine("  " + c);
        if (summary.Flagged)
            report.AppendLine(Invariant($"{FlaggedLine} more than {TileCoverage.FlagPercent} % of a tile's texels found no source. Check the review sheet."));
        if (!padSource)
            report.AppendLine("note: source padding is off; gutter colour can bleed in at source seams.");
        foreach (var warning in summary.Warnings)
            report.AppendLine("warning: " + warning);

        var sheetPng = sheet is null ? null : ImageIO.EncodePng(sheet.Render());
        var normalSheetPng = normalSheet is null ? null : ImageIO.EncodePng(normalSheet.Render());
        foreach (var (pngName, png) in encoded)
            context.Output.Write(pngName, ".png", png);
        if (sheetPng is not null)
            context.Output.Write($"{name}_review", ".png", sheetPng);
        if (normalSheetPng is not null)
            context.Output.Write($"{name}_review_N", ".png", normalSheetPng);
        context.Output.Write($"{name}_report", ".txt", new UTF8Encoding(false).GetBytes(report.ToString().Replace("\r\n", "\n")));
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    private static string Name(NormalConvention convention) => convention == NormalConvention.DirectX ? "DirectX (green = -V)" : "OpenGL (green = +V)";

    private static NormalConvention Convention(string? text, string parameter) => (text ?? NormalDefaults.VaMName).Trim().ToLowerInvariant() switch
    {
        "opengl" => NormalConvention.OpenGL,
        "directx" => NormalConvention.DirectX,
        _ => throw new JobException(parameter == "normalConvention"
            ? $"convert: {parameter} is auto, opengl or directx, not \"{text}\"."
            : $"convert: {parameter} is opengl or directx, not \"{text}\"."),
    };

    /// <summary>The map type of each input: diffuse for all when not given.</summary>
    private static List<MapType> Types(string? text, int count)
    {
        if (text is null)
            return Enumerable.Repeat(MapType.Diffuse, count).ToList();
        var types = new List<MapType>();
        foreach (var name in text.Split(',', StringSplitOptions.TrimEntries))
        {
            if (name.Length == 0 || char.IsDigit(name[0]) || !Enum.TryParse<MapType>(name, ignoreCase: true, out var type) || !Enum.IsDefined(type))
                throw new JobException($"convert: unknown map type \"{name}\" in \"types\"; types are {string.Join(", ", Enum.GetValues<MapType>().Select(SkinMaps.Name))}.");
            types.Add(type);
        }
        if (types.Count != count)
            throw new JobException($"convert: {count} input(s) but \"types\" names {types.Count}.");
        return types;
    }

    private static List<string> Names(string text) =>
        text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    private static IReadOnlyList<VamTile> Tiles(string? text)
    {
        if (text is null)
            return ConversionOptions.FigureTiles;
        var tiles = new List<VamTile>();
        foreach (var name in Names(text))
        {
            VamTile tile;
            try
            {
                tile = VamTileTable.Default[name];
            }
            catch (KeyNotFoundException e)
            {
                throw new JobException("convert: " + e.Message);
            }
            if (!string.Equals(tile.Mesh, VamTile.FigureMesh, StringComparison.OrdinalIgnoreCase))
                throw new JobException($"convert: the {tile.Name} tile isn't converted yet (SPEC 15.9, T11-8).");
            if (tiles.Contains(tile))
                throw new JobException($"convert: \"tiles\" names {tile.Name} twice.");
            tiles.Add(tile);
        }
        if (tiles.Count == 0)
            throw new JobException("convert: \"tiles\" is empty.");
        return tiles;
    }

    /// <summary>Folders from "a;b" or a JSON array, made absolute against the job's folder.</summary>
    private static List<string> Paths(string? text, string baseFolder)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        string[] items;
        if (text.TrimStart().StartsWith('['))
        {
            try
            {
                items = JsonSerializer.Deserialize<string[]>(text) ?? [];
            }
            catch (JsonException e)
            {
                throw new JobException($"convert: \"daz\" should be folders separated by ';' or a list of strings: {e.Message}");
            }
        }
        else
        {
            items = text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }
        return items.Where(i => !string.IsNullOrWhiteSpace(i)).Select(i => Path.GetFullPath(i, baseFolder)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string ResolveUvSet(string text, DazLibraryScan scan, string baseFolder)
    {
        if (text.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase))
        {
            var path = Path.GetFullPath(text, baseFolder);
            return File.Exists(path) ? path : throw new JobException($"convert: the UV set \"{path}\" doesn't exist.");
        }
        return scan.G2fUvSets.FirstOrDefault(u => string.Equals(u.Name, text, StringComparison.OrdinalIgnoreCase))?.Path
            ?? throw new JobException($"convert: no G2F UV set named \"{text}\" in the DAZ folders. Found: {(scan.G2fUvSets.Count == 0 ? "none" : string.Join(", ", scan.G2fUvSets.Select(u => u.Name)))}.");
    }
}
