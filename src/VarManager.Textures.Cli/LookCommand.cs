using VarManager.Core.Files;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Textures.Jobs;
using VarManager.Textures.Looks;

namespace VarManager.Textures.Cli;

/// <summary>
/// vmtex look (T8-2): runs a look job the way the app does, only under the output roots (the staging
/// folder of a VarManagerData folder, and out/), and with --stage puts it into that folder's pending
/// changes queue. Var Manager then shows it on the Pending screen; Apply copies it into VaM.
/// </summary>
public static partial class Program
{
    private static int Look(Options options)
    {
        var data = options.FullPath("--data") ?? throw new JobException("vmtex look needs --data <VarManagerData folder>.");
        var roots = TextureOutputRoots.ForDataFolder(data, options.FullPath("--dev-out") ?? Path.GetFullPath("out"));
        var vam = options.FullPath("--vam") ?? new SettingsStore(data).Load().Value.Folders.VamRoot;

        var jobPath = options.Positional[0];
        var job = JobFile.Load(jobPath);
        if (options.FullPath("--out") is { } output)
            job.Output = output;
        if (options.FullPath("--packages") is { } packages)
            job.Packages = packages;
        else if (!string.IsNullOrEmpty(job.Packages))
            job.Packages = Path.GetFullPath(job.Packages, Path.GetDirectoryName(Path.GetFullPath(jobPath))!);

        var fileOps = new FileOps(() => new FileOpsLocations(vam is null ? null : new VamFolders(vam).AddonPackages, null), new VamProcessDetector(), new WindowsRecycleBin());
        var queue = new PendingQueue(data, fileOps, new VamProcessDetector(), () => new QueueLocations(vam is null ? null : new VamFolders(vam).AddonPackages, null, null));
        var service = new GeneratedLookService(roots, queue, () => vam);

        var result = service.Generate(job, Path.GetDirectoryName(Path.GetFullPath(jobPath))!);
        Report(result);
        if (!options.Has("--stage"))
            return 0;

        var staged = service.Stage(result);
        foreach (var file in staged.AlreadyInstalled)
            Console.WriteLine($"in VaM {file}");
        Console.WriteLine(staged.Entry is null
            ? "nothing to stage: VaM already has every file"
            : $"staged \"{staged.Entry.Title}\" ({staged.Staged.Count} file(s)) in {Path.Combine(data, PendingQueue.FileName)}; review and apply it in Var Manager");
        return 0;
    }
}
