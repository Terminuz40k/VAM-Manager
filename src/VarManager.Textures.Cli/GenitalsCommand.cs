using System.Text;
using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Settings;
using VarManager.Core.TextureSets;
using VarManager.Textures.Genitals;
using VarManager.Textures.Imaging;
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

    /// <summary>
    /// vmtex genitals donors (T11-8b): lists the genitals donors (VaM's FemaleBase, the texture-set index
    /// of a VarManagerData folder, its added files and folders, and any --add) with each one's check,
    /// and with --out writes the list as a review sheet and a text report. Results and thumbnails are
    /// cached in --cache (default &lt;data&gt;\TextureCache).
    /// </summary>
    private static int GenitalDonors(Options options)
    {
        var template = options.FullPath("--template") ?? throw new JobException("vmtex genitals donors: give the genitals UV template with --template (G2F GENS (defaultmat).png).");
        var data = options.FullPath("--data");
        var settings = data is null ? null : new SettingsStore(data).Load().Value;
        var vam = options.FullPath("--vam") ?? settings?.Folders.VamRoot
            ?? throw new JobException("vmtex genitals donors: give VaM's folder with --vam, or a VarManagerData folder with --data whose settings name it.");
        var cache = options.FullPath("--cache") ?? (data is null ? null : Path.Combine(data, "TextureCache"))
            ?? throw new JobException("vmtex genitals donors: give a cache folder in app data with --cache, or a VarManagerData folder with --data.");
        var (torso, genitals) = FemaleBaseMaps.Find(FemaleBaseMaps.Folder(vam));
        var added = options.Values("--add").Select(Path.GetFullPath).ToList();
        var sources = DonorSources(data, settings, vam, added);
        var defaultDonor = options.Value("--default") ?? settings?.Genitals.DefaultDonor;

        var output = options.FullPath("--out");
        if (output is not null)
        {
            var inputs = new[] { Path.GetDirectoryName(template)!, FemaleBaseMaps.Folder(vam) }.Concat(added.Select(a => File.Exists(a) ? Path.GetDirectoryName(a)! : a));
            foreach (var input in inputs)
            {
                if (OutputGuard.IsInside(output, input) || OutputGuard.IsInside(input, output))
                    throw new JobRefusedException($"the output folder {output} overlaps the input folder {input}; outputs never go next to the inputs (texture rule 1).");
            }
        }

        var catalog = new GenitalDonorCatalog(GenitalMaskSources.FromFiles(template, torso, genitals), cache);
        var donors = catalog.List(sources, new Progress<(int Done, int Total, string Name)>(p =>
        {
            if (p.Done < p.Total)
                Console.Error.WriteLine($"checking {p.Done + 1}/{p.Total}: {p.Name}");
        }));
        var picked = GenitalDonorCatalog.Pick(donors, null, null, defaultDonor, out var note);

        var report = new StringBuilder();
        foreach (var donor in donors)
        {
            var status = !donor.Valid ? "REJECTED" : donor.Hair ? "hair" : "ok";
            report.AppendLine($"[{status}] {donor.Name} ({donor.Source.Origin}: {donor.Source.Location})");
            report.AppendLine($"    key: {donor.Key}");
            foreach (var problem in donor.Problems)
                report.AppendLine("    problem: " + problem);
            foreach (var warning in donor.Warnings)
                report.AppendLine("    warning: " + warning);
            foreach (var line in donor.Report.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("problem:") && !l.StartsWith("warning:") && !l.StartsWith("status:")))
                report.AppendLine("    " + line);
            if (donor.ThumbnailPath is not null)
                report.AppendLine("    thumbnail: " + donor.ThumbnailPath);
        }
        report.AppendLine($"genitals tile donor: {picked?.Name ?? "none (VaM's own maps can't be read)"}");
        if (note is not null)
            report.AppendLine("note: " + note);
        Console.Write(report.ToString());

        if (output is not null)
        {
            Directory.CreateDirectory(output);
            var sheet = Path.Combine(output, "genital-donors.png");
            ImageIO.SavePng(GenitalDonorSheet.Render(donors, defaultDonor), sheet);
            File.WriteAllText(Path.Combine(output, "genital-donors.txt"), report.ToString());
            Console.WriteLine($"wrote {sheet}");
        }
        return 0;
    }

    /// <summary>
    /// The donors the list knows: VaM's FemaleBase, then with a VarManagerData folder its texture-set
    /// index and added donors, then <paramref name="added"/>.
    /// </summary>
    private static List<GenitalDonorSource> DonorSources(string? data, AppSettings? settings, string vam, IEnumerable<string> added)
    {
        var sources = new List<GenitalDonorSource> { GenitalDonorFinder.FemaleBase(vam) };
        if (data is not null)
        {
            var index = new IndexStore(data).Load().Index;
            var own = new OwnContentService(data).Current;
            sources.AddRange(GenitalDonorFinder.FromLibrary(TextureSetCatalog.Build(index, own, vam), index, own, vam));
            sources.AddRange(GenitalDonorFinder.FromAdded(settings?.Genitals.AddedDonors ?? [], vam));
        }
        sources.AddRange(GenitalDonorFinder.FromAdded(added, vam));
        return sources;
    }

    /// <summary>
    /// vmtex genitals tile (T11-8c): builds a genitals-tile job from a torso set (--torso, optionally
    /// --torso-s, --torso-g, --torso-n) and a donor, and runs it. The donor is --donor (a key from vmtex
    /// genitals donors), else the default in --data's settings, else VaM's FemaleBase; a chosen donor that
    /// is gone or refused falls back to FemaleBase with a note. With --save the job file keeps plain-file
    /// paths relative to its own folder.
    /// </summary>
    private static int GenitalsTile(Options options)
    {
        const string command = "vmtex genitals tile";
        var template = options.FullPath("--template") ?? throw new JobException($"{command}: give the genitals UV template with --template (G2F GENS (defaultmat).png).");
        var torso = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [TextureSlots.Diffuse] = options.FullPath("--torso") ?? throw new JobException($"{command}: give the torso diffuse map with --torso."),
        };
        foreach (var (option, map) in new[] { ("--torso-s", TextureSlots.Specular), ("--torso-g", TextureSlots.Gloss), ("--torso-n", TextureSlots.Normal) })
        {
            if (options.FullPath(option) is { } path)
                torso[map] = path;
        }
        var data = options.FullPath("--data");
        var settings = data is null ? null : new SettingsStore(data).Load().Value;
        var vam = options.FullPath("--vam") ?? settings?.Folders.VamRoot
            ?? throw new JobException($"{command}: give VaM's folder with --vam, or a VarManagerData folder with --data whose settings name it.");
        var cache = options.FullPath("--cache") ?? (data is null ? null : Path.Combine(data, "TextureCache"))
            ?? throw new JobException($"{command}: give a cache folder in app data with --cache, or a VarManagerData folder with --data.");
        var output = options.FullPath("--out") ?? throw new JobException($"{command}: give an output folder with --out.");
        var femaleBase = FemaleBaseMaps.Folder(vam);
        var (torsoBase, genitalsBase) = FemaleBaseMaps.Find(femaleBase);

        // Only the chosen donor and the fallback are checked: the whole list can be long.
        var key = GenitalDonorKeys.Resolve(options.Value("--donor"), null, settings?.Genitals.DefaultDonor);
        var added = options.Values("--add").Select(Path.GetFullPath).ToList();
        if (options.Value("--donor") is { } given && Path.IsPathFullyQualified(given) && (File.Exists(given) || Directory.Exists(given)) && !added.Contains(Path.GetFullPath(given), StringComparer.OrdinalIgnoreCase))
            added.Add(Path.GetFullPath(given)); // a donor named by its file or folder is added for this run
        var candidates = DonorSources(data, settings, vam, added).Where(s => s.IsFallback || GenitalDonorKeys.Same(s.Key, key)).ToList();
        var catalog = new GenitalDonorCatalog(GenitalMaskSources.FromFiles(template, torsoBase, genitalsBase), cache);
        var donors = catalog.List(candidates);
        var donor = GenitalDonorCatalog.Pick(donors, key, null, null, out var note)
            ?? throw new JobException($"{command}: no donor can be used; VaM's own genitals maps in {femaleBase} can't be read either.");
        if (note is not null)
            Console.Error.WriteLine("note: " + note);
        foreach (var warning in donor.Warnings)
            Console.Error.WriteLine("warning: " + warning);
        Console.WriteLine($"donor: {donor.Name} ({donor.Key})");

        var job = GenitalsTileJob.Create(template, torso, donor, femaleBase, cache, options.Value("--name"));
        job.Output = output;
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
            kept.Inputs = kept.Inputs.Select(i => i.Contains(".var:/", StringComparison.OrdinalIgnoreCase) ? i : Relative(folder, i)).ToList();
            kept.Output = Relative(folder, output);
            kept.Parameters["femaleBase"] = Relative(folder, femaleBase);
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
