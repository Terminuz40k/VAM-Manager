using VarManager.Core.Files;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.TextureSets;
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
    /// <summary>The Var Manager app's process name (VarManager.exe).</summary>
    public const string VarManagerProcessName = "VarManager";

    /// <summary>
    /// Whether the Var Manager app is running. It keeps pending.json in memory and saves over it, so
    /// staging from vmtex then would be lost. Settable so tests don't depend on the machine.
    /// </summary>
    public static Func<bool> IsVarManagerRunning { get; set; } = () =>
    {
        var processes = System.Diagnostics.Process.GetProcessesByName(VarManagerProcessName);
        try
        {
            return processes.Length > 0;
        }
        finally
        {
            foreach (var p in processes)
                p.Dispose();
        }
    };

    private static int Look(Options options)
    {
        var data = options.FullPath("--data") ?? throw new JobException("vmtex look needs --data <VarManagerData folder>.");
        if (options.Has("--stage") && !options.Has("--force") && IsVarManagerRunning())
            throw new JobRefusedException("Var Manager is running: close it first, or it will overwrite the pending changes vmtex stages (--force stages anyway).");
        // out/ counts as an output root only when named: no folder becomes one just by being the current one.
        var roots = TextureOutputRoots.ForDataFolder(data, options.FullPath("--dev-out"));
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
        // T8-3: the characters the plugin reported, for a look with a uvSet and no character.
        var characters = new CharacterUvSetStore(data);
        characters.Import(vam is null ? null : new VamFolders(vam).PluginData, DateTimeOffset.Now);
        if (characters.ImportProblem is { } problem)
            Console.Error.WriteLine($"warning: {problem}");
        string? CharacterFor(string uvSet)
        {
            var choice = characters.Choose(uvSet, null);
            Console.WriteLine(choice.Character is null
                ? $"character: none set ({choice.Reason})"
                : $"character: {choice.Character} ({choice.Reason})");
            return choice.Character;
        }
        var service = new GeneratedLookService(roots, queue, () => vam, characterFor: CharacterFor);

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
