using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.Textures.Imaging;
using VarManager.Textures.Masks;

namespace VarManager.App.TextureStudio;

/// <summary>The painted layers of the Cleanup tab (T9-2b): the clean job's mask roles.</summary>
public static class MaskRoles
{
    /// <summary>Cleaned as a blemish or scar.</summary>
    public const string Fix = "fix";

    /// <summary>Cleaned as hair (the normal map keeps its relief).</summary>
    public const string Hair = "hair";

    /// <summary>Never changed, on any map: beats detection, the fix and hair masks and generated regions.</summary>
    public const string Protect = "protect";

    /// <summary>The donor region: fills take their content from inside it only.</summary>
    public const string Region = "region";

    /// <summary>In the order the job's inputs name them.</summary>
    public static readonly IReadOnlyList<string> All = [Fix, Hair, Protect, Region];
}

/// <summary>How a painted layer changes the generated region mask it is painted over (SPEC 4.3).</summary>
public static class MaskOps
{
    public const string Add = "add";
    public const string Subtract = "subtract";
    public const string Replace = "replace";

    public static readonly IReadOnlyList<string> All = [Add, Subtract, Replace];
}

/// <summary>The painted layers' colours on the tile, apart from the spot outlines' colours.</summary>
public static class MaskColors
{
    public static readonly Color Fix = Color.FromRgb(0xFF, 0x4D, 0x4D);
    public static readonly Color Hair = Color.FromRgb(0xFF, 0x8C, 0x1A);
    public static readonly Color Protect = Color.FromRgb(0x2E, 0xCC, 0x71);
    public static readonly Color Region = Color.FromRgb(0x00, 0xD2, 0xD2);
}

/// <summary>A rectangle of texels, end exclusive; empty when <see cref="X1"/> ≤ <see cref="X0"/>.</summary>
public readonly record struct MaskRect(int X0, int Y0, int X1, int Y1)
{
    public static readonly MaskRect Empty = new(0, 0, 0, 0);

    public bool IsEmpty => X1 <= X0 || Y1 <= Y0;

    public int Width => X1 - X0;

    public int Height => Y1 - Y0;

    public MaskRect Union(MaskRect other) => IsEmpty ? other : other.IsEmpty ? this
        : new MaskRect(Math.Min(X0, other.X0), Math.Min(Y0, other.Y0), Math.Max(X1, other.X1), Math.Max(Y1, other.Y1));
}

/// <summary>
/// One painted mask at the tile's full resolution (T9-2b): a byte per texel (0 or 255), plus a
/// downscaled coverage preview (at most <see cref="MaxPreview"/> wide) kept in step stamp by stamp, for
/// the tile view's bitmap. No WPF objects: the view owns its bitmap and copies the dirty part.
/// </summary>
public sealed class PaintedMask
{
    /// <summary>The widest preview: 1024 px (1 MB), whatever the tile's size.</summary>
    public const int MaxPreview = 1024;

    private MaskRect _dirty;
    private byte[]? _before;
    private MaskRect _stroke;

    public PaintedMask(int resolution, byte[]? values = null)
    {
        if (resolution < 1)
            throw new ArgumentOutOfRangeException(nameof(resolution));
        Resolution = resolution;
        Values = values ?? new byte[resolution * resolution];
        if (Values.Length != resolution * resolution)
            throw new ArgumentException($"A {resolution} px mask has {resolution * resolution} values, not {Values.Length}.", nameof(values));
        PreviewSize = Math.Min(resolution, MaxPreview);
        Preview = new byte[PreviewSize * PreviewSize];
        UpdatePreview(Full);
    }

    public int Resolution { get; }

    /// <summary>One byte per texel, row 0 at the top: 255 painted, 0 not.</summary>
    public byte[] Values { get; }

    public int PreviewSize { get; }

    /// <summary>The mean coverage (0 to 255) of each preview pixel's block of texels.</summary>
    public byte[] Preview { get; }

    /// <summary>Goes up with every change, so a saved copy knows whether it is still current.</summary>
    public int Version { get; private set; }

    public MaskRect Full => new(0, 0, Resolution, Resolution);

    public bool HasPaint => Values.AsSpan().IndexOfAnyExcept((byte)0) >= 0;

    /// <summary>The preview pixels changed since the last call (preview coordinates), and forgets them.</summary>
    public MaskRect TakeDirty()
    {
        var dirty = _dirty;
        _dirty = MaskRect.Empty;
        return dirty;
    }

    /// <summary>Starts a stroke: what it changes can be put back in one step.</summary>
    public void BeginStroke()
    {
        _before = (byte[])Values.Clone();
        _stroke = MaskRect.Empty;
    }

