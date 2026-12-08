using VarManager.Textures.Imaging;

namespace VarManager.Textures.Fill;

/// <summary>
/// The fill engine's result: for every filled texel, the texel its content comes from (SPEC 5.3
/// item 5). One correspondence is computed on the stacked guide and then applied to every map of the
/// tile, so diffuse, normal, specular and gloss stay consistent. Texels that aren't filled have no
/// donor (−1) and are copied unchanged.
/// </summary>
public sealed class Correspondence
{
    public Correspondence(int width, int height, int[] donor)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (donor.Length != width * height)
            throw new ArgumentException($"The donor field holds {donor.Length} values; {width}×{height} needs {width * height}.", nameof(donor));
        Width = width;
        Height = height;
        Donor = donor;
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Per texel: the index (y·width + x) of its donor texel, or −1 when the texel isn't filled.</summary>
    public int[] Donor { get; }

    /// <summary>A correspondence that fills nothing.</summary>
    public static Correspondence Empty(int width, int height) => new(width, height, Enumerable.Repeat(-1, width * height).ToArray());

    public bool IsFilled(int index) => Donor[index] >= 0;

    public int FilledCount => Donor.Count(d => d >= 0);

    /// <summary>The donor offset of a filled texel (donor − target), or (0, 0) for one that isn't filled.</summary>
    public (int Dx, int Dy) Offset(int index)
    {
        var d = Donor[index];
        return d < 0 ? (0, 0) : (d % Width - index % Width, d / Width - index / Width);
    }

    /// <summary>
    /// A copy of <paramref name="plane"/> with every filled texel replaced by its donor's value. Other
    /// texels are copied bit-identical. Donors are never filled texels, so the order doesn't matter.
    /// </summary>
    public float[] Apply(float[] plane)
    {
        if (plane.Length != Donor.Length)
            throw new ArgumentException($"The plane holds {plane.Length} values; {Width}×{Height} needs {Donor.Length}.", nameof(plane));
        var result = (float[])plane.Clone();
        for (var i = 0; i < result.Length; i++)
        {
            var d = Donor[i];
            if (d >= 0)
                result[i] = plane[d];
        }
        return result;
    }

    /// <summary><see cref="Apply(float[])"/> on every channel.</summary>
    public PlanarImage Apply(PlanarImage image)
    {
        if (image.Width != Width || image.Height != Height)
            throw new ArgumentException("The image is a different size from the correspondence.", nameof(image));
        return PlanarImage.FromPlanes(Width, Height, image.Planes.Select(Apply).ToArray());
    }
}
