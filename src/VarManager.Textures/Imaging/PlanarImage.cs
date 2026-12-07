namespace VarManager.Textures.Imaging;

/// <summary>
/// An image as one float32 plane per channel, row-major, values nominally 0..1 (8-bit value / 255,
/// 16-bit value / 65535). Every Phase 2 algorithm works on these planes; WPF bitmap types only
/// appear at load and save (<see cref="ImageIO"/>). Channel order is R, G, B(, A) for colour and a
/// single plane for grey; algorithms that work in other spaces (Lab, slope space) reuse the type
/// with their own channel meaning.
/// </summary>
public sealed class PlanarImage
{
    public PlanarImage(int width, int height, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        Width = width;
        Height = height;
        Planes = new float[channels][];
        for (var c = 0; c < channels; c++)
            Planes[c] = new float[checked(width * height)];
    }

    private PlanarImage(int width, int height, float[][] planes)
    {
        Width = width;
        Height = height;
        Planes = planes;
    }

    public int Width { get; }

    public int Height { get; }

    public float[][] Planes { get; }

    public int Channels => Planes.Length;

    public int PixelCount => Width * Height;

    public float[] this[int channel] => Planes[channel];

    /// <summary>Wraps existing planes; each must hold width × height values.</summary>
    public static PlanarImage FromPlanes(int width, int height, params float[][] planes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (planes.Length == 0)
            throw new ArgumentException("At least one plane is needed.", nameof(planes));
        foreach (var plane in planes)
        {
            if (plane.Length != width * height)
                throw new ArgumentException($"A plane holds {plane.Length} values; {width}×{height} needs {width * height}.", nameof(planes));
        }
        return new PlanarImage(width, height, planes);
    }

    public float Get(int channel, int x, int y) => Planes[channel][y * Width + x];

    public void Set(int channel, int x, int y, float value) => Planes[channel][y * Width + x] = value;

    public PlanarImage Clone() =>
        new(Width, Height, Planes.Select(p => (float[])p.Clone()).ToArray());

    /// <summary>A new image with the same size and channel count, all zero.</summary>
    public PlanarImage CreateLike(int? channels = null) => new(Width, Height, channels ?? Channels);

    public bool SameSize(PlanarImage other) => Width == other.Width && Height == other.Height;
}