    /// <summary>Ends the stroke: the texels it changed and their values before it, or null when it changed nothing.</summary>
    public MaskEdit? EndStroke()
    {
        var before = _before;
        var rect = _stroke;
        _before = null;
        _stroke = MaskRect.Empty;
        if (before is null || rect.IsEmpty)
            return null;
        return new MaskEdit(this, rect, Copy(before, rect));
    }

    /// <summary>Paints (or erases) a disc: every texel whose centre is within <paramref name="radius"/> of (x, y), at least the texel under it.</summary>
    public void Stamp(double x, double y, double radius, bool erase)
    {
        var r = Math.Max(0.5, radius);
        var n = Resolution;
        int x0 = Math.Max(0, (int)Math.Floor(x - r)), x1 = Math.Min(n, (int)Math.Ceiling(x + r) + 1);
        int y0 = Math.Max(0, (int)Math.Floor(y - r)), y1 = Math.Min(n, (int)Math.Ceiling(y + r) + 1);
        if (x0 >= x1 || y0 >= y1)
            return;
        var value = erase ? (byte)0 : (byte)255;
        var r2 = r * r;
        var changed = MaskRect.Empty;
        for (var ty = y0; ty < y1; ty++)
        {
            var dy = ty + 0.5 - y;
            for (var tx = x0; tx < x1; tx++)
            {
                var dx = tx + 0.5 - x;
                if (dx * dx + dy * dy > r2)
                    continue;
                var i = ty * n + tx;
                if (Values[i] == value)
                    continue;
                Values[i] = value;
                changed = changed.Union(new MaskRect(tx, ty, tx + 1, ty + 1));
            }
        }
        if (!changed.IsEmpty)
            Changed(changed);
    }

    /// <summary>Paints along a line from one point to the next, a stamp at most a quarter of the radius apart.</summary>
    public void Line(double fromX, double fromY, double toX, double toY, double radius, bool erase)
    {
        var length = Math.Sqrt((toX - fromX) * (toX - fromX) + (toY - fromY) * (toY - fromY));
        var steps = Math.Max(1, (int)Math.Ceiling(length / Math.Max(0.5, radius / 4)));
        for (var s = 1; s <= steps; s++)
        {
            var t = (double)s / steps;
            Stamp(fromX + (toX - fromX) * t, fromY + (toY - fromY) * t, radius, erase);
        }
    }

    /// <summary>Replaces every value (a mirror, a clear) as one step that can be undone; null when nothing changed.</summary>
    public MaskEdit? ReplaceAll(byte[] values)
    {
        if (values.Length != Values.Length)
            throw new ArgumentException("The new values are another size.", nameof(values));
        if (values.AsSpan().SequenceEqual(Values))
            return null;
        var edit = new MaskEdit(this, Full, (byte[])Values.Clone());
        values.CopyTo(Values, 0);
        Changed(Full);
        return edit;
    }

    /// <summary>Puts back the values an edit saved.</summary>
    internal void Restore(MaskRect rect, byte[] before)
    {
        for (var y = rect.Y0; y < rect.Y1; y++)
            Array.Copy(before, (y - rect.Y0) * rect.Width, Values, y * Resolution + rect.X0, rect.Width);
        Changed(rect);
    }

    private void Changed(MaskRect texels)
    {
        Version++;
        _stroke = _before is null ? _stroke : _stroke.Union(texels);
        UpdatePreview(texels);
    }

    private byte[] Copy(byte[] source, MaskRect rect)
    {
        var copy = new byte[rect.Width * rect.Height];
        for (var y = rect.Y0; y < rect.Y1; y++)
            Array.Copy(source, y * Resolution + rect.X0, copy, (y - rect.Y0) * rect.Width, rect.Width);
        return copy;
    }

    /// <summary>Recomputes the preview pixels over a rectangle of texels: each the mean of its block.</summary>
    private void UpdatePreview(MaskRect texels)
    {
        int n = Resolution, p = PreviewSize;
        var px0 = (int)((long)texels.X0 * p / n);
        var py0 = (int)((long)texels.Y0 * p / n);
        var px1 = Math.Min(p, (int)(((long)texels.X1 * p + n - 1) / n));
        var py1 = Math.Min(p, (int)(((long)texels.Y1 * p + n - 1) / n));
        for (var py = py0; py < py1; py++)
        {
            int by0 = (int)((long)py * n / p), by1 = Math.Max(by0 + 1, (int)((long)(py + 1) * n / p));
            for (var px = px0; px < px1; px++)
            {
                int bx0 = (int)((long)px * n / p), bx1 = Math.Max(bx0 + 1, (int)((long)(px + 1) * n / p));
                long sum = 0;
                for (var y = by0; y < by1; y++)
                {
                    var row = y * n;
                    for (var x = bx0; x < bx1; x++)
                        sum += Values[row + x];
                }
                Preview[py * p + px] = (byte)(sum / ((by1 - by0) * (bx1 - bx0)));
            }
        }
        _dirty = _dirty.Union(new MaskRect(px0, py0, px1, py1));
    }

