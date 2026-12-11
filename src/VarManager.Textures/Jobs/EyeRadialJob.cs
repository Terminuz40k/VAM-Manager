using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Jobs;

/// <summary>
/// The eye circles of a pack (T11-12): the eyes left to right, in texels of an image of
/// <see cref="Width"/> × <see cref="Height"/>. Other images of the pack use them scaled to their size.
/// </summary>
public sealed record EyeCircleSet(int Width, int Height, IReadOnlyList<SourceEye> Eyes)
{
    /// <summary>The circles for an image of <paramref name="width"/> × <paramref name="height"/>: the same, or scaled (refused when the shape differs).</summary>
    public IReadOnlyList<SourceEye> For(int width, int height)
    {
        if (width == Width && height == Height)
            return Eyes;
        double sx = (double)width / Width, sy = (double)height / Height;
        if (Math.Abs(sx / sy - 1) > 0.01)
            throw new JobException($"eyes-radial: the circles were set on a {Width}x{Height} image; a {width}x{height} image has another shape. Convert it in a job of its own.");
        return Eyes.Select(e => e.Scaled(sx, sy)).ToList();
    }

    /// <summary>The job.json form: <c>{ "width", "height", "eyes": [ { "pupil": { "x", "y", "r" }, "iris": { … } } ] }</c>.</summary>
    public JsonObject ToJson()
    {
        static JsonObject Circle(EyeCircle c) => new() { ["x"] = c.X, ["y"] = c.Y, ["r"] = c.R };
        var eyes = new JsonArray();
        foreach (var e in Eyes)
            eyes.Add(new JsonObject { ["pupil"] = Circle(e.Pupil), ["iris"] = Circle(e.Iris) });
        return new JsonObject { ["width"] = Width, ["height"] = Height, ["eyes"] = eyes };
    }

    /// <summary>Reads the job.json form (numbers may be strings); throws <see cref="JobException"/> saying what is wrong.</summary>
    public static EyeCircleSet Parse(JsonNode? node)
    {
        const string Shape = "eyes-radial: \"circles\" is { \"width\": w, \"height\": h, \"eyes\": [ { \"pupil\": { \"x\", \"y\", \"r\" }, \"iris\": { \"x\", \"y\", \"r\" } } ] } in texels of a w x h image";
        if (node is JsonValue text && text.TryGetValue<string>(out var s))
        {
            try
            {
                node = JsonNode.Parse(s);
            }
            catch (System.Text.Json.JsonException)
            {
                throw new JobException(Shape + ".");
            }
        }
        if (node is not JsonObject o)
            throw new JobException(Shape + ".");
        int width = (int)Number(o, "width"), height = (int)Number(o, "height");
        if (width <= 0 || height <= 0)
            throw new JobException(Shape + ": width and height above 0.");
        if (Find(o, "eyes") is not JsonArray list || list.Count is < 1 or > 2)
            throw new JobException(Shape + ": one or two eyes.");
        var eyes = new List<SourceEye>();
        foreach (var item in list)
        {
            if (item is not JsonObject e || Find(e, "pupil") is not JsonObject p || Find(e, "iris") is not JsonObject i)
                throw new JobException(Shape + ": each eye has a pupil and an iris.");
            var eye = new SourceEye(new EyeCircle(Number(p, "x"), Number(p, "y"), Number(p, "r")), new EyeCircle(Number(i, "x"), Number(i, "y"), Number(i, "r")));
            if (eye.Pupil.R <= 0 || eye.Iris.R <= eye.Pupil.R)
                throw new JobException($"eyes-radial: an eye's radii must be above 0 and its pupil smaller than its iris: {eye}.");
            var off = Math.Sqrt((eye.Pupil.X - eye.Iris.X) * (eye.Pupil.X - eye.Iris.X) + (eye.Pupil.Y - eye.Iris.Y) * (eye.Pupil.Y - eye.Iris.Y));
            if (off + eye.Pupil.R > eye.Iris.R)
                throw new JobException($"eyes-radial: an eye's pupil must lie inside its iris: {eye}.");
            if (eye.Iris.X < 0 || eye.Iris.Y < 0 || eye.Iris.X > width || eye.Iris.Y > height)
                throw new JobException($"eyes-radial: an iris centre lies outside the {width}x{height} image: {eye}.");
            eyes.Add(eye);
        }
        return new EyeCircleSet(width, height, eyes.OrderBy(e => e.Iris.X).ToList());
    }

