namespace VarManager.Textures.Cleanup;

/// <summary>
/// T7-7: how clearly a detected blemish stands out, so the clean job can keep only the clear ones
/// (<c>sensitivity</c>). The detectors (SPEC 8.2, 8.3) find everything past their thresholds; on a
/// real 4096 torso that is hundreds of spots, nearly all skin grain, pores and freckles just past the
/// threshold. A spot's strength ranks it:
/// <list type="bullet">
/// <item><b>contrast</b>: the detector's score (ΔL / <c>deltaL</c> or Δa / <c>deltaA</c>, the larger;
/// a normal-map bump's response / <c>normalThreshold</c>), 1 at the detection threshold;</item>
/// <item><b>unlike the skin round it</b>: the diffuse contrast against the ring's own spread
/// (ΔL / ring spread), divided by <see cref="DistinctRef"/>, square-rooted; grain varies by as much as
/// it stands out;</item>
/// <item><b>size</b>: spots under <see cref="PoreAreaPx"/> px² × s² (pore-sized) count less,
/// √(area / that);</item>
/// <item><b>crowding</b>: 1 / √(1 + n / <see cref="CrowdCount"/>), n the other spots found within
/// <see cref="CrowdRadiusPx"/> px × s; a spot in a freckle field is skin texture;</item>
/// <item>found on both maps: × <see cref="BothBoost"/>.</item>
/// </list>
/// The strength is about 1 at the detection threshold on smooth skin; a clear mole is 3 to 5. A spot
/// is kept when its strength reaches <see cref="Cutoff"/>(sensitivity) = <see cref="MaxCutoff"/>^(1 − sensitivity):
/// 4 at 0, 2 at 0.5, every spot found at 1. Pure arithmetic over the candidates: deterministic.
/// </summary>
public static class SpotStrength
{
    /// <summary>The contrast-to-ring-spread ratio that counts as "as unlike the skin as the texture gate asks" (SPEC 8.2's <c>minRingContrast</c> default).</summary>
    public const float DistinctRef = 3f;

    /// <summary>The area below which a spot counts as pore-sized, px² at 4096.</summary>
    public const float PoreAreaPx = 16f;

    /// <summary>The radius in which other spots are counted for crowding, px at 4096.</summary>
    public const float CrowdRadiusPx = 128f;

    /// <summary>How many neighbours halve a spot's strength (with the square root: 3 × this many).</summary>
    public const float CrowdCount = 4f;

    /// <summary>A spot found on the diffuse and the normal map both is that much more likely a real mole.</summary>
    public const float BothBoost = 1.25f;

    /// <summary>The strength a spot needs at sensitivity 0.</summary>
    public const float MaxCutoff = 4f;

    /// <summary>The Cleanup tab's default (T7-7): clear blemishes only.</summary>
    public const float DefaultSensitivity = 0.3f;

    /// <summary>The strength a spot needs at <paramref name="sensitivity"/> (0 to 1); 0 at 1 (every spot found).</summary>
    public static float Cutoff(float sensitivity) => sensitivity >= 1f ? 0f : MathF.Pow(MaxCutoff, 1f - Math.Clamp(sensitivity, 0f, 1f));

    /// <summary>A diffuse candidate's base strength: contrast × √(how unlike the ring it is).</summary>
    public static float Diffuse(BlemishCandidate c, BlemishOptions options)
    {
        var dl = Math.Max(0f, c.DeltaL);
        var da = Math.Max(0f, c.DeltaA);
        var contrast = Math.Max(dl / options.DeltaL, da / options.DeltaA);
        var distinct = Math.Max(dl / Math.Max(c.RingSpreadL, 0.25f), da / Math.Max(c.RingSpreadA, 0.25f)) / DistinctRef;
        return contrast * MathF.Sqrt(Math.Max(distinct, 0f));
    }

    /// <summary>A normal-map candidate's base strength: its response in units of the threshold (its score).</summary>
    public static float Normal(NormalBlemishCandidate c) => Math.Max(0f, c.Score);

    /// <summary>
    /// The strengths of spots with these base strengths, areas and centres on a tile <paramref name="resolution"/>
    /// px wide: the base × size × crowding (every spot counts as a neighbour, whatever its strength).
    /// </summary>
    public static float[] Rank(IReadOnlyList<float> baseStrength, IReadOnlyList<int> areaPx, IReadOnlyList<(float X, float Y)> centres, int resolution)
    {
        var n = baseStrength.Count;
        if (areaPx.Count != n || centres.Count != n)
            throw new ArgumentException("one area and one centre per spot");
        var s = resolution / (float)BlemishOptions.ReferenceResolution;
        var pore = PoreAreaPx * s * s;
        var radius = CrowdRadiusPx * s;
        var r2 = radius * radius;
        // A grid of cells one radius wide, so counting neighbours stays linear on a busy tile.
        var cells = new Dictionary<(int, int), List<int>>();
        for (var i = 0; i < n; i++)
        {
            var key = ((int)MathF.Floor(centres[i].X / radius), (int)MathF.Floor(centres[i].Y / radius));
            if (!cells.TryGetValue(key, out var list))
                cells[key] = list = [];
            list.Add(i);
        }
        var result = new float[n];
        for (var i = 0; i < n; i++)
        {
            var (x, y) = centres[i];
            int cx = (int)MathF.Floor(x / radius), cy = (int)MathF.Floor(y / radius);
            var neighbours = 0;
            for (var gy = cy - 1; gy <= cy + 1; gy++)
            {
                for (var gx = cx - 1; gx <= cx + 1; gx++)
                {
                    if (!cells.TryGetValue((gx, gy), out var list))
                        continue;
                    foreach (var k in list)
                    {
                        if (k == i)
                            continue;
                        var dx = centres[k].X - x;
                        var dy = centres[k].Y - y;
                        if (dx * dx + dy * dy <= r2)
                            neighbours++;
                    }
                }
            }
            var size = Math.Min(1f, MathF.Sqrt(Math.Max(areaPx[i], 0) / pore));
            var crowd = 1f / MathF.Sqrt(1f + neighbours / CrowdCount);
            result[i] = baseStrength[i] * size * crowd;
        }
        return result;
    }
}
