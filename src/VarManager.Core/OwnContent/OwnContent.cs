using System.Collections.Concurrent;
using System.Diagnostics;
using VarManager.Core.Data;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Core.Shared;
using VarManager.Core.TextureSets;

namespace VarManager.Core.OwnContent;

/// <summary>One of your own loose files in Saves or Custom, and the package references in it.</summary>
public sealed record OwnContentFile
{
    public required string Path { get; init; }

    public long Size { get; init; }

    public DateTime ModifiedUtc { get; init; }

    /// <summary>"Creator.Package.12", "Creator.Package.latest", "Creator.Package.min3".</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    /// <summary>
    /// The packaged hair and clothing items the file uses: "Creator.Package.12:/Custom/…/Bob.vam"
    /// (D15-5). Null in files read by an older version, which are read again once.
    /// </summary>
    public IReadOnlyList<string>? WearableUses { get; init; }

    /// <summary>
    /// The texture sets in a loose preset or scene (T8-1); each set's <see cref="TextureSetFound.Source"/>
    /// is this file's path. Empty for other files; null in files read by an older version, which are read again once.
    /// </summary>
    public IReadOnlyList<TextureSetFound>? TextureSets { get; init; }

    /// <summary>Why the file couldn't be read; it then has no references.</summary>
    public string? Error { get; init; }
}

/// <summary>A loose image under the VaM folder's Custom/Atom/Person/Textures, with its size from the header (T8-1).</summary>
public sealed record LooseTextureImage
{
    public required string Path { get; init; }

    public long Size { get; init; }

    public DateTime ModifiedUtc { get; init; }

    public int? Width { get; init; }

    public int? Height { get; init; }
}

/// <summary>Contents of owncontent.json: a cache, rebuilt from disk whenever it is lost.</summary>
public sealed class OwnContentData : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<OwnContentFile> Files { get; set; } = [];

    /// <summary>Loose texture images (T8-1); empty in caches written before.</summary>
    public List<LooseTextureImage> TextureImages { get; set; } = [];
}

/// <summary>Your own scenes, presets and other loose content, with what they reference.</summary>
public sealed class OwnContentIndex
{
    private readonly Dictionary<string, OwnContentFile> _byPath = new(StringComparer.OrdinalIgnoreCase);

    public OwnContentIndex(IEnumerable<OwnContentFile>? files = null, IEnumerable<LooseTextureImage>? textureImages = null)
    {
        foreach (var file in files ?? [])
            _byPath[file.Path] = file;
        TextureImages = (textureImages ?? []).ToList();
    }

    public IReadOnlyCollection<OwnContentFile> Files => _byPath.Values;

    /// <summary>Loose images under Custom/Atom/Person/Textures (T8-1).</summary>
    public IReadOnlyList<LooseTextureImage> TextureImages { get; }

    /// <summary>Texture sets in your own presets and scenes (T8-1).</summary>
    public IEnumerable<TextureSetFound> TextureSets => _byPath.Values.SelectMany(f => f.TextureSets ?? []);

    public OwnContentFile? ByPath(string path) => _byPath.GetValueOrDefault(path);

    /// <summary>Each file that uses packaged hair or clothing, with those uses (D15-5).</summary>
    public IEnumerable<(string File, IReadOnlyList<string> Uses)> WearableUses =>
        _byPath.Values.Where(f => f.WearableUses is { Count: > 0 }).Select(f => (f.Path, f.WearableUses!));

    /// <summary>Every file with at least one package reference.</summary>
    public IEnumerable<OwnContentFile> WithReferences => _byPath.Values.Where(f => f.References.Count > 0);
}

/// <summary>
/// Scans your own content (D9-1): loose scene and preset JSON, clothing and hair metadata and
/// script lists under VaM's Saves and Custom folders, outside any .var. A refresh only reads files
/// whose path, size or modified time changed.
/// </summary>
public static class OwnContentScanner
{
    /// <summary>The loose files that can hold package references.</summary>
    public static readonly string[] Extensions = [".json", ".vap", ".vaj", ".vam", ".cslist"];

