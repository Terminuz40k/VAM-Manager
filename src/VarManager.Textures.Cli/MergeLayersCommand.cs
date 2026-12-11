using VarManager.Textures.Jobs;
using VarManager.Textures.Layers;

namespace VarManager.Textures.Cli;

/// <summary>
/// vmtex merge-layers (T11-16): builds a merge-layers job from the layers, bottom first, and runs it.
/// With --save the job file is kept as well (and the run is from it).
/// </summary>
public static partial class Program
{
    private static int MergeLayers(Options options)
    {
        if (options.Positional.Count < 2)
            throw new JobException("vmtex merge-layers: give at least two layers, bottom first.");
        var job = BuildJob(MergeLayersJob.TypeName, options.Positional, options);
        if (options.Value("--name") is { } name)
            job.Parameters["name"] = name;
        if ((options.Value("--res") ?? options.Value("--resolution")) is { } resolution)
            job.Parameters["resolution"] = ParamValue(resolution);
        if (options.Has("--16"))
            job.Parameters["bitDepth"] = 16;
        if (options.Has("--no-sheet"))
            job.Parameters["sheet"] = false;

        if (options.Value("--save") is { } save)
        {
            var path = Path.GetFullPath(save);
            if (File.Exists(path))
                throw new JobRefusedException($"\"{save}\" exists; won't overwrite a job file.");
            job.Save(path);
            Console.WriteLine($"wrote {path}");
            return Report(JobRunner.RunFile(path));
        }
        return Report(JobRunner.Run(job, Environment.CurrentDirectory));
    }
}
