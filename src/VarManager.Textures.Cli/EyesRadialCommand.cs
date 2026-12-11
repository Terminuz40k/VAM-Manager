using VarManager.Textures.Converter;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Cli;

/// <summary>vmtex eyes-radial (T11-12): eye images of no known route, mapped radially into VaM's eye layout.</summary>
public static partial class Program
{
    private static int EyesRadial(Options options)
    {
        IReadOnlyList<string> sources;
        try
        {
            sources = SetSources.Collect(options.Positional);
        }
        catch (FileNotFoundException e)
        {
            throw new JobException("vmtex eyes-radial: " + e.Message, e);
        }
        if (sources.Count == 0)
            throw new JobException("vmtex eyes-radial: no images found in " + string.Join(", ", options.Positional) + ".");

        // The pack's circles: --circles, else fitted on the first image (printed, so the user can correct them).
        var first = JobInput.Resolve(sources[0], Environment.CurrentDirectory, options.FullPath("--packages")).LoadImage().Image;
        EyeCircleSet circles;
        if (options.Value("--circles") is { } text)
        {
            circles = EyeCircleSet.Parse(new EyeCircleSet(first.Width, first.Height, EyeCircleSet.ParseText(text)).ToJson());
            foreach (var note in EyeCircleFit.Check(circles.Eyes))
                Console.WriteLine("note: " + note);
            Console.WriteLine($"Circles given for {Path.GetFileName(sources[0])} ({first.Width}x{first.Height}):");
        }
        else
        {
            var fit = EyeCircleFit.Fit(first);
            foreach (var note in fit.Notes)
                Console.WriteLine("note: " + note);
            if (fit.Eyes.Count == 0)
                throw new JobException($"vmtex eyes-radial: no iris found in {Path.GetFileName(sources[0])}; give the circles with --circles px,py,pr,ix,iy,ir[;...] (texels: pupil, then iris).");
            circles = new EyeCircleSet(first.Width, first.Height, fit.Eyes);
            Console.WriteLine($"Circles found in {Path.GetFileName(sources[0])} ({first.Width}x{first.Height}):");
        }
        for (var e = 0; e < circles.Eyes.Count; e++)
            Console.WriteLine($"  eye {e + 1}: {circles.Eyes[e]}");
        Console.WriteLine($"  as --circles: \"{circles.ToText()}\"");
        if (sources.Count > 1)
            Console.WriteLine($"Every image of the pack ({sources.Count}) uses these circles.");

        var job = BuildJob(EyeRadialJob.TypeName, sources, options);
        job.Parameters["circles"] = circles.ToJson();
        if (options.Values("--daz").Select(Path.GetFullPath).ToList() is { Count: > 0 } dazRoots)
            job.Parameters["daz"] = string.Join(";", dazRoots);
        if ((options.Value("--eye-res") ?? options.Value("--res")) is { } res)
            job.Parameters["resolution"] = ParamValue(res);
        if (options.Value("--sclera-fill") is { } fill)
            job.Parameters["scleraFill"] = fill;
        if (options.Value("--sclera-color") is { } color)
            job.Parameters["scleraColor"] = color;
        if (options.FullPath("--cache") is { } cache)
            job.Parameters["cache"] = cache;
        if (options.Has("--16"))
            job.Parameters["bitDepth"] = 16;

        if (options.Value("--save") is { } save)
        {
            if (File.Exists(save))
                throw new JobRefusedException($"\"{save}\" exists; won't overwrite a job file.");
            job.Save(save);
            Console.WriteLine($"wrote {save}");
        }
        if (!options.Has("--confirm"))
        {
            // The confirmation step: the circles drawn on each image, nothing converted.
            var fitOnly = job.Clone();
            fitOnly.Parameters["fitOnly"] = true;
            Report(JobRunner.Run(fitOnly, Environment.CurrentDirectory));
            Console.WriteLine("Check the circles pictures (pupil red, iris green). Correct them with --circles, then run again with --daz <folder> --confirm to convert (or vmtex run the saved job).");
            return 0;
        }
        if (!job.Parameters.ContainsKey("daz"))
            throw new JobException("vmtex eyes-radial: give the folder(s) with the G2F files with --daz (Genesis 2 Female Starter Essentials).");
        return Report(JobRunner.Run(job, Environment.CurrentDirectory));
    }
}
