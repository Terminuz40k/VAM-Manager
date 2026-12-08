using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;

namespace VarManager.Textures.Normals;

/// <summary>
/// A source normal map with its slopes, for editing. <see cref="Encode"/> writes edited slopes
/// back over the source and keeps the source texels wherever nothing changed.
/// <para>
/// Why: an 8-bit normal is not unit length, and its blue channel rarely equals the one a fresh
/// encode would compute, so decode → encode alone moves many texels by one step. Texture hard
/// rule 3 says texels outside an edit are copied bit-identical from the source, so this class
/// remembers the source and the slopes it decoded to, and only re-encodes texels whose slopes
/// differ (or that an edit mask covers).
/// </para>
/// </summary>
public sealed class NormalMap
{
    private readonly PlanarImage _decoded;

    private NormalMap(PlanarImage source, PlanarImage decoded, NormalConvention convention)
    {
        Source = source;
        _decoded = decoded;
        Convention = convention;
    }

    /// <summary>The source map as loaded (3 or 4 planes, 0..1). Not modified.</summary>
    public PlanarImage Source { get; }

    public NormalConvention Convention { get; }

    public int Width => Source.Width;

    public int Height => Source.Height;

    /// <summary>Decodes <paramref name="source"/>; it is kept by reference, so don't change it afterwards.</summary>
    public static NormalMap Decode(PlanarImage source, NormalConvention convention = NormalConvention.OpenGL) =>
        new(source, NormalSlopes.Decode(source, convention), convention);

    /// <summary>A fresh copy of the decoded slopes (p, q) to edit.</summary>
    public PlanarImage Slopes() => _decoded.Clone();

    /// <summary>
    /// Encodes <paramref name="slopes"/> into a new map with the source's channel count. A texel
    /// keeps its source value when its slopes are bit-for-bit the decoded ones, or when
    /// <paramref name="editMask"/> is given and is 0 there; other texels are encoded fresh (unit
    /// length). Alpha is always copied from the source. So decode → encode with no edit returns
    /// the source exactly, and saving it at the source's bit depth gives the same texels.
    /// Edit pipelines must pass <paramref name="editMask"/> (or use <see cref="EncodeEdited"/>):
    /// without it, float drift such as split → recombine (exact only to about 1e-6) makes untouched
    /// texels differ and get re-encoded, which breaks texture rule 3.
    /// </summary>
    /// <summary>Encodes an edit: only texels where <paramref name="editMask"/> is non-zero can change.</summary>
    public PlanarImage EncodeEdited(PlanarImage slopes, float[] editMask) =>
        Encode(slopes, editMask ?? throw new ArgumentNullException(nameof(editMask)));

    public PlanarImage Encode(PlanarImage slopes, float[]? editMask = null)
    {
        NormalSlopes.CheckSlopes(slopes);
        if (slopes.Width != Width || slopes.Height != Height)
            throw new ArgumentException("The slopes differ in size from the source map.", nameof(slopes));
        if (editMask is not null)
            Gaussian.CheckPlane(editMask, Width, Height, nameof(editMask));

        var result = Source.Clone();
        float[] p = slopes[0], q = slopes[1], p0 = _decoded[0], q0 = _decoded[1];
        Parallel.For(0, Height, y =>
        {
            for (int i = y * Width, end = i + Width; i < end; i++)
            {
                var unchanged = (editMask is not null && editMask[i] == 0f) || (p[i] == p0[i] && q[i] == q0[i]);
                if (!unchanged)
                    NormalSlopes.EncodeTexel(slopes, result, i, Convention);
            }
        });
        return result;
    }
}
