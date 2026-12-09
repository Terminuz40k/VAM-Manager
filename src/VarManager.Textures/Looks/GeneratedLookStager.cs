using VarManager.Core.Files;
using VarManager.Core.Pending;
using VarManager.Textures.Jobs;

namespace VarManager.Textures.Looks;

/// <summary>What staging a generated look did.</summary>
/// <param name="Entry">The pending entry, or null when every file is already in VaM.</param>
/// <param name="Staged">VaM-relative paths of the files the entry copies, in order.</param>
/// <param name="AlreadyInstalled">VaM-relative paths of files VaM already has with the same bytes; not staged.</param>
public sealed record StagedLook(PendingEntry? Entry, IReadOnlyList<string> Staged, IReadOnlyList<string> AlreadyInstalled);

/// <summary>
/// Puts a generated look into VaM the only way Texture Studio may (T0-1 decision, texture rule 2):
/// as one pending changes entry of verified copies from the staging folder into
/// <c>&lt;VaM&gt;/Custom/Atom/Person/Textures/VarManager/…</c> and <c>…/Appearance/VarManager/…</c>.
/// Nothing touches VaM before Apply; Apply logs each copy in the action log like any other action.
/// </summary>
/// <remarks>
/// Uses Phase 1's existing Copy step (never overwrites, verifies SHA-256), so pending.json gains no new
/// entry kind and older versions read the queue as before.
/// </remarks>
public static class GeneratedLookStager
{
    /// <summary>The Pending screen group for generated looks.</summary>
    public const string Action = "Install generated look";

    /// <summary>
    /// Stages the VaM files of a <see cref="LookJob"/> run: its textures, job file and preset (the preset
    /// last, so it never lands before its textures). The run's own job copy, with absolute paths, stays
    /// in staging. Refuses a run outside the output roots and any file that would land elsewhere in VaM.
    /// </summary>
    public static StagedLook Stage(PendingQueue queue, JobResult result, string vamRoot, TextureOutputRoots roots)
    {
        if (string.IsNullOrWhiteSpace(vamRoot))
            throw new JobException("The VaM folder isn't set; set it in Settings first.");
        if (!roots.Contains(result.OutputFolder))
            throw new JobRefusedException($"Won't stage from \"{result.OutputFolder}\": it isn't under the output roots (texture rule 2).");
        var vam = Path.GetFullPath(vamRoot);

        var files = new List<(string Source, string Relative, string Destination)>();
        foreach (var file in result.Files.Select(f => Path.GetFullPath(f.Path)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var relative = Path.GetRelativePath(result.OutputFolder, file).Replace('\\', '/');
            if (!relative.Contains('/'))
                continue; // the runner's job copy at the top of the output folder
            // One check on where the file would land, after resolving ".." and the like: inside one of
            // the two VarManager folders of VaM, never elsewhere in VaM or outside it.
            var destination = Path.GetFullPath(Path.Combine(vam, relative));
            if (!IsInsideLookRoot(destination, vam))
                throw new JobRefusedException($"Won't stage \"{relative}\": generated looks only go to {LookJob.TexturesRoot}/ and {LookJob.AppearanceRoot}/ in the VaM folder.");
            if (destination.Length >= MaxPath)
                throw new JobRefusedException($"Won't stage \"{destination}\": the path is {destination.Length} characters, and Windows and VaM need it under {MaxPath}. Use a shorter creator or look name.");
            files.Add((file, relative, destination));
        }
        if (files.Count == 0)
            throw new JobException("The run has no look files to stage.");

        var steps = new List<PendingStep>();
        var staged = new List<string>();
        var installed = new List<string>();
        foreach (var (source, relative, destination) in files.OrderBy(f => f.Relative.StartsWith(LookJob.AppearanceRoot + "/", StringComparison.OrdinalIgnoreCase) ? 1 : 0))
        {
            if (File.Exists(destination))
            {
                if (!string.Equals(FileHash.Sha256(destination), FileHash.Sha256(source), StringComparison.OrdinalIgnoreCase))
                    throw new JobRefusedException($"\"{destination}\" exists with different content; generated files are never overwritten.");
                installed.Add(relative);
                continue;
            }
            steps.Add(PendingStep.Copy(source, destination));
            staged.Add(relative);
        }
        if (steps.Count == 0)
            return new StagedLook(null, staged, installed);

        var entry = queue.Stage(Action, Title(files[0].Relative), steps);
        return new StagedLook(entry, staged, installed);
    }

    /// <summary>Windows' classic path limit; VaM (Unity, .NET Framework) doesn't read longer paths.</summary>
    public const int MaxPath = 260;

    private static bool IsInsideLookRoot(string destination, string vam) =>
        new[] { LookJob.TexturesRoot, LookJob.AppearanceRoot }
            .Select(root => Path.GetFullPath(Path.Combine(vam, root.Replace('/', Path.DirectorySeparatorChar))))
            .Any(root => PathRules.IsSameOrInside(destination, root) && !PathRules.IsSameOrInside(root, destination));

    /// <summary>"Creator / Look" from <c>Custom/Atom/Person/&lt;kind&gt;/VarManager/Creator/Look/file</c>.</summary>
    private static string Title(string relative)
    {
        var parts = relative.Split('/');
        return parts.Length >= 8 ? $"{parts[5]} / {parts[6]}" : relative;
    }
}
