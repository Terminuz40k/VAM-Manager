using System.Text.Json;
using VarManager.Core.TextureSets;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Genitals;

/// <summary>One donor in the list (T11-8b): where it is, whether it can be used, and its thumbnail.</summary>
public sealed class GenitalDonor
{
    public required GenitalDonorSource Source { get; init; }

    public string Key => Source.Key;

    public string Name => Source.Name;

    /// <summary>True when the genitals tile can use it.</summary>
    public bool Valid => Problems.Count == 0;

    /// <summary>Why it can't be used, in plain words; empty when it can.</summary>
    public required IReadOnlyList<string> Problems { get; init; }

    /// <summary>Things to know that don't stop it being used: hair in its islands, a map of another size.</summary>
    public required IReadOnlyList<string> Warnings { get; init; }

    /// <summary>True when the hair detector fired inside the donor's islands (a warning, never cleaned).</summary>
    public bool Hair { get; init; }

    /// <summary>Optional maps left out because their size differs from the diffuse's.</summary>
    public IReadOnlyList<string> MismatchedMaps { get; init; } = [];

    /// <summary>The thumbnail PNG in the cache (app data), or null when none could be made.</summary>
    public string? ThumbnailPath { get; init; }

    /// <summary>The diffuse map's size; 0 when it couldn't be read.</summary>
    public int Resolution { get; init; }

    /// <summary>The check's measurements, one per line.</summary>
    public string Report { get; init; } = "";
}

/// <summary>
/// The genitals donor list (T11-8b, docs/phase2/T11-8-genitals-tile.md 3.2), the service T11-8c and
/// T11-8d use: checks each donor found by <see cref="GenitalDonorFinder"/> against the T11-8a masks
/// (<see cref="GenitalDonorCheck"/>), makes its thumbnail, and resolves which donor a tile uses (job,
/// then look, then the default, then VaM's FemaleBase).
/// </summary>
/// <remarks>
/// Results and thumbnails are cached in app data (<c>&lt;cache&gt;/genital-donors</c>, under the Texture
/// Studio's TextureCache), never in the repo and never next to the donor. The key holds the donor's key
/// and inputs, each file's size and time (a package's .var file for a map in a package), the masks'
/// input hashes and both option sets, so a changed file or a tuned option is a miss. The cache is
/// rebuildable: a file that won't read is checked again.
/// </remarks>
public sealed class GenitalDonorCatalog
{
    /// <summary>Bump when the check or the stored result changes.</summary>
    private const int FormatVersion = 2;

    public const string CacheFolderName = "genital-donors";

    private readonly GenitalMaskSources _masks;
    private readonly GenitalMaskCache _maskCache;
    private readonly GenitalMaskOptions _maskOptions;
    private readonly GenitalDonorCheckOptions _options;
    private readonly Dictionary<int, GenitalMaskSet> _masksByResolution = [];
    private readonly object _gate = new();

    /// <param name="masks">The T11-8a mask inputs (template and VaM's FemaleBase maps).</param>
    /// <param name="cacheFolder">The Texture Studio cache in app data (<c>&lt;data&gt;/TextureCache</c>); masks and donor results go under it.</param>
    public GenitalDonorCatalog(GenitalMaskSources masks, string cacheFolder, GenitalMaskOptions? maskOptions = null, GenitalDonorCheckOptions? options = null)
    {
        _masks = masks;
        _maskCache = new GenitalMaskCache(cacheFolder);
        _maskOptions = maskOptions ?? GenitalMaskOptions.Default;
        _options = options ?? GenitalDonorCheckOptions.Default;
        DonorFolder = Path.Combine(Path.GetFullPath(cacheFolder), CacheFolderName);
    }

    /// <summary>Where results and thumbnails are cached.</summary>
    public string DonorFolder { get; }

    /// <summary>The masks at a resolution, from the mask cache; kept in memory for the catalog's life.</summary>
    public GenitalMaskSet MasksAt(int resolution)
    {
        lock (_gate)
        {
            if (!_masksByResolution.TryGetValue(resolution, out var masks))
                _masksByResolution[resolution] = masks = _maskCache.GetOrBuild(_masks, resolution, _maskOptions);
            return masks;
        }
    }

