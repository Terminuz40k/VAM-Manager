using System.Text;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "genital-masks" (T11-8a, docs/phase2/T11-8-genitals-tile.md 3.1): the genitals tile's graft, inner,
/// ring and opening-zone masks from VaM's genitals UV template and VaM's FemaleBase torso and genitals
/// diffuse maps, as grey PNGs, plus a text report and (by default) the mask review sheet.
/// </summary>
/// <remarks>
/// Inputs: the template (<c>G2F GENS (defaultmat).png</c>), then either VaM's <c>torsoD.jpg</c> and
/// <c>genitalsD.png</c>, or nothing more and the parameter <c>femaleBase</c> naming VaM's FemaleBase
/// folder (relative paths are relative to the job file's folder), whose maps are read in place.
/// <para>
/// Parameters: <c>resolution</c> (default: the template's size; masks are built at the template's
/// size and resampled), <c>cache</c> (a folder in app data for built masks; leaves the outputs
/// unchanged), <c>sheet</c> (true: write the review sheet, default), and the tuning of
/// <see cref="GenitalMaskOptions"/>: <c>wireThreshold</c>, <c>gapRadius</c>, <c>holeMinNeighbours</c>,
/// <c>holeAreaRatio</c>, <c>holeMinArea</c>, <c>minIslandArea</c>, <c>innerDeltaE</c>, <c>openingDeltaE</c>,
/// <c>openingMinSpeck</c>, <c>openingClose</c>, <c>innerBorder</c>, <c>openingDilate</c>, <c>openingFeather</c>.
/// </para>
/// </remarks>
public sealed class GenitalMasksJob : IJobHandler
{
    public const string TypeName = "genital-masks";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
    [
        "resolution", "cache", "sheet", "femaleBase",
        "wireThreshold", "gapRadius", "holeMinNeighbours", "holeAreaRatio", "holeMinArea", "minIslandArea", "innerDeltaE",
        "openingDeltaE", "openingMinSpeck", "openingClose", "innerBorder", "openingDilate", "openingFeather",
    ];

    public void Run(JobContext context)
    {
        var p = context.Parameters;
        var d = GenitalMaskOptions.Default;
        GenitalMaskOptions options;
        try
        {
            options = new GenitalMaskOptions
            {
                WireThreshold = p.GetDouble("wireThreshold", d.WireThreshold),
                GapRadius = p.GetDouble("gapRadius", d.GapRadius),
                HoleMinNeighbours = p.GetInt("holeMinNeighbours", d.HoleMinNeighbours),
                HoleAreaRatio = p.GetDouble("holeAreaRatio", d.HoleAreaRatio),
                HoleMinArea = p.GetDouble("holeMinArea", d.HoleMinArea),
                MinIslandArea = p.GetDouble("minIslandArea", d.MinIslandArea),
                InnerDeltaE = p.GetDouble("innerDeltaE", d.InnerDeltaE),
                OpeningDeltaE = p.GetDouble("openingDeltaE", d.OpeningDeltaE),
                OpeningMinSpeck = p.GetDouble("openingMinSpeck", d.OpeningMinSpeck),
                OpeningClose = p.GetDouble("openingClose", d.OpeningClose),
                InnerBorder = p.GetDouble("innerBorder", d.InnerBorder),
                OpeningDilate = p.GetDouble("openingDilate", d.OpeningDilate),
                OpeningFeather = p.GetDouble("openingFeather", d.OpeningFeather),
            };
            options.Validate();
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }

        var sources = Sources(context);
        var template = context.Inputs[0];
        var templateImage = template.LoadImage().Image;
        if (templateImage.Width != templateImage.Height)
            throw new JobException($"{TypeName}: the template is {templateImage.Width}x{templateImage.Height}; it must be square.");
        var resolution = p.GetInt("resolution", templateImage.Width);
        if (resolution is < 16 or > 16384)
            throw new JobException($"{TypeName}: resolution {resolution} is out of range (16 to 16384).");

        var cacheFolder = context.Parameters.GetString("cache", null) is { } cache ? Path.GetFullPath(cache, context.BaseFolder) : null;
        if (cacheFolder is not null)
            CheckOutside(cacheFolder, context, sources.Folders, "cache");

        context.Report("Building the genital masks", 0.1);
        GenitalMaskSet masks;
        try
        {
            masks = cacheFolder is null
                ? GenitalMaskBuilder.Build(templateImage, sources.Load.LoadTorso(), sources.Load.LoadGenitals(), options).Resample(resolution)
                : new GenitalMaskCache(cacheFolder).GetOrBuild(sources.Load, resolution, options);
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }

        context.Report("Writing the masks", 0.7);
        context.Output.WritePng("genitals_graft", Plane(masks.Graft, resolution));
        context.Output.WritePng("genitals_inner", Plane(masks.Inner, resolution));
        context.Output.WritePng("genitals_ring", Plane(masks.Ring, resolution));
        context.Output.WritePng("genitals_opening", Plane(masks.Opening, resolution));
        var report = masks.Report(options);
        if (masks.InnerIslandCount != 2)
            report += $"warning: {masks.InnerIslandCount} inner islands found; VaM's layout has 2 (check the template and the FemaleBase maps)\n";
        context.Output.Write("genitals_masks", ".txt", Encoding.UTF8.GetBytes(report));

        if (p.GetBool("sheet", true))
        {
            context.Report("Rendering the review sheet", 0.8);
            var full = masks.Resolution == templateImage.Width
                ? masks
                : (cacheFolder is null
                    ? GenitalMaskBuilder.Build(templateImage, sources.Load.LoadTorso(), sources.Load.LoadGenitals(), options)
                    : new GenitalMaskCache(cacheFolder).GetOrBuild(sources.Load, templateImage.Width, options));
            var sheet = GenitalMaskSheet.Render(templateImage, sources.Load.LoadGenitals(), full);
            context.Output.WritePng("genitals_masks_sheet", sheet);
        }
    }