    /// <param name="texturesRoot">The VaM folder's Custom/Atom/Person/Textures, whose images are listed with their size (T8-1); null keeps the current list.</param>
    public static OwnContentIndex Refresh(
        OwnContentIndex current,
        IEnumerable<string> roots,
        IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default,
        string? texturesRoot = null)
    {
        var found = roots.Where(Directory.Exists).SelectMany(Find).ToList();
        var files = new ConcurrentBag<OwnContentFile>();
        var toRead = new List<FileInfo>();
        foreach (var info in found)
        {
            var known = current.ByPath(info.FullName);
            if (known is not null && known.Size == info.Length && known.ModifiedUtc == info.LastWriteTimeUtc
                && (known.Error is not null || (known.WearableUses is not null && known.TextureSets is not null)))
                files.Add(known);
            else
                toRead.Add(info);
        }

        var done = found.Count - toRead.Count;
        var lastReport = Stopwatch.StartNew();
        progress?.Report(new ScanProgress(done, found.Count, null, ScanPhase.OwnContent));
        Parallel.ForEach(
            toRead,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) },
            info =>
            {
                files.Add(Read(info));
                var n = Interlocked.Increment(ref done);
                if (progress is not null && lastReport.ElapsedMilliseconds >= 100)
                {
                    lock (lastReport)
                    {
                        progress.Report(new ScanProgress(n, found.Count, info.Name, ScanPhase.OwnContent));
                        lastReport.Restart();
                    }
                }
            });
        var images = texturesRoot is null ? current.TextureImages : RefreshTextureImages(current.TextureImages, texturesRoot, cancellationToken);
        return new OwnContentIndex(files, images);
    }

    /// <summary>
    /// Lists the images under <paramref name="texturesRoot"/> with their size (T8-1). Only new or
    /// changed files (path, size, modified time) have their header read.
    /// </summary>
    public static IReadOnlyList<LooseTextureImage> RefreshTextureImages(IReadOnlyList<LooseTextureImage> current, string texturesRoot, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(texturesRoot))
            return [];
        var known = new Dictionary<string, LooseTextureImage>(StringComparer.OrdinalIgnoreCase);
        foreach (var image in current)
            known[image.Path] = image;
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        var found = new DirectoryInfo(texturesRoot).EnumerateFiles("*", options).Where(f => PackageTextureScan.IsImage(f.Name)).ToList();
        var images = new LooseTextureImage[found.Count];
        Parallel.For(0, found.Count, new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, i =>
        {
            var info = found[i];
            if (known.TryGetValue(info.FullName, out var old) && old.Size == info.Length && old.ModifiedUtc == info.LastWriteTimeUtc)
            {
                images[i] = old;
                return;
            }
            int? width = null, height = null;
            try
            {
                using var stream = new FileStream(info.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 4096);
                if (ImageHeader.TryRead(stream, out var w, out var h, info.Name))
                    (width, height) = (w, h);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Size unknown; read again when the file changes.
            }
            images[i] = new LooseTextureImage { Path = info.FullName, Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc, Width = width, Height = height };
        });
        return images;
    }

    /// <summary>Reads one file; an unreadable file is kept with its error and no references.</summary>
    public static OwnContentFile Read(FileInfo info)
    {
        try
        {
            var text = File.ReadAllText(info.FullName);
            return new OwnContentFile
            {
                Path = info.FullName,
                Size = info.Length,
                ModifiedUtc = info.LastWriteTimeUtc,
                References = ReferenceScanner.Find(text).Select(r => r.ToString()).ToList(),
                WearableUses = ReferenceScanner.FindUses(text)
                    .Where(u => u.Value.EndsWith(".vam", StringComparison.OrdinalIgnoreCase))
                    .Select(u => $"{u.Key}:/{u.Value}")
                    .ToList(),
                TextureSets = TextureSetsIn(info, text),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new OwnContentFile { Path = info.FullName, Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc, Error = ex.Message };
        }
    }

    /// <summary>The texture sets of a loose preset (.vap) or scene/legacy preset (.json); none for other files or broken JSON.</summary>
    private static IReadOnlyList<TextureSetFound> TextureSetsIn(FileInfo info, string text)
    {
        if (!info.Extension.Equals(".vap", StringComparison.OrdinalIgnoreCase) && !info.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase))
            return [];
        // Cheap test first: no slot key, no set.
        if (!text.Contains("Url\"", StringComparison.Ordinal))
            return [];
        var collector = new TextureSlotCollector();
        try
        {
            using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text));
            SceneScanner.Count(stream, null, collector);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            // Keep the sets read whole before the error.
        }
        return collector.Take().Select(c => PackageTextureScan.ToFound(c, info.FullName)).ToList();
    }

    private static IEnumerable<FileInfo> Find(string root)
    {
        var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.System };
        return new DirectoryInfo(root).EnumerateFiles("*", options)
            .Where(f => Extensions.Contains(f.Extension, StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>Holds the own-content index, keeps owncontent.json, and refreshes it with the library.</summary>
public sealed class OwnContentService
{
    public const string FileName = "owncontent.json";

    private readonly string _filePath;

    public OwnContentService(string dataFolder)
    {
        _filePath = Path.Combine(dataFolder, FileName);
        var loaded = DataFile.Load(_filePath, () => new OwnContentData(), OwnContentData.CurrentSchemaVersion);
        Current = new OwnContentIndex(loaded.Value.Files ?? [], loaded.Value.TextureImages ?? []);
    }

    public OwnContentIndex Current { get; private set; }

    /// <summary>After a refresh has replaced <see cref="Current"/>.</summary>
    public event EventHandler? Changed;

    /// <summary>Scans Saves and Custom of the VaM folder; a cancelled scan keeps the previous index.</summary>
    public async Task RefreshAsync(string? vamRoot, IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(vamRoot))
            return;
        var roots = new[] { Path.Combine(vamRoot, "Saves"), Path.Combine(vamRoot, "Custom") };
        var textures = Path.Combine(vamRoot, "Custom", "Atom", "Person", "Textures");
        OwnContentIndex index;
        try
        {
            index = await Task.Run(() => OwnContentScanner.Refresh(Current, roots, progress, cancellationToken, textures), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        Current = index;
        try
        {
            DataFile.Save(_filePath, new OwnContentData
            {
                Files = [.. index.Files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)],
                TextureImages = [.. index.TextureImages.OrderBy(i => i.Path, StringComparer.OrdinalIgnoreCase)],
            }, compact: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A cache: the next refresh reads the files again.
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