    private static JsonNode? Find(JsonObject o, string name) =>
        o.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static double Number(JsonObject o, string name)
    {
        var node = Find(o, name);
        if (node is JsonValue v)
        {
            // A number built in memory holds its own CLR type (an int stays an int), so read its text.
            if (v.GetValueKind() == System.Text.Json.JsonValueKind.Number
                && double.TryParse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d))
                return d;
            if (v.TryGetValue<string>(out var s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) && double.IsFinite(d))
                return d;
        }
        throw new JobException($"eyes-radial: \"circles\" needs a number for \"{name}\".");
    }

    /// <summary>"x,y,r,x,y,r" per eye (pupil then iris), eyes separated by ';': the command-line form.</summary>
    public static IReadOnlyList<SourceEye> ParseText(string text)
    {
        var eyes = new List<SourceEye>();
        foreach (var part in text.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var n = part.Split(',', StringSplitOptions.TrimEntries).Select(v =>
                double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : double.NaN).ToArray();
            if (n.Length != 6 || n.Any(double.IsNaN))
                throw new JobException($"--circles: each eye is pupil x,y,r then iris x,y,r in texels (\"{part}\").");
            eyes.Add(new SourceEye(new EyeCircle(n[0], n[1], n[2]), new EyeCircle(n[3], n[4], n[5])));
        }
        if (eyes.Count is < 1 or > 2)
            throw new JobException("--circles: one or two eyes, separated by ';'.");
        return eyes;
    }

    /// <summary>The command-line form of the circles (see <see cref="ParseText"/>).</summary>
    public string ToText() => string.Join(";", Eyes.Select(e => string.Create(CultureInfo.InvariantCulture,
        $"{e.Pupil.X:0.##},{e.Pupil.Y:0.##},{e.Pupil.R:0.##},{e.Iris.X:0.##},{e.Iris.Y:0.##},{e.Iris.R:0.##}")));
}

/// <summary>
/// "eyes-radial": T11-12, the radial fallback for eye maps no route knows (Poser, Genesis 1, loose
/// iris images; docs/phase2/CONVERT-EXTRAS-AND-SKIN-BUILDER.md section 2). No route is chosen: each
/// input converts into VaM's eye layout (<see cref="EyeRadialConverter"/>) from the pack's eye
/// circles, the same for every input (confirmed once per pack).
/// </summary>
/// <remarks>
/// <para>Outputs per input, named after its file: <c>&lt;file&gt;_eyes_circles_&lt;hash&gt;.png</c> (the source
/// with the circles drawn on it, for the user to confirm), and unless <c>fitOnly</c>:
/// <c>&lt;file&gt;_eyes_D</c> (the eye map), <c>&lt;file&gt;_eyes_review</c> and <c>&lt;file&gt;_eyes_report</c>.</para>
/// <para>Parameters:</para>
/// <list type="bullet">
/// <item><c>circles</c>: the pack's eye circles (<see cref="EyeCircleSet"/>, texels of the image they were set
/// on); other sizes of the same shape are scaled. Without it the circles are fitted on the first input
/// (<see cref="EyeCircleFit"/>) and written into the job copy next to the outputs, so running that copy
/// gives the same bytes and the user can correct them there.</item>
/// <item><c>fitOnly</c>: only the circle pictures and the report (no DAZ files needed). Default false.</item>
/// <item><c>daz</c> (needed unless <c>fitOnly</c>): the folders holding the G2F files (Genesis 2 Female and its
/// base UV set, the Starter Essentials). Only read.</item>
/// <item><c>cache</c>: a folder for the UV map cache (app data).</item>
/// <item><c>resolution</c>: the eye map's size (default 2048; 64 to 8192). <c>bitDepth</c>: 8 (default) or 16.</item>
/// <item><c>scleraFill</c>: <c>neutral</c> (default; <c>scleraColor</c>, default #D9D2CC) or <c>transparent</c>: an eye image
/// of an unknown layout brings no sclera, so the sclera half is always filled.</item>
/// <item><c>review</c>: write the review sheets (default true).</item>
/// </list>
/// </remarks>
public sealed class EyeRadialJob : IJobHandler
{
    public const string TypeName = "eyes-radial";

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["circles", "fitOnly", "daz", "cache", "resolution", "bitDepth", "scleraFill", "scleraColor", "review"];

    private const int CircleSheetSize = 1024;

    private const int SheetCell = 768;

    public void Run(JobContext context)
    {
        try
        {
            RunChecked(context);
        }
        catch (Exception e) when (e is DsfFormatException or FileNotFoundException or InvalidDataException or ArgumentException or InvalidOperationException)
        {
            throw new JobException("eyes-radial: " + e.Message, e);
        }
    }