    /// <summary>A plane of 0..1 values for the Textures library.</summary>
    public float[] ToPlane()
    {
        var plane = new float[Values.Length];
        for (var i = 0; i < plane.Length; i++)
            plane[i] = Values[i] / 255f;
        return plane;
    }

    /// <summary>A plane as mask bytes: 255 where the value is over one half.</summary>
    public static byte[] FromPlane(float[] plane)
    {
        var values = new byte[plane.Length];
        for (var i = 0; i < plane.Length; i++)
            values[i] = plane[i] > 0.5f ? (byte)255 : (byte)0;
        return values;
    }

    /// <summary>A full-resolution plane averaged down to a preview's size (coverage 0 to 255).</summary>
    public static byte[] PreviewOf(float[] plane, int resolution)
    {
        var mask = new PaintedMask(resolution, FromPlane(plane));
        return mask.Preview;
    }
}

/// <summary>One change to one mask, with the values before it, so it can be undone.</summary>
public sealed record MaskEdit(PaintedMask Mask, MaskRect Rect, byte[] Before)
{
    public void Undo() => Mask.Restore(Rect, Before);

    public long Bytes => Before.LongLength;
}

/// <summary>
/// The painted masks' files (T9-2b): lossless 8-bit grey PNGs in the studio's own folder in app data,
/// named by the SHA-256 of the mask's values and size, so a name is never reused for other content and
/// a job that ran keeps reading exactly what it ran with. Never written into an input folder.
/// </summary>
public static class MaskFiles
{
    /// <summary>The file name a mask's content gets: <c>&lt;role&gt;_&lt;16 hex digits&gt;.png</c>.</summary>
    public static string NameFor(string role, int resolution, byte[] values)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(BitConverter.GetBytes(resolution));
        sha.AppendData(values);
        return $"{role}_{Convert.ToHexStringLower(sha.GetHashAndReset())[..16]}.png";
    }

    /// <summary>
    /// Saves a mask unless a readable file with its name (so its content) is already there; returns the
    /// file name. The PNG is written to a temp file, flushed to disk, then moved into place; a file under
    /// the name that is empty or can't be read (a crash mid-write) is written again.
    /// </summary>
    public static string Save(string folder, string role, int resolution, byte[] values)
    {
        var name = NameFor(role, resolution, values);
        var path = Path.Combine(folder, name);
        if (IsReadable(path, resolution))
            return name;
        Directory.CreateDirectory(folder);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(resolution, resolution, 96, 96, PixelFormats.Gray8, null, values, resolution)));
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                encoder.Save(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException) when (IsReadable(path, resolution))
        {
            // Saved at the same moment by another refresh: same name, same content.
        }
        finally
        {
            if (File.Exists(temp))
                File.Delete(temp);
        }
        return name;
    }

    /// <summary>True when the file is there, not empty, and decodes as an image of the mask's size.</summary>
    private static bool IsReadable(string path, int resolution)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                return false;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad).Frames[0];
            return frame.PixelWidth == resolution && frame.PixelHeight == resolution;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or FileFormatException)
        {
            return false;
        }
    }

    /// <summary>Loads a mask at <paramref name="resolution"/> (a painting made at another size is resampled).</summary>
    public static byte[] Load(string path, int resolution)
    {
        var image = ImageIO.Load(path).Image;
        return PaintedMask.FromPlane(ManualMasks.ToPlane(image, resolution));
    }
}

/// <summary>
/// One layer of the Cleanup tab's painting (T9-2b): its role in the clean job, its colour on the tile,
/// the painted mask (null until the tile's size is known) and, for fix, hair and protect, the generated
/// region mask it is painted over and how (add, subtract, replace).
/// </summary>
public sealed class CleanupMaskLayer : ObservableObject
{
    private readonly Action _changed;
    private PaintedMask? _mask;
    private string? _region;
    private string _op = MaskOps.Add;
    private byte[]? _regionPreview;
    private bool _isVisible = true;

    public CleanupMaskLayer(string role, string label, Color color, Action changed)
    {
        Role = role;
        Label = label;
        Color = color;
        Brush = new SolidColorBrush(color);
        Brush.Freeze();
        _changed = changed;
    }

    public string Role { get; }

    public string Label { get; }

    public Color Color { get; }

    public Brush Brush { get; }

    /// <summary>Whether a generated region can be under it (not the donor region).</summary>
    public bool CanUseRegion => Role != MaskRoles.Region;

    public PaintedMask? Mask
    {
        get => _mask;
        internal set
        {
            if (SetProperty(ref _mask, value))
            {
                SavedFile = null;
                SavedVersion = -1;
                OnPropertyChanged(nameof(HasPaint));
            }
        }
    }

    public bool HasPaint => _mask?.HasPaint == true;

