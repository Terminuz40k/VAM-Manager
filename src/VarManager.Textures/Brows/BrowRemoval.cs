using VarManager.Textures.Fill;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Normals;

namespace VarManager.Textures.Brows;

/// <summary>Settings of <see cref="BrowRemoval"/> (docs/phase2/SPEC.md 9.2). Texel sizes are at 4096 and scale with the tile (s = width ÷ 4096).</summary>
public sealed record BrowRemovalOptions
{
    public const float DefaultEditDilatePx = 12f;

    public const float MaxEditDilatePx = 128f;

    /// <summary>
    /// How far the brow mask is grown into the edit mask, in px × s (SPEC 9.2: 12). Brow relief in
    /// normal maps usually reaches past the painted brow.
    /// </summary>
    public float EditDilatePx { get; init; } = DefaultEditDilatePx;

    /// <summary>
    /// Also remove the brow from the diffuse (and the specular and gloss maps, if given), base policy
    /// replace (SPEC 9.2: off by default; for looks that use eyebrow hair items or a decal).
    /// </summary>
    public bool RemoveDiffuse { get; init; }

    /// <summary>
    /// The normal map's base policy. SPEC 9.2 asks for <see cref="BasePolicy.Keep"/> (the brow ridge
    /// stays, only the strand detail is replaced); replace is there for comparison only.
    /// </summary>
    public BasePolicy NormalPolicy { get; init; } = BasePolicy.Keep;

    /// <summary>The fill's settings (feather, σ_shape, PatchMatch and its seed, base correction).</summary>
    public MultiMapFillOptions Fill { get; init; } = new();

    public void Validate()
    {
        if (!float.IsFinite(EditDilatePx) || EditDilatePx < 0 || EditDilatePx > MaxEditDilatePx)
            throw new ArgumentException($"The edit mask growth is 0 to {MaxEditDilatePx} px × s, not {EditDilatePx}.", nameof(EditDilatePx));
        if (!Enum.IsDefined(NormalPolicy))
            throw new ArgumentOutOfRangeException(nameof(NormalPolicy));
        ArgumentNullException.ThrowIfNull(Fill);
        Fill.Validate();
    }
}

/// <summary>A face tile's maps for <see cref="BrowRemoval"/>: the normal map, and the maps the diffuse option edits.</summary>
public sealed class BrowRemovalMaps
{
    /// <summary>The face normal map (3 or 4 planes, 0..1). Required.</summary>
    public required PlanarImage Normal { get; init; }

    public NormalConvention Convention { get; init; } = NormalDefaults.VaM;

    /// <summary>The face diffuse (sRGB, 0..1). Edited only with <see cref="BrowRemovalOptions.RemoveDiffuse"/>.</summary>
    public PlanarImage? Diffuse { get; init; }

    /// <summary>Edited with the diffuse, if given.</summary>
    public PlanarImage? Specular { get; init; }

    /// <summary>Edited with the diffuse, if given.</summary>
    public PlanarImage? Gloss { get; init; }
}

/// <summary>What <see cref="BrowRemoval.Remove"/> produced.</summary>
public sealed class BrowRemovalResult
{
    internal BrowRemovalResult(PlanarImage normal, PlanarImage? diffuse, PlanarImage? specular, PlanarImage? gloss, float[] editMask, int editTexels,
        float editDilate, MultiMapFillResult fill)
    {
        Normal = normal;
        Diffuse = diffuse;
        Specular = specular;
        Gloss = gloss;
        EditMask = editMask;
        EditTexels = editTexels;
        EditDilate = editDilate;
        Fill = fill;
    }

    /// <summary>The normal map without brow strands, the source's channel count. Texels outside <see cref="MultiMapFillResult.Footprint"/> are bit-identical to the source.</summary>
    public PlanarImage Normal { get; }

    /// <summary>The diffuse without the brow; null unless the diffuse option was on.</summary>
    public PlanarImage? Diffuse { get; }

    public PlanarImage? Specular { get; }

    public PlanarImage? Gloss { get; }

    /// <summary>The edit mask (1 = edited): the brow mask grown by <see cref="EditDilate"/> texels, on the brows' islands.</summary>
    public float[] EditMask { get; }

    public int EditTexels { get; }

    /// <summary>The growth used, in texels.</summary>
    public float EditDilate { get; }

    /// <summary>The fill's own result: correspondence, donor check, footprint, base shift.</summary>
    public MultiMapFillResult Fill { get; }
}

