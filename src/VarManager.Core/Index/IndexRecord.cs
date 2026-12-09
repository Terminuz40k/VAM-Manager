using System.Text.Json.Serialization;
using VarManager.Core.Data;
using VarManager.Core.Packages;
using VarManager.Core.Security;
using VarManager.Core.Shared;
using VarManager.Core.TextureSets;

namespace VarManager.Core.Index;

/// <summary>Which of the three scanned folders a file is in.</summary>
public enum PackageLocation
{
    AddonPackages,
    Archive,
    Inbox,
    /// <summary>The Keep folder (R1-13): looks parked out of VaM while the user sorts. Added last; stored as "keep".</summary>
    Keep,
}

/// <summary>
/// Scene path, Person atom count and props; null when the scene's JSON couldn't be read. Props is
/// also null in records written before it was counted (see <see cref="IndexRecord.NeedsReread"/>).
/// </summary>
public sealed record IndexScene(string Path, int? Persons, int? Props = null);

/// <summary>The content summary as stored in index.json.</summary>
public sealed record IndexContent
{
    public IReadOnlyList<IndexScene> Scenes { get; init; } = [];

    public int AppearancePresets { get; init; }

    public int Hair { get; init; }

    public int Clothing { get; init; }

    public int Morphs { get; init; }

    public int Textures { get; init; }

    public long TotalSize { get; init; }

    /// <summary>
    /// Every hair and clothing item (D15-1). Null in records written before items were listed (see
    /// <see cref="IndexRecord.NeedsReread"/>); empty when the package has none.
    /// </summary>
    public IReadOnlyList<WearableItem>? Wearables { get; init; }

    /// <summary>The hair and clothing items its scenes and presets use, as written there (D15-1); null in older records.</summary>
    public IReadOnlyList<string>? WearableUses { get; init; }

    /// <summary>
    /// The texture sets in its presets and scenes (T8-1). Null in records written before texture sets
    /// were indexed: a refresh fills it in once without reading the rest of the package again
    /// (see <see cref="IndexRecord.NeedsTextureCheck"/>); empty when the package has none.
    /// </summary>
    public IReadOnlyList<TextureSetFound>? TextureSets { get; init; }

    /// <summary>The images under Custom/Atom/Person/Textures with their size (T8-1); null in older records, as <see cref="TextureSets"/>.</summary>
    public IReadOnlyList<TextureImage>? TextureImages { get; init; }

    [JsonIgnore]
    public int PersonAtoms => Scenes.Sum(s => s.Persons ?? 0);

    public static IndexContent From(ContentSummary c) => new()
    {
        Scenes = c.Scenes.Select(s => new IndexScene(s.Path, s.PersonAtoms, s.Props)).ToList(),
        Wearables = c.Wearables,
        WearableUses = c.WearableUses,
        AppearancePresets = c.AppearancePresets,
        Hair = c.Hair,
        Clothing = c.Clothing,
        Morphs = c.Morphs,
        Textures = c.Textures,
        TotalSize = c.TotalSize,
        TextureSets = c.TextureSets,
        TextureImages = c.TextureImages,
    };
}

/// <summary>
/// One physical .var file. The same package in two places (installed and archived, or a
/// duplicate in two subfolders) is two records. Keyed by <see cref="Path"/>.
/// </summary>
public sealed record IndexRecord
{
    /// <summary>Full path on disk.</summary>
    public required string Path { get; init; }

    public required PackageLocation Location { get; init; }

    /// <summary>Creator.Package.Version as spelled in the file name; null if the name didn't parse.</summary>
    public string? FullName { get; init; }

    public string? Creator { get; init; }

    public string? Package { get; init; }

    public int? Version { get; init; }

    public long Size { get; init; }

    public DateTime ModifiedUtc { get; init; }

    /// <summary>SHA-256, filled in lazily when a feature needs it.</summary>
    public string? Sha256 { get; init; }

    public bool Unreadable { get; init; }

    /// <summary>Why the package is unreadable.</summary>
    public string? Reason { get; init; }

    public string? Description { get; init; }

    public string? LicenseType { get; init; }

    public string? ProgramVersion { get; init; }

    public bool HadReferenceIssues { get; init; }

    public IReadOnlyList<string> Dependencies { get; init; } = [];

