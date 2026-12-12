using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.TextureSets;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "genitals-tile" (T11-8c, docs/phase2/T11-8-genitals-tile.md 3.3 and 3.4): the genitals tile of a
/// converted or body-swapped set, from its torso maps and a genitals donor. Each genitals map starts as
/// a bit-identical copy of the torso map; the donor's opening zone (feathered) and inner islands (not
/// feathered) are pasted over it; the diffuse paste is tone-matched to the torso (<see cref="GenitalTileBuilder"/>);
/// specular, gloss and normal are pasted unchanged; the gutter round the paste is re-padded.
/// </summary>
/// <remarks>
/// <para>Inputs, in order: the genitals UV template (<c>G2F GENS (defaultmat).png</c>); the torso's maps
/// named by <c>maps</c> (default <c>diffuse</c>; diffuse first, then any of specular, gloss, normal); then
/// the donor's maps named by <c>donorMaps</c> (default <c>diffuse</c>; diffuse first). A map type the
/// torso has and the donor hasn't takes the islands from VaM's FemaleBase genitals map of that type,
/// read in place; without one either, that map is the torso map unchanged (with a note). A map type the
/// torso hasn't is not written (VaM uses its default genitals map there, which matches its default torso
/// map). Maps of another size than the torso diffuse are resampled to it, with a note.</para>
/// <para>Parameters: <c>femaleBase</c> (VaM's FemaleBase folder, required: the masks, and the fallback
/// maps), <c>cache</c> (a folder in app data for the masks), <c>donor</c> (the donor's key, T11-8b;
/// recorded in the report), <c>name</c> (the outputs' stem; default the torso diffuse's name with
/// "torso" made "genitals", else <c>genitals</c>), <c>sheet</c> (the review sheet, default true),
/// <c>checkDonor</c> (run the T11-8b donor check first, default true: a refused donor stops the job, hair
/// gives a warning, never a clean), and the tuning of <see cref="GenitalTileOptions"/>:
/// <c>mucosaRedness</c>, <c>mucosaSoftness</c>, <c>featureChroma</c>, <c>featureDarkness</c>, <c>featureColour</c> (T5-6: <c>skin</c>, <c>natural</c> or <c>vibrant</c> mucosa), <c>featureColourNote</c> (a line for the report's notes: why the caller chose that colour), <c>mucosaHueShift</c>,
/// <c>minScale</c>, <c>maxScale</c>, <c>localMatch</c>, <c>localSigma</c>, <c>innerBorder</c>, <c>seamBand</c>, <c>fillTorsoGaps</c>, <c>gapFrom</c>, <c>gapTo</c>, <c>replacePlaceholders</c>, <c>placeholderShare</c>, <c>flatSpread</c>, <c>dither</c>, <c>padRadius</c>.</para>
/// <para>Outputs: <c>&lt;name&gt;_D</c>, <c>_S</c>, <c>_G</c>, <c>_N</c> (lossless PNG, at the torso map's
/// bit depth), <c>&lt;name&gt;_report</c> (.json: the donor, the file per genitals slot, the tone
/// measurements, notes and warnings) and <c>&lt;name&gt;_review</c> (the sheet).</para>
/// </remarks>
public sealed class GenitalsTileJob : IJobHandler
{
    public const string TypeName = "genitals-tile";

