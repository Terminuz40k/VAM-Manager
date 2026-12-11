using System.Globalization;
using System.Text.Json;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Swatch;

/// <summary>
/// "swatch" (T13-6, docs/phase2/CONVERT-EXTRAS-AND-SKIN-BUILDER.md section 3): a skin preset's thumbnail,
/// a square JPEG of the face diffuse around the eyes, nose and mouth with the base preset's Skin Color
/// applied, and the look's pack counts in the bottom-right corner.
/// </summary>
/// <remarks>
/// <para>Inputs: the face diffuse; then, unless <c>region</c> is given, the figure .dsf (Genesis2Female.dsf)
/// and the UV set .dsf the face map is laid out in (the character's, for example Base Female), which give
/// the region (<see cref="SwatchRegion"/>).</para>
/// <para>Parameters: <c>region</c> (x,y,width,height as fractions of the tile; instead of the .dsf files);
/// <c>margin</c> (around the features, a fraction of their size, default 0.04); <c>cache</c> (a folder in app
/// data for the UV map and mask; doesn't change the result); <c>skinColor</c> (the base preset's Skin Color,
/// <c>h,s,v</c> as the preset stores it or <c>#rrggbb</c>; default white); <c>contents</c> (the package's extras:
/// an array of <c>{"kind": "lips"|"makeup"|"eyes", "variant": name}</c>); <c>textColor</c> (#rrggbb, default
/// #FFD400, the Settings value); <c>textSize</c> (px at 512, default 56); <c>size</c> (default 512);
/// <c>quality</c> (JPEG, default 90); <c>renderer</c> (<c>flat</c>, the only one until the T13-5 preview);
/// <c>name</c> (output stem, default <c>swatch</c>).</para>
/// <para>Writes <c>&lt;name&gt;_&lt;hash&gt;.jpg</c> and <c>&lt;name&gt;_&lt;hash&gt;.json</c> (the region, colour
/// and counts used). VaM shows a preset's thumbnail from a JPEG with the preset's base name next to the
/// <c>.vap</c>; the package step (T13-7) copies the JPEG there under that name. A JPEG, not a PNG
/// (texture rule 3 is about maps): VaM's convention for thumbnails.</para>
/// </remarks>
public sealed class SwatchJob : IJobHandler
{
    public const string TypeName = "swatch";

    public const int DefaultSize = 512;

    public const int DefaultQuality = 90;

    public string Type => TypeName;

    public IReadOnlyCollection<string>? ParameterNames { get; } =
        ["region", "margin", "cache", "skinColor", "contents", "textColor", "textSize", "size", "quality", "renderer", "name"];

    /// <summary>The renderers a job can pick; T13-5 adds its preview here.</summary>
    public static IReadOnlyList<ISwatchRenderer> Renderers { get; } = [new FlatSwatchRenderer()];

