using System.Text.Json;
using VarManager.Core.TextureSets;

namespace VarManager.Core.Builder;

/// <summary>What kind of file a local file is, for grouping the offer.</summary>
public static class LocalFileKinds
{
    public const string Texture = "Texture";
    public const string Morph = "Morph";
    public const string Hair = "Hair";
    public const string Clothing = "Clothing";
    public const string Preset = "Preset";
    public const string Audio = "Audio";
    public const string Thumbnail = "Thumbnail";
    public const string Plugin = "Plugin";
    public const string Other = "Other";

    /// <summary>The order the offer lists them in.</summary>
    public static readonly IReadOnlyList<string> Order = [Hair, Clothing, Morph, Texture, Preset, Audio, Plugin, Thumbnail, Other];

    public static string Of(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (path.StartsWith("Custom/Hair/", StringComparison.OrdinalIgnoreCase))
            return Hair;
        if (path.StartsWith("Custom/Clothing/", StringComparison.OrdinalIgnoreCase))
            return Clothing;
        if (ext is ".vmi" or ".vmb" or ".dsf" || path.StartsWith("Custom/Atom/Person/Morphs/", StringComparison.OrdinalIgnoreCase))
            return Morph;
        if (ext is ".jpg" or ".jpeg" or ".png" or ".tif" or ".tiff" or ".tga" or ".bmp")
            return Texture;
        if (ext is ".vap")
            return Preset;
        if (ext is ".wav" or ".mp3" or ".ogg")
            return Audio;
        if (ext is ".cs" or ".cslist" or ".dll")
            return Plugin;
        return Other;
    }
}

/// <summary>A local file that an added scene, look or preset uses.</summary>
/// <param name="Path">Relative to the VaM folder, forward slashes.</param>
/// <param name="Kind">One of <see cref="LocalFileKinds"/>.</param>
/// <param name="UsedBy">The file that names it (relative), or the file it belongs with (a thumbnail, a morph's .vmb).</param>
public sealed record LocalFileUse(string Path, string Kind, string UsedBy);

/// <summary>
/// The loose files a scene, look or preset uses (D17-2): the textures, morphs, hair, clothing, audio and
/// presets it names by a path in Custom or Saves, and the files that go with those (a morph's .vmb, a
/// hair or clothing item's .vab, .vaj and thumbnail, a preset's thumbnail). Hair, clothing and presets it finds are read in
/// turn, so a clothing item's own textures are offered too.
/// <para>
/// The path forms are the ones the rest of the app already sorts out (<see cref="TexturePaths"/>): a path
/// relative to the VaM folder ("Custom/…", "Saves/…") or to the file's own folder. References into
/// packages ("Creator.Package.1:/…") and SELF:/ aren't local files and are skipped. Only files that exist
/// on disk are offered. Reads the disk; nothing is written.
/// </para>
/// </summary>
public static class LocalFiles
{
    /// <summary>Text files whose string values are read for further paths.</summary>
    private static readonly string[] ReadExtensions = [".json", ".vap", ".vaj", ".vam"];

