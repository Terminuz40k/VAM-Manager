using VarManager.Core.Assets;
using VarManager.Core.Data;
using VarManager.Core.Index;
using VarManager.Core.Shared;
using VarManager.Core.User;

namespace VarManager.Core.Bridge;

/// <summary>A scene in a look, and how many Person atoms it has (null when its JSON couldn't be read).</summary>
public sealed record BridgeScene(string Path, int? Persons);

/// <summary>One look as the plugin sees it: what it is, where it is, what it needs, and your marks.</summary>
public sealed class BridgeLook
{
    public string FullName { get; set; } = "";

    public string PackageId { get; set; } = "";

    public string Creator { get; set; } = "";

    public string Package { get; set; } = "";

    public int Version { get; set; }

    /// <summary>In AddonPackages, so VaM has it loaded. False for a look only in the archive.</summary>
    public bool Installed { get; set; }

    /// <summary>Disabled here: archived and taken out of AddonPackages (D8).</summary>
    public bool Disabled { get; set; }

    public long Size { get; set; }

    /// <summary>Why it counts as a look ("Ships an appearance preset", "Marked as a look").</summary>
    public string LookReason { get; set; } = "";

    /// <summary>"look", "notLook" or null: your manual choice, if any.</summary>
    public string? LookOverride { get; set; }

    public int AppearancePresets { get; set; }

    public List<BridgeScene> Scenes { get; set; } = [];

    /// <summary>Its direct dependencies from meta.json.</summary>
    public List<string> Dependencies { get; set; } = [];

    /// <summary>References at any depth that nothing in AddonPackages satisfies; VaM shows the look red for these.</summary>
    public List<string> MissingDependencies { get; set; } = [];

    /// <summary>Missing references the archive could fill (restore from archive).</summary>
    public List<string> RestorableFromArchive { get; set; } = [];

    public bool Favorite { get; set; }

    public int Rating { get; set; }

    public List<string> Tags { get; set; } = [];

    public List<string> Collections { get; set; } = [];

    /// <summary>
    /// Your note on this version (D16-2): its own note, else the note for every version; null for none.
    /// Added without a schema change; older plugins ignore it.
    /// </summary>
    public string? Note { get; set; }
}

/// <summary>One installed hair or clothing item as the plugin sees it (P7-1), from the Assets catalog (D15).</summary>
public sealed class BridgeAsset
{
    /// <summary>The id VaM wears it by: "Creator.Package.Version:/Custom/Hair/.../Bob.vam".</summary>
    public string Id { get; set; } = "";

    /// <summary>Full name of the package it comes from (the newest installed version).</summary>
    public string Package { get; set; } = "";

    /// <summary>Path inside the package; the thumbnail is the same path with ".jpg".</summary>
    public string Path { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>The creator its .vam gives, else the package's.</summary>
    public string Creator { get; set; } = "";

    /// <summary>"hair" or "clothing".</summary>
    public string Kind { get; set; } = "";

    /// <summary>"female", "male" or null when its folder says neither.</summary>
    public string? Gender { get; set; }

    public List<string> Tags { get; set; } = [];

    /// <summary>Installed packages and your own files that use it.</summary>
    public int Uses { get; set; }

    /// <summary>Bundled in a look rather than shipped in an asset package.</summary>
    public bool InLook { get; set; }
}

/// <summary>
/// Contents of &lt;VaM&gt;/Saves/PluginData/VarManager/index.json: what the desktop app tells the
/// plugin (D13-1). Documented in docs/bridge.md; the plugin must check <see cref="SchemaVersion"/>.
/// </summary>
public sealed class BridgeIndexFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;
    public const string FileName = "index.json";

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public DateTimeOffset ExportedAt { get; set; }

    public string App { get; set; } = "Var Manager";

    public List<BridgeLook> Looks { get; set; } = [];

    /// <summary>Every tag in use, sorted.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>Every collection, sorted.</summary>
    public List<string> Collections { get; set; } = [];

    /// <summary>Full name of every package in AddonPackages, sorted, so the plugin can tell which ones are new (P2-4).</summary>
    public List<string> InstalledPackages { get; set; } = [];

    /// <summary>Every installed hair and clothing item (P7-1), by package then path.</summary>
    public List<BridgeAsset> Assets { get; set; } = [];
}