    private static void RunChecked(JobContext context)
    {
        var p = context.Parameters;
        if (context.Inputs.Count == 0)
            throw new JobException("eyes-radial: give one or more eye images (a pack).");
        var fitOnly = p.GetBool("fitOnly", false);
        var resolution = p.GetInt("resolution", EyeOptions.DefaultResolution);
        if (resolution is < ConversionOptions.MinResolution or > ConversionOptions.MaxResolution)
            throw new JobException($"eyes-radial: resolution {resolution} is out of range ({ConversionOptions.MinResolution} to {ConversionOptions.MaxResolution}).");
        var bitDepth = p.GetInt("bitDepth", 8);
        if (bitDepth is not (8 or 16))
            throw new JobException($"eyes-radial: bitDepth is 8 or 16, not {bitDepth}.");
        var fill = (p.GetString("scleraFill", null) ?? EyeOptions.Name(ScleraFill.Neutral)).Trim().ToLowerInvariant() switch
        {
            "neutral" => ScleraFill.Neutral,
            "transparent" => ScleraFill.Transparent,
            var other => throw new JobException($"eyes-radial: scleraFill is neutral or transparent, not \"{other}\"."),
        };
        var colorText = p.GetString("scleraColor", null) ?? EyeOptions.DefaultScleraColor;
        var color = UvWire.ParseColor(colorText) ?? throw new JobException($"eyes-radial: scleraColor is a colour written #rrggbb, not \"{colorText}\".");
        var review = p.GetBool("review", true);
        EyeCircleSet? given = p.Find("circles") is { } circlesNode ? EyeCircleSet.Parse(circlesNode) : null;
        var names = OutputNames(context.Inputs);

        // The G2F target, unless only the circles are wanted.
        UvMapSource? target = null;
        UvMapCache? uvMaps = null;
        if (!fitOnly)
            (target, uvMaps) = Target(context);

        // The pack's circles: given, or fitted on the first image and kept in the job copy.
        context.Report($"Reading {Path.GetFileName(context.Inputs[0].Source)}");
        var first = context.Inputs[0].LoadImage().Image;
        EyeCircleSet circles;
        if (given is not null)
        {
            circles = given;
        }
        else
        {
            context.Report("Finding the irises");
            var fit = EyeCircleFit.Fit(first, context.Cancellation);
            if (fit.Eyes.Count == 0)
                throw new JobException($"eyes-radial: no iris found in {Path.GetFileName(context.Inputs[0].Source)}: {string.Join(" ", fit.Notes)} Give \"circles\" (vmtex eyes-radial --circles).");
            circles = new EyeCircleSet(first.Width, first.Height, fit.Eyes);
            context.Job.Parameters["circles"] = circles.ToJson();
        }

        // Notes from the circles alone (not from the fit), so the job copy reports the same.
        var circleNotes = EyeCircleFit.Check(circles.Eyes);
        for (var k = 0; k < context.Inputs.Count; k++)
        {
            var input = context.Inputs[k];
            var image = k == 0 ? first : LoadInput(context, input);
            var eyes = circles.For(image.Width, image.Height);
            var report = new StringBuilder();
            report.AppendLine(Invariant($"vmtex eyes-radial: {Path.GetFileName(input.Source)} ({image.Width}x{image.Height}), no route: radial fallback into VaM's eye layout, {resolution} px, {bitDepth}-bit"));
            report.AppendLine(Invariant($"circles (texels of this image; the pack's set on {circles.Width}x{circles.Height}):"));
            for (var e = 0; e < eyes.Count; e++)
                report.AppendLine(Invariant($"  eye {e + 1}: {eyes[e]}"));
            foreach (var note in circleNotes)
                report.AppendLine("note: " + note);
            context.Output.Write($"{names[k]}_eyes_circles", ".png", ImageIO.EncodePng(EyeCircleFit.Overlay(image, eyes, CircleSheetSize)));
            if (fitOnly)
            {
                report.AppendLine("fit only: no eye map written. Check the circles picture (pupil red, iris green), then run the job without fitOnly.");
                context.Output.Write($"{names[k]}_eyes_report", ".txt", Utf8(report));
                continue;
            }
            context.Report($"Converting {names[k]} ({k + 1} of {context.Inputs.Count})", (double)k / context.Inputs.Count);
            var options = new RadialEyeOptions { Resolution = resolution, ScleraFill = fill, ScleraColor = color, Cancellation = context.Cancellation };
            var result = EyeRadialConverter.Convert(target!, image, eyes, options, uvMaps);
            report.AppendLine("VaM's iris discs (texels of the output; from the G2F mesh and UV set):");
            for (var d = 0; d < result.Rings.Count; d++)
                report.AppendLine(Invariant($"  disc {d + 1}: {result.Rings[d]}, reads eye {result.EyeOfDisc[d] + 1}"));
            report.AppendLine("mapping: VaM's visible pupil reads the source pupil, the iris band the band between the pupil and iris circles, past the limbus the source's ring outside its iris");
            report.AppendLine(fill == ScleraFill.Neutral
                ? Invariant($"sclera: a plain neutral sclera ({colorText.Trim()}); an eye image of an unknown layout has none to convert")
                : "sclera: transparent (an alpha channel, opaque on the iris half)");
            foreach (var note in result.Notes)
                report.AppendLine("note: " + note);
            context.Output.Write($"{names[k]}_eyes_D", ".png", ImageIO.EncodePng(result.Image, bitDepth));
            if (review)
            {
                var sheet = new ReviewSheet($"eyes-radial {resolution} px: {names[k]}: the source with its circles, the result, the result under VaM's eye wireframe", 3, SheetCell);
                sheet.Add("source: pupil red, iris green", EyeCircleFit.Overlay(image, eyes, SheetCell));
                sheet.Add("converted (G2F eye layout)", SheetImages.ToRgb(SheetImages.Fit(result.Image, SheetCell, SheetCell)));
                sheet.Add("VaM's wireframe; red visible pupil, green limbus", EyeRadialConverter.Overlay(target!, result.Image, result.Rings, SheetCell, uvMaps));
                context.Output.Write($"{names[k]}_eyes_review", ".png", ImageIO.EncodePng(sheet.Render()));
            }
            context.Output.Write($"{names[k]}_eyes_report", ".txt", Utf8(report));
        }
    }

