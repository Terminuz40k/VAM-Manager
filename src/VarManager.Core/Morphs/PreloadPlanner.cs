using System.IO.Compression;
using System.Text.Json;
using VarManager.Core.Archive;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.User;

namespace VarManager.Core.Morphs;

/// <summary>What turning preload morphs off or on would do to one package (D18-3).</summary>
/// <param name="Spec">The repack that sets the flag; null when <paramref name="RestoresOriginal"/> or there is a problem.</param>
/// <param name="ArchiveCopy">The archive original: checked before the change, or put back.</param>
/// <param name="NeedsArchiveCopy">The entry copies the original into the archive first (hard rule 7).</param>
/// <param name="RestoresOriginal">
/// The package is Var Manager's earlier preload change and nothing else, and its archive original already
/// has the wanted value: the original is put back instead of changing the package again.
/// </param>
public sealed record PreloadPlan(
    IndexRecord Package,
    bool TurnOn,
    RepackSpec? Spec,
    string? ArchiveCopy,
    bool NeedsArchiveCopy,
    bool RestoresOriginal,
    string? Problem)
{
    public bool CanStage => Problem is null && ArchiveCopy is not null && (Spec is not null || RestoresOriginal);
}

/// <summary>
/// Turns preload morphs off, or back on, for installed packages (D18-3; user decision 2026-12-10).
/// VaM has no per-package setting for it of its own (its AddonPackagesUserPrefs hold only plugin
/// choices), so the flag in the package's meta.json, "customOptions" › "preloadMorphs", is changed:
/// one "Preload morphs" entry per package that archives the original first if the archive doesn't
/// hold it (hard rule 7), then one repack (D11-1) that sets the flag to "false" or "true" and keeps
/// every other field and file. After Apply the strip log records the change (<see cref="StripRecord.PreloadMorphs"/>),
/// so Restore original, Disable and Undo (D18-1) work from the archive original.
/// </summary>
public sealed class PreloadPlanner
{
    public const string Action = "Preload morphs";

    public const string On = "true";
    public const string Off = "false";

    private readonly ArchivePlanner _archive;
    private readonly Func<string, string> _hash;

    /// <param name="hash">SHA-256 of a file; the app passes one backed by the index's hashes.</param>
    public PreloadPlanner(Func<string, string>? hash = null)
    {
        _hash = hash ?? Files.FileHash.Sha256;
        _archive = new ArchivePlanner(_hash);
    }

    /// <param name="turnOn">True turns preload morphs on ("true"); false turns them off ("false").</param>
    /// <param name="changed">The strip log's record for this version (an earlier strip, code strip or preload change), or null.</param>
    public PreloadPlan Plan(IndexRecord package, PackageIndex index, string? archiveRoot, bool turnOn, StripRecord? changed = null)
    {
        if (package.Location == PackageLocation.Archive)
            return Problem(package, turnOn, "It is in the archive, and archive copies are never changed. Enable it first.");
        if (package.Location != PackageLocation.AddonPackages || package.Unreadable)
            return Problem(package, turnOn, "Only readable, installed packages can be changed.");

        var value = turnOn ? On : Off;
        bool current;
        try
        {
            var text = ReadMeta(package.Path);
            if (text is null)
                return Problem(package, turnOn, "The package has no meta.json.");
            current = VarReader.ParseMeta(text).PreloadMorphs == true;
            // The same edit Apply makes, so a meta.json it can't make is refused now, not at Apply.
            ReferenceRewriter.SetPreloadMorphs(text, value);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Problem(package, turnOn, $"The package couldn't be read: {ex.Message}");
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            // ArgumentException: a key twice in one object, which JsonNode refuses.
            return Problem(package, turnOn, $"Its meta.json can't be changed: {ex.Message}");
        }
        if (current == turnOn)
            return Problem(package, turnOn, turnOn ? "Preload morphs is on already." : "Preload morphs is off already.");

        if (changed is { StrippedSha256: { } changedSha } && File.Exists(changed.ArchiveCopy))
        {
            // Var Manager changed this version before: the archive original stays the original, and the
            // changed file is never archived itself.
            // Putting the original back is only right while the file is still exactly the change that was logged;
            // otherwise the repack below checks that at Apply (DerivedFromArchived) and refuses a file changed since.
            if (IsPreloadOnly(changed) && IsLoggedChange(package.Path, changedSha)
                && OriginalHas(changed.ArchiveCopy, turnOn) && SameExceptMeta(package.Path, changed.ArchiveCopy))
                return new PreloadPlan(package, turnOn, null, changed.ArchiveCopy, false, true, null);
            var derived = new RepackSpec { PreloadMorphs = value, ChangedFrom = new RepackDerivation(changed.OriginalSha256, changedSha) };
            return new PreloadPlan(package, turnOn, derived, changed.ArchiveCopy, false, false, null);
        }

        var (archiveCopy, needsCopy, problem) = ArchiveFirst.Resolve(package, index, archiveRoot, _archive, "changed");
        if (problem is not null)
            return Problem(package, turnOn, problem);
        return new PreloadPlan(package, turnOn, new RepackSpec { PreloadMorphs = value }, archiveCopy, needsCopy, false, null);
    }

