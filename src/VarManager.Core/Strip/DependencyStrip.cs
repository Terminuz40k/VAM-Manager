using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.Core.Archive;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.Shared;

namespace VarManager.Core.Strip;

/// <summary>How a package uses a file from one of its dependencies.</summary>
public enum StripUseKind
{
    /// <summary>An appearance preset, or a Person atom in a scene: clothing, hair, morphs, textures.</summary>
    Character,

    /// <summary>A plugin: a .cs, .cslist or .dll, wherever it is loaded.</summary>
    Plugin,

    /// <summary>Anything else: environments, other atoms, scene assets, sounds.</summary>
    Scene,
}

/// <summary>One file of a dependency the package uses, and where.</summary>
public sealed record StripUse(string Entry, string Path, StripUseKind Kind);

/// <summary>
/// One top-level dependency in a package's meta.json (D11-2): whether it is missing, the nested
/// dependencies that go with it, and every use of it (or of a nested one) in the package.
/// </summary>
public sealed record StripCandidate(string Name, bool Missing, IReadOnlyList<string> Nested, int MissingNested, IReadOnlyList<StripUse> Uses)
{
    public bool UsedByCharacter => Uses.Any(u => u.Kind == StripUseKind.Character);

    /// <summary>The package uses it, but only for plugins.</summary>
    public bool OnlyPlugins => Uses.Count > 0 && Uses.All(u => u.Kind == StripUseKind.Plugin);

    public bool Used => Uses.Count > 0;
}

/// <summary>
/// Reads a package for stripping (D11-2): its top-level dependencies with their nested ones, and
/// what in the package uses each. Scenes are read atom by atom so a Person atom's use counts as
/// the character's; appearance presets and anything under Custom/Atom/Person always do.
/// </summary>
public static class StripAnalyzer
{
    private static readonly string[] TextExtensions = [".json", ".vap", ".vaj", ".vam", ".cslist"];
    private static readonly string[] PluginExtensions = [".cs", ".cslist", ".dll"];

