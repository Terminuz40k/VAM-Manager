using System.IO.Compression;
using VarManager.Core.Archive;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.Security;
using VarManager.Core.Shared;

namespace VarManager.Core.Strip;

/// <summary>
/// A scene or preset that loads a plugin file the code strip removes (U1-5).
/// </summary>
/// <param name="File">The removed entry, "Custom/Scripts/Creator/Plugin.cslist".</param>
/// <param name="Where">
/// Where the use is: an entry of the same package ("Saves/scene/Demo.json"), an entry of another
/// installed package ("Creator.Package.2: Saves/scene/Demo.json"), or one of your own files.
/// </param>
public sealed record CodeUse(string File, string Where)
{
    /// <summary>A scene, which may stop working without the plugin; anything else is a preset.</summary>
    public bool IsScene =>
        Where.Replace('\\', '/').Contains("Saves/scene/", StringComparison.OrdinalIgnoreCase) && Where.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Works out what stripping flagged code takes out of a package (U1-5), and what uses it. The files
/// are the ones the security scan flagged (U1-4, the index's <c>security.flags[].file</c>), every
/// .cslist that names one of them (VaM would load the rest of that plugin without it), and the other
/// parts of those script lists that no kept script list names: without their list they are no
/// working plugin, and left behind they would still count as plugin code.
/// </summary>
public static class CodeStripAnalyzer
{
    private const string CsList = ".cslist";

    /// <summary>Entries whose text can load a plugin: scenes, presets, item metadata and script lists.</summary>
    private static readonly string[] TextExtensions = [".json", ".vap", ".vaj", ".vam", CsList];

