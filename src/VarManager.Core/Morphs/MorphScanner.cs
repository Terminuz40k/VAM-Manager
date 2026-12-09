using System.IO.Compression;
using System.Text.Json;
using VarManager.Core.Debloat;
using VarManager.Core.Index;
using VarManager.Core.Packages;

namespace VarManager.Core.Morphs;

/// <summary>One file of a morph: its entry and uncompressed size.</summary>
public sealed record MorphFile(string Path, long Size);

/// <summary>
/// One morph in a package (D18-2): its .vmi with the .vmb of the same name, or a .dsf on its own,
/// grouped as de-bloat groups them (<see cref="AssetGrouper"/>), and the name VaM shows for it.
/// </summary>
/// <param name="Key">The main entry: the .vmi, or the .dsf.</param>
/// <param name="DisplayName">The .vmi's "displayName", else the file name without extension.</param>
/// <param name="Files">Every file of the morph, the main one first.</param>
public sealed record MorphInfo(string Key, string DisplayName, IReadOnlyList<MorphFile> Files)
{
    public long Size => Files.Sum(f => f.Size);

    /// <summary>
    /// The file holding the shape: the .vmb, or the .dsf of a DAZ morph. Two morphs with the same
    /// bytes here change the figure the same way, whatever they are called.
    /// </summary>
    public MorphFile Delta =>
        Files.FirstOrDefault(f => f.Path.EndsWith(".vmb", StringComparison.OrdinalIgnoreCase))
        ?? Files.FirstOrDefault(f => f.Path.EndsWith(".dsf", StringComparison.OrdinalIgnoreCase))
        ?? Files[0];

    /// <summary>
    /// "female", "male", "female_genitalia"…: the folder after Custom/Atom/Person/Morphs. VaM lists
    /// morphs per figure, so a female and a male morph of the same name aren't duplicates. Lower case.
    /// </summary>
    public string Figure
    {
        get
        {
            var parts = Key.Split('/');
            return parts.Length > 5 ? parts[4].ToLowerInvariant() : "";
        }
    }
}

/// <summary>The morphs of one package and its preload flag, valid while path, size and mtime don't change.</summary>
public sealed record MorphPackageInfo(string Path, long Size, DateTime ModifiedUtc, bool? PreloadMorphs, IReadOnlyList<MorphInfo> Morphs, string? Problem = null);

/// <summary>
/// Reads the morphs of installed packages for the duplicate morph report (D18-2): meta.json's
/// preload flag and each .vmi's display name. Only meta.json and the .vmi files are read; the
/// sizes come from the zip directory. Results are kept in memory by path + size + mtime, so a
/// second run reads only what changed. Nothing is written: the index stays as it is.
/// </summary>
public sealed class MorphScanner
{
    public const string MorphFolder = "Custom/Atom/Person/Morphs/";

    /// <summary>Bigger than this, a .vmi isn't the small metadata file VaM writes: its file name is used.</summary>
    private const long MaxVmiSize = 1024 * 1024;

    private static readonly JsonDocumentOptions Lenient = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    private readonly object _gate = new();
    private readonly Dictionary<string, MorphPackageInfo> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How many packages were opened (not served from memory); for tests.</summary>
    public int Reads { get; private set; }

    public MorphPackageInfo Read(IndexRecord package)
    {
        lock (_gate)
        {
            if (_cache.TryGetValue(package.Path, out var known) && known.Size == package.Size && known.ModifiedUtc == package.ModifiedUtc)
                return known;
        }
        MorphPackageInfo info;
        try
        {
            info = ReadFile(package);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
        {
            // Not cached: a locked file is tried again next time.
            return new MorphPackageInfo(package.Path, package.Size, package.ModifiedUtc, null, [], ex.Message);
        }
        lock (_gate)
        {
            _cache[package.Path] = info;
            Reads++;
        }
        return info;
    }

    private static MorphPackageInfo ReadFile(IndexRecord package)
    {
        using var zip = ZipFile.OpenRead(package.Path);
        bool? preload = null;
        var meta = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName, VarReader.MetaEntryName, StringComparison.OrdinalIgnoreCase));
        if (meta is not null)
        {
            try
            {
                using var reader = new StreamReader(meta.Open(), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
                preload = VarReader.ParseMeta(reader.ReadToEnd()).PreloadMorphs;
            }
            catch (JsonException)
            {
                // The index marks such a package unreadable; it isn't listed anyway.
            }
        }

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in zip.Entries)
        {
            var path = AssetGrouper.Normalize(entry.FullName);
            if (path.StartsWith(MorphFolder, StringComparison.OrdinalIgnoreCase) && !path.EndsWith('/'))
                entries.TryAdd(path, entry);
        }
        var morphs = new List<MorphInfo>();
        foreach (var item in AssetGrouper.Group(entries.Keys).Where(i => i.Kind == AssetKind.Morph))
        {
            var files = item.Files.Select(f => new MorphFile(f, entries[f].Length)).ToList();
            morphs.Add(new MorphInfo(item.Key, DisplayName(item.Key, entries[item.Key]), files));
        }
        return new MorphPackageInfo(package.Path, package.Size, package.ModifiedUtc, preload, morphs);
    }

    /// <summary>The .vmi's displayName, else the file name.</summary>
    private static string DisplayName(string key, ZipArchiveEntry entry)
    {
        var fallback = System.IO.Path.GetFileNameWithoutExtension(key);
        if (!key.EndsWith(".vmi", StringComparison.OrdinalIgnoreCase) || entry.Length > MaxVmiSize)
            return fallback;
        try
        {
            using var reader = new StreamReader(entry.Open(), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            using var doc = JsonDocument.Parse(reader.ReadToEnd(), Lenient);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("displayName", out var name)
                && name.ValueKind == JsonValueKind.String
                && name.GetString() is { } text
                && !string.IsNullOrWhiteSpace(text))
                return text.Trim();
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or IOException)
        {
            // A broken .vmi still shows under its file name.
        }
        return fallback;
    }
}
