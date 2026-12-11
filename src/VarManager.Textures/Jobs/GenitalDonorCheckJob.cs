using System.Text;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "genital-donor-check" (T11-8b, docs/phase2/T11-8-genitals-tile.md 3.2): checks one genitals donor
/// against the T11-8a masks and writes its report and list thumbnail, the same check the donor list
/// runs (<see cref="GenitalDonorCheck"/>).
/// </summary>
/// <remarks>
/// Inputs: the genitals UV template (<c>G2F GENS (defaultmat).png</c>), then the donor's diffuse map, then
/// optionally its specular, gloss and normal maps (only their sizes are checked) in the order the
/// parameter <c>maps</c> names them (default <c>specular,gloss,normal</c>). Parameters: <c>femaleBase</c>
/// (VaM's FemaleBase folder, required; read in place), <c>cache</c> (a folder in app data for the
/// masks), and the tuning of <see cref="GenitalDonorCheckOptions"/>: <c>workResolution</c>,
/// <c>minResolution</c>, <c>bandInner</c>, <c>bandOuter</c>, <c>minBandSkinShare</c>, <c>minBandSpread</c>, <c>minInnerContrast</c>, <c>minRingContrast</c>, <c>minRingSkinShare</c>,
/// <c>mucosaRedness</c>, <c>hairEdgeMargin</c>, <c>hairWarnShare</c>, <c>thumbnailSize</c>. A rejected donor is a result, not a failure: the report
/// says why.
/// </remarks>
public sealed class GenitalDonorCheckJob : IJobHandler
{
    public const string TypeName = "genital-donor-check";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
    [
        "femaleBase", "cache", "maps",
        "workResolution", "minResolution", "bandInner", "bandOuter", "minBandSkinShare", "minBandSpread", "minInnerContrast", "minRingContrast", "minRingSkinShare", "mucosaRedness", "hairEdgeMargin", "hairWarnShare",
        "thumbnailSize",
    ];

    public void Run(JobContext context)
    {
        var p = context.Parameters;
        var d = GenitalDonorCheckOptions.Default;
        var options = new GenitalDonorCheckOptions
        {
            WorkResolution = p.GetInt("workResolution", d.WorkResolution),
            MinResolution = p.GetInt("minResolution", d.MinResolution),
            BandInner = p.GetDouble("bandInner", d.BandInner),
            BandOuter = p.GetDouble("bandOuter", d.BandOuter),
            MinBandSkinShare = p.GetDouble("minBandSkinShare", d.MinBandSkinShare),
            MinBandSpread = p.GetDouble("minBandSpread", d.MinBandSpread),
            MinInnerContrast = p.GetDouble("minInnerContrast", d.MinInnerContrast),
            MinRingContrast = p.GetDouble("minRingContrast", d.MinRingContrast),
            MinRingSkinShare = p.GetDouble("minRingSkinShare", d.MinRingSkinShare),
            MucosaRedness = p.GetDouble("mucosaRedness", d.MucosaRedness),
            HairEdgeMargin = p.GetDouble("hairEdgeMargin", d.HairEdgeMargin),
            HairWarnShare = p.GetDouble("hairWarnShare", d.HairWarnShare),
            ThumbnailSize = p.GetInt("thumbnailSize", d.ThumbnailSize),
        };
        if (options.WorkResolution is < 64 or > 8192 || options.MinResolution < 16 || options.ThumbnailSize is < 16 or > 1024
            || options.BandInner < 0 || options.MucosaRedness < 0 || options.HairEdgeMargin < 0 || options.BandOuter <= options.BandInner || options.MinRingSkinShare is < 0 or > 1 || options.MinBandSkinShare is < 0 or > 1 || options.MinBandSpread < 0 || options.HairWarnShare is < 0 or > 1)
            throw new JobException($"{TypeName}: a tuning parameter is out of range (workResolution 64 to 8192, thumbnailSize 16 to 1024, bandOuter above bandInner, minBandSpread at least 0, shares 0 to 1).");

        var inputs = context.Inputs;
        if (inputs.Count < 2)
            throw new JobException($"{TypeName}: inputs are the genitals UV template, then the donor's diffuse map (then optionally its specular, gloss and normal maps).");
        var mapNames = (p.GetString("maps", null) ?? "specular,gloss,normal").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (inputs.Count - 2 > mapNames.Length)
            throw new JobException($"{TypeName}: {inputs.Count - 2} extra maps but \"maps\" names {mapNames.Length}.");

        var femaleBase = p.GetString("femaleBase", null) ?? throw new JobException($"{TypeName}: give VaM's FemaleBase folder in the parameter \"femaleBase\".");
        var folder = Path.GetFullPath(femaleBase, context.BaseFolder);
        string torsoPath, genitalsPath;
        try
        {
            (torsoPath, genitalsPath) = FemaleBaseMaps.Find(folder);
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

        var template = inputs[0];
        string templateHash;
        using (var stream = template.OpenRead())
            templateHash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(stream));
        var sources = new GenitalMaskSources(templateHash, GenitalMaskSources.HashFile(torsoPath), GenitalMaskSources.HashFile(genitalsPath),
            () => template.LoadImage().Image, () => ImageIO.Load(torsoPath).Image, () => ImageIO.Load(genitalsPath).Image);

        Func<int, GenitalMaskSet> masksAt;
        if (cacheFolder is not null)
        {
            var maskCache = new GenitalMaskCache(cacheFolder);
            masksAt = n => maskCache.GetOrBuild(sources, n);
        }
        else
        {
            GenitalMaskSet? full = null;
            masksAt = n =>
            {
                full ??= GenitalMaskBuilder.Build(sources.LoadTemplate(), sources.LoadTorso(), sources.LoadGenitals());
                return full.Resolution == n ? full : full.Resample(n);
            };
        }

        var sizes = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
        for (var i = 2; i < inputs.Count; i++)
        {
            var image = inputs[i].LoadImage().Image;
            sizes[mapNames[i - 2]] = (image.Width, image.Height);
        }

        context.Report("Checking the donor", 0.1);
        GenitalDonorCheckResult result;
        try
        {
            result = GenitalDonorCheck.Check(inputs[1].LoadImage().Image, masksAt, sizes, options);
        }
        catch (ArgumentException e)
        {
            throw new JobException($"{TypeName}: {e.Message}", e);
        }
        context.Report("Writing the report", 0.9);
        context.Output.Write("genitals_donor", ".txt", Encoding.UTF8.GetBytes(result.Report()));
        if (result.Thumbnail is not null)
            context.Output.WritePng("genitals_donor_thumb", result.Thumbnail);
    }
}
