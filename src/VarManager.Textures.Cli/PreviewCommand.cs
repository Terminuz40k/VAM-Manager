using System.Globalization;
using VarManager.Core.SkinPresets;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Preview;

namespace VarManager.Textures.Cli;

/// <summary>
/// vmtex preview (T13-5): renders a skin preset with the Skin Builder's approximate desktop preview, on
/// the G2F figure from the user's .dsf files, to a PNG with a content-hash name. Read-only on every input.
/// </summary>
public static partial class Program
{
    private static int SkinPreview(Options options)
    {
        var presetPath = Path.GetFullPath(options.Positional[0]);
        var figure = options.FullPath("--figure") ?? throw new JobException("vmtex preview needs --figure <Genesis2Female.dsf>.");
        var uv = options.FullPath("--uv") ?? throw new JobException("vmtex preview needs --uv <UV set .dsf>.");
        var output = options.FullPath("--out") ?? Path.GetFullPath(Path.Combine("out", "review", "preview"));
        var vam = options.FullPath("--vam");
        var packages = options.FullPath("--packages");
        var inputs = new List<string> { figure, uv };
        if (File.Exists(presetPath))
            inputs.Add(presetPath);
        OutputRules.CheckFolder(output, inputs.Select(p => Path.GetDirectoryName(p)!));

        var preset = SkinPreset.Load(presetPath, packages);
        var mesh = PreviewMesh.FromDsf(DsfReader.LoadGeometry(figure), DsfReader.LoadUvSet(uv));
        var (maps, errors) = PreviewMaps.Load(PreviewMaps.SlotsOf(preset), url => PreviewMaps.OpenUrl(url, vam, packages));
        foreach (var (slot, error) in errors)
            Console.WriteLine($"{slot.Item1} {slot.Item2}: not shown ({error})");

        var (width, height) = ParseSize(options.Value("--size") ?? "720x960");
        var view = (options.Value("--view") ?? "body").ToLowerInvariant();
        var camera = view switch
        {
            "face" => PreviewCamera.Face(mesh),
            "torso" => PreviewCamera.Torso(mesh),
            "body" => PreviewCamera.FullBody(mesh, (float)width / height),
            _ => throw new JobException($"--view is face, torso or body, not \"{view}\"."),
        };
        camera = camera.Orbit(Float(options, "--yaw", 0), Float(options, "--pitch", 0));
        var supersample = (int)Float(options, "--supersample", 2);
        var surface = SkinPreviewRenderer.Rasterize(mesh, maps, camera, width, height, Math.Clamp(supersample, 1, 4));
        var frame = SkinPreviewRenderer.Shade(surface, SkinShading.FromPreset(preset));
        var png = ImageIO.EncodePng(frame.ToImage());
        Directory.CreateDirectory(output);
        var name = OutputRules.HashedName($"preview_{Path.GetFileNameWithoutExtension(presetPath)}_{view}", ".png", png);
        var path = Path.Combine(output, name);
        if (!File.Exists(path))
            File.WriteAllBytes(path, png);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{path} (approximate; rasterize {surface.Milliseconds:0} ms, shade {frame.Milliseconds:0} ms)"));
        return 0;
    }

    private static (int Width, int Height) ParseSize(string text)
    {
        var parts = text.Split('x', 'X');
        if (parts.Length == 2 && int.TryParse(parts[0], CultureInfo.InvariantCulture, out var w) && int.TryParse(parts[1], CultureInfo.InvariantCulture, out var h)
            && w is >= 16 and <= 4096 && h is >= 16 and <= 4096)
            return (w, h);
        throw new JobException($"--size is <width>x<height> (16 to 4096 each), not \"{text}\".");
    }

    private static float Float(Options options, string name, float fallback) =>
        options.Value(name) is { } text
            ? float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : throw new JobException($"{name} needs a number, not \"{text}\".")
            : fallback;
}
