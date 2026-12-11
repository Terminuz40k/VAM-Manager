using System.Globalization;
using System.Text.Json.Nodes;
using VarManager.Core.Settings;
using VarManager.Core.SkinPresets;
using VarManager.Textures.Jobs;
using VarManager.Textures.Swatch;

namespace VarManager.Textures.Cli;

/// <summary>
/// vmtex swatch (T13-6): builds a swatch job (a skin preset's thumbnail with the pack counts) and runs it.
/// The Skin Color comes from --skin-color or a skin preset (--preset); the counts' colour from --color,
/// else a VarManagerData folder's settings (--data), else #FFD400; the contents from a JSON file
/// (--contents) and --item kind=variant.
/// </summary>
public static partial class Program
{
    private static int Swatch(Options options)
    {
        try
        {
            return SwatchChecked(options);
        }
        catch (FormatException e)
        {
            throw new JobException("vmtex swatch: " + e.Message, e);
        }
    }

    private static int SwatchChecked(Options options)
    {
        var face = options.Positional[0];
        var output = options.FullPath("--out") ?? throw new JobException("vmtex swatch: give an output folder with --out.");
        var data = options.FullPath("--data");
        var settings = data is null ? null : new SettingsStore(data).Load().Value;

        var job = new JobFile { Type = SwatchJob.TypeName, Inputs = [Path.GetFullPath(face)], Output = output, Packages = options.FullPath("--packages") };
        if (options.Value("--region") is { } region)
        {
            job.Parameters["region"] = region;
        }
        else
        {
            var figure = options.FullPath("--figure");
            var uv = options.FullPath("--uv");
            if (figure is null || uv is null)
                throw new JobException("vmtex swatch: give the figure and UV set with --figure <Genesis2Female.dsf> --uv <UV set .dsf>, or the face region with --region x,y,w,h.");
            job.Inputs.Add(figure);
            job.Inputs.Add(uv);
            if ((options.FullPath("--cache") ?? (data is null ? null : Path.Combine(data, "TextureCache"))) is { } cache)
                job.Parameters["cache"] = cache;
        }
        if (options.Value("--margin") is { } margin)
            job.Parameters["margin"] = ParamValue(margin);

        if (options.Value("--skin-color") is { } skin)
        {
            job.Parameters["skinColor"] = skin;
        }
        else if (options.Value("--preset") is { } presetPath)
        {
            var preset = SkinPreset.Load(Path.GetFullPath(presetPath), options.FullPath("--packages"));
            if (preset.GetSkinColor(SkinPreset.SkinColor) is { } hsv)
                job.Parameters["skinColor"] = string.Create(CultureInfo.InvariantCulture, $"{hsv.H},{hsv.S},{hsv.V}");
            else
                Console.WriteLine("the preset has no Skin Color; the swatch uses white (the map as it is)");
        }

        var contents = new JsonArray();
        if (options.FullPath("--contents") is { } contentsFile)
        {
            foreach (var item in SwatchPackCounts.Parse(JsonNode.Parse(File.ReadAllText(contentsFile))))
                contents.Add(new JsonObject { ["kind"] = item.Kind, ["variant"] = item.Variant });
        }
        foreach (var item in options.Values("--item"))
        {
            var equals = item.IndexOf('=');
            if (equals <= 0)
                throw new JobException($"--item {item}: write it as kind=variant, for example lips=Red.");
            contents.Add(new JsonObject { ["kind"] = item[..equals], ["variant"] = item[(equals + 1)..] });
        }
        if (contents.Count > 0)
            job.Parameters["contents"] = contents;

        job.Parameters["textColor"] = options.Value("--color") ?? settings?.SkinBuilder.EffectiveSwatchTextColor() ?? SkinBuilderSettings.DefaultSwatchTextColor;
        if (options.Value("--size") is { } size)
            job.Parameters["size"] = ParamValue(size);
        if (options.Value("--text-size") is { } textSize)
            job.Parameters["textSize"] = ParamValue(textSize);
        if (options.Value("--name") is { } name)
            job.Parameters["name"] = name;

        if (options.Value("--save") is { } save)
        {
            var path = Path.GetFullPath(save);
            if (File.Exists(path))
                throw new JobRefusedException($"\"{save}\" exists; won't overwrite a job file.");
            job.Save(path);
            Console.WriteLine($"wrote {path}");
        }
        var result = JobRunner.Run(job, Environment.CurrentDirectory);
        if (result.Files.FirstOrDefault(f => f.Path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) is { } record
            && JsonNode.Parse(File.ReadAllText(record.Path)) is JsonObject json)
        {
            Console.WriteLine($"region {json["region"]}");
            var lines = (json["counts"] as JsonArray)?.Select(c => c?["text"]?.GetValue<string>()).ToList() ?? [];
            Console.WriteLine(lines.Count == 0 ? "no pack counts" : "counts: " + string.Join(" / ", lines));
        }
        return Report(result);
    }
}
