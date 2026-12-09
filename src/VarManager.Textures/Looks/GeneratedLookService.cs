using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Looks;

/// <summary>
/// Generated looks for the app (T8-2; T9 builds the screen on it): runs <see cref="LookJob"/>s into
/// the staging folder, only ever under the output roots, and stages the results into VaM as pending
/// changes. Package references resolve in AddonPackages unless the job names another folder.
/// </summary>
public sealed class GeneratedLookService
{
    private readonly PendingQueue _queue;
    private readonly Func<string?> _vamRoot;
    private readonly JobRegistry? _registry;

    /// <param name="vamRoot">The VaM folder from settings, read on every call.</param>
    public GeneratedLookService(TextureOutputRoots roots, PendingQueue queue, Func<string?> vamRoot, JobRegistry? registry = null)
    {
        Roots = roots;
        _queue = queue;
        _vamRoot = vamRoot;
        _registry = registry;
    }

    public TextureOutputRoots Roots { get; }

    /// <summary>
    /// Runs a look job. Without an output folder it goes to the look's staging folder; without a
    /// packages folder references resolve in AddonPackages. Any output folder outside the roots is
    /// refused before anything runs.
    /// </summary>
    public JobResult Generate(JobFile job, string baseFolder)
    {
        if (!string.Equals(job.Type, LookJob.TypeName, StringComparison.OrdinalIgnoreCase))
            throw new JobException($"Not a look job: \"{job.Type}\".");
        var run = job.Clone();
        if (string.IsNullOrWhiteSpace(run.Output))
        {
            var parameters = new JobParameters(run.Parameters);
            run.Output = Roots.LookFolder(parameters.GetString("creator", null)!, parameters.GetString("look", null)!);
        }
        if (string.IsNullOrWhiteSpace(run.Packages) && _vamRoot() is { Length: > 0 } vam)
            run.Packages = new VamFolders(vam).AddonPackages;
        return Roots.Run(run, baseFolder, _registry);
    }

    /// <summary>Runs a look's kept job file again (after a package update, say) into the look's staging folder.</summary>
    public JobResult Rerun(string storedJobPath)
    {
        var job = JobFile.Load(storedJobPath);
        job.Output = "";
        job.Packages = null;
        return Generate(job, Path.GetDirectoryName(Path.GetFullPath(storedJobPath))!);
    }

    /// <summary>Stages a run's look files as one pending entry (see <see cref="GeneratedLookStager"/>).</summary>
    public StagedLook Stage(JobResult result) =>
        GeneratedLookStager.Stage(_queue, result, _vamRoot() ?? "", Roots);
}
