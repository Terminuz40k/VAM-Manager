using VarManager.Core.Packages;
using VarManager.Core.SkinPresets;

namespace VarManager.Textures.Preview;

/// <summary>
/// The slot maps the preview draws with: at most one <see cref="PreviewTexture"/> per region and map
/// kind (VaM's 4 × 6 skin slots). An empty slot is drawn neutral (no map).
/// </summary>
public sealed class PreviewMaps
{
    private readonly Dictionary<(SkinRegion, SkinMap), PreviewTexture> _maps = [];

    public PreviewTexture? this[SkinRegion region, SkinMap map]
    {
        get => _maps.GetValueOrDefault((region, map));
        set
        {
            if (value is null)
                _maps.Remove((region, map));
            else
                _maps[(region, map)] = value;
        }
    }

    public int Count => _maps.Count;

    public IEnumerable<(SkinRegion Region, SkinMap Map)> Slots => _maps.Keys;

    /// <summary>The default cap on a map's longer side in the preview: enough for a face close-up.</summary>
    public const int DefaultMaxSize = 2048;

    /// <summary>
    /// Loads every slot of <paramref name="slots"/> that names a file, through <paramref name="open"/>.
    /// A slot that can't be read is left empty and its error returned, keyed by slot, so one bad map never
    /// stops the preview.
    /// </summary>
    public static (PreviewMaps Maps, IReadOnlyDictionary<(SkinRegion, SkinMap), string> Errors) Load(
        IReadOnlyDictionary<(SkinRegion, SkinMap), string> slots, Func<string, Stream> open, int maxSize = DefaultMaxSize,
        CancellationToken cancellationToken = default)
    {
        var maps = new PreviewMaps();
        var errors = new Dictionary<(SkinRegion, SkinMap), string>();
        var gate = new object();
        Parallel.ForEach(slots.Where(s => !string.IsNullOrWhiteSpace(s.Value)),
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = 4 },
            slot =>
            {
                try
                {
                    using var stream = open(slot.Value);
                    var texture = PreviewTexture.Load(stream, maxSize);
                    lock (gate)
                        maps[slot.Key.Item1, slot.Key.Item2] = texture;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                    or ArgumentException or InvalidDataException or InvalidOperationException
                    or System.Runtime.InteropServices.COMException or FileFormatException)
                {
                    lock (gate)
                        errors[slot.Key] = ex.Message;
                }
            });
        return (maps, errors);
    }

    /// <summary>The 24 slot URLs of a preset that name a map ("" is an empty slot).</summary>
    public static IReadOnlyDictionary<(SkinRegion, SkinMap), string> SlotsOf(SkinPreset preset)
    {
        var slots = new Dictionary<(SkinRegion, SkinMap), string>();
        foreach (var region in Enum.GetValues<SkinRegion>())
        {
            foreach (var map in Enum.GetValues<SkinMap>())
            {
                if (preset.GetTextureUrl(region, map) is { Length: > 0 } url)
                    slots[(region, map)] = url;
            }
        }
        return slots;
    }

    /// <summary>
    /// Opens a slot URL the way VaM resolves it: a package path (<c>C:\…\X.var:/Custom/…</c>, or
    /// <c>Creator.Package.N:/Custom/…</c> looked up in <paramref name="packagesFolder"/>), an absolute file,
    /// or a path relative to the VaM folder (<c>Custom/Atom/Person/Textures/…</c>). Read-only.
    /// </summary>
    public static Stream OpenUrl(string url, string? vamRoot, string? packagesFolder)
    {
        if (url.StartsWith("SELF:/", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"\"{url}\" points inside the preset's own package; open the preset from its package.");
        if (PackageEntryReader.TryParse(url, out var entry))
            return PackageEntryReader.Open(entry!, packagesFolder);
        if (Path.IsPathRooted(url))
            return File.OpenRead(url);
        if (vamRoot is null)
            throw new ArgumentException($"\"{url}\" is relative to the VaM folder, which isn't set.");
        return File.OpenRead(Path.Combine(vamRoot, url.Replace('/', Path.DirectorySeparatorChar)));
    }
}