/// <summary>
/// Brow removal on a face tile (docs/phase2/SPEC.md 9.2): the brow mask, grown by 12 px × s, is
/// filled with <see cref="MultiMapFill"/>. The normal map keeps its base layer (policy keep), so
/// the brow ridge stays and only the strand relief is replaced by the skin detail of donors outside
/// the mask (forehead and brow bone, by the caller's donor constraints). With the diffuse option the
/// diffuse (and specular and gloss) are filled with the same correspondence, policy replace.
/// </summary>
/// <remarks>Deterministic: same maps, mask, constraints and seed, same result.</remarks>
public static class BrowRemoval
{
    /// <summary>
    /// The edit mask: <paramref name="browMask"/> (above 0.5) grown by <paramref name="radius"/>
    /// texels, kept on the islands that hold a brow texel (never the gutter, never another island).
    /// </summary>
    public static float[] EditMask(float[] browMask, int width, int height, int[]? islands, float radius)
    {
        ArgumentNullException.ThrowIfNull(browMask);
        var n = width * height;
        if (browMask.Length != n)
            throw new ArgumentException($"The brow mask holds {browMask.Length} values; {width}×{height} needs {n}.", nameof(browMask));
        if (islands is not null && islands.Length != n)
            throw new ArgumentException($"Islands holds {islands.Length} values; {width}×{height} needs {n}.", nameof(islands));
        var hole = new float[n];
        var browIslands = new HashSet<int>();
        for (var i = 0; i < n; i++)
        {
            if (!(browMask[i] > 0.5f) || (islands is not null && islands[i] < 0))
                continue;
            hole[i] = 1f;
            if (islands is not null)
                browIslands.Add(islands[i]);
        }
        var grown = radius >= 0.5f ? Morphology.Dilate(hole, width, height, radius) : hole;
        var edit = new float[n];
        for (var i = 0; i < n; i++)
        {
            if (grown[i] > 0.5f && (islands is null || (islands[i] >= 0 && browIslands.Contains(islands[i]))))
                edit[i] = 1f;
        }
        return edit;
    }

    /// <param name="maps">The face tile's maps, all the same size.</param>
    /// <param name="browMask">Both brows' masks over the tile (above 0.5 = brow), for example from <see cref="BrowDetector"/>.</param>
    /// <param name="constraints">Donor rules: islands, frame map and the texels that must never donate (eye surroundings, stray brow hair).</param>
    public static BrowRemovalResult Remove(BrowRemovalMaps maps, float[] browMask, DonorConstraints? constraints = null, BrowRemovalOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(maps);
        ArgumentNullException.ThrowIfNull(maps.Normal);
        ArgumentNullException.ThrowIfNull(browMask);
        options ??= new BrowRemovalOptions();
        options.Validate();
        constraints ??= new DonorConstraints();
        int w = maps.Normal.Width, h = maps.Normal.Height;
        if (options.RemoveDiffuse && maps.Diffuse is null)
            throw new ArgumentException("Removing the brow from the diffuse needs the diffuse.", nameof(maps));
        if (!options.RemoveDiffuse && (maps.Specular is not null || maps.Gloss is not null))
            throw new ArgumentException("The specular and gloss maps are edited with the diffuse; turn the diffuse option on, or leave them out.", nameof(maps));

        var radius = options.EditDilatePx * w / (float)BrowDetectionOptions.ReferenceResolution;
        var edit = EditMask(browMask, w, h, constraints.Islands, radius);
        var editTexels = edit.Count(v => v > 0);
        if (editTexels == 0)
            throw new ArgumentException("The brow mask covers no island texel; there is no brow to remove.", nameof(browMask));

        var fillMaps = new List<FillMap> { new(FillMapKind.Normal, maps.Normal, options.NormalPolicy, maps.Convention) };
        if (options.RemoveDiffuse)
        {
            fillMaps.Add(new FillMap(FillMapKind.Diffuse, maps.Diffuse!, BasePolicy.Replace));
            if (maps.Specular is not null)
                fillMaps.Add(new FillMap(FillMapKind.Specular, maps.Specular, BasePolicy.Replace));
            if (maps.Gloss is not null)
                fillMaps.Add(new FillMap(FillMapKind.Gloss, maps.Gloss, BasePolicy.Replace));
        }
        var fill = MultiMapFill.Fill(fillMaps, edit, constraints, options.Fill);
        PlanarImage? Edited(FillMapKind kind)
        {
            var k = fillMaps.FindIndex(m => m.Kind == kind);
            return k < 0 ? null : fill.Images[k];
        }
        return new BrowRemovalResult(fill.Images[0], Edited(FillMapKind.Diffuse), Edited(FillMapKind.Specular), Edited(FillMapKind.Gloss),
            edit, editTexels, radius, fill);
    }
}