    private static readonly JsonNodeOptions NodeOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <param name="isMissing">Whether a dependency reference resolves to nothing installed; the app passes the dependency graph.</param>
    public static IReadOnlyList<StripCandidate> Analyze(ZipArchive zip, Func<string, bool> isMissing)
    {
        var meta = zip.GetEntry(VarRepacker.MetaEntry) ?? throw new InvalidDataException("The package has no meta.json.");
        var root = Parse(ReferenceRewriter.ReadText(meta).Text) as JsonObject ?? throw new JsonException("meta.json doesn't contain a JSON object.");
        if (root["dependencies"] is not JsonObject deps)
            return [];

        // Every package id under a top-level dependency points back to it.
        var owners = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var nested = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, node) in deps)
        {
            var below = new List<string>();
            Collect(node, below);
            nested[name] = below;
            foreach (var id in below.Prepend(name).Select(PackageIdOf).OfType<string>())
            {
                if (!owners.TryGetValue(id, out var set))
                    owners[id] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(name);
            }
        }

        var uses = deps.Select(d => d.Key).ToDictionary(n => n, _ => new List<StripUse>(), StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var path = entry.FullName.Replace('\\', '/');
            if (string.Equals(path, VarRepacker.MetaEntry, StringComparison.OrdinalIgnoreCase) || !TextExtensions.Any(x => path.EndsWith(x, StringComparison.OrdinalIgnoreCase)))
                continue;
            foreach (var (text, kind) in Parts(path, ReferenceRewriter.ReadText(entry).Text))
            {
                foreach (var use in ReferenceScanner.FindUses(text))
                {
                    if (!owners.TryGetValue(use.Key.PackageId, out var names))
                        continue;
                    var useKind = PluginExtensions.Any(x => use.Value.EndsWith(x, StringComparison.OrdinalIgnoreCase)) ? StripUseKind.Plugin : kind;
                    foreach (var name in names)
                    {
                        var item = new StripUse(path, $"{use.Key}:/{use.Value}", useKind);
                        if (!uses[name].Contains(item))
                            uses[name].Add(item);
                    }
                }
            }
        }

        return deps.Select(d => new StripCandidate(
                d.Key,
                isMissing(d.Key),
                nested[d.Key],
                nested[d.Key].Count(isMissing),
                uses[d.Key]))
            .ToList();
    }

    /// <summary>The text to scan in an entry, with whose use it is: a scene atom by atom, anything else whole.</summary>
    private static IEnumerable<(string Text, StripUseKind Kind)> Parts(string path, string text)
    {
        if (path.EndsWith(".vap", StringComparison.OrdinalIgnoreCase) || path.StartsWith("Custom/Atom/Person/", StringComparison.OrdinalIgnoreCase))
            return [(text, StripUseKind.Character)];
        if (!path.StartsWith("Saves/scene/", StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return [(text, StripUseKind.Scene)];
        JsonArray? atoms;
        try
        {
            atoms = (Parse(text) as JsonObject)?["atoms"] as JsonArray;
        }
        catch (JsonException)
        {
            atoms = null;
        }
        if (atoms is null)
            return [(text, StripUseKind.Scene)];
        return atoms.OfType<JsonObject>().Select(atom => (
            atom.ToJsonString(),
            atom["type"] is JsonValue type && string.Equals(type.ToString(), "Person", StringComparison.OrdinalIgnoreCase) ? StripUseKind.Character : StripUseKind.Scene));
    }

    private static void Collect(JsonNode? node, List<string> into)
    {
        if (node is not JsonObject o || o["dependencies"] is not JsonObject deps)
            return;
        foreach (var (name, child) in deps)
        {
            into.Add(name);
            Collect(child, into);
        }
    }

    private static string? PackageIdOf(string reference) =>
        PackageReference.TryParse(reference, out var parsed, out _) ? parsed.PackageId : null;

    internal static JsonNode? Parse(string text) => JsonNode.Parse(text.TrimStart('﻿'), NodeOptions, DocumentOptions);
}

/// <summary>The settings applied to candidates (D11-2): what is ticked by default, and what a strip warns about or refuses.</summary>
public static class StripRules
{
    /// <summary>Missing dependencies are ticked, except those used only for plugins while you keep plugin dependencies.</summary>
    public static bool TickedByDefault(StripCandidate candidate, StripSettings settings) =>
        candidate.Missing && !(settings.KeepPluginDependencies && candidate.OnlyPlugins);

    /// <summary>True when the dependency stays unticked because it only serves plugins and you keep those.</summary>
    public static bool KeptAsPlugin(StripCandidate candidate, StripSettings settings) =>
        settings.KeepPluginDependencies && candidate.OnlyPlugins;

    /// <summary>What stripping <paramref name="ticked"/> warns about, and whether the setting refuses it.</summary>
    public static (IReadOnlyList<string> Warnings, bool Blocked) Check(IEnumerable<StripCandidate> ticked, StripSettings settings)
    {
        var warnings = new List<string>();
        var blocked = false;
        foreach (var candidate in ticked)
        {
            var relevant = settings.WhenUsed switch
            {
                StripUsePolicy.SayNothing => [],
                StripUsePolicy.WarnIfCharacter => candidate.Uses.Where(u => u.Kind == StripUseKind.Character).ToList(),
                _ => candidate.Uses,
            };
            if (relevant.Count == 0)
                continue;
            blocked |= settings.WhenUsed == StripUsePolicy.Block;
            var who = relevant.Any(u => u.Kind == StripUseKind.Character) ? "the character" : "the package";
            var files = relevant.Select(u => u.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var shown = string.Join(", ", files.Take(3)) + (files.Count > 3 ? $" and {files.Count - 3:N0} more" : "");
            warnings.Add($"{candidate.Name} is used by {who} ({(files.Count == 1 ? "1 file" : $"{files.Count:N0} files")}: {shown}). Those parts load without it.");
        }
        return (warnings, blocked);
    }
}

/// <summary>What stripping dependencies from one package would do (D11-2).</summary>
public sealed record StripPlan(
    IndexRecord Package,
    IReadOnlyList<string> Strip,
    RepackSpec? Spec,
    string? ArchiveCopy,
    bool NeedsArchiveCopy,
    string? NewMeta,
    IReadOnlyList<string> Warnings,
    string? Problem)
{
    public bool CanStage => Problem is null && Spec is not null;
}

/// <summary>
/// Plans and stages stripping dependencies from a package (D11-2). One "Strip dependencies"
/// entry: archive the original first if the archive doesn't hold it (hard rule 7), then one repack
/// (D11-1) that removes the ticked top-level dependencies, with their nested ones, from meta.json.
/// The file keeps its name.
/// </summary>
public sealed class StripPlanner
{
    public const string Action = "Strip dependencies";

    private readonly ArchivePlanner _archive;

    /// <param name="hash">SHA-256 of a file; the app passes one backed by the index's hashes.</param>
    public StripPlanner(Func<string, string>? hash = null) => _archive = new ArchivePlanner(hash);

    /// <param name="stripped">The strip already in place on this version (D11-3): its archive original is used, so the stripped file is never archived.</param>
    public StripPlan Plan(
        IndexRecord package,
        IReadOnlyList<StripCandidate> candidates,
        IEnumerable<string> strip,
        PackageIndex index,
        string? archiveRoot,
        StripSettings settings,
        User.StripRecord? stripped = null)
    {
        var names = strip.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (package.Location != PackageLocation.AddonPackages || package.Unreadable)
            return Problem(package, names, [], "Only readable, installed packages can be stripped.");
        if (names.Count == 0)
            return Problem(package, names, [], "Tick the dependencies to strip.");
        var ticked = candidates.Where(c => names.Contains(c.Name, StringComparer.OrdinalIgnoreCase)).ToList();
        var (warnings, blocked) = StripRules.Check(ticked, settings);
        if (blocked)
            return Problem(package, names, warnings, "The package uses what you ticked, and Settings say to block that.");

        var (archiveCopy, needsCopy, problem) = stripped is not null && File.Exists(stripped.ArchiveCopy)
            ? (stripped.ArchiveCopy, false, null)
            : ArchiveFirst.Resolve(package, index, archiveRoot, _archive, "stripped");
        if (problem is not null)
            return Problem(package, names, warnings, problem);

        var spec = new RepackSpec
        {
            RemoveDependencies = names,
            ChangedFrom = stripped is { StrippedSha256: { } changed } ? new RepackDerivation(stripped.OriginalSha256, changed) : null,
        };
        string newMeta;
        try
        {
            using var zip = ZipFile.OpenRead(package.Path);
            var meta = zip.GetEntry(VarRepacker.MetaEntry) ?? throw new InvalidDataException("The package has no meta.json.");
            newMeta = ReferenceRewriter.UpdateMeta(ReferenceRewriter.ReadText(meta).Text, [], new HashSet<string>(), names);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return Problem(package, names, warnings, $"The package couldn't be read: {ex.Message}");
        }
        return new StripPlan(package, names, spec, archiveCopy, needsCopy, newMeta, warnings, null);
    }

    private static StripPlan Problem(IndexRecord package, IReadOnlyList<string> names, IReadOnlyList<string> warnings, string problem) =>
        new(package, names, null, null, false, null, warnings, problem);

    /// <summary>Stages the plan unless the package is queued for stripping already; returns whether it was staged.</summary>
    /// <param name="group">The Pending group, for a bulk strip (D11-4); null for one package.</param>
    public static bool Stage(PendingQueue queue, StripPlan plan, string? group = null)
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
        var title = plan.Strip.Count == 1 ? $"Strip {plan.Strip[0]} from {name}" : $"Strip {plan.Strip.Count:N0} dependencies from {name}";
        queue.Stage(Action, title, steps, plan.Warnings.ToList(), group);
        return true;
    }
}
