using System.Globalization;
using System.Text.Json;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;

namespace VarManager.Textures.Layers;

/// <summary>
/// "merge-layers" (T11-16): the inputs, RGBA PNGs on the face layout taken bottom first (the last input
/// is on top), composited into one face detail map with <see cref="LayerMerge.Composite"/>.
/// </summary>
/// <remarks>
/// <para>Parameters:</para>
/// <list type="bullet">
/// <item><c>name</c>: the output stem, default <c>merged</c>; writes <c>&lt;name&gt;_face_detail_&lt;hash&gt;.png</c>.</item>
/// <item><c>resolution</c>: the output width in texels (the height keeps the inputs' aspect). Default: the
/// largest input. An input of another size is resampled (<see cref="LayerMerge.Resample"/>) and the
/// report says so. Inputs of different aspect ratios are refused.</item>
/// <item><c>bitDepth</c>: 8 (default) or 16.</item>
/// <item><c>sheet</c>: write the review sheet (default true).</item>
/// </list>
/// <para>Besides the map, the job writes <c>&lt;name&gt;_merge_&lt;hash&gt;.json</c>: what the Skin Builder tray
/// (T13-2) lists the map by. Its <c>kind</c> is <see cref="Kind"/>, then the output's file name, size and
/// bit depth, and the layers bottom first, each with its input, SHA-256, size, whether it had alpha and
/// how it was resampled. The job copy next to it holds the inputs in the same order.</para>
/// </remarks>
public sealed class MergeLayersJob : IJobHandler
{
    public const string TypeName = "merge-layers";

    /// <summary>What the merged map is, for the Skin Builder tray: a layer for the face Detail slot.</summary>
    public const string Kind = "faceDetail";

    /// <summary>The report's own schema version; fields are only ever added.</summary>
    public const int ReportSchemaVersion = 1;