    /// <summary>
    /// Checks every donor, VaM's FemaleBase first, then the others in the order given. A donor that
    /// can't be read is listed with the reason, never dropped.
    /// </summary>
    public IReadOnlyList<GenitalDonor> List(IEnumerable<GenitalDonorSource> sources, IProgress<(int Done, int Total, string Name)>? progress = null, CancellationToken cancellationToken = default)
    {
        var all = sources.OrderBy(s => s.IsFallback ? 0 : 1).ToList();
        var donors = new List<GenitalDonor>(all.Count);
        for (var i = 0; i < all.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report((i, all.Count, all[i].Name));
            donors.Add(Check(all[i]));
        }
        progress?.Report((all.Count, all.Count, ""));
        return donors;
    }

    /// <summary>One donor's check and thumbnail, from the cache when nothing changed.</summary>
    public GenitalDonor Check(GenitalDonorSource source)
    {
        if (source.Problem is not null || source.Diffuse is null)
            return new GenitalDonor { Source = source, Problems = [source.Problem ?? "The diffuse map can't be found."], Warnings = [] };

        string key;
        try
        {
            key = CacheKey(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JobException or ArgumentException or NotSupportedException)
        {
            return new GenitalDonor { Source = source, Problems = [$"Its files can't be read: {ex.Message}"], Warnings = [] };
        }
        var stem = Path.Combine(DonorFolder, CacheFile.KeyHash(key));
        if (ReadCached(stem, key, source) is { } cached)
            return cached;

        GenitalDonorCheckResult result;
        try
        {
            var diffuse = JobInput.Resolve(source.Diffuse, Environment.CurrentDirectory, null).LoadImage().Image;
            result = GenitalDonorCheck.Check(diffuse, MasksAt, OtherSizes(source), _options);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JobException or InvalidDataException or NotSupportedException
            or FileFormatException or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            return new GenitalDonor { Source = source, Problems = [$"The diffuse map can't be read: {ex.Message}"], Warnings = [] };
        }

        string? thumb = null;
        try
        {
            Directory.CreateDirectory(DonorFolder);
            if (result.Thumbnail is not null)
            {
                thumb = stem + ".png";
                var temp = thumb + ".tmp";
                ImageIO.SavePng(result.Thumbnail, temp);
                File.Move(temp, thumb, overwrite: true);
            }
            var stored = new Stored
            {
                Version = FormatVersion,
                Key = key,
                Problems = result.Problems,
                Warnings = result.Warnings,
                Hair = result.Hair,
                MismatchedMaps = result.MismatchedMaps,
                Resolution = result.Width,
                Report = result.Report(),
                Thumbnail = thumb is not null,
            };
            var json = stem + ".json";
            File.WriteAllText(json + ".tmp", JsonSerializer.Serialize(stored));
            File.Move(json + ".tmp", json, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The cache is only a speed-up: the result stands without it.
            System.Diagnostics.Trace.WriteLine($"genital donor cache: {ex.Message}");
            thumb = thumb is not null && File.Exists(thumb) ? thumb : null;
        }
        return new GenitalDonor
        {
            Source = source,
            Problems = result.Problems,
            Warnings = result.Warnings,
            Hair = result.Hair,
            MismatchedMaps = result.MismatchedMaps,
            ThumbnailPath = thumb,
            Resolution = result.Width,
            Report = result.Report(),
        };
    }

    /// <summary>
    /// The donor a genitals tile uses (<see cref="GenitalDonorKeys.Resolve"/>: job, then look, then the
    /// default, then VaM's FemaleBase). A chosen donor that isn't in the list or can't be used falls back
    /// to FemaleBase, and <paramref name="note"/> says so in plain words. Null when not even FemaleBase can
    /// be used (the VaM folder isn't set or its maps are missing).
    /// </summary>
    public static GenitalDonor? Pick(IReadOnlyList<GenitalDonor> donors, string? job, string? look, string? defaultDonor, out string? note)
    {
        note = null;
        var key = GenitalDonorKeys.Resolve(job, look, defaultDonor);
        var fallback = donors.FirstOrDefault(d => d.Source.IsFallback && d.Valid);
        if (GenitalDonorKeys.IsFemaleBase(key))
            return fallback;
        var chosen = donors.FirstOrDefault(d => GenitalDonorKeys.Same(d.Key, key));
        if (chosen is { Valid: true })
            return chosen;
        var instead = fallback is not null
            ? "VaM's own genitals maps are used instead."
            : "VaM's own genitals maps can't be read either, so there is no donor.";
        note = chosen is null
            ? $"The chosen genitals donor ({key}) isn't in the donor list any more; {instead}"
            : $"The chosen genitals donor \"{chosen.Name}\" can't be used ({chosen.Problems[0]}); {instead}";
        return fallback;
    }

    private IReadOnlyDictionary<string, (int Width, int Height)> OtherSizes(GenitalDonorSource source)
    {
        var sizes = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (map, input) in source.OtherMaps())
        {
            if (source.Sizes.TryGetValue(map, out var known))
            {
                sizes[map] = known;
                continue;
            }
            try
            {
                var resolved = JobInput.Resolve(input, Environment.CurrentDirectory, null);
                using (var stream = resolved.OpenRead())
                {
                    if (Core.Packages.ImageHeader.TryRead(stream, out var w, out var h, resolved.Name + Path.GetExtension(input)))
                    {
                        sizes[map] = (w, h);
                        continue;
                    }
                }
                var image = resolved.LoadImage().Image;
                sizes[map] = (image.Width, image.Height);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JobException or InvalidDataException or NotSupportedException
                or FileFormatException or System.Runtime.InteropServices.COMException or ArgumentException)
            {
                // An unreadable optional map is left out; the diffuse decides whether the donor can be used.
                sizes[map] = (0, 0);
            }
        }
        return sizes;
    }

    private string CacheKey(GenitalDonorSource source)
    {
        var parts = new List<string>
        {
            $"v{FormatVersion}", source.Key, _masks.TemplateHash, _masks.TorsoHash, _masks.GenitalsHash, _maskOptions.Signature, _options.Signature,
        };
        foreach (var input in new[] { source.Diffuse, source.Specular, source.Gloss, source.Normal })
        {
            if (input is null)
            {
                parts.Add("-");
                continue;
            }
            var file = FileOf(input);
            var info = new FileInfo(file);
            if (!info.Exists)
                throw new IOException($"{file} isn't there.");
            parts.Add($"{input}|{info.Length}|{info.LastWriteTimeUtc.Ticks}");
        }
        return string.Join('|', parts);
    }

    /// <summary>The file on disk an input lives in: the .var for a package entry.</summary>
    private static string FileOf(string input)
    {
        var at = input.IndexOf(".var:/", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? Path.GetFullPath(input) : Path.GetFullPath(input[..(at + 4)]);
    }

    private GenitalDonor? ReadCached(string stem, string key, GenitalDonorSource source)
    {
        var json = stem + ".json";
        if (!File.Exists(json))
            return null;
        try
        {
            var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(json));
            if (stored is null || stored.Version != FormatVersion || stored.Key != key)
                return null;
            var thumb = stem + ".png";
            if (stored.Thumbnail && !File.Exists(thumb))
                return null;
            return new GenitalDonor
            {
                Source = source,
                Problems = stored.Problems ?? [],
                Warnings = stored.Warnings ?? [],
                Hair = stored.Hair,
                MismatchedMaps = stored.MismatchedMaps ?? [],
                ThumbnailPath = stored.Thumbnail ? thumb : null,
                Resolution = stored.Resolution,
                Report = stored.Report ?? "",
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>A cached result: rebuildable, so no schema migration; a mismatch is a miss.</summary>
    private sealed class Stored
    {
        public int Version { get; set; }

        public string Key { get; set; } = "";

        public List<string>? Problems { get; set; }

        public List<string>? Warnings { get; set; }

        public bool Hair { get; set; }

        public List<string>? MismatchedMaps { get; set; }

        public int Resolution { get; set; }

        public string? Report { get; set; }

        public bool Thumbnail { get; set; }
    }
}