    /// <summary>The map types in VaM's order, with the output suffix each gets.</summary>
    internal static readonly (string Map, string Suffix)[] MapTypes =
        [(TextureSlots.Diffuse, "D"), (TextureSlots.Specular, "S"), (TextureSlots.Gloss, "G"), (TextureSlots.Normal, "N")];

    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".tif", ".tiff"];

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
    [
        "femaleBase", "cache", "donor", "maps", "donorMaps", "name", "sheet", "checkDonor",
        "mucosaRedness", "mucosaSoftness", "featureChroma", "featureDarkness", "featureColour", "mucosaHueShift", "minScale", "maxScale", "localMatch", "localSigma", "innerBorder", "seamBand", "fillTorsoGaps", "gapFrom", "gapTo",
        "replacePlaceholders", "placeholderShare", "flatSpread", "dither", "padRadius", "featureColourNote",
    ];

    /// <summary>
    /// A genitals-tile job for a torso set and a donor from the list (T11-8b), ready for
    /// <see cref="JobRunner"/> once its output is set. The donor's maps the check left out (another
    /// size than its diffuse) aren't used.
    /// </summary>
    /// <param name="torso">The torso's maps by type (diffuse required).</param>
    public static JobFile Create(string template, IReadOnlyDictionary<string, string> torso, GenitalDonor donor, string femaleBase, string? cache = null,
        string? name = null, int seed = 0)
    {
        var source = donor.Source;
        var donorMaps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (source.Diffuse is not null)
            donorMaps[TextureSlots.Diffuse] = source.Diffuse;
        foreach (var (map, input) in source.OtherMaps())
        {
            if (!donor.MismatchedMaps.Contains(map, StringComparer.OrdinalIgnoreCase))
                donorMaps[map] = input;
        }
        return Create(template, torso, donorMaps, donor.Key, femaleBase, cache, name, seed);
    }

    /// <summary>A genitals-tile job from map paths (the inputs as jobs take them).</summary>
    public static JobFile Create(string template, IReadOnlyDictionary<string, string> torso, IReadOnlyDictionary<string, string> donor, string donorKey,
        string femaleBase, string? cache = null, string? name = null, int seed = 0)
    {
        if (!torso.ContainsKey(TextureSlots.Diffuse) || !donor.ContainsKey(TextureSlots.Diffuse))
            throw new JobException($"{TypeName}: the torso and the donor each need a diffuse map.");
        var torsoTypes = MapTypes.Select(t => t.Map).Where(torso.ContainsKey).ToList();
        var donorTypes = MapTypes.Select(t => t.Map).Where(donor.ContainsKey).ToList();
        var job = new JobFile
        {
            Type = TypeName,
            Inputs = [template, .. torsoTypes.Select(t => torso[t]), .. donorTypes.Select(t => donor[t])],
            Seed = seed,
        };
        job.Parameters["femaleBase"] = femaleBase;
        job.Parameters["donor"] = donorKey;
        job.Parameters["maps"] = string.Join(",", torsoTypes);
        job.Parameters["donorMaps"] = string.Join(",", donorTypes);
        if (cache is not null)
            job.Parameters["cache"] = cache;
        if (name is not null)
            job.Parameters["name"] = name;
        return job;
    }

    public void Run(JobContext context)
    {
        var p = context.Parameters;
        var d = GenitalTileOptions.Default;
        GenitalTileOptions options;
        try
        {
            options = new GenitalTileOptions
            {
                MucosaRedness = p.GetDouble("mucosaRedness", d.MucosaRedness),
                MucosaSoftness = p.GetDouble("mucosaSoftness", d.MucosaSoftness),
                FeatureChroma = p.GetDouble("featureChroma", d.FeatureChroma),
                FeatureDarkness = p.GetDouble("featureDarkness", d.FeatureDarkness),
                MucosaHueShift = p.GetDouble("mucosaHueShift", d.MucosaHueShift),
                FeatureColour = (p.GetString("featureColour", d.FeatureColour) ?? d.FeatureColour).ToLowerInvariant(),
                MinScale = p.GetDouble("minScale", d.MinScale),
                MaxScale = p.GetDouble("maxScale", d.MaxScale),
                LocalMatch = p.GetBool("localMatch", d.LocalMatch),
                LocalSigma = p.GetDouble("localSigma", d.LocalSigma),
                InnerBorder = p.GetDouble("innerBorder", d.InnerBorder),
                SeamBand = p.GetDouble("seamBand", d.SeamBand),
                FillTorsoGaps = p.GetBool("fillTorsoGaps", d.FillTorsoGaps),
                GapFrom = p.GetDouble("gapFrom", d.GapFrom),
                GapTo = p.GetDouble("gapTo", d.GapTo),
                ReplacePlaceholders = p.GetBool("replacePlaceholders", d.ReplacePlaceholders),
                PlaceholderShare = p.GetDouble("placeholderShare", d.PlaceholderShare),
                FlatSpread = p.GetDouble("flatSpread", d.FlatSpread),
                Dither = p.GetBool("dither", d.Dither),
                PadRadius = p.Has("padRadius") ? p.GetInt("padRadius", 0) : null,
            };
            options.Validate();
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }

        var torsoTypes = MapList(p.GetString("maps", null), "maps");
        var donorTypes = MapList(p.GetString("donorMaps", null), "donorMaps");
        var inputs = context.Inputs;
        if (inputs.Count != 1 + torsoTypes.Count + donorTypes.Count)
            throw new JobException($"{TypeName}: inputs are the genitals UV template, the torso's maps named by \"maps\" ({string.Join(", ", torsoTypes)}), then the donor's maps named by \"donorMaps\" ({string.Join(", ", donorTypes)}): {1 + torsoTypes.Count + donorTypes.Count} in all, not {inputs.Count}.");
        var torsoInputs = torsoTypes.Select((t, k) => (t, inputs[1 + k])).ToDictionary(x => x.t, x => x.Item2, StringComparer.OrdinalIgnoreCase);
        var donorInputs = donorTypes.Select((t, k) => (t, inputs[1 + torsoTypes.Count + k])).ToDictionary(x => x.t, x => x.Item2, StringComparer.OrdinalIgnoreCase);

        var femaleBase = p.GetString("femaleBase", null) ?? throw new JobException($"{TypeName}: give VaM's FemaleBase folder in the parameter \"femaleBase\".");
        var folder = Path.GetFullPath(femaleBase, context.BaseFolder);
        string torsoBase, genitalsBase;
        try
        {
            (torsoBase, genitalsBase) = FemaleBaseMaps.Find(folder);
        }
        catch (FileNotFoundException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        var protectedFolders = inputs.SelectMany(i => i.ProtectedFolders).Append(folder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var input in protectedFolders)
        {
            if (OutputGuard.IsInside(context.Output.Folder, input) || OutputGuard.IsInside(input, context.Output.Folder))
                throw new JobRefusedException($"{TypeName}: the output folder {context.Output.Folder} overlaps the input folder {input} (texture rule 1).");
        }
        var cacheFolder = p.GetString("cache", null) is { } cache ? Path.GetFullPath(cache, context.BaseFolder) : null;
        if (cacheFolder is not null && protectedFolders.Any(f => OutputGuard.IsInside(cacheFolder, f) || OutputGuard.IsInside(f, cacheFolder)))
            throw new JobRefusedException($"{TypeName}: the cache folder {cacheFolder} overlaps an input folder (texture rule 1).");

        var notes = new List<string>();
        if (p.GetString("featureColourNote", null) is { } colourNote && !string.IsNullOrWhiteSpace(colourNote))
            notes.Add(colourNote.Trim());
        var warnings = new List<string>();

        context.Report("Reading the torso diffuse", 0.02);
        var torsoD = torsoInputs[TextureSlots.Diffuse].LoadImage();
        var n = torsoD.Image.Width;
        if (torsoD.Image.Height != n)
            throw new JobException($"{TypeName}: the torso diffuse is {n}x{torsoD.Image.Height}; VaM's tiles are square.");
        if (torsoD.Image.Channels < 3)
            throw new JobException($"{TypeName}: the torso diffuse must be a colour image.");

        context.Report("Genital masks", 0.05);
        var template = inputs[0];
        string templateHash;
        using (var stream = template.OpenRead())
            templateHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        var sources = new GenitalMaskSources(templateHash, GenitalMaskSources.HashFile(torsoBase), GenitalMaskSources.HashFile(genitalsBase),
            () => template.LoadImage().Image, () => ImageIO.Load(torsoBase).Image, () => ImageIO.Load(genitalsBase).Image);
        Func<int, GenitalMaskSet> masksAt;
        if (cacheFolder is not null)
        {
            var maskCache = new GenitalMaskCache(cacheFolder);
            masksAt = size => maskCache.GetOrBuild(sources, size);
        }
        else
        {
            GenitalMaskSet? full = null;
            masksAt = size =>
            {
                full ??= GenitalMaskBuilder.Build(sources.LoadTemplate(), sources.LoadTorso(), sources.LoadGenitals());
                return full.Resolution == size ? full : full.Resample(size);
            };
        }
        GenitalMaskSet masks;
        try
        {
            masks = masksAt(n);
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        if (masks.InnerIslandCount != 2)
            warnings.Add($"The genital masks have {masks.InnerIslandCount} inner islands; VaM's layout has 2. Check the template and VaM's FemaleBase maps.");

        context.Report("Reading the donor", 0.15);
        var donorD = donorInputs[TextureSlots.Diffuse].LoadImage().Image;
        if (p.GetBool("checkDonor", true))
        {
            var check = GenitalDonorCheck.Check(donorD, masksAt);
            if (!check.Valid)
                throw new JobException($"{TypeName}: the donor can't be used: {check.Problems[0]}");
            warnings.AddRange(check.Warnings);
        }
        if (donorD.Width != n || donorD.Height != n)
            notes.Add($"The donor diffuse is {donorD.Width}x{donorD.Height}; it was resampled to the torso's {n}x{n}.");
        donorD = GenitalTileBuilder.Fit(donorD, n);
        if (donorD.Channels < 3)
            throw new JobException($"{TypeName}: the donor diffuse must be a colour image.");

        var layout = GenitalTileLayout.For(masks, options.PadRadius);
        var name = OutputName(p.GetString("name", null), torsoInputs[TextureSlots.Diffuse].Name);
        var slots = new JsonObject();

        context.Report("Building the genitals diffuse", 0.25);
        GenitalDiffuseResult diffuse;
        try
        {
            diffuse = GenitalTileBuilder.BuildDiffuse(torsoD.Image, donorD, masks, layout, options, context.Seed, torsoD.BitDepth > 8 ? 16 : 8);
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        var written = context.Output.WritePng($"{name}_D", diffuse.Image, torsoD.BitDepth > 8 ? 16 : 8);
        slots[TextureSlots.Key(TextureSlots.Genitals, TextureSlots.Diffuse)] = Path.GetFileName(written.Path);
        if (diffuse.Report.DeltaE >= 3)
            warnings.Add(string.Create(CultureInfo.InvariantCulture, $"The toned donor's skin is still {diffuse.Report.DeltaE:0.0} dE from the torso's (the aim is under 3): the transfer hit a clamp. Check the graft edge in VaM."));

        if (p.GetBool("sheet", true))
        {
            context.Report("Rendering the review sheet", 0.5);
            var title = string.Create(CultureInfo.InvariantCulture,
                $"T11-8c genitals tile {name}: ring skin dE {diffuse.Report.DeltaEBefore:0.0} -> {diffuse.Report.DeltaE:0.0}, graft edge dE {diffuse.Report.EdgeSummary}, outer seam dE {diffuse.Report.SeamSummary}");
            var sheet = GenitalTileSheet.Render(title, torsoD.Image, donorD, diffuse.Image, masks, diffuse.Mucosa);
            context.Output.WritePng($"{name}_review", sheet);
        }
        var toneReport = diffuse.Report;
        var pasteWeight = diffuse.Alpha;
        // A few odd texels (a mole, stray paint) are normal; a gutter patch on the mesh is thousands at 4096.
        if (toneReport.GapTexelsOutside > 2000.0 * n / GenitalMaskBuilder.ReferenceResolution * n / GenitalMaskBuilder.ReferenceResolution)
            warnings.Add($"The torso map isn't skin on {toneReport.GapTexelsOutside} genitals-mesh texels outside the opening zone (gutter or paint where the torso tile has no mesh); they stay the torso's, so check the area round the anus and vulva in VaM.");
        if (toneReport.ReplacedIslands > 0)
            notes.Add($"The torso map has placeholder paint where the genitals mesh sits ({toneReport.PlaceholderTexels} texels: a flat block or smeared padding, not skin); {toneReport.ReplacedIslands} of the genitals mesh's outer pieces were taken whole from the toned donor, matched to the torso where they meet the body.");
        if (toneReport.EdgeTexels == 0)
            notes.Add($"The graft edge isn't measured (edgeDeltaE is null): {toneReport.NoEdgeReason}.");
        diffuse = null!;
        torsoD = null!;
        donorD = null!;

        var step = 0;
        foreach (var (map, suffix) in MapTypes.Skip(1))
        {
            step++;
            if (!torsoInputs.TryGetValue(map, out var torsoInput))
            {
                if (donorInputs.ContainsKey(map))
                    notes.Add($"The torso has no {map} map, so no genitals {map} map is written; VaM uses its default there, which matches its default torso {map} map.");
                continue;
            }
            context.Report($"Building the genitals {map} map", 0.55 + 0.1 * step);
            var torsoMap = torsoInput.LoadImage();
            if (torsoMap.Image.Width != n || torsoMap.Image.Height != n)
                notes.Add($"The torso {map} map is {torsoMap.Image.Width}x{torsoMap.Image.Height}; it was resampled to {n}x{n}.");
            var torsoImage = GenitalTileBuilder.Fit(torsoMap.Image, n);
            PlanarImage? donorMap = null;
            if (donorInputs.TryGetValue(map, out var donorInput))
            {
                donorMap = donorInput.LoadImage().Image;
            }
            else if (FemaleBaseMap(folder, suffix) is { } fallback)
            {
                donorMap = ImageIO.Load(fallback).Image;
                notes.Add($"The donor has no {map} map; its islands come from VaM's FemaleBase {Path.GetFileName(fallback)}.");
            }
            PlanarImage result;
            if (donorMap is null)
            {
                result = torsoImage;
                notes.Add($"Neither the donor nor VaM's FemaleBase has a genitals {map} map, so the genitals {map} map is the torso's unchanged.");
            }
            else
            {
                if (donorMap.Width != n || donorMap.Height != n)
                    notes.Add($"The donor {map} map is {donorMap.Width}x{donorMap.Height}; it was resampled to {n}x{n}.");
                result = GenitalTileBuilder.BuildOther(torsoImage, GenitalTileBuilder.Fit(donorMap, n), layout, map == TextureSlots.Normal, pasteWeight);
            }
            var file = context.Output.WritePng($"{name}_{suffix}", result, torsoMap.BitDepth > 8 ? 16 : 8);
            slots[TextureSlots.Key(TextureSlots.Genitals, map)] = Path.GetFileName(file.Path);
        }

        context.Report("Writing the report", 0.95);
        var report = new JsonObject
        {
            ["donor"] = p.GetString("donor", null) ?? GenitalDonorKeys.FemaleBase,
            ["resolution"] = n,
            ["slots"] = slots,
            ["tone"] = new JsonObject
            {
                ["torsoRingSkin"] = Lab(toneReport.TorsoSkin),
                ["donorRingSkin"] = Lab(toneReport.DonorSkin),
                ["tonedRingSkin"] = Lab(toneReport.TonedSkin),
                ["ringSkinDeltaEBefore"] = Round(toneReport.DeltaEBefore),
                ["ringSkinDeltaE"] = Round(toneReport.DeltaE),
                ["edgeDeltaEBefore"] = Measured(toneReport.EdgeDeltaEBefore),
                ["edgeDeltaE"] = Measured(toneReport.EdgeDeltaE),
                ["edgeTexels"] = toneReport.EdgeTexels,
                ["seamDeltaEBefore"] = Measured(toneReport.SeamDeltaEBefore),
                ["seamDeltaE"] = Measured(toneReport.SeamDeltaE),
                ["seamTexels"] = toneReport.SeamTexels,
                ["lScale"] = Round(toneReport.LScale, 4),
                ["chromaRatio"] = Round(toneReport.ChromaRatio, 4),
                ["hueShift"] = Round(toneReport.HueShift),
                ["mucosaThreshold"] = Round(toneReport.MucosaThreshold),
                ["mucosaTexels"] = toneReport.MucosaTexels,
                ["skinLikeTexels"] = toneReport.SkinTexels,
                ["torsoGapTexels"] = toneReport.GapTexels,
                ["torsoGapTexelsOutside"] = toneReport.GapTexelsOutside,
                ["placeholderTexels"] = toneReport.PlaceholderTexels,
                ["replacedIslands"] = toneReport.ReplacedIslands,
            },
            ["options"] = options.Signature,
            ["notes"] = new JsonArray(notes.Select(x => (JsonNode)x).ToArray()),
            ["warnings"] = new JsonArray(warnings.Select(x => (JsonNode)x).ToArray()),
        };
        context.Output.Write($"{name}_report", ".json", Encoding.UTF8.GetBytes(report.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
    }

    /// <summary>
    /// The genitals slots a run filled (T11-8d), from its <c>&lt;name&gt;_report</c>: slot key
    /// (<c>genitalsDiffuseUrl</c>, …) to the file's full path, in VaM's order, ready for
    /// <see cref="Looks.LookJob.Create"/> with <c>genitalsTile</c> on. Empty when the run wrote no report
    /// or it can't be read.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string>> Slots(JobResult result)
    {
        var report = result.Files.Select(f => f.Path)
            .FirstOrDefault(p => Path.GetFileName(p).Contains("_report_", StringComparison.Ordinal) && p.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        if (report is null)
            return [];
        try
        {
            if (JsonNode.Parse(File.ReadAllText(report))?["slots"] is not JsonObject slots)
                return [];
            var list = new List<KeyValuePair<string, string>>();
            foreach (var (map, _) in MapTypes)
            {
                var key = TextureSlots.Key(TextureSlots.Genitals, map);
                if (slots[key]?.GetValue<string>() is { Length: > 0 } file)
                    list.Add(new(key, Path.Combine(Path.GetDirectoryName(report)!, file)));
            }
            return list;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    /// <summary>The outputs' stem: the parameter, else the torso diffuse's name with "torso" made "genitals" and its map suffix dropped.</summary>
    internal static string OutputName(string? given, string torsoName)
    {
        if (!string.IsNullOrWhiteSpace(given))
            return given.Trim();
        var at = torsoName.LastIndexOf("torso", StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            return "genitals";
        var stem = torsoName[..at] + "genitals";
        return stem;
    }

    /// <summary>VaM's FemaleBase genitals map of a type (<c>genitalsS.png</c>, …), or null.</summary>
    private static string? FemaleBaseMap(string folder, string suffix) =>
        ImageExtensions.Select(x => Path.Combine(folder, "genitals" + suffix + x)).FirstOrDefault(File.Exists);

    private static List<string> MapList(string? text, string parameter)
    {
        var list = new List<string>();
        foreach (var part in (text ?? TextureSlots.Diffuse).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var map = MapTypes.Select(t => t.Map).FirstOrDefault(m => m.Equals(part, StringComparison.OrdinalIgnoreCase))
                ?? throw new JobException($"{TypeName}: \"{part}\" in \"{parameter}\" isn't a map type; use diffuse, specular, gloss, normal.");
            if (list.Contains(map))
                throw new JobException($"{TypeName}: \"{map}\" is named twice in \"{parameter}\".");
            list.Add(map);
        }
        if (list.Count == 0 || list[0] != TextureSlots.Diffuse)
            throw new JobException($"{TypeName}: \"{parameter}\" starts with diffuse.");
        return list;
    }

    private static JsonArray Lab(double[] v) => [Round(v[0]), Round(v[1]), Round(v[2])];

    private static double Round(double v, int digits = 2) => double.IsNaN(v) ? -1 : Math.Round(v, digits);

    /// <summary>A measure that may not have been taken (no texels to take it on): null then, never NaN or a stand-in number.</summary>
    private static JsonNode? Measured(double v) => double.IsNaN(v) ? null : JsonValue.Create(Math.Round(v, 2));
}
