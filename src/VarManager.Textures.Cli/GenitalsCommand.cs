using VarManager.Core.Settings;
using VarManager.Textures.Genitals;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Cli;

/// <summary>
/// vmtex genitals masks (T11-8a): builds a genital-masks job from the genitals UV template and VaM's
/// FemaleBase folder (from --female-base, --vam, or the VaM folder in a VarManagerData folder's
/// settings) and runs it. With --save the job file keeps paths relative to its own folder, so it
/// holds no absolute user paths and still runs from there.
/// </summary>
public static partial class Program
{
    private static int GenitalMasks(Options options)
    {
        var template = options.FullPath("--template") ?? throw new JobException("vmtex genitals masks: give the genitals UV template with --template (G2F GENS (defaultmat).png).");
        var data = options.FullPath("--data");
        var femaleBase = options.FullPath("--female-base");
        if (femaleBase is null)
        {
            var vam = options.FullPath("--vam")
                ?? (data is null ? null : new SettingsStore(data).Load().Value.Folders.VamRoot)
                ?? throw new JobException("vmtex genitals masks: give VaM's folder with --vam, its FemaleBase folder with --female-base, or a VarManagerData folder with --data whose settings name VaM's folder.");
            femaleBase = FemaleBaseMaps.Folder(vam);
        }
        var output = options.FullPath("--out") ?? throw new JobException("vmtex genitals masks: give an output folder with --out.");
        var cache = options.FullPath("--cache") ?? (data is null ? null : Path.Combine(data, "TextureCache"));

        var job = new JobFile { Type = GenitalMasksJob.TypeName, Inputs = [template], Output = output };
        job.Parameters["femaleBase"] = femaleBase;
        if (cache is not null)
            job.Parameters["cache"] = cache;
        if ((options.Value("--res") ?? options.Value("--resolution")) is { } resolution)
            job.Parameters["resolution"] = ParamValue(resolution);
        if (options.Has("--no-sheet"))
            job.Parameters["sheet"] = false;
        foreach (var param in options.Values("--param"))
        {
            var equals = param.IndexOf('=');
            if (equals <= 0)
                throw new JobException($"--param {param}: write it as name=value.");
            job.Parameters[param[..equals]] = ParamValue(param[(equals + 1)..]);
        }

        if (options.Value("--save") is { } save)
        {
            var path = Path.GetFullPath(save);
            if (File.Exists(path))
                throw new JobRefusedException($"\"{save}\" exists; won't overwrite a job file.");
            var folder = Path.GetDirectoryName(path)!;
            var kept = job.Clone();
            kept.Inputs = [Relative(folder, template)];
            kept.Output = Relative(folder, output);
            kept.Parameters["femaleBase"] = Relative(folder, femaleBase);
            if (cache is not null)
                kept.Parameters["cache"] = Relative(folder, cache);
            kept.Save(path);
            Console.WriteLine($"wrote {path}");
            return Report(JobRunner.RunFile(path));
        }
        return Report(JobRunner.Run(job, Environment.CurrentDirectory));
    }

    /// <summary>A path relative to <paramref name="folder"/> when both are on the same drive; else as is.</summary>
    private static string Relative(string folder, string path) =>
        string.Equals(Path.GetPathRoot(folder), Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase)
            ? Path.GetRelativePath(folder, path)
            : path;
}
