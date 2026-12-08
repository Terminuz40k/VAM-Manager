using VarManager.Textures.Imaging;

namespace VarManager.Textures.Fill;

/// <summary>
/// Where a filled texel may take its content from (docs/phase2/SPEC.md 5.3 item 4). A donor must be
/// on the same island as its target, outside every edit and exclusion mask, within the donor radius
/// (or inside the user's donor region, which then replaces the radius), and its tangent frame must be
/// within <see cref="MaxAngleDegrees"/> of the target's. All planes are width × height of the tile.
/// </summary>
public sealed class DonorConstraints
{
    /// <summary>The donor radius when none is given: 10% of the tile width.</summary>
    public const float DefaultRadiusFraction = 0.1f;

    /// <summary>The largest frame angle difference between target and donor, by default.</summary>
    public const float DefaultMaxAngleDegrees = 20f;

    /// <summary>
    /// Island id per texel; −1 is gutter (never filled, never a donor). Null means the whole tile is
    /// one island.
    /// </summary>
    public int[]? Islands { get; init; }

    /// <summary>
    /// Texels above 0.5 never donate: other edit masks and exclusion masks, combined by the
    /// caller. The hole itself never donates either, whether or not it's in here.
    /// </summary>
    public float[]? Exclusion { get; init; }

    /// <summary>
    /// A user-drawn donor region (above 0.5 = inside). When given, donors must be inside it and the
    /// donor radius doesn't apply.
    /// </summary>
    public float[]? DonorRegion { get; init; }

    /// <summary>The donor radius in texels; 0 means <see cref="DefaultRadiusFraction"/> of the tile width.</summary>
    public float DonorRadius { get; init; }

    /// <summary>
    /// The frame map (SPEC 4.2, <c>UvTileMaps.FrameMap()</c>): planes 0–2 are the 3D direction of +U,
    /// planes 3–5 the direction of +V; further planes are ignored. Null skips the angle rule.
    /// </summary>
    public PlanarImage? Frame { get; init; }

    /// <summary>
    /// The largest angle between the target's and the donor's +U directions, and between their +V
    /// directions, in degrees.
    /// </summary>
    public float MaxAngleDegrees { get; init; } = DefaultMaxAngleDegrees;
}

/// <summary>The result of checking a correspondence against the donor rules, for the debug map and tests.</summary>
public sealed class DonorCheck(byte[] states, int targets, int valid, int violations, int unfilled)
{
    public const byte NotTarget = 0, Valid = 1, Violation = 2, Unfilled = 3;

    /// <summary>Per texel: <see cref="NotTarget"/>, <see cref="Valid"/>, <see cref="Violation"/> or <see cref="Unfilled"/>.</summary>
    public byte[] States { get; } = states;

    /// <summary>Texels that should be filled: in the hole and on an island.</summary>
    public int Targets { get; } = targets;

    public int ValidCount { get; } = valid;

    /// <summary>Filled texels whose donor breaks a rule, plus non-targets given a donor. Must be 0.</summary>
    public int Violations { get; } = violations;

    /// <summary>Targets with no donor (their island has no texel that may donate to them).</summary>
    public int UnfilledCount { get; } = unfilled;
}

/// <summary>
/// The donor rules for one tile, resolved: which texels are targets, which may donate, and whether a
/// (target, donor) pair is allowed. The fill engine uses the same rules; <see cref="Check"/> re-checks
/// a finished correspondence texel by texel.
/// </summary>
public sealed class DonorRules
{
    private readonly float[] _hole;
    private readonly DonorConstraints _constraints;

