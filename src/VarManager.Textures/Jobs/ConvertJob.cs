using System.Globalization;
using System.Text;
using System.Text.Json;
using VarManager.Core.TextureSets;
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
/// is, in order. A route map without a diffuse image leaves out the tiles that read it (T11-10); at
/// least one map needs one. The job holds the confirmed assignment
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
/// <item><c>variants</c> (T11-10, "convert all"): one entry per input, comma-separated like <c>maps</c>:
/// empty for an input every output set reads, else the suffixes of the sets that read it joined
/// with '+' (for example <c>A,B,,</c> for two face images and a shared torso and limbs). Each set is
/// converted on its own and named <c>&lt;name&gt;_&lt;suffix&gt;</c>, with its own review sheets and
/// report; the sets share the correspondence (and its cache). Without it: one set of every input.</item>
/// <item><c>classes</c> (T11-13, a set job; replaces <c>maps</c>, <c>types</c> and <c>variants</c>): the
/// class of each input, comma-separated, <c>kind:map</c> or <c>kind</c> (<see cref="SetClass"/>): diffuse,
/// makeup, lips, normal, bump, specular, gloss, roughness (each with its route map), eyes, skip. An empty
/// entry leaves that input to <see cref="SetClassifier"/> (name, then layout). The base set converts
/// every plain map; each make-up face and lip map converts on its own, named after its file, in the tiles
/// that read its map (diffuse only); each eye map converts on its own into VaM's eye layout (T11-11). Writes a set report
/// <c>&lt;name&gt;_set_&lt;hash&gt;.txt</c> (every file, its class and result) and a set review sheet. The default
/// <c>name</c> is the plain images' shared name start.</item>
/// <item>Eye maps (T11-11, <see cref="EyeConverter"/>): an input of map <c>eyes</c> (in <c>maps</c>; one per job,
/// diffuse) or of class <c>eyes</c> converts into VaM's eye layout, written <c>&lt;name&gt;_eyes_D_&lt;hash&gt;.png</c>
/// (a set job names it after the eye file) with a review sheet <c>&lt;name&gt;_eyes_review</c> (the source, the result,
/// the result under VaM's eye wireframe) and report <c>&lt;name&gt;_eyes_report</c>. The eye socket (G2F's lacrimals)
/// reads the skin's head or face image when the job has it. <c>eyeResolution</c>: the eye map's size (default 2048;
/// 64 to 8192). <c>convertSclera</c>: false keeps the iris half only (default true); <c>sclera</c>: per input,
/// comma-separated like <c>maps</c>, <c>on</c>, <c>off</c> or empty (the job's <c>convertSclera</c>), so each eye map
/// can say. <c>scleraFill</c>: what the sclera half is when it isn't converted, <c>neutral</c> (default, a plain
/// sclera of <c>scleraColor</c>, default #D9D2CC) or <c>transparent</c> (an alpha channel). A job without eye
/// inputs converts exactly as before.</item>
/// <item>Make-up detail maps (T11-14, <see cref="MakeupDetail"/>; a set job): each make-up face converts in full, as above,
/// and also into a detail map on the face tile, <c>&lt;make-up name&gt;_face_detail_&lt;hash&gt;.png</c>: RGBA (straight
/// alpha), alpha where the converted make-up face differs from the set's converted plain face, colour the make-up's, with a
/// review sheet <c>&lt;make-up name&gt;_face_detail_review</c>. A set without a plain image of the make-up's map, or a job
/// without the face tile, writes no detail map and the set report says why. <c>makeupDetail</c>: false writes none (default
/// true). <c>makeupThreshold</c>: the ΔE above which a texel is make-up (default 5). <c>makeupClose</c>: the closing radius
/// in texels at 4096 (default 6; 0 to 64). <c>makeupFeather</c>: how far outside the make-up the alpha fades, in texels at
/// 4096 (default 12; 0 to 128).</item>
/// <item>Lip detail maps (T11-15, <see cref="LipDetail"/>; a set job): each lip map converts on the face tile, as above, and
/// also into a layer for VaM's face Detail slot, <c>&lt;lip name&gt;_face_detail_&lt;hash&gt;.png</c> (RGBA, straight alpha),
/// with a review sheet <c>&lt;lip name&gt;_face_detail_review</c>. Its alpha fades out inside where the lip map's
/// rectangle (its non-black bounding box) lands, so no rectangle edge shows. <c>lipDetail</c>: false writes none (default
/// true). <c>lipAlpha</c>: <c>lips</c> (default: VaM's Lips surface from the G2F UV data, full strength out to <c>lipDilate</c>
/// past its edge, then feathered over <c>lipFeather</c>) or <c>rectangle</c> (all of where the rectangle lands, feathered).
/// <c>lipDilate</c>: in texels at 4096, negative inside the Lips surface's edge (default −4, so the default feather straddles
/// the edge and carries little of the source's skin; −64 to 128). <c>lipFeather</c>: in texels at 4096 (default 8; 0 to 128). <c>lipSlot</c>:
/// <c>detail</c> (default) or <c>decal</c>, the slot it is meant for; it names the file (<c>_face_decal_</c>), the pixels
/// are the same.</item>
/// <item><c>names</c> (T11-10): <c>set</c> (default, and what every job before it means) names outputs after the set, as
/// above; <c>source</c> names each after the file it was made from: <c>&lt;source file&gt;_&lt;hash&gt;.png</c> for a diffuse,
/// <c>_N</c>, <c>_S</c>, <c>_G</c>, <c>_R</c> before the hash for the others (<see cref="ConvertLedger.NameOf"/>). A tile made
/// from several files alike (G3 limbs: arms and legs) keeps the name after the set.</item>
/// <item><c>shareMaps</c> (T11-10): true converts and writes a map once when its source files are the same in several
/// of the job's sets (default false: every set writes all of its maps).</item>
/// <item>With either, the job writes <c>&lt;name&gt;_outputs_&lt;hash&gt;.json</c> (<see cref="ConvertRecord"/>): every set,
/// complete, with the file of each of its maps. The names don't say it, so what uses the outputs reads this.</item>
/// <item><c>classRules</c> (T11-10): which version of the class rules classes the files <c>classes</c> leaves empty
/// (<see cref="SetClassifier.LatestRules"/>; default 1, the rules before this parameter).</item>
/// <item>A set job with several plain heads named for different characters (T11-10, <see cref="SetCharacters"/>) converts a
/// base set per character: its own head with the maps the characters share. Its make-up faces, lip maps and eye maps go
/// with the head of the same name.</item>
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
            "bumpStrength", "normalConvention", "outputNormalConvention", "rotateNormals", "nailFix", "nailSmoothing", "variants", "classes",
            "eyeResolution", "convertSclera", "scleraFill", "scleraColor", "sclera",
            "makeupDetail", "makeupThreshold", "makeupClose", "makeupFeather",
            "lipDetail", "lipAlpha", "lipDilate", "lipFeather", "lipSlot", "names", "shareMaps", "classRules"];

    /// <summary><c>names</c>: outputs named after the set (the default) or after their source files (T11-10).</summary>
    public const string NamesSet = "set", NamesSource = "source";

    /// <summary>The map name an eye map takes in <c>maps</c> (T11-11); the route's own maps never use it.</summary>
    public const string EyeMap = "eyes";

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

        // T11-13: "classes" makes it a set job: every input classed (plain map, make-up, lips, eyes,
        // bump, ...), the plan made from the classes. It replaces "maps", "types" and "variants".
        var classesText = p.GetString("classes", null);
        List<SetClass?>? givenClasses = null;
        List<string> allMaps = [];
        List<MapType> allTypes = [];
        List<(string? Suffix, List<int> Inputs)> variants = [];
        int? eyeInput = null;
        if (classesText is not null)
        {
            if (p.Has("maps") || p.Has("types") || p.Has("variants"))
                throw new JobException("convert: \"classes\" (a set job) replaces \"maps\", \"types\" and \"variants\"; give one or the other.");
            givenClasses = Classes(classesText, table, context.Inputs.Count);
        }
        else
        {
            allMaps = Names(p.GetString("maps", null) ?? throw new JobException($"convert: set \"maps\", the route map of each input ({string.Join(",", routeMaps)})."));
            if (allMaps.Count != context.Inputs.Count)
                throw new JobException($"convert: {context.Inputs.Count} input(s) but \"maps\" names {allMaps.Count}.");
            foreach (var map in allMaps)
            {
                if (!routeMaps.Contains(map, StringComparer.OrdinalIgnoreCase) && !string.Equals(map, EyeMap, StringComparison.OrdinalIgnoreCase))
                    throw new JobException($"convert: route {routeId} has no {map} map; its maps are {string.Join(", ", routeMaps)} (and {EyeMap} for an eye map).");
            }
            allTypes = Types(p.GetString("types", null), allMaps.Count);
            // T11-11: an eye map converts on its own, into VaM's eye layout; the skin sets leave it out.
            var eyes = Enumerable.Range(0, allMaps.Count).Where(i => string.Equals(allMaps[i], EyeMap, StringComparison.OrdinalIgnoreCase)).ToList();
            if (eyes.Count > 1)
                throw new JobException($"convert: \"maps\" names {EyeMap} {eyes.Count} times; convert several eye maps with a set job (\"classes\").");
            if (eyes.Count == 1)
            {
                eyeInput = eyes[0];
                if (allTypes[eyeInput.Value] != MapType.Diffuse)
                    throw new JobException($"convert: an eye map converts as a diffuse image, not {SkinMaps.Name(allTypes[eyeInput.Value])}.");
                if (table.Eyes is null)
                    throw new JobException($"convert: route {routeId}'s tile table has no eye surfaces.");
            }
            // T11-10: one output set per variant; a job without "variants" is one set of every input.
            variants = Variants(p.GetString("variants", null), allMaps.Count);
            if (eyeInput is { } eye)
            {
                if (p.GetString("variants", null) is { } variantText && variantText.Split(',')[eye].Trim().Length > 0)
                    throw new JobException("convert: \"variants\" can't name an eye map; it converts once.");
                variants = variants.Select(v => (v.Suffix, v.Inputs.Where(i => i != eye).ToList())).ToList();
                if (variants.All(v => v.Inputs.Count == 0))
                    variants = [];
            }
            foreach (var variant in variants)
                CheckSet(routeId, routeMaps, variant.Inputs.Select(i => allMaps[i]).ToList(), variant.Inputs.Select(i => allTypes[i]).ToList(), variant.Suffix);
        }
        var bumpStrength = p.GetDouble("bumpStrength", MapSampler.DefaultBumpStrengthMm);
        if (!double.IsFinite(bumpStrength) || bumpStrength <= 0 || bumpStrength > MapSampler.MaxBumpStrengthMm)
            throw new JobException($"convert: bumpStrength is in mm, above 0 and at most {MapSampler.MaxBumpStrengthMm}, not {bumpStrength.ToString(CultureInfo.InvariantCulture)}.");
        var sourceText = p.GetString("normalConvention", null)?.Trim().ToLowerInvariant();
        NormalConvention? givenConvention = sourceText is null or "auto" ? null : Convention(sourceText, "normalConvention");
        var outputConvention = Convention(p.GetString("outputNormalConvention", null), "outputNormalConvention");
        var rotateNormals = p.GetBool("rotateNormals", true);
        var nailFix = p.GetBool("nailFix", NailFixByDefault(table.RouteId));
        var nailSmoothing = p.GetDouble("nailSmoothing", NailFixOptions.DefaultSmoothingPx);
        if (!double.IsFinite(nailSmoothing) || nailSmoothing < 0 || nailSmoothing > NailFixOptions.MaxSmoothingPx)
            throw new JobException($"convert: nailSmoothing is in texels at 4096, 0 to {NailFixOptions.MaxSmoothingPx}, not {nailSmoothing.ToString(CultureInfo.InvariantCulture)}.");

        var eyeResolution = p.GetInt("eyeResolution", EyeOptions.DefaultResolution);
        if (eyeResolution is < ConversionOptions.MinResolution or > ConversionOptions.MaxResolution)
            throw new JobException($"convert: eyeResolution {eyeResolution} is out of range ({ConversionOptions.MinResolution} to {ConversionOptions.MaxResolution}).");
        var convertSclera = p.GetBool("convertSclera", true);
        var scleraPerInput = ScleraPerInput(p.GetString("sclera", null), context.Inputs.Count);
        var scleraFill = (p.GetString("scleraFill", null) ?? EyeOptions.Name(ScleraFill.Neutral)).Trim().ToLowerInvariant() switch
        {
            "neutral" => ScleraFill.Neutral,
            "transparent" => ScleraFill.Transparent,
            var other => throw new JobException($"convert: scleraFill is neutral or transparent, not \"{other}\"."),
        };
        var scleraColorText = p.GetString("scleraColor", null) ?? EyeOptions.DefaultScleraColor;
        var scleraColor = UvWire.ParseColor(scleraColorText) ?? throw new JobException($"convert: scleraColor is a colour written #rrggbb, not \"{scleraColorText}\".");

        // T11-14: the make-up detail maps of a set job.
        MakeupDetailOptions? makeup = null;
        if (p.GetBool("makeupDetail", true))
        {
            makeup = new MakeupDetailOptions
            {
                Threshold = p.GetDouble("makeupThreshold", MakeupDetailOptions.DefaultThreshold),
                ClosePx = p.GetDouble("makeupClose", MakeupDetailOptions.DefaultClosePx),
                FeatherPx = p.GetDouble("makeupFeather", MakeupDetailOptions.DefaultFeatherPx),
            };
            if (makeup.Problem() is { } problem)
                throw new JobException("convert: " + problem);
        }

        // T11-15: the lip maps' detail maps of a set job.
        LipDetailOptions? lips = null;
        if (p.GetBool("lipDetail", true))
        {
            lips = new LipDetailOptions
            {
                Alpha = (p.GetString("lipAlpha", null) ?? "lips").Trim().ToLowerInvariant() switch
                {
                    "lips" => LipAlphaSource.Lips,
                    "rectangle" => LipAlphaSource.Rectangle,
                    var other => throw new JobException($"convert: lipAlpha is lips or rectangle, not \"{other}\"."),
                },
                DilatePx = p.GetDouble("lipDilate", LipDetailOptions.DefaultDilatePx),
                FeatherPx = p.GetDouble("lipFeather", LipDetailOptions.DefaultFeatherPx),
                Slot = (p.GetString("lipSlot", null) ?? "detail").Trim().ToLowerInvariant() switch
                {
                    "detail" => LipSlot.Detail,
                    "decal" => LipSlot.Decal,
                    var other => throw new JobException($"convert: lipSlot is detail or decal, not \"{other}\"."),
                },
            };
            if (lips.Problem() is { } problem)
                throw new JobException("convert: " + problem);
        }

        var sourceNames = (p.GetString("names", null) ?? NamesSet).Trim().ToLowerInvariant() switch
        {
            NamesSet => false,
            NamesSource => true,
            var other => throw new JobException($"convert: names is {NamesSet} or {NamesSource}, not \"{other}\"."),
        };
        var shareMaps = p.GetBool("shareMaps", false);
        var classRules = p.GetInt("classRules", 1);
        if (classRules is < 1 or > SetClassifier.LatestRules)
            throw new JobException($"convert: classRules is 1 to {SetClassifier.LatestRules}, not {classRules}.");

        var tiles = Tiles(p.GetString("tiles", null));
        var resolution = p.GetInt("resolution", 4096);
        if (resolution is < ConversionOptions.MinResolution or > ConversionOptions.MaxResolution)
            throw new JobException($"convert: resolution {resolution} is out of range ({ConversionOptions.MinResolution} to {ConversionOptions.MaxResolution}).");
        var bitDepth = p.GetInt("bitDepth", 8);
        if (bitDepth is not (8 or 16))
            throw new JobException($"convert: bitDepth is 8 or 16, not {bitDepth}.");
        // A set job's default name comes from its plain images' names (below).
        var givenName = p.GetString("name", null);
        var baseName = givenName ?? "converted";
        if (string.IsNullOrWhiteSpace(baseName) || baseName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || baseName is "." or "..")
            throw new JobException($"convert: \"{baseName}\" can't be an output name.");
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

        var route = scan.Route(table.RouteId)!;
        // One cache for every variant: the correspondence is built (or read) once, the other sets only sample.
        var settings = new Settings(route.Route.Id, route.Route.Name, table, source, resolution, bitDepth, padSource, review, bumpStrength,
            givenConvention, outputConvention, rotateNormals, nailFix, nailSmoothing,
            cacheFolder is null ? null : new CorrespondenceCache(cacheFolder), cacheFolder is null ? null : new UvMapCache(cacheFolder),
            new EyeSettings(eyeResolution, convertSclera, scleraPerInput, scleraFill, scleraColor), makeup, lips,
            sourceNames, shareMaps, SourceFileNames.Of(context.Job.Inputs));
        if (givenClasses is not null)
        {
            RunSet(context, settings, givenClasses, classRules, tiles, givenName);
            return;
        }
        var sets = variants.Select(v => new ConvertSetInputs(v.Suffix is null ? baseName : $"{baseName}_{v.Suffix}", v.Suffix, v.Inputs,
            v.Inputs.Select(i => allMaps[i]).ToList(), v.Inputs.Select(i => allTypes[i]).ToList())).ToList();
        var ledger = new ConvertLedger(sets, settings.Stems);
        var record = new List<ConvertRecordSet>();
        for (var v = 0; v < sets.Count; v++)
        {
            var set = sets[v];
            string[] header = set.Label is null
                ? []
                : [$"variant {set.Label} ({v + 1} of {sets.Count}): the inputs below; every variant of the job shares the inputs it doesn't replace."];
            var converted = ConvertOne(context, settings, set, ledger, tiles, header,
                set.Label is null ? "Converting the tiles" : $"Converting the tiles ({set.Label})", null);
            record.Add(new ConvertRecordSet(set.Name, ConvertRecord.Skin, converted.Maps));
        }
        if (eyeInput is { } eyeIndex)
        {
            // The eye socket reads the skin's own head or face image: the first diffuse input of that map.
            var skin = table.Eyes!.SkinMaps
                .Select(m => Enumerable.Range(0, allMaps.Count).FirstOrDefault(i => i != eyeIndex && allTypes[i] == MapType.Diffuse
                    && string.Equals(allMaps[i], m, StringComparison.OrdinalIgnoreCase), -1) is var k and >= 0 ? (Map: m, Input: context.Inputs[k]) : default)
                .Where(x => x.Map is not null).ToList();
            var (_, file) = ConvertEyes(context, settings, eyeIndex, skin, baseName, "Converting the eye map");
            record.Add(EyeRecord(context, eyeIndex, skin, baseName, file));
        }
        WriteRecord(context, settings, baseName, record);
    }

    /// <summary>The run's record (T11-10), for a job whose names or shared maps need it.</summary>
    private static void WriteRecord(JobContext context, Settings s, string name, IReadOnlyList<ConvertRecordSet> sets)
    {
        if (s.SourceNames || s.ShareMaps)
            context.Output.Write(name + ConvertRecord.FileStem, ".json", new UTF8Encoding(false).GetBytes(new ConvertRecord(sets).ToJson()));
    }

    private static ConvertRecordSet EyeRecord(JobContext context, int input, IReadOnlyList<(string Map, JobInput Input)> skin, string name, string file) =>
        new(name, ConvertRecord.Eyes, [new ConvertRecordMap(ConvertRecord.EyeTile, TextureSlots.Diffuse, file,
            [Path.GetFileName(context.Inputs[input].Source), .. skin.Select(x => Path.GetFileName(x.Input.Source))])]);

    /// <summary>The eye maps' options of one job (T11-11).</summary>
    private sealed record EyeSettings(int Resolution, bool ConvertSclera, IReadOnlyList<bool?> ScleraPerInput, ScleraFill Fill, (float R, float G, float B) Color)
    {
        /// <summary>Whether input <paramref name="input"/>'s sclera converts: its own entry, else the job's.</summary>
        public bool Sclera(int input) => ScleraPerInput.Count > input && ScleraPerInput[input] is { } own ? own : ConvertSclera;
    }

    /// <summary>
    /// Converts one eye map (T11-11) and writes <c>&lt;name&gt;_eyes_D</c>, its review sheet (the source, the
    /// result, the result under VaM's eye wireframe) and its report. <paramref name="skin"/> holds the
    /// skin images the eye socket may read (head or face).
    /// </summary>
    private static (ConvertedEyes Eyes, string File) ConvertEyes(JobContext context, Settings s, int input, IReadOnlyList<(string Map, JobInput Input)> skin, string name, string step)
    {
        var e = s.Eyes;
        var sclera = e.Sclera(input);
        var eyeInput = context.Inputs[input];
        context.Report($"Reading {Path.GetFileName(eyeInput.Source)}");
        var eyes = eyeInput.LoadImage().Image;
        var skinImages = new Dictionary<string, PlanarImage>(StringComparer.OrdinalIgnoreCase);
        var report = new StringBuilder();
        report.AppendLine(Invariant($"vmtex convert: eye map, route {s.RouteId} ({s.RouteName}), {e.Resolution} px, {s.BitDepth}-bit"));
        report.AppendLine(Invariant($"  eyes   {Path.GetFileName(eyeInput.Source)}  ({eyes.Width}x{eyes.Height})"));
        foreach (var (map, skinInput) in skin)
        {
            context.Report($"Reading {Path.GetFileName(skinInput.Source)}");
            var image = skinInput.LoadImage().Image;
            skinImages[map] = image;
            report.AppendLine(Invariant($"  {map,-6} {Path.GetFileName(skinInput.Source)}  ({image.Width}x{image.Height}), for the eye socket"));
        }
        report.AppendLine(sclera
            ? "sclera: converted"
            : $"sclera: NOT converted, the iris half only; the sclera half is {(e.Fill == ScleraFill.Neutral ? "a plain neutral sclera" : "transparent")}");
        context.Report(step);
        var options = new EyeOptions
        {
            Resolution = e.Resolution,
            ConvertSclera = sclera,
            ScleraFill = e.Fill,
            ScleraColor = e.Color,
            PadSource = s.PadSource,
            Cancellation = context.Cancellation,
        };
        var converted = EyeConverter.Convert(s.Source, eyes, skinImages, options, s.Correspondences, s.UvMaps);
        report.AppendLine("coverage (texels that found no source are filled by padding):");
        report.AppendLine("  " + converted.Coverage);
        foreach (var note in converted.Notes)
            report.AppendLine("note: " + note);
        if (converted.Coverage.Flagged)
            report.AppendLine(Invariant($"{FlaggedLine} more than {TileCoverage.FlagPercent} % of the eye map's texels found no source. Check the review sheet."));

        var png = ImageIO.EncodePng(converted.Image, s.BitDepth);
        byte[]? sheetPng = null;
        if (s.Review)
        {
            var sheet = new ReviewSheet($"convert {s.RouteId} ({s.RouteName}), eye map {e.Resolution} px: {name}: the source, the result, the result under VaM's eye wireframe", 3, EyeSheetCell);
            sheet.Add($"source: {Path.GetFileName(eyeInput.Source)}", SheetImages.ToRgb(SheetImages.Fit(eyes, EyeSheetCell, EyeSheetCell)));
            sheet.Add("converted (G2F eye layout)", SheetImages.ToRgb(SheetImages.Fit(converted.Image, EyeSheetCell, EyeSheetCell)));
            sheet.Add("converted, VaM's eye wireframe", EyeConverter.Overlay(s.Source, converted.Image, EyeSheetCell));
            sheetPng = ImageIO.EncodePng(sheet.Render());
        }
        var written = context.Output.Write(s.SourceNames ? s.Stems[input] : $"{name}_eyes_D", ".png", png);
        if (sheetPng is not null)
            context.Output.Write($"{name}_eyes_review", ".png", sheetPng);
        context.Output.Write($"{name}_eyes_report", ".txt", new UTF8Encoding(false).GetBytes(report.ToString().Replace("\r\n", "\n")));
        return (converted, Path.GetFileName(written.Path));
    }

    private const int EyeSheetCell = 768;

    /// <summary>"sclera": per input <c>on</c>, <c>off</c> or empty (the job's <c>convertSclera</c>); none given: all empty.</summary>
    private static IReadOnlyList<bool?> ScleraPerInput(string? text, int count)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];
        var entries = text.Split(',', StringSplitOptions.TrimEntries);
        if (entries.Length != count)
            throw new JobException($"convert: {count} input(s) but \"sclera\" has {entries.Length} entries.");
        return entries.Select(e => e.ToLowerInvariant() switch
        {
            "" => (bool?)null,
            "on" or "true" => true,
            "off" or "false" => false,
            _ => throw new JobException($"convert: \"sclera\" entries are on, off or empty, not \"{e}\"."),
        }).ToList();
    }

    /// <summary>What every set of one job shares: the route, the converter's options and the caches.</summary>
    private sealed record Settings(string RouteId, string RouteName, TileTable Table, ConverterSource Source, int Resolution, int BitDepth,
        bool PadSource, bool Review, double BumpStrength, NormalConvention? GivenConvention, NormalConvention OutputConvention,
        bool RotateNormals, bool NailFix, double NailSmoothing, CorrespondenceCache? Correspondences, UvMapCache? UvMaps, EyeSettings Eyes,
        MakeupDetailOptions? Makeup, LipDetailOptions? Lips, bool SourceNames, bool ShareMaps, IReadOnlyList<string> Stems);

    /// <summary>What a converted set came to: the converter's summary, the tiles converted now, and every map of the set with its file.</summary>
    private sealed record SetResult(ConversionSummary Summary, List<ConvertedTile> Written, IReadOnlyList<ConvertRecordMap> Maps);

    /// <summary>
    /// Converts one output set: reads its inputs, runs the converter on <paramref name="tiles"/> and
    /// writes <c>&lt;name&gt;_&lt;tile&gt;_&lt;type&gt;</c> per tile, the review sheets and the report.
    /// <paramref name="keep"/> (a set job's variant) sees each converted tile before it is encoded: it
    /// returns why to leave the tile out, or null to write it (and may change its image, as a lip map
    /// does); <paramref name="onTile"/> sees each tile written. <paramref name="variant"/> is the variant's own input.
    /// </summary>
    /// <remarks>
    /// With <c>shareMaps</c>, a set after the first converts only the maps <paramref name="ledger"/> hasn't
    /// got: the images those need are read, and the rest of the set is the earlier sets' files.
    /// </remarks>
    private static SetResult ConvertOne(JobContext context, Settings s, ConvertSetInputs set, ConvertLedger ledger, IReadOnlyList<VamTile> tiles,
        IReadOnlyList<string> header, string step, Func<ConvertedTile, string?>? keep, Action<ConvertedTile>? onTile = null, int? variant = null)
    {
        var (name, maps, types) = (set.Name, set.Maps, set.Types);
        var inputs = set.Inputs.Select(i => context.Inputs[i]).ToList();
        var sharing = s.ShareMaps && variant is null && ledger.HasSets;
        var sourceConvention = s.GivenConvention;
        var report = new StringBuilder();
        report.AppendLine(Invariant($"vmtex convert: route {s.RouteId} ({s.RouteName}), {s.Resolution} px, {s.BitDepth}-bit"));
        foreach (var line in header)
            report.AppendLine(line);
        // The set's images: all of them for a set converted whole, only those the tiles left to do need otherwise.
        var sizes = new Dictionary<int, (int Width, int Height)>();
        PlanarImage LoadInput(int i)
        {
            context.Report($"Reading {Path.GetFileName(inputs[i].Source)}");
            var image = inputs[i].LoadImage().Image;
            sizes[i] = (image.Width, image.Height);
            return image;
        }
        SkinMaps LoadSkin(Func<int, bool> wanted)
        {
            // Images are read again for each set: the converter pads them in place.
            var skin = new SkinMaps();
            foreach (var type in types.Distinct().Order())
            {
                for (var i = 0; i < maps.Count; i++)
                {
                    if (types[i] == type && wanted(i))
                        skin.Add(type, maps[i], LoadInput(i));
                }
            }
            return skin;
        }
        var whole = sharing ? null : LoadSkin(_ => true);
        var sourcesAt = report.Length; // the source map list, written below once every size is known
        var hasNormal = types.Contains(MapType.Normal) || types.Contains(MapType.Bump);
        if (types.Contains(MapType.Normal) && sourceConvention is null)
        {
            // Read once per set of normal maps: a set sharing them all with an earlier one has the same answer.
            var key = string.Join(",", Enumerable.Range(0, maps.Count).Where(i => types[i] == MapType.Normal).Select(i => $"{maps[i]}:{set.Inputs[i]}").Order(StringComparer.Ordinal));
            if (!ledger.Conventions.TryGetValue(key, out var known))
            {
                var normals = whole?.Of(MapType.Normal).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase)
                    ?? Enumerable.Range(0, maps.Count).Where(i => types[i] == MapType.Normal).ToDictionary(i => maps[i], LoadInput, StringComparer.OrdinalIgnoreCase);
                var lines = new List<string>();
                var detection = NormalConventionDetector.DetectEach(normals
                    .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => (kv.Key, (PlanarImage?)kv.Value)));
                foreach (var (mapName, each) in detection.Maps)
                    lines.Add($"  normal map {mapName,-6} convention check: {each}");
                var vote = detection.Pooled;
                lines.Add(vote.Convention is { } found
                    ? $"normal maps: convention detected as {Name(found)}, all maps pooled ({vote})."
                    : $"normal maps: convention UNCERTAIN, {vote.Doubt} (all maps pooled: {vote}); read as VaM's {Name(NormalDefaults.VaM)}, a fallback, not a finding. Set normalConvention if that is wrong.");
                known = (vote.Convention ?? NormalDefaults.VaM, lines);
                ledger.Conventions[key] = known;
            }
            sourceConvention = known.Convention;
            known.Lines.ForEach(line => report.AppendLine(line));
        }
        var convention = (sourceConvention ?? NormalDefaults.VaM).ToString();
        if (types.Contains(MapType.Normal))
            report.AppendLine(Invariant($"normal maps: read as {Name(sourceConvention!.Value)}, turned into the target's tangent frames: {(s.RotateNormals ? "yes" : "NO (control)")}"));
        if (types.Contains(MapType.Bump))
            report.AppendLine(Invariant($"bump maps: converted to normals in the target layout, a full step = {s.BumpStrength:0.###} mm"));
        if (types.Contains(MapType.Normal) && types.Contains(MapType.Bump))
            report.AppendLine("normal and bump maps are combined into one normal map (slopes added).");
        if (hasNormal)
            report.AppendLine($"normal map written as {Name(s.OutputConvention)}.");

        var sheet = s.Review ? new ConversionSheet($"convert {s.RouteId} ({s.RouteName}), {s.Resolution} px: {name}") : null;
        var normalSheet = s.Review && hasNormal
            ? new ConversionSheet($"convert {s.RouteId} ({s.RouteName}), {s.Resolution} px: {name}, normal map relit on grey, {Relight.Describe(Relight.CompareAzimuth)}")
            : null;
        ConversionOptions Options(IReadOnlyList<VamTile> these) => new()
        {
            Resolution = s.Resolution,
            Tiles = these,
            PadSource = s.PadSource,
            RotateNormals = s.RotateNormals,
            SourceNormalConvention = sourceConvention ?? NormalDefaults.VaM,
            OutputNormalConvention = s.OutputConvention,
            BumpStrengthMm = (float)s.BumpStrength,
            NailFix = s.NailFix ? new NailFixOptions { SmoothingPx = (float)s.NailSmoothing } : null,
            Cancellation = context.Cancellation,
        };
        // Tiles are encoded as they finish but written only once every tile has succeeded, so a
        // failing tile (a kit check, a damaged file) never leaves a partial set on disk.
        var encoded = new List<(string Tile, MapType Layer, byte[] Png)>();
        var frameLines = new List<string>();
        var leftOut = new List<string>();
        var written = new List<ConvertedTile>();
        context.Report(step);
        void OnConverted(ConvertedTile tile, IReadOnlyList<MapType>? layers)
        {
            context.Report($"Converted {tile.Tile.Name}");
            if (keep?.Invoke(tile) is { } why)
            {
                leftOut.Add($"  {tile.Tile.Name}: {why}");
                return;
            }
            if (s.SourceNames || s.ShareMaps)
                ledger.Learn(tile);
            // Without the correspondence: the list lives until every tile is done, and only the
            // callback (T11-15) needs where each texel read its source.
            written.Add(tile with { Correspondence = null, SourceOffsets = null });
            // The converter always samples the diffuse; a set that only has another map of its own doesn't write it again.
            if (layers is null || layers.Contains(MapType.Diffuse))
                encoded.Add((tile.Tile.Name, MapType.Diffuse, ImageIO.EncodePng(tile.Image, s.BitDepth)));
            foreach (var (type, layer) in tile.Layers.OrderBy(kv => kv.Key))
                encoded.Add((tile.Tile.Name, type, ImageIO.EncodePng(layer, s.BitDepth)));
            if (tile.Frames is { } frames)
                frameLines.Add($"  {tile.Tile.Name}: {frames}");
            if (sheet is not null)
            {
                var tileMaps = s.UvMaps?.GetOrBuild(s.Source.Target, tile.Tile, s.Resolution)
                    ?? UvTileMapBuilder.Build(s.Source.Target.Geometry, s.Source.Target.UvSet, tile.Tile, s.Resolution);
                sheet.Add(tile, tileMaps);
                if (normalSheet is not null && tile.Layers.TryGetValue(MapType.Normal, out var normal))
                {
                    var relit = Relight.Render(NormalSlopes.Decode(normal, s.OutputConvention), Relight.CompareAzimuth);
                    normalSheet.Add(tile, tileMaps, relit);
                }
            }
            onTile?.Invoke(tile);
        }

        ConversionSummary summary;
        if (whole is not null)
        {
            summary = SkinConverter.Convert(s.Source, whole, Options(tiles), tile => OnConverted(tile, null), s.Correspondences, s.UvMaps);
        }
        else
        {
            summary = new ConversionSummary(s.Source.RouteId, s.Resolution, [], []);
            var work = ledger.Work(set, tiles, s.Table, convention, out var lacking);
            foreach (var w in work)
            {
                bool Wanted(int i) => types[i] == MapType.Diffuse ? ReadsMap(i) : w.Layers.Contains(types[i] == MapType.Bump ? MapType.Normal : types[i]) && ReadsMap(i);
                bool ReadsMap(int i) => w.Maps.Contains(maps[i], StringComparer.OrdinalIgnoreCase);
                bool IsNormal(int i) => types[i] is MapType.Normal or MapType.Bump;
                // A flat normal tile (none of the maps it reads has one) still needs the set's normal maps to be there.
                var flat = w.Layers.Contains(MapType.Normal) && !Enumerable.Range(0, maps.Count).Any(i => IsNormal(i) && ReadsMap(i));
                var part = SkinConverter.Convert(s.Source, LoadSkin(i => Wanted(i) || (flat && IsNormal(i))), Options(w.Tiles), tile => OnConverted(tile, w.Layers), s.Correspondences, s.UvMaps);
                summary = summary with
                {
                    Coverage = [.. summary.Coverage, .. part.Coverage],
                    Warnings = summary.Warnings.Union(part.Warnings).ToList(),
                    Nails = [.. summary.Nails, .. part.Nails],
                    Skipped = [.. summary.Skipped, .. part.Skipped],
                };
            }
            summary = summary with { Skipped = [.. summary.Skipped, .. lacking] };
        }

        var sources = new StringBuilder();
        foreach (var type in types.Distinct().Order())
        {
            sources.AppendLine($"source maps ({SkinMaps.Name(type)}):");
            for (var i = 0; i < maps.Count; i++)
            {
                if (types[i] == type)
                    sources.AppendLine(Invariant($"  {maps[i],-6} {Path.GetFileName(inputs[i].Source)}  ") + (sizes.TryGetValue(i, out var size) ? Invariant($"({size.Width}x{size.Height})") : "(read for an earlier set)"));
            }
        }
        report.Insert(sourcesAt, sources.ToString());

        if (frameLines.Count > 0)
        {
            report.AppendLine("normal map frames (how far the source frames turn into the target's):");
            frameLines.ForEach(line => report.AppendLine(line));
        }
        if (s.NailFix)
        {
            report.AppendLine(Invariant($"fingernail fix: on, nails read the source's fingertip nail area, smoothed with sigma {s.NailSmoothing:0.##} px at 4096:"));
            if (summary.Nails.Count == 0)
                report.AppendLine("  no tile with nails was converted.");
            foreach (var nail in summary.Nails)
                report.AppendLine("  " + nail);
        }
        else if (string.Equals(s.Table.RouteId, NailFixRoute, StringComparison.OrdinalIgnoreCase))
        {
            report.AppendLine("fingernail fix: OFF (nailFix false), the nails are as the route converts them: soft, read from an empty area of the source.");
        }
        if (summary.Skipped.Count > 0)
        {
            report.AppendLine("tiles not converted (the skin has no diffuse image for a map they read):");
            foreach (var skip in summary.Skipped)
                report.AppendLine("  " + skip);
        }
        if (leftOut.Count > 0)
        {
            report.AppendLine("tiles converted but not written:");
            leftOut.ForEach(line => report.AppendLine(line));
        }
        report.AppendLine(sharing ? "coverage of the tiles converted for this set (texels that found no source are filled by padding):"
            : "coverage (texels that found no source are filled by padding):");
        foreach (var c in summary.Coverage)
            report.AppendLine("  " + c);
        if (summary.Flagged)
            report.AppendLine(Invariant($"{FlaggedLine} more than {TileCoverage.FlagPercent} % of a tile's texels found no source. Check the review sheet."));
        if (!s.PadSource)
            report.AppendLine("note: source padding is off; gutter colour can bleed in at source seams.");
        foreach (var warning in summary.Warnings)
            report.AppendLine("warning: " + warning);

        // A set whose every map is an earlier one's has nothing of its own to show.
        if (written.Count == 0 && sharing)
            sheet = null;
        if (sharing && !written.Any(t => t.Layers.ContainsKey(MapType.Normal)))
            normalSheet = null;
        var sheetPng = sheet is null ? null : ImageIO.EncodePng(sheet.Render());
        var normalSheetPng = normalSheet is null ? null : ImageIO.EncodePng(normalSheet.Render());
        var own = new Dictionary<(string Tile, MapType Layer), ConvertRecordMap>();
        foreach (var (tile, layer, png) in encoded)
        {
            var mapName = s.SourceNames ? ledger.NameOf(set, tile, layer, variant) : $"{name}_{tile}_{SkinMaps.Suffix(layer)}";
            var file = context.Output.Write(mapName, ".png", png);
            if (s.SourceNames || s.ShareMaps)
                own[(tile, layer)] = ledger.Wrote(set, tile, layer, convention, Path.GetFileName(file.Path), context.Inputs);
        }
        // Every map of the set: its own files, and the ones an earlier set wrote.
        var complete = new List<ConvertRecordMap>();
        if (s.SourceNames || s.ShareMaps)
        {
            report.AppendLine("files of this set:");
            foreach (var tile in tiles.Where(t => !summary.Skipped.Any(x => string.Equals(x.Tile, t.Name, StringComparison.OrdinalIgnoreCase))))
            {
                foreach (var layer in set.Layers)
                {
                    if (own.TryGetValue((tile.Name, layer), out var mine))
                    {
                        complete.Add(mine);
                        report.AppendLine($"  {tile.Name} {SkinMaps.Name(layer)}: {mine.File}");
                    }
                    else if (sharing && ledger.Shared(set, tile.Name, layer, convention) is { } shared)
                    {
                        complete.Add(shared.Map);
                        report.AppendLine($"  {tile.Name} {SkinMaps.Name(layer)}: {shared.Map.File} (the same file as {shared.Set}'s)");
                    }
                }
            }
        }
        if (sheetPng is not null)
            context.Output.Write($"{name}_review", ".png", sheetPng);
        if (normalSheetPng is not null)
            context.Output.Write($"{name}_review_N", ".png", normalSheetPng);
        context.Output.Write($"{name}_report", ".txt", new UTF8Encoding(false).GetBytes(report.ToString().Replace("\r\n", "\n")));
        return new SetResult(summary, written, complete);
    }

    /// <summary>
    /// A set job (T11-13): classes every input (the job's classes, the classifier for the ones it leaves
    /// empty), plans the base set and a variant per make-up face and lip map (<see cref="SetPlan"/>),
    /// converts them on the shared correspondence, and writes the set report
    /// (<c>&lt;name&gt;_set_&lt;hash&gt;.txt</c>: every file with its class and result) and the set review
    /// sheet (<c>&lt;name&gt;_set_review_&lt;hash&gt;.png</c>: every file with its class, then the outputs).
    /// </summary>
    private static void RunSet(JobContext context, Settings s, List<SetClass?> given, int classRules, IReadOnlyList<VamTile> tiles, string? givenName)
    {
        var inputs = context.Inputs;
        var count = inputs.Count;
        var auto = given.Any(c => c is null);
        // T11-10: with several plain heads given, the images say which one a make-up face of neither's name goes on.
        var faceMap = SetClassifier.FaceMap(s.Table);
        var measure = auto || given.Count(c => c is { Kind: SetKind.Diffuse } && string.Equals(c.Map, faceMap, StringComparison.OrdinalIgnoreCase)) > 1;
        var sheet = s.Review ? new ReviewSheet($"convert set {s.RouteId} ({s.RouteName}), {s.Resolution} px: every file with its class and result, then the outputs", SetSheetColumns, SetSheetCell) : null;
        var thumbs = new PlanarImage?[count];
        var images = new SetImage[count];
        for (var i = 0; i < count; i++)
        {
            SetImageStats? stats = null;
            if (measure || sheet is not null)
            {
                context.Report($"Reading {Path.GetFileName(inputs[i].Source)}");
                var image = inputs[i].LoadImage().Image;
                if (measure)
                    stats = SetImageStats.Measure(image);
                if (sheet is not null)
                    thumbs[i] = SheetImages.Fit(image, SetSheetCell, SetSheetCell);
            }
            images[i] = new SetImage(inputs[i].Source, inputs[i].Name, stats);
        }
        var found = auto ? SetClassifier.Classify(s.Table, images, rules: classRules) : null;
        var classes = new SetClass[count];
        var reasons = new string[count];
        for (var i = 0; i < count; i++)
        {
            classes[i] = given[i] ?? found![i].Class;
            reasons[i] = given[i] is null ? found![i].Reason : "given in the job";
        }

        var name = givenName ?? SetClassifier.CommonName(Enumerable.Range(0, count).Where(i => classes[i].Kind == SetKind.Diffuse).Select(i => inputs[i].Name)) ?? "converted";
        SetPlan plan;
        try
        {
            plan = SetPlan.Build(s.Table, classes, inputs.Select(i => i.Name).ToList(), tiles, name,
                s.SourceNames ? s.Stems : null, images.Select(i => i.Stats).ToList());
        }
        catch (ArgumentException e)
        {
            throw new JobException("convert: " + e.Message, e);
        }

        // Per input: the tiles that read it, per part; and the output thumbnails for the sheet.
        var results = new string?[count];
        var outputs = new List<(string Label, PlanarImage Image)>();
        // T11-14: the base set's converted face tile, kept for the make-up faces' detail maps.
        var detailWanted = s.Makeup is not null && plan.Parts.Any(x => x.Variant is { } m && classes[m].Kind == SetKind.Makeup);
        // T11-15: the lip detail maps' review sheets show the layer over the plain face too.
        var lipWanted = s.Lips is not null && plan.Parts.Any(x => x.Variant is { } l && classes[l].Kind == SetKind.Lips);
        // Only its image: the base tile's other layers (normal, specular, ...) aren't held.
        PlanarImage? plainFace = null;
        var several = plan.Characters.Count > 0;
        var sets = plan.Parts.Select(part => new ConvertSetInputs(part.Name, several && part.Variant is null ? plan.Characters[part.Character].Label : null,
            part.Inputs.Select(x => x.Input).ToList(), part.Inputs.Select(x => x.Map).ToList(), part.Inputs.Select(x => x.Type).ToList())).ToList();
        // The base sets share their maps; a variant converts only its own face.
        var ledger = new ConvertLedger(sets.Where((_, k) => plan.Parts[k].Variant is null).ToList(), s.Stems);
        var record = new List<ConvertRecordSet>();
        for (var k = 0; k < plan.Parts.Count; k++)
        {
            var part = plan.Parts[k];
            string[] header = part.Variant is { } v
                ? [$"set job: {SetClass.Name(classes[v].Kind)} {Path.GetFileName(inputs[v].Source)} in place of the plain {classes[v].Map} image; the tiles that read it, diffuse only ({k + 1} of {plan.Count})."]
                : several
                    ? [$"set job: the base set of {plan.Characters[part.Character].Label}, its own plain maps and the ones the set's {plan.Characters.Count} characters share ({k + 1} of {plan.Count})."]
                    : [$"set job: the base set, every plain map and its other map types ({k + 1} of {plan.Count})."];
            if (part.HeadNote is { } note)
                header = [.. header, note + "."];
            // The plain face to compare with is the part's own character's.
            if (part.Variant is null)
                plainFace = null;
            if (part.Variant is { } lip && classes[lip].Kind == SetKind.Lips)
                header = [.. header, "a lip map: the texels the tile reads from other maps are black, as the lip map is outside the mouth."];
            Func<ConvertedTile, string?>? keep = part.Variant is { } variant ? tile =>
            {
                var map = classes[variant].Map!;
                if (!Reads(tile, map))
                    return $"no texel reads the {map} map; the base set's tile applies";
                if (classes[variant].Kind == SetKind.Lips)
                    BlackOutside(tile, map);
                return null;
            } : null;
            var isMakeup = part.Variant is { } mu && classes[mu].Kind == SetKind.Makeup;
            MakeupDetailWrite? detail = null;
            // T11-15: a lip map's rectangle, from its source image (read here; the converter pads its own copy).
            var isLips = part.Variant is { } lv && classes[lv].Kind == SetKind.Lips && s.Lips is not null;
            LipSource? lipSource = null;
            if (isLips)
            {
                var lipImage = inputs[part.Variant!.Value].LoadImage().Image;
                lipSource = new LipSource(LipDetail.FindRectangle(lipImage), lipImage.Width, lipImage.Height);
            }
            var partLedger = part.Variant is null ? ledger : new ConvertLedger([sets[k]], s.Stems);
            var setResult = ConvertOne(context, s, sets[k], partLedger, part.Tiles, header,
                $"Converting {part.Name} ({k + 1} of {plan.Count})", keep, tile =>
                {
                    if ((detailWanted || lipWanted) && part.Variant is null && IsFaceTile(tile))
                        plainFace = tile.Image;
                    if (isLips && lipSource is { Rectangle: not null } && detail is null && tile.Tile.MaterialGroups.Contains(SetPlan.LipsGroup, StringComparer.OrdinalIgnoreCase))
                        detail = LipDetailFor(context, s, plainFace, tile, classes[part.Variant!.Value].Map!, lipSource, part.Name);
                    if (isMakeup && s.Makeup is not null && plainFace is not null && IsFaceTile(tile))
                        detail = MakeupDetailFor(context, s, plainFace, tile, classes[part.Variant!.Value].Map!, part.Name);
                    if (sheet is null)
                        return;
                    outputs.Add(($"{part.Name}: {tile.Tile.Name} D", SheetImages.Fit(tile.Image, SetSheetCell, SetSheetCell)));
                    foreach (var (type, layer) in tile.Layers.OrderBy(kv => kv.Key))
                        outputs.Add(($"{part.Name}: {tile.Tile.Name} {SkinMaps.Suffix(type)}", SheetImages.Fit(layer, SetSheetCell, SetSheetCell)));
                }, part.Variant);
            var (summary, written) = (setResult.Summary, setResult.Written);
            var recordMaps = setResult.Maps.ToList();
            foreach (var x in part.Inputs)
            {
                // A base input is reported with the base set; one a variant borrows isn't reported again.
                if (part.Variant is { } own && own != x.Input)
                    continue;
                var read = written.Where(t => Reads(t, x.Map)).Select(t => t.Tile.Name).ToList();
                if (several && part.Variant is null && results[x.Input] is { } shared && shared.StartsWith("converted", StringComparison.Ordinal))
                {
                    // A map the characters share: reported with the first, and that the others use it too.
                    results[x.Input] = $"{shared}; also in {part.Name}";
                    continue;
                }
                results[x.Input] = read.Count > 0
                    ? $"converted: {part.Name}, tiles {string.Join(", ", read)} ({SkinMaps.Name(x.Type)}{(x.Type == MapType.Bump ? ", written as the normal map" : "")})" + (part.Variant is not null && part.HeadNote is { } on ? "; " + on : "")
                    : $"not converted: no tile reading the {x.Map} map was converted ({string.Join("; ", summary.Skipped)})";
            }

            // T11-15: the lip map's detail map, or why there is none.
            if (isLips && results[part.Variant!.Value] is { } lipDone && lipDone.StartsWith("converted", StringComparison.Ordinal))
            {
                if (detail is { } d)
                {
                    AddDetail(d, s.Lips is null ? TextureSlots.Detail : LipDetailOptions.Name(s.Lips.Slot));
                    if (d.SheetPng is not null)
                        context.Output.Write(d.Name + "_review", ".png", d.SheetPng);
                    results[part.Variant.Value] = lipDone + "; " + d.Summary;
                    if (sheet is not null)
                        outputs.Add(($"{d.Name} (alpha)", SheetImages.Fit(d.Alpha, SetSheetCell, SetSheetCell)));
                }
                else
                {
                    results[part.Variant.Value] = lipDone + "; no lip detail map: " + (lipSource?.Rectangle is null
                        ? "the lip map is black throughout (no rectangle found)"
                        : "no tile with the lips was written");
                }
            }

            // T11-14: the make-up face's detail map, or why there is none.
            if (isMakeup && s.Makeup is not null && results[part.Variant!.Value] is { } done && done.StartsWith("converted", StringComparison.Ordinal))
            {
                var map = classes[part.Variant.Value].Map!;
                if (detail is { } d)
                {
                    AddDetail(d, TextureSlots.Detail);
                    if (d.SheetPng is not null)
                        context.Output.Write(d.Name + "_review", ".png", d.SheetPng);
                    results[part.Variant.Value] = done + "; " + d.Summary;
                    if (sheet is not null)
                        outputs.Add(($"{d.Name} (alpha)", SheetImages.Fit(d.Alpha, SetSheetCell, SetSheetCell)));
                }
                else
                {
                    var why = !part.Tiles.Any(t => string.Equals(t.Name, FaceTile, StringComparison.OrdinalIgnoreCase))
                        ? "the job's tiles leave out the face tile"
                        : plainFace is null
                            ? $"the set has no plain {map} image (converted on the face tile) to compare it with"
                            : $"its face tile wasn't written (no texel reads the {map} map)";
                    results[part.Variant.Value] = done + "; no make-up detail map: " + why;
                }
            }
            record.Add(new ConvertRecordSet(part.Name, part.Variant is { } own2 ? SetClass.Name(classes[own2].Kind) : ConvertRecord.Skin, recordMaps));

            void AddDetail(MakeupDetailWrite d, string slot)
            {
                var file = context.Output.Write(d.Name, ".png", d.Png);
                recordMaps.Add(new ConvertRecordMap(FaceTile, slot, Path.GetFileName(file.Path), [Path.GetFileName(inputs[part.Variant!.Value].Source)]));
            }
        }

        // Eye maps (T11-11): each on its own, into VaM's eye layout, named after its file.
        for (var k = 0; k < plan.Eyes.Count; k++)
        {
            var eye = plan.Eyes[k];
            var skin = eye.SkinInputs.Select(x => (x.Map, inputs[x.Input])).ToList();
            var (eyeResult, eyeFile) = ConvertEyes(context, s, eye.Input, skin, eye.Name, $"Converting {eye.Name} ({plan.Parts.Count + k + 1} of {plan.Count})");
            results[eye.Input] = $"converted: {eye.Name}, the eye map{(s.Eyes.Sclera(eye.Input) ? "" : ", iris half only (sclera not converted)")}"
                + (skin.Count > 0 ? $"; the eye socket reads {string.Join(", ", skin.Select(x => Path.GetFileName(x.Item2.Source)))}" : "")
                + (eye.HeadNote is { } eyeNote ? "; " + eyeNote : "");
            record.Add(EyeRecord(context, eye.Input, skin, eye.Name, eyeFile));
            if (sheet is not null)
                outputs.Add(($"{eye.Name}: eyes D", SheetImages.ToRgb(SheetImages.Fit(eyeResult.Image, SetSheetCell, SetSheetCell))));
        }

        var report = new StringBuilder();
        report.AppendLine(Invariant($"vmtex convert (set job): route {s.RouteId} ({s.RouteName}), {s.Resolution} px, {count} file(s), {plan.Count} output set(s), name {name}"));
        if (several)
            report.AppendLine($"{plan.Characters.Count} characters, each with its own plain head and the maps they share: "
                + string.Join(", ", plan.Characters.Select(c => $"{c.Label} ({Path.GetFileName(inputs[c.Head].Source)})")));
        report.AppendLine("every file, its class (and how it was found) and its result:");
        var converted = 0;
        for (var i = 0; i < count; i++)
        {
            var result = results[i] ?? (classes[i].Kind == SetKind.Skip ? "skipped: " + reasons[i] : plan.Skipped[i] is { } why ? "skipped: " + why : "skipped");
            if (result.StartsWith("converted", StringComparison.Ordinal))
                converted++;
            report.AppendLine(Invariant($"{i + 1,3}. {Path.GetFileName(inputs[i].Source)}"));
            report.AppendLine($"     class:  {classes[i]} ({reasons[i]})");
            report.AppendLine($"     result: {result}");
            if (record.Count > 0 && (s.SourceNames || s.ShareMaps) && FilesFrom(inputs[i]) is { Length: > 0 } files)
                report.AppendLine($"     files:  {files}");
            sheet?.Add($"{i + 1}. {classes[i]} | {Short(result)} | {Path.GetFileName(inputs[i].Source)}", thumbs[i]!);
        }
        report.AppendLine(Invariant($"{converted} of {count} file(s) converted; each output set's own report has its coverage."));
        if (sheet is not null)
        {
            while (sheet.Count % SetSheetColumns != 0)
                sheet.AddEmpty();
            foreach (var (label, image) in outputs)
                sheet.Add(label, image);
            context.Output.Write($"{name}_set_review", ".png", ImageIO.EncodePng(sheet.Render()));
        }
        context.Output.Write($"{name}_set", ".txt", new UTF8Encoding(false).GetBytes(report.ToString().Replace("\r\n", "\n")));

        WriteRecord(context, s, name, record);

        string FilesFrom(JobInput input) => string.Join(", ", record.SelectMany(x => x.Maps)
            .Where(m => m.From.Count > 0 && string.Equals(m.From[0], Path.GetFileName(input.Source), StringComparison.OrdinalIgnoreCase)).Select(m => m.File).Distinct(StringComparer.OrdinalIgnoreCase));

        static string Short(string result) => result.StartsWith("converted", StringComparison.Ordinal) ? "converted"
            : result.StartsWith("skipped", StringComparison.Ordinal) ? "skipped" : "not converted";
    }

    private const int SetSheetColumns = 4, SetSheetCell = 384;

    /// <summary>The VaM tile a make-up detail map is made on (T11-14): the face, where VaM's face Detail slot goes.</summary>
    public const string FaceTile = "face";

    private static bool IsFaceTile(ConvertedTile tile) => string.Equals(tile.Tile.Name, FaceTile, StringComparison.OrdinalIgnoreCase);

    /// <summary>A make-up detail map ready to write: its name stem, PNG, review sheet, alpha thumbnail source and a line for the set report.</summary>
    private sealed record MakeupDetailWrite(string Name, byte[] Png, byte[]? SheetPng, PlanarImage Alpha, string Summary);

    /// <summary>
    /// T11-14: the detail map of a converted make-up face tile over the base set's converted plain face
    /// tile (both from the same correspondence), on the texels that read the make-up's <paramref name="map"/>.
    /// </summary>
    private static MakeupDetailWrite MakeupDetailFor(JobContext context, Settings s, PlanarImage plain, ConvertedTile makeup, string map, string partName)
    {
        context.Report($"Making the make-up detail map of {partName}");
        var index = MapIndex(makeup, map);
        var region = new bool[makeup.Map.Length];
        var known = new bool[makeup.Map.Length];
        for (var i = 0; i < region.Length; i++)
        {
            known[i] = makeup.Map[i] >= 0;
            region[i] = makeup.Map[i] == index;
        }
        var options = s.Makeup!;
        var result = MakeupDetail.Build(plain, makeup.Image, region, known, options);
        var fidelity = MakeupDetail.Fidelity(result.Detail, plain, makeup.Image, known, s.BitDepth);
        var name = $"{partName}_{makeup.Tile.Name}_detail";
        var sheet = s.Review
            ? ImageIO.EncodePng(MakeupDetailSheet.Render(
                Invariant($"make-up detail map {name}: dE above {options.Threshold:0.##}, closed {options.ClosePx:0.##} px, feathered {options.FeatherPx:0.##} px (at 4096); straight alpha"),
                plain, makeup.Image, result.Detail, region))
            : null;
        var summary = Invariant($"make-up detail map {name} ({result.Detail.Width} px RGBA): alpha over {result.AlphaPercent:0.0} % of the {map} map's texels ")
            + Invariant($"({result.CoreTexels} opaque), dE above {options.Threshold:0.##}, closed {options.ClosePx:0.##} px, feathered {options.FeatherPx:0.##} px; ")
            + Invariant($"over the plain face it gives back the make-up face within mean dE {fidelity.Mean:0.00} (max {fidelity.Max:0.0}) inside the alpha");
        if (result.AlphaTexels == 0)
            summary += "; the make-up face doesn't differ from the plain face above the threshold, so the map is transparent";
        return new MakeupDetailWrite(name, ImageIO.EncodePng(result.Detail, s.BitDepth), sheet,
            PlanarImage.FromPlanes(result.Detail.Width, result.Detail.Height, result.Detail[3]), summary);
    }

    /// <summary>A lip map's painted rectangle (null when it is black throughout) and its image size.</summary>
    private sealed record LipSource(SourceRectangle? Rectangle, int Width, int Height);

    /// <summary>
    /// T11-15: the lip detail map of a converted lip map tile (black outside the lip map's map): alpha from
    /// VaM's Lips surface (the tile's UV maps, from the G2F UV data) or the rectangle, inside where the
    /// lip map's rectangle lands. <paramref name="plain"/>, the set's plain face when it has one, is only
    /// for the review sheet.
    /// </summary>
    private static MakeupDetailWrite LipDetailFor(JobContext context, Settings s, PlanarImage? plain, ConvertedTile lip, string map, LipSource source, string partName)
    {
        context.Report($"Making the lip detail map of {partName}");
        var options = s.Lips!;
        var index = MapIndex(lip, map);
        var n = lip.Image.Width;
        var region = new bool[lip.Map.Length];
        var known = new bool[lip.Map.Length];
        for (var i = 0; i < region.Length; i++)
        {
            known[i] = lip.Map[i] >= 0;
            region[i] = lip.Map[i] == index;
        }
        var landed = LipDetail.Landed(lip, index, source.Rectangle!, source.Width, source.Height);
        bool[]? lipsSurface = null;
        if (options.Alpha == LipAlphaSource.Lips)
        {
            // VaM's Lips surface, read from the G2F UV data at run time (never a table in the code).
            var target = s.UvMaps?.GetOrBuild(s.Source.Target, lip.Tile, n)
                ?? UvTileMapBuilder.Build(s.Source.Target.Geometry, s.Source.Target.UvSet, lip.Tile, n);
            var id = Array.FindIndex(target.SurfaceNames, x => string.Equals(x, SetPlan.LipsGroup, StringComparison.OrdinalIgnoreCase));
            if (id >= 0)
            {
                lipsSurface = new bool[target.TexelCount];
                var surface = target.Surface;
                for (var i = 0; i < lipsSurface.Length; i++)
                    lipsSurface[i] = surface[i] == id;
            }
        }
        var result = LipDetail.Build(lip.Image, region, known, landed, lipsSurface, options);
        var slot = LipDetailOptions.Name(options.Slot);
        var name = $"{partName}_{lip.Tile.Name}_{slot}";
        var how = result.UsedLipsSurface
            ? Invariant($"alpha from the Lips surface, full strength to {Math.Abs(options.DilatePx):0.##} px {(options.DilatePx < 0 ? "inside" : "outside")} its edge, feathered {options.FeatherPx:0.##} px (at 4096)")
            : Invariant($"alpha from the rectangle, feathered {options.FeatherPx:0.##} px (at 4096)")
                + (options.Alpha == LipAlphaSource.Lips ? " (the tile has no Lips surface)" : "");
        var sheet = s.Review
            ? ImageIO.EncodePng(LipDetailSheet.Render(
                Invariant($"lip detail map {name} (for the face {slot} slot): {how}, inside where the lip map's rectangle {source.Rectangle} lands; straight alpha"),
                lip.Image, result.Detail, region, landed, plain is not null && plain.SameSize(lip.Image) ? [("the set's plain face", plain)] : []))
            : null;
        var summary = Invariant($"lip detail map {name} ({result.Detail.Width} px RGBA, for the face {slot} slot): {how}, ")
            + Invariant($"inside where the lip map's rectangle {source.Rectangle} lands; alpha over {result.AlphaTexels} texels ({result.OpaqueTexels} opaque)");
        if (result.UsedLipsSurface)
        {
            summary += Invariant($"; the rectangle covers {result.LipsCoveredPercent:0.0} % of the Lips surface");
            if (result.LipsCoveredPercent < 95)
                summary += " (the lip map's rectangle doesn't cover all of the lips: the rest stays the face's own)";
        }
        if (result.AlphaTexels == 0)
            summary += "; the rectangle lands on none of the lips, so the map is transparent";
        return new MakeupDetailWrite(name, ImageIO.EncodePng(result.Detail, s.BitDepth), sheet,
            PlanarImage.FromPlanes(result.Detail.Width, result.Detail.Height, result.Detail[3]), summary);
    }

    /// <summary>
    /// Sets every texel of the tile's image that reads another map than <paramref name="map"/> to black,
    /// then pads the gutter again (texture rule 4): a lip map converted with the face route's other maps
    /// shows only the lip map, and the islands' edges (the lips' inner edge too) keep their own colour.
    /// </summary>
    private static void BlackOutside(ConvertedTile tile, string map)
    {
        var index = MapIndex(tile, map);
        var known = new bool[tile.Map.Length];
        for (var i = 0; i < tile.Map.Length; i++)
        {
            known[i] = tile.Map[i] >= 0;
            if (!known[i] || tile.Map[i] == index)
                continue;
            for (var c = 0; c < tile.Image.Channels; c++)
                tile.Image[c][i] = 0f;
        }
        SkinConverter.PadOutput(tile.Image, known);
    }

    private static int MapIndex(ConvertedTile tile, string map)
    {
        for (var m = 0; m < tile.Maps.Count; m++)
        {
            if (string.Equals(tile.Maps[m], map, StringComparison.OrdinalIgnoreCase))
                return m;
        }
        return -1;
    }

    /// <summary>True when some texel of a converted tile reads <paramref name="map"/>.</summary>
    private static bool Reads(ConvertedTile tile, string map)
    {
        var index = MapIndex(tile, map);
        return index >= 0 && Array.IndexOf(tile.Map, (sbyte)index) >= 0;
    }

    /// <summary>
    /// The set job's classes (T11-13): one entry per input, comma-separated, <c>kind:map</c> or <c>kind</c>
    /// (<see cref="SetClass"/>); an empty entry leaves that input to the classifier.
    /// </summary>
    private static List<SetClass?> Classes(string text, TileTable table, int count)
    {
        var entries = text.Split(',', StringSplitOptions.TrimEntries);
        if (entries.Length != count)
            throw new JobException($"convert: {count} input(s) but \"classes\" has {entries.Length} entries.");
        var classes = new List<SetClass?>();
        foreach (var entry in entries)
        {
            try
            {
                classes.Add(entry.Length == 0 ? null : SetClass.Parse(entry, table));
            }
            catch (FormatException e)
            {
                throw new JobException("convert: \"classes\": " + e.Message, e);
            }
        }
        return classes;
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

    /// <summary>
    /// The output sets: from <c>variants</c> (T11-10), each set's suffix and the inputs it reads (the
    /// shared ones and its own), in the order the suffixes first appear; without it one set, no suffix,
    /// of every input.
    /// </summary>
    private static List<(string? Suffix, List<int> Inputs)> Variants(string? text, int count)
    {
        var all = Enumerable.Range(0, count).ToList();
        if (string.IsNullOrWhiteSpace(text))
            return [(null, all)];
        var entries = text.Split(',', StringSplitOptions.TrimEntries);
        if (entries.Length != count)
            throw new JobException($"convert: {count} input(s) but \"variants\" has {entries.Length} entries.");
        var labels = entries.Select(e => e.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)).ToList();
        var suffixes = new List<string>();
        foreach (var suffix in labels.SelectMany(l => l))
        {
            if (!ConvertVariants.IsValidSuffix(suffix))
                throw new JobException($"convert: \"{suffix}\" in \"variants\" can't name an output set; use letters, digits, '-' and '_'.");
            if (!suffixes.Contains(suffix, StringComparer.OrdinalIgnoreCase))
                suffixes.Add(suffix);
        }
        if (suffixes.Count == 0)
            return [(null, all)];
        if (suffixes.Count == 1)
            throw new JobException($"convert: \"variants\" names one set ({suffixes[0]}); give two or more, or none.");
        return suffixes.Select(s => ((string?)s, all.Where(i => labels[i].Length == 0 || labels[i].Contains(s, StringComparer.OrdinalIgnoreCase)).ToList())).ToList();
    }

    /// <summary>One output set's inputs: no map and type twice, a diffuse image for every route map, scalar types complete.</summary>
    private static void CheckSet(string routeId, IReadOnlyList<string> routeMaps, List<string> maps, List<MapType> types, string? suffix)
    {
        var of = suffix is null ? "" : $" (set {suffix})";
        var twice = maps.Zip(types).GroupBy(mt => (mt.First.ToLowerInvariant(), mt.Second)).FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
            throw new JobException(twice.Key.Second == MapType.Diffuse
                ? $"convert: \"maps\" names {twice.Key.Item1} twice{of}."
                : $"convert: \"maps\" and \"types\" name the {twice.Key.Item1} {SkinMaps.Name(twice.Key.Second)} map twice{of}.");
        // T11-10: a skin with diffuse images for only some maps (a face only) converts the tiles those
        // maps cover; one diffuse image at least.
        var withDiffuse = routeMaps.Where(m => maps.Where((_, i) => types[i] == MapType.Diffuse).Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
        if (withDiffuse.Count == 0)
            throw new JobException($"convert: route {routeId} needs a diffuse image for at least one of its maps ({string.Join(", ", routeMaps)}){of}.");
        foreach (var scalar in types.Distinct().Where(SkinMaps.IsScalar))
        {
            var given = maps.Where((_, i) => types[i] == scalar).ToList();
            var lacking = withDiffuse.Where(m => !given.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
            if (lacking.Count > 0)
                throw new JobException($"convert: a {SkinMaps.Name(scalar)} map is given for {string.Join(", ", given)} but not for {string.Join(", ", lacking)}{of}; give one for every map, or none.");
        }
    }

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
    internal static List<string> Paths(string? text, string baseFolder)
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