    public IReadOnlyList<string> AllDependencies { get; init; } = [];

    public IndexContent? Content { get; init; }

    /// <summary>
    /// The security scan of its plugin code (U1-4). Null in records written before the scan existed;
    /// a refresh fills it in without reading the rest of the package again (see <see cref="NeedsSecurityCheck"/>).
    /// </summary>
    public SecurityReport? Security { get; init; }

    /// <summary>
    /// Not checked yet, checked with an older version of the rules, or not checked because the file
    /// was locked (stored with rules version 0, so it is tried again). A refresh checks such an
    /// unchanged file once: it opens the zip's file list and reads only the plugin code in it, and keeps
    /// everything else in the record. Unlike <see cref="NeedsReread"/>, nothing else is read again.
    /// </summary>
    [JsonIgnore]
    public bool NeedsSecurityCheck => Security is null || Security.RulesVersion != SecurityRules.Current.Version;

    /// <summary>
    /// A readable package whose record predates the texture set index (T8-1). A refresh scans such an
    /// unchanged file once for its texture sets: it reads only presets, scenes and image headers, and
    /// keeps everything else in the record. Like <see cref="NeedsSecurityCheck"/>, not a reread.
    /// </summary>
    [JsonIgnore]
    public bool NeedsTextureCheck => Content is not null && (Content.TextureSets is null || Content.TextureImages is null);

    /// <summary>
    /// An archived re-upload: a file under a <c>_reuploads</c> folder in the archive
    /// (<c>&lt;Creator&gt;\_reuploads\&lt;yyyy-MM-dd&gt;\</c>). It is another copy of the package, not a duplicate.
    /// </summary>
    [JsonIgnore]
    public bool IsReupload =>
        Location == PackageLocation.Archive
        && System.IO.Path.GetDirectoryName(Path)?.Split(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar)
            .Any(s => string.Equals(s, ReuploadsFolder, StringComparison.OrdinalIgnoreCase)) == true;

    public const string ReuploadsFolder = "_reuploads";

    /// <summary>
    /// A record from an older version that lacks a scene's props count (a readable scene with no
    /// Props), or an installed package's hair and clothing items (D15-1). A refresh reads such a
    /// file again, once, even though it is unchanged. Archived and inbox files keep their record:
    /// the Assets section only shows installed packages, and rereading a whole archive would be slow.
    /// </summary>
    [JsonIgnore]
    public bool NeedsReread =>
        Content?.Scenes.Any(s => s.Persons is not null && s.Props is null) == true
        || (Location == PackageLocation.AddonPackages && Content is not null && (Content.Wearables is null || Content.WearableUses is null));

    /// <summary>Creator.Package, the key for user data (tags, ratings) across versions.</summary>
    [JsonIgnore]
    public string? PackageId => Creator is null || Package is null ? null : $"{Creator}.{Package}";

    [JsonIgnore]
    public PackageName? Name =>
        FullName is not null && PackageName.TryParseFullName(FullName, out var name, out _) ? name : null;

    /// <summary>Builds a record from what the reader found in the file.</summary>
    public static IndexRecord From(VarReadResult read, PackageLocation location, long size, DateTime modifiedUtc, string? sha256 = null) => new()
    {
        Path = System.IO.Path.GetFullPath(read.Path),
        Location = location,
        FullName = read.Name?.FullName,
        Creator = read.Name?.Creator,
        Package = read.Name?.Package,
        Version = read.Name?.Version,
        Size = size,
        ModifiedUtc = modifiedUtc,
        Sha256 = sha256,
        Unreadable = !read.IsReadable,
        Reason = read.Reason,
        Description = read.Meta?.Description,
        LicenseType = read.Meta?.LicenseType,
        ProgramVersion = read.Meta?.ProgramVersion,
        HadReferenceIssues = read.Meta?.HadReferenceIssues ?? false,
        Dependencies = read.Meta?.DirectDependencies ?? [],
        AllDependencies = read.Meta?.AllDependencies ?? [],
        Content = read.Content is null ? null : IndexContent.From(read.Content),
        Security = read.Security,
    };
}

/// <summary>Contents of index.json.</summary>
public sealed class IndexFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public DateTimeOffset? ScannedAt { get; set; }

    public List<IndexRecord> Records { get; set; } = [];
}
