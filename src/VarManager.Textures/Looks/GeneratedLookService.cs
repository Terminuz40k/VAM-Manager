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
    private readonly Func<string, string?>? _characterFor;

    /// <param name="vamRoot">The VaM folder from settings, read on every call.</param>
    /// <param name="characterFor">
    /// A character known to use a UV set (T8-3, <see cref="Core.TextureSets.CharacterUvSetStore.CharacterFor"/>),
    /// or null when none is known; null leaves the job's <c>character</c> as it is.
    /// </param>
    public GeneratedLookService(TextureOutputRoots roots, PendingQueue queue, Func<string?> vamRoot, JobRegistry? registry = null,
        Func<string, string?>? characterFor = null)
    {
        Roots = roots;
        _queue = queue;
        _vamRoot = vamRoot;
        _registry = registry;
        _characterFor = characterFor;
    }

    public TextureOutputRoots Roots { get; }

    /// <summary>
    /// Runs a look job. Without an output folder it goes to the look's staging folder; without a
    /// packages folder references resolve in AddonPackages. Any output folder outside the roots is
    /// refused before anything runs. A job with a <c>uvSet</c> and no <c>character</c> gets the
    /// character this machine knows to use that UV set, if any (T8-3); it is written into the job, so
    /// the kept job file runs the same everywhere.
    /// </summary>
    public JobResult Generate(JobFile job, string baseFolder)
    {
        if (!string.Equals(job.Type, LookJob.TypeName, StringComparison.OrdinalIgnoreCase))
            throw new JobException($"Not a look job: \"{job.Type}\".");
        var run = job.Clone();
        var given = new JobParameters(run.Parameters);
        if (_characterFor is not null && !given.Has("character") && given.GetString("uvSet", null) is { } uvSet
            && !string.IsNullOrWhiteSpace(uvSet) && _characterFor(uvSet.Trim()) is { Length: > 0 } character)
            run.Parameters["character"] = character;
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