    /// <summary>Files that go with a file of the same name in the same folder.</summary>
    private static readonly Dictionary<string, string[]> Companions = new(StringComparer.OrdinalIgnoreCase)
    {
        [".vmi"] = [".vmb"],
        [".vmb"] = [".vmi"],
        // A hair or clothing item: its geometry, settings and thumbnail. Its textures are the ones its
        // .vam and .vaj name, read in turn; other items in the same folder aren't offered.
        [".vam"] = [".vab", ".vaj", ".jpg"],
        [".vap"] = [".jpg"],
        [".json"] = [".jpg"],
    };

    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
        MaxDepth = 512,
    };

    /// <summary>True for the files adding offers local files for: scenes, looks and presets.</summary>
    public static bool HasUses(string relative)
    {
        var ext = Path.GetExtension(relative);
        return ext.Equals(".vap", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".json", StringComparison.OrdinalIgnoreCase) && relative.StartsWith("Saves/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The local files <paramref name="relative"/> uses, sorted by kind and path, without the file itself.</summary>
    /// <param name="kept">Originals kept in the archive (D17-6): found and read like loose files.</param>
    public static IReadOnlyList<LocalFileUse> Find(string vamRoot, string relative, CancellationToken cancellationToken = default, KeptOriginals? kept = null)
    {
        var disk = new ProjectDisk(vamRoot, kept);
        var start = ProjectFiles.Normalize(relative);
        var found = new Dictionary<string, LocalFileUse>(StringComparer.OrdinalIgnoreCase);
        var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { start };
        var queue = new Queue<string>();
        queue.Enqueue(start);
        AddCompanions(disk, start, found, queue, read);

        while (queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var source = queue.Dequeue();
            foreach (var value in StringValues(disk.Locate(source)))
            {
                if (Resolve(disk, source, value) is not { } path || string.Equals(path, start, StringComparison.OrdinalIgnoreCase) || found.ContainsKey(path))
                    continue;
                found[path] = new LocalFileUse(path, LocalFileKinds.Of(path), source);
                if (IsReadable(path) && read.Add(path))
                    queue.Enqueue(path);
                AddCompanions(disk, path, found, queue, read);
            }
        }

        return found.Values
            .OrderBy(f => IndexOf(LocalFileKinds.Order, f.Kind))
            .ThenBy(f => f.Path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The loose files <paramref name="relative"/> names directly by plain path (not SELF:/ or another
    /// package), relative to the VaM folder; none when it isn't a JSON file that reads. For the cleanup of
    /// loose originals (D17-4): a file a loose scene or preset that stays uses is kept.
    /// </summary>
    public static IReadOnlyList<string> Uses(string vamRoot, string relative)
    {
        var source = ProjectFiles.Normalize(relative);
        if (!IsReadable(source))
            return [];
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var disk = new ProjectDisk(vamRoot);
        foreach (var value in StringValues(ProjectFiles.ToFull(vamRoot, source)))
            if (Resolve(disk, source, value) is { } path && !string.Equals(path, source, StringComparison.OrdinalIgnoreCase))
                found.Add(path);
        return found.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The same for loose files only.</summary>
    public static string? Resolve(string vamRoot, string source, string value) => Resolve(new ProjectDisk(vamRoot), source, value);

    /// <summary>
    /// The local file a string value names, relative to the VaM folder, if it is one that exists under
    /// Custom or Saves, or whose original is kept in the archive; null otherwise. "Path.vam:Item" (a wearable with its item id) gives the path.
    /// </summary>
    public static string? Resolve(ProjectDisk disk, string source, string value)
    {
        if (value.Length < 5 || value.Length > 400 || value.IndexOfAny(['\n', '\r', '\t', '"', '<', '>', '|', '*', '?']) >= 0)
            return null;
        if (value.StartsWith("SELF:/", StringComparison.OrdinalIgnoreCase) || TexturePaths.TryReference(value, out _, out _))
            return null; // inside a package
        var colon = value.IndexOf(':');
        if (colon >= 0)
        {
            if (colon == 1)
                return null; // a drive letter: outside the VaM folder
            value = value[..colon];
        }
        var ext = Path.GetExtension(value);
        if (ext.Length < 2 || ext.Length > 13 || !ext.Skip(1).All(char.IsLetterOrDigit))
            return null;
        var path = TexturePaths.IsVamRelative(value) ? ProjectFiles.Normalize(value) : TexturePaths.Relative(source, value);
        if (!ProjectFiles.IsAllowed(path))
            return null;
        try
        {
            return disk.Locate(path) is null ? null : path;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static void AddCompanions(ProjectDisk disk, string path, Dictionary<string, LocalFileUse> found, Queue<string> queue, HashSet<string> read)
    {
        var ext = Path.GetExtension(path);
        var stem = path[..^ext.Length];
        if (!Companions.TryGetValue(ext, out var extensions))
            return;
        var companions = extensions.Select(e => stem + e).Where(c => disk.Locate(c) is not null);

        foreach (var companion in companions)
        {
            // Already offered, or the file the offer is for (read is seeded with it).
            if (found.ContainsKey(companion) || read.Contains(companion))
                continue;
            var isThumbnail = Path.GetExtension(companion).Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                && string.Equals(companion[..^4], stem, StringComparison.OrdinalIgnoreCase);
            found[companion] = new LocalFileUse(companion, isThumbnail ? LocalFileKinds.Thumbnail : LocalFileKinds.Of(companion), path);
            if (IsReadable(companion) && read.Add(companion))
                queue.Enqueue(companion);
        }
    }

    private static bool IsReadable(string path) =>
        ReadExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Every string value in the file's JSON; none when it isn't readable JSON.</summary>
    private static IEnumerable<string> StringValues(string? fullPath)
    {
        if (fullPath is null)
            yield break;
        JsonDocument document;
        try
        {
            using var stream = File.OpenRead(fullPath);
            document = JsonDocument.Parse(stream, Options);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        using (document)
        {
            var stack = new Stack<JsonElement>();
            stack.Push(document.RootElement);
            while (stack.Count > 0)
            {
                var element = stack.Pop();
                switch (element.ValueKind)
                {
                    case JsonValueKind.Object:
                        foreach (var property in element.EnumerateObject())
                            stack.Push(property.Value);
                        break;
                    case JsonValueKind.Array:
                        foreach (var item in element.EnumerateArray())
                            stack.Push(item);
                        break;
                    case JsonValueKind.String:
                        yield return element.GetString()!;
                        break;
                }
            }
        }
    }

    private static int IndexOf(IReadOnlyList<string> list, string value)
    {
        for (var i = 0; i < list.Count; i++)
        {
            if (list[i] == value)
                return i;
        }
        return list.Count;
    }
}
