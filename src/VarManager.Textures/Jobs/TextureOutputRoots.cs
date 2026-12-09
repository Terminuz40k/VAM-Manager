using VarManager.Textures.Imaging;

namespace VarManager.Textures.Jobs;

/// <summary>
/// Texture rule 2 for the app's job runs (T8-2): outputs go only under the configured output roots,
/// the staging folder in app data and, during development, <c>out/</c>. A job naming any other
/// folder, VaM's Textures folder included, is refused before anything is read or written. Files reach
/// VaM only through the pending changes queue (<see cref="VarManager.Textures.Looks.GeneratedLookStager"/>).
/// </summary>
/// <remarks>
/// vmtex's plain <c>run</c> keeps rule 1 only (never into an input's folder), as since T1-4; the app
/// and <c>vmtex look</c> run jobs through this class.
/// </remarks>
public sealed class TextureOutputRoots
{
    /// <summary>The staging folder's name inside VarManagerData.</summary>
    public const string StagingFolderName = "TextureStaging";

    /// <summary>Where looks are generated inside the staging folder: <c>looks/&lt;Creator&gt;/&lt;Look&gt;</c>.</summary>
    public const string LooksFolderName = "looks";

    public TextureOutputRoots(string staging, string? development = null)
    {
        if (string.IsNullOrWhiteSpace(staging))
            throw new ArgumentException("The staging folder is required.", nameof(staging));
        Staging = Path.TrimEndingDirectorySeparator(Path.GetFullPath(staging));
        Development = string.IsNullOrWhiteSpace(development) ? null : Path.TrimEndingDirectorySeparator(Path.GetFullPath(development));
    }

    /// <summary>The staging folder in app data: <c>VarManagerData\TextureStaging</c>.</summary>
    public string Staging { get; }

    /// <summary>The development output root (<c>out/</c>), or null when there is none.</summary>
    public string? Development { get; }

    public IReadOnlyList<string> All => Development is null ? [Staging] : [Staging, Development];

    /// <summary>The roots for a VarManagerData folder, plus an optional development <c>out/</c> folder.</summary>
    public static TextureOutputRoots ForDataFolder(string dataDirectory, string? development = null) =>
        new(Path.Combine(dataDirectory, StagingFolderName), development);

    /// <summary>The default staging folder for one look: <c>TextureStaging\looks\&lt;Creator&gt;\&lt;Look&gt;</c>.</summary>
    public string LookFolder(string creator, string look) =>
        Path.Combine(Staging, LooksFolderName, LookNames.Check(creator, "creator"), LookNames.Check(look, "look"));

    /// <summary>True when <paramref name="outputFolder"/> is one of the roots or inside one.</summary>
    public bool Contains(string outputFolder) =>
        !string.IsNullOrWhiteSpace(outputFolder) && All.Any(root => OutputGuard.IsInside(outputFolder, root));

    /// <summary>Refuses (<see cref="JobRefusedException"/>) an output folder outside every root.</summary>
    public void Check(string outputFolder)
    {
        if (string.IsNullOrWhiteSpace(outputFolder))
            throw new JobException("The job has no output folder.");
        if (!Contains(Path.GetFullPath(outputFolder)))
            throw new JobRefusedException(
                $"Won't write to \"{outputFolder}\": job outputs go only under the output roots ({string.Join(", ", All)}) (texture rule 2). "
                + "Generated files reach VaM through the pending changes queue.");
    }

    /// <summary>Runs a job after checking its output folder against the roots.</summary>
    public JobResult Run(JobFile job, string baseFolder, JobRegistry? registry = null) =>
        Run(job, baseFolder, registry, null, CancellationToken.None);

    /// <summary>Runs a job with progress and cancel after checking its output folder against the roots (T9-4).</summary>
    public JobResult Run(JobFile job, string baseFolder, JobRegistry? registry, IProgress<JobProgress>? progress, CancellationToken cancellation)
    {
        if (string.IsNullOrWhiteSpace(job.Output))
            throw new JobException("The job has no output folder.");
        Check(Path.GetFullPath(job.Output, baseFolder));
        return JobRunner.Run(job, baseFolder, registry, progress, cancellation);
    }
}

/// <summary>Creator and look names, used as folder names: refused rather than silently changed.</summary>
public static class LookNames
{
    /// <summary>The longest creator or look name: both appear twice in a staged path, so this keeps paths well short of 260 characters.</summary>
    public const int MaxLength = 40;

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM0", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT0", "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string Check(string? name, string what)
    {
        var value = name?.Trim() ?? "";
        if (value.Length == 0)
            throw new JobException($"The {what} name is empty.");
        if (value.Length > MaxLength || value is "." or ".." || value.EndsWith('.') || value.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || value.IndexOfAny(['/', '\\', ':']) >= 0 || value.EndsWith(".var", StringComparison.OrdinalIgnoreCase))
            throw new JobException($"\"{value}\" can't be a {what} name: use letters, digits, spaces, '-' or '_' (at most {MaxLength} characters, no / \\ : * ? \" < > |).");
        // Windows reserves device names, with or without an extension ("CON", "nul.txt").
        var stem = value.Split('.')[0].TrimEnd();
        if (Reserved.Contains(stem))
            throw new JobException($"\"{value}\" can't be a {what} name: Windows reserves \"{stem}\" for a device.");
        return value;
    }
}