    /// <summary>The generated region mask painted over, or null for none.</summary>
    public string? Region
    {
        get => _region;
        set
        {
            if (!CanUseRegion)
                value = null;
            if (string.IsNullOrEmpty(value))
                value = null;
            if (SetProperty(ref _region, value))
            {
                _regionPreview = null;
                OnPropertyChanged(nameof(RegionChoice));
                OnPropertyChanged(nameof(HasRegion));
                Revision++;
                _changed();
            }
        }
    }

    /// <summary>The region as the picker shows it ("None" for none).</summary>
    public string RegionChoice
    {
        get => _region ?? NoRegion;
        set => Region = value == NoRegion ? null : value;
    }

    public const string NoRegion = "None";

    public bool HasRegion => _region is not null;

    /// <summary>add, subtract or replace.</summary>
    public string Op
    {
        get => _op;
        set
        {
            if (!MaskOps.All.Contains(value))
                throw new ArgumentException($"A painted mask adds, subtracts or replaces, not '{value}'.");
            if (SetProperty(ref _op, value))
            {
                Revision++;
                _changed();
            }
        }
    }

    private bool _isOn = true;

    /// <summary>
    /// T7-7: whether the layer goes into the job (the details pane's on/off). Off keeps the painting and
    /// the region, stored, but the clean job doesn't get them.
    /// </summary>
    public bool IsOn
    {
        get => _isOn;
        set
        {
            if (SetProperty(ref _isOn, value))
            {
                Revision++;
                _changed();
            }
        }
    }

    /// <summary>Sets the region and op as stored, without building the job again.</summary>
    internal void Load(string? region, string? op, bool on = true)
    {
        if (_isOn != on)
        {
            _isOn = on;
            OnPropertyChanged(nameof(IsOn));
        }
        _region = CanUseRegion && !string.IsNullOrEmpty(region) ? region : null;
        _op = op is not null && MaskOps.All.Contains(op) ? op : MaskOps.Add;
        _regionPreview = null;
        OnPropertyChanged(nameof(Region));
        OnPropertyChanged(nameof(RegionChoice));
        OnPropertyChanged(nameof(HasRegion));
        OnPropertyChanged(nameof(Op));
        OnPropertyChanged(nameof(DetailText));
    }

    /// <summary>The generated region at the preview's size (coverage 0 to 255), once made; null without one.</summary>
    public byte[]? RegionPreview
    {
        get => _regionPreview;
        internal set
        {
            if (ReferenceEquals(_regionPreview, value))
                return;
            _regionPreview = value;
            Revision++;
        }
    }

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (SetProperty(ref _isVisible, value))
                Revision++;
        }
    }

    /// <summary>Goes up when what the view draws for the layer changes as a whole (region, op, visibility, a new mask).</summary>
    public int Revision
    {
        get => _revision;
        private set
        {
            if (SetProperty(ref _revision, value))
                OnPropertyChanged(nameof(DetailText));
        }
    }

    private int _revision;

    /// <summary>The painted file as last saved, and the mask's version it was saved at.</summary>
    internal string? SavedFile { get; set; }

    internal int SavedVersion { get; set; } = -1;

    /// <summary>
    /// The stored entry of a painting that couldn't be read: kept in the choices file, unchanged, until
    /// the user paints, clears or mirrors this layer, so a damaged file never loses the link to it.
    /// </summary>
    internal Core.TextureSets.CleanupMask? KeptStored { get; set; }

    /// <summary>Tells the view the mask's pixels changed (a stroke, an undo, a mirror).</summary>
    internal void Touched()
    {
        OnPropertyChanged(nameof(HasPaint));
        OnPropertyChanged(nameof(Mask));
        OnPropertyChanged(nameof(DetailText));
    }

    /// <summary>The details pane's line (T7-7): what the layer is made of, and whether the job gets it.</summary>
    public string DetailText
    {
        get
        {
            var what = (HasPaint, _region) switch
            {
                (true, { } r) => $"Painted, {_op} on the {r} region",
                (false, { } r) => _op == MaskOps.Replace ? $"Nothing painted (replaces the {r} region)" : $"The {r} region",
                (true, null) => "Painted",
                _ => "Nothing painted",
            };
            return _isOn ? what : $"{what}; off, not in the clean";
        }
    }

    /// <summary>
    /// What the layer covers at a preview pixel (0 to 255): the painting applied to the generated
    /// region by the op, as the job will get it.
    /// </summary>
    public byte CoverageAt(int i)
    {
        var painted = _mask?.Preview[i] ?? 0;
        if (_regionPreview is not { } region || i >= region.Length)
            return painted;
        return _op switch
        {
            MaskOps.Add => Math.Max(region[i], painted),
            MaskOps.Subtract => (byte)(region[i] * (255 - painted) / 255),
            _ => painted,
        };
    }
}
