using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Review;

/// <summary>
/// Decoded maps for the previews (T9-3), kept so a light, region or mode change never decodes a file
/// again. Keyed by the caller (a file path or package entry, plus what identifies its version); the
/// least recently used are dropped past a memory budget. Thread-safe: two renders asking for the same
/// map at once decode it once.
/// </summary>
/// <remarks>
/// A render takes its maps through a <see cref="Lease"/>. Maps a lease holds, and the maps of the last
/// lease that finished, are never dropped: a render whose maps together pass the budget (a 4096 normal
/// map and diffuse, before and after) keeps them all for the next light change instead of decoding
/// them again each time. The budget is met again once a later render no longer needs them.
/// Only the colour planes are kept (no alpha: sampling and relighting never use it); normal maps are
/// kept as slopes only.
/// </remarks>
public sealed class PreviewImageCache
{
    /// <summary>The default budget: four 4096 maps (two normal maps as slopes, two diffuse maps) fit.</summary>
    public const long DefaultBudgetBytes = 768L * 1024 * 1024;

    private readonly object _lock = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> _recent = new();
    private HashSet<Entry> _lastUsed = [];
    private long _bytes;

    /// <summary>How many times the cache was cleared: a lease from before the last clear keeps nothing here.</summary>
    private int _clears;

    private int _loads;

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

    /// <summary>Starts a render's use of the cache: what it takes is kept until it is disposed, and then as the last render's maps.</summary>
    public Lease Use()
    {
        lock (_lock)
            return new Lease(this, _clears);
    }

    /// <summary>The image under <paramref name="key"/>, loaded with <paramref name="load"/> the first time (outside a render).</summary>
    public PlanarImage Image(string key, Func<PlanarImage> load)
    {
        using var lease = Use();
        return lease.Image(key, load);
    }

    /// <summary>The slopes of the normal map under <paramref name="key"/> (outside a render).</summary>
    public PlanarImage Slopes(string key, NormalConvention convention, Func<PlanarImage> loadRgb)
    {
        using var lease = Use();
        return lease.Slopes(key, convention, loadRgb);
    }

    /// <summary>Whether <paramref name="key"/>'s image is cached (loaded or loading).</summary>
    public bool ContainsImage(string key)
    {
        lock (_lock)
            return _entries.ContainsKey("image|" + key);
    }

    /// <summary>Drops every map (the look changed, or the screen was left). Renders still running keep what they hold, and put nothing back.</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _recent.Clear();
            _lastUsed = [];
            _bytes = 0;
            _clears++;
        }
    }

    /// <summary>One render's use of the cache (see <see cref="Use"/>).</summary>
    public sealed class Lease : IDisposable
    {
        private readonly PreviewImageCache _cache;
        private readonly HashSet<Entry> _held = [];
        private bool _disposed;

        internal Lease(PreviewImageCache cache, int clears)
        {
            _cache = cache;
            Clears = clears;
        }

        /// <summary><see cref="_clears"/> when the render started.</summary>
        internal int Clears { get; }

        /// <summary>The image under <paramref name="key"/> without alpha, loaded with <paramref name="load"/> the first time.</summary>
        public PlanarImage Image(string key, Func<PlanarImage> load) => _cache.Get(this, "image|" + key, () => WithoutAlpha(load()));

        /// <summary>
        /// The slopes of the normal map under <paramref name="key"/> (<see cref="NormalSlopes.Decode"/> in
        /// <paramref name="convention"/>); only the slopes are kept, not the map's colours.
        /// </summary>
        public PlanarImage Slopes(string key, NormalConvention convention, Func<PlanarImage> loadRgb) =>
            _cache.Get(this, $"slopes|{convention}|{key}", () => NormalSlopes.Decode(loadRgb(), convention));

        /// <summary>Under the cache's lock.</summary>
        internal void Hold(Entry entry)
        {
            if (_held.Add(entry))
                entry.Pins++;
        }

        public void Dispose()
        {
            lock (_cache._lock)
            {
                if (_disposed)
                    return;
                _disposed = true;
                foreach (var entry in _held)
                    entry.Pins--;
                if (Clears == _cache._clears)
                    _cache._lastUsed = _held;
                _cache.Trim(null);
            }
        }
    }

    private static PlanarImage WithoutAlpha(PlanarImage image) =>
        image.Channels == 4 ? PlanarImage.FromPlanes(image.Width, image.Height, image[0], image[1], image[2]) : image;

    private PlanarImage Get(Lease lease, string key, Func<PlanarImage> load)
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
                // A render from before the last clear reads its map for itself only: nobody asks for it again.
                if (lease.Clears != _clears)
                    node = new LinkedListNode<Entry>(entry);
                else
                    _entries[key] = node = _recent.AddFirst(entry);
            }
            else
            {
                _recent.Remove(node);
                _recent.AddFirst(node);
            }
            lease.Hold(node.Value);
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
            Trim(node.Value);
        }
        return image;
    }

    /// <summary>Drops the least recently used until within budget, never a map a render holds or the last render used. Under the lock.</summary>
    private void Trim(Entry? keep)
    {
        var candidate = _recent.Last;
        while (_bytes > BudgetBytes && candidate is not null)
        {
            var previous = candidate.Previous;
            var entry = candidate.Value;
            if (entry != keep && entry.Pins == 0 && !_lastUsed.Contains(entry))
            {
                _recent.Remove(candidate);
                _entries.Remove(entry.Key);
                if (entry.Counted)
                    _bytes -= entry.Bytes;
            }
            candidate = previous;
        }
    }

    internal sealed class Entry(string key, Lazy<PlanarImage> image)
    {
        public string Key { get; } = key;

        public Lazy<PlanarImage> Image { get; } = image;

        public bool Counted { get; set; }

        public long Bytes { get; set; }

        /// <summary>How many renders hold it now (under the cache's lock).</summary>
        public int Pins { get; set; }
    }
}