    private bool IsLoggedChange(string path, string sha256)
    {
        try
        {
            return string.Equals(_hash(path), sha256, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>A strip log record of a preload change and nothing else.</summary>
    public static bool IsPreloadOnly(StripRecord record) =>
        record.PreloadMorphs is not null && record.Dependencies.Count == 0 && record.CodeFiles is not { Count: > 0 };

    private static PreloadPlan Problem(IndexRecord package, bool turnOn, string problem) =>
        new(package, turnOn, null, null, false, false, problem);

    private static string? ReadMeta(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.GetEntry(VarRepacker.MetaEntry) is { } meta ? ReferenceRewriter.ReadText(meta).Text : null;
    }

    /// <summary>The archive original's meta.json says the same as <paramref name="turnOn"/> (not set counts as off).</summary>
    private static bool OriginalHas(string archive, bool turnOn)
    {
        try
        {
            return ReadMeta(archive) is { } text && (VarReader.ParseMeta(text).PreloadMorphs == true) == turnOn;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return false;
        }
    }

    /// <summary>Every entry but meta.json has the same name, size and CRC-32 in both packages.</summary>
    private static bool SameExceptMeta(string a, string b)
    {
        try
        {
            using var left = ZipFile.OpenRead(a);
            using var right = ZipFile.OpenRead(b);
            static Dictionary<string, (long, uint)> Entries(ZipArchive zip) => zip.Entries
                .Where(e => !string.Equals(e.FullName, VarRepacker.MetaEntry, StringComparison.OrdinalIgnoreCase))
                .GroupBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (g.First().Length, g.First().Crc32), StringComparer.OrdinalIgnoreCase);
            var l = Entries(left);
            var r = Entries(right);
            return l.Count == r.Count && l.All(e => r.TryGetValue(e.Key, out var o) && o == e.Value);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Whether any queued entry has a step on this file; such a package isn't staged again.</summary>
    public static bool IsQueued(PendingQueue queue, string path)
    {
        var full = Path.GetFullPath(path);
        return queue.Entries.SelectMany(e => e.Steps).Any(s => string.Equals(Path.GetFullPath(s.Source), full, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Stages the plan unless the package already has a queued change; returns whether it was staged.</summary>
    /// <param name="group">The Pending group, for several packages; null for one.</param>
    public static bool Stage(PendingQueue queue, PreloadPlan plan, string? group = null)
    {
        if (!plan.CanStage || IsQueued(queue, plan.Package.Path))
            return false;
        var path = Path.GetFullPath(plan.Package.Path);
        var name = plan.Package.FullName ?? Path.GetFileNameWithoutExtension(path);
        var onOff = plan.TurnOn ? "on" : "off";
        if (plan.RestoresOriginal)
        {
            queue.Stage(Action, $"Turn preload morphs {onOff} in {name} · put back the archive original",
                [PendingStep.RestoreOriginal(path, plan.ArchiveCopy!)], null, group);
            return true;
        }
        List<PendingStep> steps = plan.NeedsArchiveCopy
            ? [PendingStep.Copy(path, plan.ArchiveCopy!), PendingStep.RepackWith(path, plan.ArchiveCopy!, plan.Spec!)]
            : [PendingStep.RepackWith(path, plan.ArchiveCopy!, plan.Spec!)];
        queue.Stage(Action, $"Turn preload morphs {onOff} in {name}", steps, null, group);
        return true;
    }

    /// <summary>The Pending group for several packages.</summary>
    public static string Group(int packages, bool turnOn) => $"Turn preload morphs {(turnOn ? "on" : "off")} · {packages:N0} packages";

    /// <summary>Stages every plan that can be staged, as one Pending group when there are several; returns how many were staged.</summary>
    public static int StageAll(PendingQueue queue, IReadOnlyList<PreloadPlan> plans)
    {
        var stageable = plans.Where(p => p.CanStage && !IsQueued(queue, p.Package.Path)).ToList();
        var group = stageable.Count > 1 ? Group(stageable.Count, stageable[0].TurnOn) : null;
        return plans.Count(p => Stage(queue, p, group));
    }

    /// <summary>"Staged 2 packages to turn preload morphs off. Apply it on the Pending screen · 1 skipped: …".</summary>
    public static string Notice(IReadOnlyList<PreloadPlan> plans, int staged)
    {
        var parts = new List<string>();
        var turnOn = plans.Count > 0 && plans[0].TurnOn;
        var stageable = plans.Count(p => p.CanStage);
        if (staged == 0)
            parts.Add(stageable > 0 ? "It is in the Pending queue already" : "Nothing to change");
        else
        {
            parts.Add($"Staged {(staged == 1 ? "1 package" : $"{staged:N0} packages")} to turn preload morphs {(turnOn ? "on" : "off")}. Apply it on the Pending screen; the archive keeps each original");
            if (stageable > staged)
                parts.Add($"{stageable - staged:N0} already in the queue");
        }
        var skipped = plans.Where(p => !p.CanStage).ToList();
        if (skipped.Count == 1)
            parts.Add($"{Name(skipped[0].Package)}: {skipped[0].Problem}");
        else if (skipped.Count > 1)
            parts.Add($"{skipped.Count:N0} skipped ({Name(skipped[0].Package)}: {skipped[0].Problem})");
        return string.Join(" · ", parts);
    }

    private static string Name(IndexRecord record) => record.FullName ?? Path.GetFileNameWithoutExtension(record.Path);
}
