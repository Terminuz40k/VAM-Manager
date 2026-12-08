using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;
using VarManager.Textures.Review;

namespace VarManager.Textures.Jobs;

/// <summary>
/// "sheet": writes a review sheet PNG (docs/phase2/SPEC.md section 11), named
/// <c>&lt;first input&gt;_&lt;kind&gt;_&lt;hash&gt;.png</c>.
/// </summary>
/// <remarks>
/// Parameters:
/// <list type="bullet">
/// <item><c>kind</c>: <c>relit</c> (default), <c>compare</c> or <c>uv</c>.
///   relit: inputs normal map[, diffuse]. compare: inputs before, after (both diffuse, or both
///   normal maps with <c>map</c> = <c>normal</c>), or before diffuse, after diffuse, before normal,
///   after normal. uv: inputs image, UV file (JSON, see <see cref="UvWireframe.ParseJson"/>).</item>
/// <item><c>map</c>: what a two-input comparison compares, <c>diffuse</c> (default) or <c>normal</c>.</item>
/// <item><c>convention</c>: normal maps' green channel, <c>directx</c> (default, VaM) or <c>opengl</c>.</item>
/// <item><c>cell</c>: the largest size a tile is shown at, in pixels (default 512).</item>
/// <item><c>elevation</c>: light elevation in degrees (default 35).</item>
/// <item><c>maxDeltaE</c>, <c>maxAngle</c>: the heatmaps' full scale (default 10 and 10°).</item>
/// <item><c>regions</c>: a list of <c>{"name", "x", "y", "width", "height"}</c> in texels, up to
///   40. compare: one row per region, the whole tile when absent. relit: crop rows after the whole tile.</item>
/// </list>
/// </remarks>
public sealed class SheetJob : IJobHandler
{
    public const string TypeName = "sheet";

    public static readonly IReadOnlyList<string> Kinds = ["relit", "compare", "uv"];

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["kind", "map", "convention", "cell", "elevation", "maxDeltaE", "maxAngle", "regions"];

    /// <summary>The lowest light elevation: below it the diffuse scale (1 / sin elevation) blows every texel out to white.</summary>
    public const double MinElevation = 5;

    public void Run(JobContext context)
    {
        try
        {
            RunChecked(context);
        }
        catch (ArgumentException ex)
        {
            // Sizes that don't match, regions off the tile: the job's fault, so a job error.
            throw new JobException("sheet: " + ex.Message, ex);
        }
    }