    /// <summary>The entries to remove, as the zip names them, sorted. Empty when nothing flagged is in the package.</summary>
    public static IReadOnlyList<string> FilesToRemove(ZipArchive zip, SecurityReport report)
    {
        var entries = zip.Entries.Where(e => !e.FullName.EndsWith('/'))
            .GroupBy(e => Normalize(e.FullName), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var code = report.CodeFiles.Select(Normalize).Where(entries.ContainsKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var removed = report.Flags.Select(f => Normalize(f.File)).Where(entries.ContainsKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (removed.Count == 0)
            return [];

        var lists = entries.Keys.Where(k => k.EndsWith(CsList, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(k => k, k => ListedFiles(k, ReferenceRewriter.ReadText(entries[k]).Text), StringComparer.OrdinalIgnoreCase);
        bool changed;
        do
        {
            changed = false;
            // A script list that names a removed file goes too.
            foreach (var (list, files) in lists)
            {
                if (!removed.Contains(list) && files.Any(removed.Contains))
                    changed |= removed.Add(list);
            }
            // The parts of a removed list go with it, unless a kept list names them.
            var kept = lists.Where(l => !removed.Contains(l.Key)).SelectMany(l => l.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var part in lists.Where(l => removed.Contains(l.Key)).SelectMany(l => l.Value))
            {
                if (code.Contains(part) && !kept.Contains(part))
                    changed |= removed.Add(part);
            }
        }
        while (changed);

        return removed.Select(r => entries[r].FullName).Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The files a .cslist names, as entry paths: each line is a path relative to the list's own
    /// folder ("Plugin.cs", "Parts/Ui.cs", "../Shared/Util.cs"), or a SELF:/ path from the package root.
    /// </summary>
    public static IReadOnlyList<string> ListedFiles(string listPath, string text)
    {
        var folder = Normalize(listPath);
        var slash = folder.LastIndexOf('/');
        folder = slash < 0 ? "" : folder[..(slash + 1)];
        var files = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿').Trim('"');
            if (line.Length == 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;
            string path;
            if (line.StartsWith(ReferenceRewriter.SelfPrefix, StringComparison.OrdinalIgnoreCase))
                path = line[ReferenceRewriter.SelfPrefix.Length..];
            else if (line.Contains(":/", StringComparison.Ordinal))
                continue; // A file in another package: not this package's to remove.
            else
                path = folder + line;
            if (Resolve(path) is { } resolved)
                files.Add(resolved);
        }
        return files;
    }

    /// <summary>Every scene, preset or other text entry in the package that loads one of the removed files (by SELF:/ path or plain path).</summary>
    public static IReadOnlyList<CodeUse> UsesInPackage(ZipArchive zip, IReadOnlyCollection<string> removed)
    {
        var gone = removed.Select(Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var uses = new List<CodeUse>();
        foreach (var entry in zip.Entries)
        {
            var name = Normalize(entry.FullName);
            if (gone.Contains(name)
                || string.Equals(name, VarRepacker.MetaEntry, StringComparison.OrdinalIgnoreCase)
                || !TextExtensions.Any(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase)))
                continue;
            var text = ReferenceRewriter.ReadText(entry).Text;
            uses.AddRange(gone.Where(file => MentionsPath(text, file)).Select(file => new CodeUse(Entry(removed, file), name)));
        }
        return uses;
    }

    /// <summary>
    /// The uses of the removed files in text from outside the package: references in the form
    /// "Creator.Package.Version:/path" (any version) to <paramref name="packageId"/>.
    /// </summary>
    public static IReadOnlyList<CodeUse> UsesInText(string text, string packageId, IReadOnlyCollection<string> removed, string where)
    {
        var gone = removed.ToDictionary(Normalize, f => f, StringComparer.OrdinalIgnoreCase);
        var uses = new List<CodeUse>();
        foreach (var use in ReferenceScanner.FindUses(text))
        {
            if (!string.Equals(use.Key.PackageId, packageId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (gone.TryGetValue(Normalize(use.Value), out var file) && !uses.Any(u => u.File == file))
                uses.Add(new CodeUse(file, where));
        }
        return uses;
    }

    /// <summary>
    /// The uses in other installed packages that list <paramref name="package"/> as a dependency:
    /// their scenes and presets that load a removed file.
    /// </summary>
    public static IReadOnlyList<CodeUse> UsesInOtherPackages(IndexRecord package, PackageIndex index, IReadOnlyCollection<string> removed)
    {
        if (package.PackageId is not { } id || removed.Count == 0)
            return [];
        var uses = new List<CodeUse>();
        foreach (var other in index.In(PackageLocation.AddonPackages).Where(r => !r.Unreadable && !string.Equals(r.Path, package.Path, StringComparison.OrdinalIgnoreCase)))
        {
            if (!other.Dependencies.Concat(other.AllDependencies).Any(d => PackageReference.TryParse(d, out var r, out _) && string.Equals(r.PackageId, id, StringComparison.OrdinalIgnoreCase)))
                continue;
            try
            {
                using var zip = ZipFile.OpenRead(other.Path);
                foreach (var entry in zip.Entries)
                {
                    var name = Normalize(entry.FullName);
                    if (string.Equals(name, VarRepacker.MetaEntry, StringComparison.OrdinalIgnoreCase)
                        || !TextExtensions.Any(x => name.EndsWith(x, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    uses.AddRange(UsesInText(ReferenceRewriter.ReadText(entry).Text, id, removed, $"{other.FullName ?? Path.GetFileNameWithoutExtension(other.Path)}: {name}"));
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                // A package that can't be read now can't be checked; the strip doesn't depend on it.
            }
        }
        return uses;
    }

    /// <summary>
    /// The uses of the removed files in your own loose scenes and presets: the own-content files that
    /// reference <paramref name="package"/>'s id, read again for the exact paths. Named relative to
    /// the VaM folder when it is known. A file that can't be read now is skipped.
    /// </summary>
    public static IReadOnlyList<CodeUse> UsesInOwnFiles(IndexRecord package, IEnumerable<OwnContent.OwnContentFile> ownFiles, string? vamRoot, IReadOnlyCollection<string> removed)
    {
        if (package.PackageId is not { } id || removed.Count == 0)
            return [];
        var uses = new List<CodeUse>();
        foreach (var file in ownFiles.Where(f => f.References.Any(r =>
                     PackageReference.TryParse(r, out var parsed, out _) && string.Equals(parsed.PackageId, id, StringComparison.OrdinalIgnoreCase))))
        {
            try
            {
                var where = string.IsNullOrEmpty(vamRoot) ? file.Path : Path.GetRelativePath(vamRoot, file.Path).Replace('\\', '/');
                uses.AddRange(UsesInText(File.ReadAllText(file.Path), id, removed, where));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Not readable now: not named; the strip doesn't depend on it.
            }
        }
        return uses;
    }

    /// <summary>Every use outside the package: other installed packages that depend on it, and your own files.</summary>
    public static IReadOnlyList<CodeUse> UsesElsewhere(IndexRecord package, PackageIndex index, IEnumerable<OwnContent.OwnContentFile> ownFiles, string? vamRoot, IReadOnlyCollection<string> removed) =>
        [.. UsesInOtherPackages(package, index, removed), .. UsesInOwnFiles(package, ownFiles, vamRoot, removed)];

    /// <summary>The path appears as a whole path: after SELF:/ (or another ":/"), a quote, a space or the start, and not continued.</summary>
    internal static bool MentionsPath(string text, string path)
    {
        var at = text.IndexOf(path, StringComparison.OrdinalIgnoreCase);
        while (at >= 0)
        {
            var end = at + path.Length;
            var before = at == 0 || text[at - 1] is '"' or '\'' or ' ' or '\t' or '\n' or '\r' or '='
                || (text[at - 1] == '/' && at >= 2 && text[at - 2] == ':');
            var after = end >= text.Length || !IsPathChar(text[end]);
            if (before && after)
                return true;
            at = text.IndexOf(path, at + 1, StringComparison.OrdinalIgnoreCase);
        }
        return false;
    }

    private static bool IsPathChar(char c) =>
        char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or '\\' or '(' or ')' or '[' or ']' or '+' or '&' or '~' or '#';

    /// <summary>The removed entry as the caller spelled it.</summary>
    private static string Entry(IReadOnlyCollection<string> removed, string normalized) =>
        removed.First(r => string.Equals(Normalize(r), normalized, StringComparison.OrdinalIgnoreCase));

    internal static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

    /// <summary>Folds "." and ".." out of a path; null when it climbs above the package root.</summary>
    private static string? Resolve(string path)
    {
        var parts = new List<string>();
        foreach (var part in Normalize(path).Split('/'))
        {
            if (part is "" or ".")
                continue;
            if (part == "..")
            {
                if (parts.Count == 0)
                    return null;
                parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(part);
        }
        return parts.Count == 0 ? null : string.Join('/', parts);
    }
}

/// <summary>What stripping the flagged code from one package would do (U1-5).</summary>
public sealed record CodeStripPlan(
    IndexRecord Package,
    IReadOnlyList<string> Files,
    IReadOnlyList<CodeUse> Uses,
    RepackSpec? Spec,
    string? ArchiveCopy,
    bool NeedsArchiveCopy,
    IReadOnlyList<string> Warnings,
    string? Problem)
{
    public bool CanStage => Problem is null && Spec is not null;

    /// <summary>The scenes that load a removed file, each once.</summary>
    public IReadOnlyList<string> Scenes => Uses.Where(u => u.IsScene).Select(u => u.Where).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The presets and other files that load a removed file, each once.</summary>
    public IReadOnlyList<string> Presets => Uses.Where(u => !u.IsScene).Select(u => u.Where).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
}

/// <summary>
/// Plans and stages stripping flagged code from packages (U1-5), single or bulk. One "Strip flagged
/// code" entry per package: archive the original first if the archive doesn't hold it (hard rule 7),
/// then one repack (D11-1) that removes the files and drops them from meta.json's content list. The
/// file keeps its name. After Apply the strip log records it like a dependency strip (D11-3), so the
/// package shows as Stripped and Restore original puts the archive original back.
/// </summary>
public sealed class CodeStripPlanner
{
    public const string Action = "Strip flagged code";

    /// <summary>Scenes and presets named in a warning; the dry-run lists every one.</summary>
    public const int NamedInWarning = 5;

    private readonly ArchivePlanner _archive;

    /// <param name="hash">SHA-256 of a file; the app passes one backed by the index's hashes.</param>
    public CodeStripPlanner(Func<string, string>? hash = null) => _archive = new ArchivePlanner(hash);

    /// <param name="stripped">The strip already in place on this version (D11-3): its archive original is used, so the stripped file is never archived.</param>
    /// <param name="usesElsewhere">
    /// Uses outside the package, given the files that go; the app passes other installed packages and
    /// your own scenes and presets. Null checks the other installed packages only.
    /// </param>
    public CodeStripPlan Plan(
        IndexRecord package,
        PackageIndex index,
        string? archiveRoot,
        User.StripRecord? stripped = null,
        Func<IReadOnlyList<string>, IReadOnlyList<CodeUse>>? usesElsewhere = null)
    {
        if (package.Location != PackageLocation.AddonPackages || package.Unreadable)
            return Problem(package, "Only readable, installed packages can be stripped.");
        if (package.Security is not { } report)
            return Problem(package, "Not checked yet. Refresh checks it.");
        if (!report.IsFlagged)
            return Problem(package, report.Verdict == SecurityVerdict.Unchecked ? "It couldn't be checked." : "The security scan flagged nothing in it.");

        IReadOnlyList<string> files;
        List<CodeUse> uses;
        try
        {
            using var zip = ZipFile.OpenRead(package.Path);
            files = CodeStripAnalyzer.FilesToRemove(zip, report);
            if (files.Count == 0)
                return Problem(package, "The flagged files aren't in the package any more. Refresh first.");
            if (zip.GetEntry(VarRepacker.MetaEntry) is null)
                return Problem(package, "The package has no meta.json.");
            uses = [.. CodeStripAnalyzer.UsesInPackage(zip, files)];
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return Problem(package, $"The package couldn't be read: {ex.Message}");
        }
        uses.AddRange(usesElsewhere is null ? CodeStripAnalyzer.UsesInOtherPackages(package, index, files) : usesElsewhere(files));

        var (archiveCopy, needsCopy, problem) = stripped is not null && File.Exists(stripped.ArchiveCopy)
            ? (stripped.ArchiveCopy, false, null)
            : ArchiveFirst.Resolve(package, index, archiveRoot, _archive, "stripped");
        if (problem is not null)
            return Problem(package, problem) with { Files = files, Uses = uses };

        var spec = new RepackSpec
        {
            RemoveEntries = [.. files],
            RemovedFileUses = uses.Count == 0
                ? null
                : uses.GroupBy(u => u.File, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.Select(u => u.Where).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), StringComparer.OrdinalIgnoreCase),
            ChangedFrom = stripped is { StrippedSha256: { } changed } ? new RepackDerivation(stripped.OriginalSha256, changed) : null,
        };
        var plan = new CodeStripPlan(package, files, uses, spec, archiveCopy, needsCopy, [], null);
        return plan with { Warnings = Warnings(plan) };
    }

    /// <summary>The scenes that may stop working, and the presets that load the plugin, each named.</summary>
    public static IReadOnlyList<string> Warnings(CodeStripPlan plan)
    {
        var warnings = new List<string>();
        if (plan.Scenes.Count > 0)
            warnings.Add($"{(plan.Scenes.Count == 1 ? "This scene" : $"These {plan.Scenes.Count:N0} scenes")} may stop working without the removed plugin: {Named(plan.Scenes)}.");
        if (plan.Presets.Count > 0)
            warnings.Add($"{(plan.Presets.Count == 1 ? "This preset loads" : $"These {plan.Presets.Count:N0} presets load")} the removed plugin and will load without it: {Named(plan.Presets)}.");
        return warnings;
    }

    private static string Named(IReadOnlyList<string> items) =>
        string.Join(", ", items.Take(NamedInWarning)) + (items.Count > NamedInWarning ? $" and {items.Count - NamedInWarning:N0} more (the dry-run lists them all)" : "");

    private static CodeStripPlan Problem(IndexRecord package, string problem) =>
        new(package, [], [], null, null, false, [], problem);

    /// <summary>
    /// A dependency strip that also removes the flagged code (U1-5), for redoing both on a new version
    /// as one repack: two separate repacks of the same file would conflict in the queue.
    /// </summary>
    /// <remarks>When the code part can't be staged, the dependencies still are, with a warning saying why the code wasn't stripped.</remarks>
    public static StripPlan Combine(StripPlan dependencies, CodeStripPlan code)
    {
        if (!dependencies.CanStage)
            return dependencies;
        if (!code.CanStage)
            return dependencies with { Warnings = [.. dependencies.Warnings, SkippedCode(code)] };
        return dependencies with
        {
            Spec = dependencies.Spec! with { RemoveEntries = [.. code.Files], RemovedFileUses = code.Spec!.RemovedFileUses },
            Warnings = [.. dependencies.Warnings, .. code.Warnings],
        };
    }

    /// <summary>"The flagged plugin code of Synth.Tool.2 wasn't stripped: …", for a redo whose code part can't be staged.</summary>
    public static string SkippedCode(CodeStripPlan code) =>
        $"The flagged plugin code of {code.Package.FullName} wasn't stripped: {code.Problem} Only the dependencies are.";

    /// <summary>
    /// The notice after redoing strips (D11-3, U1-5): "Staged 2 strips to redo · 1 not staged: … ·
    /// flagged code skipped: …". <paramref name="skippedCode"/> are the redos that went ahead with
    /// the dependencies only, each saying why the code wasn't stripped.
    /// </summary>
    public static string RedoNotice(int staged, IReadOnlyList<string> refused, IReadOnlyList<string> skippedCode)
    {
        var parts = new List<string> { staged == 1 ? "Staged 1 strip to redo" : $"Staged {staged:N0} strips to redo" };
        if (refused.Count > 0)
            parts.Add($"{refused.Count:N0} not staged: {refused[0]}");
        parts.AddRange(skippedCode);
        return string.Join(" · ", parts);
    }

    /// <summary>Stages the plan unless the package is queued for a code strip already; returns whether it was staged.</summary>
    /// <param name="group">The Pending group, for a bulk strip; null for one package.</param>
    public static bool Stage(PendingQueue queue, CodeStripPlan plan, string? group = null)
    {
        if (!plan.CanStage)
            return false;
        var path = Path.GetFullPath(plan.Package.Path);
        if (queue.Entries.Where(e => e.Action == Action).SelectMany(e => e.Steps).Any(s => string.Equals(s.Source, path, StringComparison.OrdinalIgnoreCase)))
            return false;
        List<PendingStep> steps = plan.NeedsArchiveCopy
            ? [PendingStep.Copy(path, plan.ArchiveCopy!), PendingStep.RepackWith(path, plan.ArchiveCopy!, plan.Spec!)]
            : [PendingStep.RepackWith(path, plan.ArchiveCopy!, plan.Spec!)];
        var name = plan.Package.FullName ?? Path.GetFileNameWithoutExtension(path);
        var title = $"Strip flagged code from {name} · {(plan.Files.Count == 1 ? "1 file" : $"{plan.Files.Count:N0} files")}";
        queue.Stage(Action, title, steps, plan.Warnings.ToList(), group);
        return true;
    }

    /// <summary>The Pending group of a bulk strip.</summary>
    public static string Group(int packages) => $"Strip flagged code · {packages:N0} packages";

    /// <summary>Stages every plan that can be staged, as one Pending group when there are several; returns how many were staged.</summary>
    public static int StageAll(PendingQueue queue, IReadOnlyList<CodeStripPlan> plans)
    {
        var stageable = plans.Count(p => p.CanStage);
        var group = stageable > 1 ? Group(stageable) : null;
        return plans.Count(p => Stage(queue, p, group));
    }

    /// <summary>"Staged 2 packages to strip flagged code (5 files) · 3 scenes may stop working · 1 skipped: …".</summary>
    public static string Notice(IReadOnlyList<CodeStripPlan> plans, int staged)
    {
        var stageable = plans.Where(p => p.CanStage).ToList();
        var parts = new List<string>();
        if (staged == 0)
            parts.Add(stageable.Count > 0 ? "It is in the Pending queue already" : "Nothing to strip");
        else
        {
            var files = stageable.Sum(p => p.Files.Count);
            parts.Add($"Staged {(staged == 1 ? "1 package" : $"{staged:N0} packages")} to strip flagged code ({(files == 1 ? "1 file" : $"{files:N0} files")}). Apply it on the Pending screen; the dry-run lists every file");
            var scenes = stageable.Sum(p => p.Scenes.Count);
            if (scenes > 0)
                parts.Add(scenes == 1 ? "1 scene may stop working" : $"{scenes:N0} scenes may stop working");
            if (stageable.Count > staged)
                parts.Add($"{stageable.Count - staged:N0} already in the queue");
        }
        var skipped = plans.Where(p => !p.CanStage).ToList();
        if (skipped.Count == 1)
            parts.Add($"{skipped[0].Package.FullName}: {skipped[0].Problem}");
        else if (skipped.Count > 1)
            parts.Add($"{skipped.Count:N0} skipped ({skipped[0].Package.FullName}: {skipped[0].Problem})");
        return string.Join(" · ", parts);
    }
}