    public void Run(JobContext context)
    {
        var p = context.Parameters;
        if (context.Inputs.Count == 0)
            throw new JobException("swatch: the first input is the face diffuse.");
        var size = p.GetInt("size", DefaultSize);
        if (size is < 64 or > 4096)
            throw new JobException($"swatch: size {size} is out of range (64 to 4096).");
        var quality = p.GetInt("quality", DefaultQuality);
        if (quality is < 1 or > 100)
            throw new JobException($"swatch: quality {quality} is out of range (1 to 100).");
        var name = p.GetString("name", "swatch")!;
        var rendererName = p.GetString("renderer", FlatSwatchRenderer.RendererName)!;
        var renderer = Renderers.FirstOrDefault(r => r.Name.Equals(rendererName, StringComparison.OrdinalIgnoreCase))
            ?? throw new JobException($"swatch: renderer \"{rendererName}\" isn't known; use {string.Join(", ", Renderers.Select(r => r.Name))}.");

        var skinText = p.GetString("skinColor", null);
        var skin = skinText is null ? (1f, 1f, 1f)
            : SwatchColors.Parse(skinText) ?? throw new JobException($"swatch: skinColor is h,s,v (0 to 1 each, as the preset stores it) or #rrggbb, not \"{skinText}\".");
        var textText = p.GetString("textColor", SwatchColors.DefaultTextColor)!;
        var textColor = SwatchColors.IsHex(textText) ? SwatchColors.Parse(textText)!.Value
            : throw new JobException($"swatch: textColor is a colour written #rrggbb, not \"{textText}\".");
        var textSize = p.GetDouble("textSize", new SwatchTextStyle().FontSize);
        if (textSize is < 8 or > 200)
            throw new JobException($"swatch: textSize {textSize} is out of range (8 to 200 px at 512).");

        IReadOnlyList<SwatchPackCount> counts;
        try
        {
            counts = SwatchPackCounts.Count(SwatchPackCounts.Parse(p.Find("contents")));
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            throw new JobException("swatch: " + e.Message, e);
        }

        context.Report("Finding the face region");
        var region = Region(context);

        context.Report("Rendering the swatch");
        var face = context.Inputs[0].LoadImage().Image;
        if (face.Channels < 3)
            throw new JobException($"swatch: \"{context.Inputs[0].Name}\" has no colour; the first input is the face diffuse.");
        var image = renderer.Render(new SwatchScene(face, region, skin), size);
        SwatchOverlay.Draw(image, counts, new SwatchTextStyle { FontSize = textSize, TextColor = textColor });

        var jpeg = context.Output.Write(name, ".jpg", ImageIO.EncodeJpeg(image, quality));
        context.Output.Write(name, ".json", Record(Path.GetFileName(jpeg.Path), region, skinText, textText, counts, renderer.Name));
    }

    private static PreviewRect Region(JobContext context)
    {
        var p = context.Parameters;
        var margin = p.GetDouble("margin", SwatchRegion.DefaultMargin);
        if (margin is < 0 or > 1)
            throw new JobException($"swatch: margin {margin.ToString(CultureInfo.InvariantCulture)} is out of range (0 to 1).");
        if (p.GetString("region", null) is { } text)
        {
            if (context.Inputs.Count > 1)
                throw new JobException("swatch: give either the region or the figure and UV set .dsf files, not both.");
            try
            {
                return SwatchRegion.Parse(text);
            }
            catch (FormatException e)
            {
                throw new JobException("swatch: " + e.Message, e);
            }
        }
        if (context.Inputs.Count != 3)
            throw new JobException("swatch: after the face diffuse, give the figure .dsf and its UV set .dsf (for the face region), or the region parameter.");
        var figure = context.Inputs[1].FilePath;
        var uvSet = context.Inputs[2].FilePath;
        if (figure is null || uvSet is null || !figure.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase) || !uvSet.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase))
            throw new JobException("swatch: inputs 2 and 3 are the figure .dsf and the UV set .dsf, as plain files.");
        string? cache = null;
        if (p.GetString("cache", null) is { } cacheText)
        {
            cache = Path.GetFullPath(cacheText, context.BaseFolder);
            OutputRules.CheckFolder(cache, context.Inputs.SelectMany(i => i.ProtectedFolders));
        }
        try
        {
            return SwatchRegion.FromUvLayout(MaskSourceFiles.Open(figure, uvSet), cache, margin);
        }
        catch (Exception e) when (e is FileNotFoundException or Daz.DsfFormatException or InvalidOperationException or KeyNotFoundException)
        {
            throw new JobException("swatch: " + e.Message, e);
        }
    }

    private static byte[] Record(string image, PreviewRect region, string? skinColor, string textColor, IReadOnlyList<SwatchPackCount> counts, string renderer)
    {
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            json.WriteStartObject();
            json.WriteNumber("schemaVersion", 1);
            json.WriteString("image", image);
            json.WriteString("region", SwatchRegion.Format(region));
            json.WriteString("renderer", renderer);
            json.WriteString("skinColor", skinColor ?? "#FFFFFF");
            json.WriteString("textColor", textColor);
            json.WriteStartArray("counts");
            foreach (var count in counts)
            {
                json.WriteStartObject();
                json.WriteString("kind", count.Kind);
                json.WriteNumber("count", count.Count);
                json.WriteString("text", count.Text);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return buffer.ToArray();
    }
}