    public const int MaxResolution = 16384;

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } = ["name", "resolution", "bitDepth", "sheet"];

    public void Run(JobContext context)
    {
        var p = context.Parameters;
        var name = p.GetString("name", "merged") ?? "merged";
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new JobException($"merge-layers: \"{name}\" can't be an output name.");
        var bitDepth = p.GetInt("bitDepth", 8);
        if (bitDepth is not (8 or 16))
            throw new JobException($"merge-layers: bitDepth is 8 or 16, not {bitDepth}.");
        var writeSheet = p.GetBool("sheet", true);
        if (context.Inputs.Count < 2)
            throw new JobException($"merge-layers: give at least two layers, bottom first; the job has {context.Inputs.Count}.");

        var loaded = new List<(JobInput Input, LoadedImage Image)>();
        for (var k = 0; k < context.Inputs.Count; k++)
        {
            context.Report($"Reading layer {k + 1} of {context.Inputs.Count}", 0.5 * k / context.Inputs.Count);
            var input = context.Inputs[k];
            var image = input.LoadImage();
            if (image.Channels is not (1 or 3 or 4))
                throw new JobException($"merge-layers: \"{input.Source}\" has {image.Channels} channels; a layer is RGBA, RGB or grey.");
            loaded.Add((input, image));
        }

        // Output size: the largest input, or the resolution asked for; every input of the same aspect.
        var largest = loaded.MaxBy(l => (long)l.Image.Image.Width * l.Image.Image.Height).Image.Image;
        foreach (var (input, image) in loaded)
        {
            if ((long)image.Image.Width * largest.Height != (long)largest.Width * image.Image.Height)
                throw new JobException($"merge-layers: \"{input.Source}\" is {image.Image.Width}×{image.Image.Height}, another shape than {largest.Width}×{largest.Height}; layers on the face layout share one aspect ratio.");
        }
        int width = largest.Width, height = largest.Height;
        if (p.Has("resolution"))
        {
            width = p.GetInt("resolution", width);
            if (width is < 16 or > MaxResolution)
                throw new JobException($"merge-layers: resolution is 16 to {MaxResolution}, not {width}.");
            if ((long)width * largest.Height % largest.Width != 0)
                throw new JobException($"merge-layers: resolution {width} doesn't keep the layers' aspect ({largest.Width}×{largest.Height}) in whole texels.");
            height = (int)((long)width * largest.Height / largest.Width);
        }

        var layers = new List<PlanarImage>();
        var resampled = new List<string?>();
        foreach (var (_, image) in loaded)
        {
            var rgba = LayerMerge.ToRgba(image.Image);
            int sw = rgba.Width, sh = rgba.Height;
            if (sw == width && sh == height)
            {
                layers.Add(rgba);
                resampled.Add(null);
            }
            else
            {
                layers.Add(LayerMerge.Resample(rgba, width, height));
                resampled.Add(string.Create(CultureInfo.InvariantCulture,
                    $"{(width <= sw && height <= sh ? "area average" : "bilinear")} from {sw}x{sh}"));
            }
        }

        context.Report("Merging the layers", 0.6);
        var merged = LayerMerge.Composite(layers);
        context.Report("Writing the merged map", 0.8);
        var output = context.Output.WritePng(name + "_face_detail", merged, bitDepth);

        var json = Report(output.Path, width, height, bitDepth, loaded, resampled, context);
        context.Output.Write(name + "_merge", ".json", json);

        if (writeSheet)
        {
            context.Report("Writing the review sheet", 0.9);
            var sheet = Sheet($"merge-layers: {loaded.Count} layers, bottom first, into {Path.GetFileName(output.Path)}",
                layers, loaded.Select(l => l.Input.Name).ToList(), merged);
            context.Output.WritePng(name + "_merge_review", sheet);
        }
    }

    private static byte[] Report(string outputPath, int width, int height, int bitDepth,
        List<(JobInput Input, LoadedImage Image)> loaded, List<string?> resampled, JobContext context)
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", ReportSchemaVersion);
            json.WriteString("kind", Kind);
            json.WriteString("tile", "face");
            json.WriteString("output", Path.GetFileName(outputPath));
            json.WriteNumber("width", width);
            json.WriteNumber("height", height);
            json.WriteNumber("bitDepth", bitDepth);
            json.WriteString("order", "bottom first");
            json.WriteString("compositing", "straight-alpha over");
            json.WriteStartArray("layers");
            for (var k = 0; k < loaded.Count; k++)
            {
                var (input, image) = loaded[k];
                json.WriteStartObject();
                json.WriteNumber("position", k + 1);
                json.WriteString("input", context.Job.Inputs[k]);
                json.WriteString("name", input.Name);
                json.WriteString("sha256", context.Job.ResolvedInputs is { } r && k < r.Count ? r[k].Sha256 : "");
                json.WriteNumber("width", image.Image.Width);
                json.WriteNumber("height", image.Image.Height);
                json.WriteBoolean("alpha", image.Channels == 4);
                if (resampled[k] is { } how)
                    json.WriteString("resampled", how);
                else
                    json.WriteNull("resampled");
                json.WriteEndObject();
            }
            json.WriteEndArray();
            var notes = new List<string>();
            for (var k = 0; k < loaded.Count; k++)
            {
                if (loaded[k].Image.Channels != 4)
                    notes.Add($"Layer {k + 1} ({loaded[k].Input.Name}) has no alpha: it is opaque and hides every layer below it.");
                if (resampled[k] is { } how)
                    notes.Add($"Layer {k + 1} ({loaded[k].Input.Name}) was resampled to {width}x{height} ({how}).");
            }
            json.WriteStartArray("notes");
            foreach (var note in notes)
                json.WriteStringValue(note);
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return stream.ToArray();
    }

    /// <summary>The review sheet: each layer and the merged map over a checkerboard, with their alphas.</summary>
    public static PlanarImage Sheet(string title, IReadOnlyList<PlanarImage> layers, IReadOnlyList<string> names, PlanarImage merged)
    {
        int w = merged.Width, h = merged.Height;
        var checker = Checkerboard(w, h, Math.Max(4, w / 128));
        var sheet = new ReviewSheet(title, 4, 512);
        for (var k = 0; k < layers.Count; k++)
        {
            var label = $"layer {k + 1}{(k == 0 ? " (bottom)" : k == layers.Count - 1 ? " (top)" : "")}: {names[k]}";
            sheet.Add(label + " over a checkerboard", LayerMerge.Over(layers[k], checker));
            sheet.Add($"layer {k + 1} alpha", PlanarImage.FromPlanes(w, h, layers[k][3]));
        }
        if (layers.Count % 2 == 1)
        {
            sheet.AddEmpty();
            sheet.AddEmpty();
        }
        sheet.Add("merged over a checkerboard", LayerMerge.Over(merged, checker));
        sheet.Add("merged alpha", PlanarImage.FromPlanes(w, h, merged[3]));
        sheet.Add("merged colour (no alpha)", PlanarImage.FromPlanes(w, h, merged[0], merged[1], merged[2]));
        return sheet.Render();
    }

    private static PlanarImage Checkerboard(int w, int h, int square)
    {
        var image = new PlanarImage(w, h, 3);
        Parallel.For(0, h, y =>
        {
            for (var x = 0; x < w; x++)
            {
                var v = ((x / square) + (y / square)) % 2 == 0 ? 0.35f : 0.65f;
                var i = y * w + x;
                image[0][i] = image[1][i] = image[2][i] = v;
            }
        });
        return image;
    }
}