    private static PlanarImage LoadInput(JobContext context, JobInput input)
    {
        context.Report($"Reading {Path.GetFileName(input.Source)}");
        return input.LoadImage().Image;
    }

    /// <summary>The G2F figure and base UV set from the DAZ folders, with the output and cache rules checked.</summary>
    private static (UvMapSource Target, UvMapCache? Cache) Target(JobContext context)
    {
        var p = context.Parameters;
        var dazRoots = ConvertJob.Paths(p.GetString("daz", null), context.BaseFolder);
        if (dazRoots.Count == 0)
            throw new JobException("eyes-radial: set \"daz\", the folder(s) holding the G2F files (Genesis 2 Female Starter Essentials), or \"fitOnly\".");
        foreach (var root in dazRoots)
        {
            if (!Directory.Exists(root))
                throw new JobException($"eyes-radial: the DAZ folder \"{root}\" doesn't exist.");
        }
        OutputRules.CheckFolder(context.Job.Output, dazRoots);
        var scan = DazLibraryScanner.Scan(dazRoots, wholeRoots: dazRoots.Where(DazDropFolder.IsDropFolder).ToList());
        var route = scan.Route("g2f") ?? throw new JobException("eyes-radial: the DAZ requirements have no g2f files.");
        if (!route.Available)
            throw new JobException("eyes-radial: " + ConverterSource.DescribeMissing(scan, "g2f"));
        string Found(string suffix) => route.Files.First(f => f.File.Path.Replace('\\', '/').EndsWith(suffix, StringComparison.OrdinalIgnoreCase)).FoundAt!;
        var target = new UvMapSource(Found("/Genesis2Female.dsf"), Found("/Base Female.dsf"));
        var dsfFolders = new[] { target.GeometryPath, target.UvSetPath }.Select(f => Path.GetDirectoryName(f)!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        OutputRules.CheckFolder(context.Job.Output, dsfFolders);
        UvMapCache? cache = null;
        if (p.GetString("cache", null) is { Length: > 0 } cacheText)
        {
            var folder = Path.GetFullPath(cacheText, context.BaseFolder);
            OutputRules.CheckFolder(folder, context.Inputs.SelectMany(i => i.ProtectedFolders).Concat(dazRoots));
            foreach (var dsf in dsfFolders.Concat(dazRoots))
            {
                if (OutputGuard.IsInside(folder, dsf) || OutputGuard.IsInside(dsf, folder))
                    throw new JobRefusedException($"eyes-radial: the cache folder \"{folder}\" overlaps the DAZ folder \"{dsf}\"; keep caches in app data.");
            }
            cache = new UvMapCache(folder);
        }
        return (target, cache);
    }

    /// <summary>Each input's output name: its file name's stem, made unique in the pack.</summary>
    private static List<string> OutputNames(IReadOnlyList<JobInput> inputs)
    {
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var input in inputs)
        {
            var stem = SetClassifier.FileStem(input.Name);
            if (stem.Length == 0)
                stem = "eyes";
            var name = stem;
            for (var n = 2; !seen.Add(name); n++)
                name = $"{stem}-{n}";
            names.Add(name);
        }
        return names;
    }

    private static byte[] Utf8(StringBuilder text) => new UTF8Encoding(false).GetBytes(text.ToString().Replace("\r\n", "\n"));

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