    private static void RunChecked(JobContext context)
    {
        var p = context.Parameters;
        var kind = (p.GetString("kind", "relit") ?? "relit").ToLowerInvariant();
        var cell = p.GetInt("cell", 512);
        if (cell is < 64 or > 4096)
            throw new JobException($"sheet: cell is 64 to 4096 pixels, not {cell}.");
        var options = new RelightOptions { ElevationDegrees = p.GetDouble("elevation", 35) };
        if (!double.IsFinite(options.ElevationDegrees) || options.ElevationDegrees is < MinElevation or > 90)
            throw new JobException($"sheet: elevation is {MinElevation} to 90 degrees, not {options.ElevationDegrees}.");
        var convention = ParseConvention(p.GetString("convention", NormalDefaults.VaMName));
        var inputs = context.Inputs;
        if (inputs.Count == 0)
            throw new JobException("sheet: the job has no inputs.");
        var name = inputs[0].Name + "_" + kind;

        PlanarImage sheet;
        switch (kind)
        {
            case "relit":
                {
                    if (inputs.Count > 2)
                        throw new JobException("sheet relit: give a normal map and optionally a diffuse.");
                    var slopes = Slopes(inputs[0], convention);
                    var albedo = inputs.Count == 2 ? inputs[1].LoadImage().Image : null;
                    sheet = ReviewSheets.Relit($"Relit preview: {inputs[0].Name}", slopes, albedo, cell, options, Regions(context.Job.Parameters));
                    break;
                }
            case "compare":
                {
                    var pair = inputs.Count switch
                    {
                        2 => (p.GetString("map", "diffuse") ?? "diffuse").ToLowerInvariant() switch
                        {
                            "diffuse" => new ComparePair { BeforeDiffuse = inputs[0].LoadImage().Image, AfterDiffuse = inputs[1].LoadImage().Image },
                            "normal" => new ComparePair { BeforeSlopes = Slopes(inputs[0], convention), AfterSlopes = Slopes(inputs[1], convention) },
                            var other => throw new JobException($"sheet compare: map is diffuse or normal, not \"{other}\"."),
                        },
                        4 => new ComparePair
                        {
                            BeforeDiffuse = inputs[0].LoadImage().Image,
                            AfterDiffuse = inputs[1].LoadImage().Image,
                            BeforeSlopes = Slopes(inputs[2], convention),
                            AfterSlopes = Slopes(inputs[3], convention),
                        },
                        _ => throw new JobException("sheet compare: give before and after (2 inputs), or before and after diffuse then before and after normal (4 inputs)."),
                    };
                    sheet = ReviewSheets.Compare($"Compare: {inputs[0].Name} → {inputs[1].Name}", pair, Regions(context.Job.Parameters), cell,
                        Positive(p, "maxDeltaE", ReviewSheets.DefaultMaxDeltaE), Positive(p, "maxAngle", ReviewSheets.DefaultMaxAngle), options);
                    break;
                }
            case "uv":
                {
                    if (inputs.Count != 2)
                        throw new JobException("sheet uv: give an image and a UV file.");
                    string json;
                    using (var reader = new StreamReader(inputs[1].OpenRead(), Encoding.UTF8))
                        json = reader.ReadToEnd();
                    IReadOnlyList<UvSegment> segments;
                    try
                    {
                        segments = UvWireframe.ParseJson(json);
                    }
                    catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
                    {
                        throw new JobException($"sheet uv: \"{inputs[1].Source}\" isn't a UV file: {ex.Message}", ex);
                    }
                    sheet = ReviewSheets.UvOverlay($"UV wireframe: {inputs[0].Name}", inputs[0].LoadImage().Image, segments, cell);
                    break;
                }
            default:
                throw new JobException($"sheet: kind is {string.Join(", ", Kinds)}, not \"{kind}\".");
        }
        context.Output.WritePng(name, sheet);
    }

    /// <summary>A heatmap scale: finite and above 0, or the heatmap would be all one colour.</summary>
    private static float Positive(JobParameters p, string name, float fallback)
    {
        var value = p.GetDouble(name, fallback);
        return double.IsFinite(value) && value > 0
            ? (float)value
            : throw new JobException($"sheet: {name} is a number above 0, not {value}.");
    }

    private static PlanarImage Slopes(JobInput input, NormalConvention convention)
    {
        var image = input.LoadImage().Image;
        if (image.Channels < 3)
            throw new JobException($"sheet: \"{input.Source}\" has {image.Channels} channel(s); a normal map has 3 or 4.");
        return NormalSlopes.Decode(image, convention);
    }

    private static NormalConvention ParseConvention(string? value) => (value ?? NormalDefaults.VaMName).ToLowerInvariant() switch
    {
        "opengl" or "gl" => NormalConvention.OpenGL,
        "directx" or "dx" => NormalConvention.DirectX,
        _ => throw new JobException($"sheet: convention is opengl or directx, not \"{value}\"."),
    };

    private static List<ReviewRegion>? Regions(JsonObject parameters)
    {
        var node = parameters.FirstOrDefault(kv => kv.Key.Equals("regions", StringComparison.OrdinalIgnoreCase)).Value;
        if (node is null)
            return null;
        if (node is not JsonArray list)
            throw new JobException("sheet: regions is a list of {\"name\", \"x\", \"y\", \"width\", \"height\"}.");
        var regions = new List<ReviewRegion>();
        foreach (var item in list)
        {
            if (item is not JsonObject region)
                throw new JobException($"sheet: a region is an object, not {item?.ToJsonString() ?? "null"}.");
            var r = new JobParameters(region);
            var width = r.GetInt("width", 0);
            var height = r.GetInt("height", 0);
            if (width <= 0 || height <= 0)
                throw new JobException($"sheet: region {region.ToJsonString()} needs a width and height above 0.");
            regions.Add(new ReviewRegion(r.GetString("name", null) ?? $"region {regions.Count + 1}", r.GetInt("x", 0), r.GetInt("y", 0), width, height));
        }
        if (regions.Count > ReviewSheets.MaxRegions)
            throw new JobException($"sheet: up to {ReviewSheets.MaxRegions} regions, not {regions.Count}.");
        return regions;
    }
}
