using System.Text.Json;
using VarManager.Core.Data;
using VarManager.Core.Index;

namespace VarManager.Core.Sorting;

/// <summary>One package type from PackageTypes.json (D16-1).</summary>
public sealed class PackageType
{
    /// <summary>"Hair": the key stored in user.json for a reclassification. Never renamed.</summary>
    public required string Id { get; init; }

    /// <summary>"Hair": shown in the app.</summary>
    public required string Label { get; init; }

    /// <summary>The folder under AddonPackages: "Hair".</summary>
    public required string Folder { get; init; }

    /// <summary>The facts of which any one gives a package this type.</summary>
    public required IReadOnlyList<string> When { get; init; }
}

/// <summary>What a package holds, as the type rule sees it.</summary>
public sealed record PackageFacts(
    bool Look,
    int Scenes,
    int Plugins,
    int Hair,
    int Clothing,
    int Morphs,
    int Textures,
    int Presets)
{
    /// <summary>The facts of an index record; <paramref name="isLook"/> is the Looks verdict with the user's choice.</summary>
    public static PackageFacts Of(IndexRecord record, bool isLook)
    {
        var c = record.Content;
        return new PackageFacts(
            isLook,
            c?.Scenes.Count ?? 0,
            record.Security?.CodeFiles.Count ?? 0,
            c?.Hair ?? 0,
            c?.Clothing ?? 0,
            c?.Morphs ?? 0,
            c?.Textures ?? 0,
            c?.AppearancePresets ?? 0);
    }

    public bool Has(string fact) => fact switch
    {
        PackageTypes.Facts.Look => Look,
        PackageTypes.Facts.Scenes => Scenes > 0,
        PackageTypes.Facts.Plugins => Plugins > 0,
        PackageTypes.Facts.Hair => Hair > 0,
        PackageTypes.Facts.Clothing => Clothing > 0,
        PackageTypes.Facts.Morphs => Morphs > 0,
        PackageTypes.Facts.Textures => Textures > 0,
        PackageTypes.Facts.Presets => Presets > 0,
        PackageTypes.Facts.Always => true,
        _ => false,
    };
}

/// <summary>
/// The package types and the priority rule for Sort into folders (D16-1), from the data file
/// PackageTypes.json built into the app: a package gets the first listed type whose facts hold.
/// </summary>
public sealed class PackageTypes
{
    public const string ResourceName = "VarManager.Core.Sorting.PackageTypes.json";

    /// <summary>The facts a type's "when" may name.</summary>
    public static class Facts
    {
        public const string Look = "look";
        public const string Scenes = "scenes";
        public const string Plugins = "plugins";
        public const string Hair = "hair";
        public const string Clothing = "clothing";
        public const string Morphs = "morphs";
        public const string Textures = "textures";
        public const string Presets = "presets";
        public const string Always = "always";

        public static readonly IReadOnlyList<string> All = [Look, Scenes, Plugins, Hair, Clothing, Morphs, Textures, Presets, Always];
    }

    private static readonly Lazy<PackageTypes> Default = new(() =>
    {
        using var stream = typeof(PackageTypes).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"{ResourceName} is missing from the build.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    });

    private readonly Dictionary<string, PackageType> _byId;

    private PackageTypes(int version, IReadOnlyList<PackageType> types)
    {
        Version = version;
        Types = types;
        _byId = types.ToDictionary(t => t.Id, StringComparer.OrdinalIgnoreCase);
        Fallback = types[^1];
    }

    /// <summary>The types built into the app.</summary>
    public static PackageTypes Current => Default.Value;

    public int Version { get; }

    /// <summary>Every type, highest priority first.</summary>
    public IReadOnlyList<PackageType> Types { get; }

    /// <summary>The last type, which holds for every package ("Other").</summary>
    public PackageType Fallback { get; }

    /// <summary>The type with this id (any case); null for an unknown id, for example one a newer version wrote.</summary>
    public PackageType? Find(string? id) => id is not null && _byId.TryGetValue(id, out var type) ? type : null;

    /// <summary>The type the rule gives: the first whose facts hold.</summary>
    public PackageType Detect(PackageFacts facts) =>
        Types.FirstOrDefault(t => t.When.Any(facts.Has)) ?? Fallback;

    /// <summary>Reads the types file; throws <see cref="InvalidDataException"/> when it can't be used.</summary>
    public static PackageTypes Parse(string json)
    {
        TypesFile? file;
        try
        {
            file = JsonSerializer.Deserialize<TypesFile>(json, JsonDefaults.DataFile);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"The package types file isn't valid JSON: {ex.Message}", ex);
        }
        if (file?.Types is not { Count: > 0 })
            throw new InvalidDataException("The package types file lists no types.");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var types = new List<PackageType>();
        foreach (var t in file.Types)
        {
            if (t is null || string.IsNullOrWhiteSpace(t.Id))
                throw new InvalidDataException("A package type has no id.");
            var id = t.Id.Trim();
            if (!ids.Add(id))
                throw new InvalidDataException($"The package type \"{id}\" is listed twice.");
            var folder = string.IsNullOrWhiteSpace(t.Folder) ? id : t.Folder.Trim();
            if (folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folder is "." or "..")
                throw new InvalidDataException($"The package type \"{id}\" has a folder name that can't be used: \"{folder}\".");
            if (!folders.Add(folder))
                throw new InvalidDataException($"Two package types use the folder \"{folder}\".");
            var when = (t.When ?? []).OfType<string>().Where(w => !string.IsNullOrWhiteSpace(w)).Select(w => w.Trim()).ToList();
            if (when.Count == 0)
                throw new InvalidDataException($"The package type \"{id}\" has no \"when\".");
            if (when.FirstOrDefault(w => !Facts.All.Contains(w, StringComparer.Ordinal)) is { } unknown)
                throw new InvalidDataException($"The package type \"{id}\" names an unknown fact \"{unknown}\".");
            types.Add(new PackageType
            {
                Id = id,
                Label = string.IsNullOrWhiteSpace(t.Label) ? id : t.Label.Trim(),
                Folder = folder,
                When = when,
            });
        }
        if (!types[^1].When.Contains(Facts.Always))
            throw new InvalidDataException("The last package type must hold for every package (\"when\": [\"always\"]).");
        return new PackageTypes(file.Version, types);
    }

    private sealed class TypesFile
    {
        public int Version { get; set; }

        public List<TypeEntry?>? Types { get; set; }
    }

    private sealed class TypeEntry
    {
        public string? Id { get; set; }

        public string? Label { get; set; }

        public string? Folder { get; set; }

        public List<string?>? When { get; set; }
    }
}