    private static PlanarImage Plane(float[] values, int resolution) => PlanarImage.FromPlanes(resolution, resolution, values);

    private sealed record ResolvedSources(GenitalMaskSources Load, IReadOnlyList<string> Folders);

    private static ResolvedSources Sources(JobContext context)
    {
        var inputs = context.Inputs;
        var femaleBase = context.Parameters.GetString("femaleBase", null);
        if (inputs.Count == 0 || inputs.Count is not (1 or 3) || (inputs.Count == 1) != (femaleBase is not null))
            throw new JobException($"{TypeName}: inputs are the genitals UV template, then VaM's FemaleBase torsoD and genitalsD; or only the template with the parameter \"femaleBase\" (VaM's FemaleBase folder).");

        JobInput template = inputs[0];
        if (inputs.Count == 3)
        {
            JobInput torso = inputs[1], genitals = inputs[2];
            return new ResolvedSources(new GenitalMaskSources(Hash(template), Hash(torso), Hash(genitals),
                () => template.LoadImage().Image, () => torso.LoadImage().Image, () => genitals.LoadImage().Image), []);
        }

        var folder = Path.GetFullPath(femaleBase!, context.BaseFolder);
        string torsoPath, genitalsPath;
        try
        {
            (torsoPath, genitalsPath) = FemaleBaseMaps.Find(folder);
        }
        catch (FileNotFoundException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        // VaM's folder is an input folder too: outputs never go into it (texture rule 1).
        CheckOutside(context.Output.Folder, context, [folder], "output");
        return new ResolvedSources(new GenitalMaskSources(Hash(template), GenitalMaskSources.HashFile(torsoPath), GenitalMaskSources.HashFile(genitalsPath),
            () => template.LoadImage().Image, () => ImageIO.Load(torsoPath).Image, () => ImageIO.Load(genitalsPath).Image), [folder]);
    }

    private static void CheckOutside(string folder, JobContext context, IEnumerable<string> extra, string what)
    {
        foreach (var input in context.Inputs.SelectMany(i => i.ProtectedFolders).Concat(extra).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (OutputGuard.IsInside(folder, input) || OutputGuard.IsInside(input, folder))
                throw new JobRefusedException($"{TypeName}: the {what} folder {folder} overlaps the input folder {input}; derived data never goes next to the inputs (texture rule 1).");
        }
    }

    private static string Hash(JobInput input)
    {
        using var stream = input.OpenRead();
        return Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
    }
}