/// <summary>Builds and writes the plugin's index (D13-1): looks only, with dependency status and your marks.</summary>
public static class BridgeExporter
{
    /// <param name="look">The look verdict with overrides; the app passes LookDetection with user.json.</param>
    /// <param name="assets">The Assets catalog (D15-2); the app passes it with your own files' uses.</param>
    public static BridgeIndexFile Build(PackageIndex index, UserStore user, Func<IndexRecord, LookVerdict> look, DateTimeOffset? now = null, IReadOnlyList<AssetEntry>? assets = null)
    {
        var graph = new DependencyGraph(index);
        var installed = index.In(PackageLocation.AddonPackages).Where(r => r.FullName is not null)
            .Select(r => r.FullName!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var looks = new List<BridgeLook>();
        // One entry per full name: the installed copy, else the main archive copy.
        foreach (var group in index.Records.Where(r => r.FullName is not null && r.Location != PackageLocation.Inbox)
                     .GroupBy(r => r.FullName!, StringComparer.OrdinalIgnoreCase))
        {
            var record = group.OrderBy(r => r.Location == PackageLocation.AddonPackages ? 0 : r.IsReupload ? 2 : 1).First();
            var verdict = look(record);
            if (!verdict.IsLook || record.Unreadable)
                continue;
            var isInstalled = installed.Contains(record.FullName!);
            var missing = isInstalled ? graph.MissingDependencies(record) : record.AllDependencies.Where(r => graph.Resolve(r) is null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var id = record.PackageId!;
            var manual = user.LookOverride(id);
            looks.Add(new BridgeLook
            {
                FullName = record.FullName!,
                PackageId = id,
                Creator = record.Creator!,
                Package = record.Package!,
                Version = record.Version ?? 0,
                Installed = isInstalled,
                Disabled = !isInstalled && user.Disabled(record.FullName) is not null,
                Size = record.Size,
                LookReason = verdict.Reason,
                LookOverride = manual switch
                {
                    User.LookOverride.Look => "look",
                    User.LookOverride.NotLook => "notLook",
                    _ => null,
                },
                AppearancePresets = record.Content?.AppearancePresets ?? 0,
                Scenes = record.Content?.Scenes.Select(s => new BridgeScene(s.Path, s.Persons)).ToList() ?? [],
                Dependencies = [.. record.Dependencies],
                MissingDependencies = [.. missing],
                RestorableFromArchive = [.. missing.Where(r => graph.ResolveElsewhere(r) is { Location: PackageLocation.Archive })],
                Favorite = user.IsFavorite(id),
                Rating = user.Rating(id),
                Tags = [.. user.Tags(id)],
                Collections = [.. user.CollectionsOf(id)],
                Note = user.Note(id, record.Version),
            });
        }
        return new BridgeIndexFile
        {
            ExportedAt = now ?? DateTimeOffset.Now,
            Looks = [.. looks.OrderBy(l => l.FullName, StringComparer.OrdinalIgnoreCase)],
            Tags = [.. user.AllTags().Select(t => t.Tag)],
            Collections = [.. user.AllCollections().Select(c => c.Name)],
            InstalledPackages = [.. installed.Order(StringComparer.OrdinalIgnoreCase)],
            Assets = [.. (assets ?? []).Select(Asset)
                .OrderBy(a => a.Package, StringComparer.OrdinalIgnoreCase).ThenBy(a => a.Path, StringComparer.OrdinalIgnoreCase)],
        };
    }

    private static BridgeAsset Asset(AssetEntry entry) => new()
    {
        Id = entry.Package.FullName + ":/" + entry.Item.Path,
        Package = entry.Package.FullName ?? "",
        Path = entry.Item.Path,
        Name = entry.Item.DisplayName,
        Creator = entry.Creator,
        Kind = entry.Item.IsHair ? "hair" : "clothing",
        Gender = entry.Item.Gender?.ToLowerInvariant(),
        Tags = [.. (entry.Item.Tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
        Uses = entry.UseCount,
        InLook = entry.InLook,
    };

    /// <summary>Writes index.json into the shared folder, atomically, creating the folder if needed.</summary>
    public static string Write(string sharedFolder, BridgeIndexFile file)
    {
        var path = Path.Combine(sharedFolder, BridgeIndexFile.FileName);
        DataFile.Save(path, file);
        return path;
    }
}