    public DonorRules(int width, int height, float[] hole, DonorConstraints constraints)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentNullException.ThrowIfNull(hole);
        ArgumentNullException.ThrowIfNull(constraints);
        var n = width * height;
        CheckMask(hole, n, "hole");
        CheckLength(constraints.Islands, n, nameof(constraints.Islands));
        CheckMask(constraints.Exclusion, n, nameof(constraints.Exclusion));
        CheckMask(constraints.DonorRegion, n, nameof(constraints.DonorRegion));
        if (!float.IsFinite(constraints.MaxAngleDegrees) || constraints.MaxAngleDegrees is < 0 or > 180)
            throw new ArgumentException($"The largest frame angle difference is 0 to 180 degrees, not {constraints.MaxAngleDegrees}.", nameof(constraints));
        if (!float.IsFinite(constraints.DonorRadius) || constraints.DonorRadius < 0)
            throw new ArgumentException($"The donor radius is 0 (the default) or more texels, not {constraints.DonorRadius}.", nameof(constraints));
        if (constraints.Frame is { } frame)
        {
            if (frame.Width != width || frame.Height != height)
                throw new ArgumentException($"The frame map is {frame.Width}×{frame.Height}; the tile is {width}×{height}.", nameof(constraints));
            if (frame.Channels < 6)
                throw new ArgumentException($"The frame map needs 6 planes (+U and +V directions), not {frame.Channels}.", nameof(constraints));
            for (var c = 0; c < 6; c++)
            {
                if (!AllFinite(frame[c]))
                    throw new ArgumentException($"The frame map's plane {c} holds a value that isn't a finite number.", nameof(constraints));
            }
        }
        Width = width;
        Height = height;
        _hole = hole;
        _constraints = constraints;
        Radius = constraints.DonorRadius > 0 ? constraints.DonorRadius : DonorConstraints.DefaultRadiusFraction * width;
        MaxAngle = constraints.MaxAngleDegrees * MathF.PI / 180f;
        CosMaxAngle = Math.Cos(constraints.MaxAngleDegrees * Math.PI / 180.0);
    }

    public int Width { get; }

    public int Height { get; }

    /// <summary>The donor radius in texels (only used without a donor region).</summary>
    public float Radius { get; }

    public bool HasRegion => _constraints.DonorRegion is not null;

    /// <summary>The frame map, or null when the angle rule is off.</summary>
    public PlanarImage? Frame => _constraints.Frame;

    /// <summary>The largest frame angle difference in radians.</summary>
    public float MaxAngle { get; }

    /// <summary>cos(<see cref="MaxAngle"/>), the bound <see cref="FramesWithin"/> compares against.</summary>
    public double CosMaxAngle { get; }

    public int Island(int index) => _constraints.Islands?[index] ?? 0;

    /// <summary>A texel to fill: in the hole (above 0.5) and on an island.</summary>
    public bool IsTarget(int index) => _hole[index] > 0.5f && Island(index) >= 0;

    /// <summary>A texel that may donate to some target: on an island, outside every mask, inside the donor region if there is one.</summary>
    public bool IsDonorTexel(int index) =>
        Island(index) >= 0
        && _hole[index] <= 0.5f
        && (_constraints.Exclusion is null || _constraints.Exclusion[index] <= 0.5f)
        && (_constraints.DonorRegion is null || _constraints.DonorRegion[index] > 0.5f);

    /// <summary>Whether <paramref name="donor"/> may donate to <paramref name="target"/>: every rule of SPEC 5.3 item 4.</summary>
    public bool IsValid(int target, int donor)
    {
        if (target < 0 || donor < 0 || target >= _hole.Length || donor >= _hole.Length)
            return false;
        if (!IsTarget(target) || !IsDonorTexel(donor) || Island(donor) != Island(target))
            return false;
        if (!HasRegion)
        {
            int dx = donor % Width - target % Width, dy = donor / Width - target / Width;
            if (!WithinRadius(dx, dy, Radius))
                return false;
        }
        if (Frame is not { } f)
            return true;
        return FramesWithin(
            f[0][target], f[1][target], f[2][target], f[3][target], f[4][target], f[5][target],
            f[0][donor], f[1][donor], f[2][donor], f[3][donor], f[4][donor], f[5][donor], CosMaxAngle);
    }

    /// <summary>Checks every target of a correspondence: filled with a valid donor, filled with a bad one, or not filled.</summary>
    public DonorCheck Check(Correspondence correspondence)
    {
        if (correspondence.Width != Width || correspondence.Height != Height)
            throw new ArgumentException("The correspondence is for a different tile size.", nameof(correspondence));
        var states = new byte[Width * Height];
        int targets = 0, valid = 0, violations = 0, unfilled = 0;
        for (var i = 0; i < states.Length; i++)
        {
            var donor = correspondence.Donor[i];
            if (!IsTarget(i))
            {
                // A non-target with a donor is also a violation: only the hole may change.
                if (donor >= 0)
                {
                    states[i] = DonorCheck.Violation;
                    violations++;
                }
                continue;
            }
            targets++;
            if (donor < 0)
            {
                states[i] = DonorCheck.Unfilled;
                unfilled++;
            }
            else if (IsValid(i, donor))
            {
                states[i] = DonorCheck.Valid;
                valid++;
            }
            else
            {
                states[i] = DonorCheck.Violation;
                violations++;
            }
        }
        return new DonorCheck(states, targets, valid, violations, unfilled);
    }

    /// <summary>dx² + dy² ≤ r², in doubles so every caller rounds the same way.</summary>
    public static bool WithinRadius(int dx, int dy, float radius) =>
        (double)dx * dx + (double)dy * dy <= (double)radius * radius;

    /// <summary>
    /// Whether two tangent frames are within the angle whose cosine is <paramref name="cosMax"/>:
    /// the angle between the +U directions and the angle between the +V directions are both at most
    /// that. Vectors need not be unit length; a zero vector matches nothing. Doubles, so every caller
    /// (the engine and <see cref="Check"/>) decides the same way for the same floats.
    /// </summary>
    public static bool FramesWithin(
        float tux, float tuy, float tuz, float tvx, float tvy, float tvz,
        float dux, float duy, float duz, float dvx, float dvy, float dvz, double cosMax) =>
        VectorsWithin(tux, tuy, tuz, dux, duy, duz, cosMax) && VectorsWithin(tvx, tvy, tvz, dvx, dvy, dvz, cosMax);

    private static bool VectorsWithin(double ax, double ay, double az, double bx, double by, double bz, double cosMax)
    {
        var la = ax * ax + ay * ay + az * az;
        var lb = bx * bx + by * by + bz * bz;
        if (la <= 0 || lb <= 0)
            return false;
        return ax * bx + ay * by + az * bz >= cosMax * Math.Sqrt(la * lb);
    }

    internal static bool AllFinite(float[] plane)
    {
        foreach (var v in plane)
        {
            if (!float.IsFinite(v))
                return false;
        }
        return true;
    }

    private static void CheckLength<T>(T[]? plane, int n, string name)
    {
        if (plane is not null && plane.Length != n)
            throw new ArgumentException($"{name} holds {plane.Length} values; the tile needs {n}.", name);
    }

    private static void CheckMask(float[]? plane, int n, string name)
    {
        CheckLength(plane, n, name);
        if (plane is not null && !AllFinite(plane))
            throw new ArgumentException($"{name} holds a value that isn't a finite number.", name);
    }
}
