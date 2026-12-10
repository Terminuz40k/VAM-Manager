using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Review;

/// <summary>
/// Decoded maps for the previews (T9-3), kept so a light, region or mode change never decodes a file
/// again. Keyed by the caller (a file path or package entry, plus what identifies its version); the
/// least recently used are dropped past a memory budget, never the one just asked for. Thread-safe:
/// two renders asking for the same map at once decode it once.
/// </summary>
public sealed class PreviewImageCache
{
    /// <summary>The default budget: four 4096 maps (two normal maps as slopes, two diffuse maps) fit.</summary>
    public const long DefaultBudgetBytes = 768L * 1024 * 1024;

    private readonly object _lock = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> _recent = new();
    private long _bytes;

    public PreviewImageCache(long budgetBytes = DefaultBudgetBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(budgetBytes);
        BudgetBytes = budgetBytes;
    }

    public long BudgetBytes { get; }

    /// <summary>The bytes the cached images hold now.</summary>
    public long Bytes
    {
        get
        {
            lock (_lock)
                return _bytes;
        }
    }

    public int Count
    {
        get
        {
            lock (_lock)
                return _entries.Count;
        }
    }

    /// <summary>How many times a loader ran (a miss); for tests.</summary>
    public int Loads => _loads;

    private int _loads;

    /// <summary>The image under <paramref name="key"/>, loaded with <paramref name="load"/> the first time.</summary>
    public PlanarImage Image(string key, Func<PlanarImage> load) => Get("image|" + key, load);

    /// <summary>
    /// The slopes of the normal map under <paramref name="key"/> (<see cref="NormalSlopes.Decode"/> in
    /// <paramref name="convention"/>); only the slopes are kept, not the map's colours.
    /// </summary>
    public PlanarImage Slopes(string key, NormalConvention convention, Func<PlanarImage> loadRgb) =>
        Get($"slopes|{convention}|{key}", () => NormalSlopes.Decode(loadRgb(), convention));

    /// <summary>Whether <paramref name="key"/>'s image is cached (loaded or loading).</summary>
    public bool ContainsImage(string key)
    {
        lock (_lock)
            return _entries.ContainsKey("image|" + key);
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _recent.Clear();
            _bytes = 0;
        }
    }

    private PlanarImage Get(string key, Func<PlanarImage> load)
    {
        LinkedListNode<Entry> node;
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out node!))
            {
                var entry = new Entry(key, new Lazy<PlanarImage>(() =>
                {
                    Interlocked.Increment(ref _loads);
                    return load();
                }, LazyThreadSafetyMode.ExecutionAndPublication));
                node = _recent.AddFirst(entry);
                _entries[key] = node;
            }
            else
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
            }
        }

        PlanarImage image;
        try
        {
            image = node.Value.Image.Value;
        }
        catch
        {
            // A map that can't be read isn't remembered: the next ask tries again.
            lock (_lock)
            {
                if (_entries.TryGetValue(key, out var current) && current == node)
                {
                    _entries.Remove(key);
                    _recent.Remove(node);
                }
            }
            throw;
        }

        lock (_lock)
        {
            if (!node.Value.Counted && _entries.TryGetValue(key, out var current) && current == node)
            {
                node.Value.Counted = true;
                node.Value.Bytes = (long)image.PixelCount * image.Channels * sizeof(float);
                _bytes += node.Value.Bytes;
            }
            // Drop the least recently used until within budget, never the one just asked for.
            while (_bytes > BudgetBytes && _recent.Last is { } last && last != node)
            {
                _recent.RemoveLast();
                _entries.Remove(last.Value.Key);
                if (last.Value.Counted)
                    _bytes -= last.Value.Bytes;
            }
        }
        return image;
    }

    private sealed class Entry(string key, Lazy<PlanarImage> image)
    {
        public string Key { get; } = key;

        public Lazy<PlanarImage> Image { get; } = image;

        public bool Counted { get; set; }

        public long Bytes { get; set; }
    }
}
