using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Brows;

/// <summary>
/// The brow hair direction field (docs/phase2/SPEC.md 9.3) over a rectangle of the face tile that
/// holds both brows and the reach around them. Directions are unit vectors in texel coordinates
/// (x right, y down, row 0 at the top), pointing from a hair's root toward its tip. Texels outside
/// the reach of a brow, and gutter texels, are undefined: owner 0 and direction (0, 0).
/// </summary>
public sealed class BrowFlowField
{
    internal BrowFlowField(int resolution, int x, int y, int width, int height)
    {
        Resolution = resolution;
        X = x;
        Y = y;
        Width = width;
        Height = height;
        var count = width * height;
        Owner = new sbyte[count];
        DirectionX = new float[count];
        DirectionY = new float[count];
        TemplateX = new float[count];
        TemplateY = new float[count];
        MeasuredX = new float[count];
        MeasuredY = new float[count];
        Coherence = new float[count];
        Contrast = new float[count];
        Weight = new float[count];
    }

    /// <summary>The tile's resolution.</summary>
    public int Resolution { get; }

    /// <summary>The field's rectangle in the tile (texels); every plane is <see cref="Width"/> × <see cref="Height"/>.</summary>
    public int X { get; }

    public int Y { get; }

    public int Width { get; }

    public int Height { get; }

    /// <summary>Per texel: +1 in the reach of the left brow, −1 of the right one, 0 undefined.</summary>
    public sbyte[] Owner { get; }

    /// <summary>The flow θ: the template turned toward the measured direction by <see cref="Weight"/>.</summary>
    public float[] DirectionX { get; }

    public float[] DirectionY { get; }

    /// <summary>The parametric template direction (herringbone).</summary>
    public float[] TemplateX { get; }

    public float[] TemplateY { get; }

    /// <summary>The measured strand direction (structure tensor), with the sign that agrees with the template.</summary>
    public float[] MeasuredX { get; }

    public float[] MeasuredY { get; }

    /// <summary>Structure tensor coherence c, 0 .. 1.</summary>
    public float[] Coherence { get; }

    /// <summary>Strand contrast relative to the surrounding skin: the RMS gradient of the high-passed L over the skin's median (1 = as busy as the skin).</summary>
    public float[] Contrast { get; }

    /// <summary>The blend weight w of the measured direction, 0 .. 1 (0 = template only).</summary>
    public float[] Weight { get; }

    private float _skinLeft, _skinRight;

    /// <summary>The median strand contrast of the skin around the brow on side +1 (left) or −1 (right), raw (CIELAB L per texel), at least the floor; 0 when not measured.</summary>
    public float SkinContrast(int side) => side > 0 ? _skinLeft : _skinRight;

    internal void SetSkinContrast(int side, float value)
    {
        if (side > 0)
            _skinLeft = value;
        else
            _skinRight = value;
    }

    /// <summary>True when the field covers no texels (no brow found).</summary>
    public bool IsEmpty => Width == 0 || Height == 0;

    /// <summary>The plane index of tile texel (x, y), or −1 outside the rectangle.</summary>
    public int IndexOf(int x, int y)
    {
        x -= X;
        y -= Y;
        return x < 0 || y < 0 || x >= Width || y >= Height ? -1 : y * Width + x;
    }

    /// <summary>
    /// The flow direction at tile coordinates (x, y), bilinear over the defined neighbouring texels
    /// and renormalized (texel (x, y) is at (x, y)). False where no neighbour is defined.
    /// </summary>
    public bool TryGetDirection(float x, float y, out float dx, out float dy)
    {
        dx = dy = 0;
        if (!float.IsFinite(x) || !float.IsFinite(y))
            return false;
        var fx = x - X;
        var fy = y - Y;
        int x0 = (int)MathF.Floor(fx), y0 = (int)MathF.Floor(fy);
        float ax = fx - x0, ay = fy - y0;
        float sx = 0, sy = 0, sw = 0;
        for (var k = 0; k < 4; k++)
        {
            int cx = x0 + (k & 1), cy = y0 + (k >> 1);
            if (cx < 0 || cy < 0 || cx >= Width || cy >= Height)
                continue;
            var i = cy * Width + cx;
            if (Owner[i] == 0)
                continue;
            var w = ((k & 1) == 1 ? ax : 1 - ax) * ((k >> 1) == 1 ? ay : 1 - ay);
            sx += w * DirectionX[i];
            sy += w * DirectionY[i];
            sw += w;
        }
        var length = MathF.Sqrt(sx * sx + sy * sy);
        if (sw <= 0 || length < 1e-6f)
            return false;
        dx = sx / length;
        dy = sy / length;
        return true;
    }
}

/// <summary>
/// The brow flow field (docs/phase2/SPEC.md 9.3): a parametric herringbone template built on each
/// brow's spine, overridden by the strand direction measured on the diffuse where the painted
/// strands are clear.
/// <list type="bullet">
/// <item><b>Frame:</b> the spine's tangent (head to tail) and its "up" normal (up on the body,
/// worked out in 3D through the frame map by T4-1), so the template is right on mirrored layouts.</item>
/// <item><b>Template:</b> angle from the tangent as a function of t and of the side of the spine:
/// head nearly straight up, body converging on the spine from below (+) and above (−), tail along
/// the spine and slightly down; smooth between zones (<see cref="TemplateAngle"/>).</item>
/// <item><b>Measured:</b> structure tensor of the high-passed CIELAB L, coherence c; the line's
/// sign is the one that agrees with the template.</item>
/// <item><b>Blend:</b> turn the template toward the measured line by
/// w = clamp((c − 0.3)/0.4, 0, 1) · (strand contrast over the skin's, gated) · fidelity, faded to 0
/// just outside the brow mask and as the measured line nears perpendicular to the template.</item>
/// </list>
/// Pure and deterministic: every texel depends only on the inputs.
/// </summary>
public static class BrowFlow
{
    /// <param name="diffuse">The face tile diffuse, sRGB, at the UV maps' resolution (3+ channels; 1 or 2 is read as grey).</param>
    /// <param name="maps">The face tile's UV maps (island texels; gutter texels are undefined).</param>
    /// <param name="detection">Brow detection on the same diffuse (masks, spines, texel size).</param>
    public static BrowFlowField Compute(PlanarImage diffuse, UvTileMaps maps, BrowDetection detection, BrowFlowOptions? options = null)
    {
        options ??= BrowFlowOptions.Default;
        options.Validate();
        var n = maps.Resolution;
        if (diffuse.Width != n || diffuse.Height != n)
            throw new ArgumentException($"The diffuse is {diffuse.Width}x{diffuse.Height}; the UV maps are {n}x{n}.", nameof(diffuse));
        if (detection.Resolution != n)
            throw new ArgumentException($"The brow detection is at {detection.Resolution} px; the UV maps are {n} px.", nameof(detection));

        var scale = n / (float)BrowDetectionOptions.ReferenceResolution;
        var texelMm = detection.TexelMm > 0 && float.IsFinite(detection.TexelMm) ? detection.TexelMm : 1f;
        var reachPx = options.ReachMm / texelMm;
        var featherPx = options.MeasuredFeatherPx * scale;
        var spineBlendPx = options.SpineBlendMm / texelMm;
        var detailSigma = options.DetailSigmaPx * scale;
        var gradientSigma = options.GradientSigmaPx * scale;
        var integrationSigma = Math.Max(0.5f, options.IntegrationSigmaPx * scale);

        // The rectangle: every found brow's mask plus the reach.
        var brows = detection.Brows.Where(b => b.Found).ToArray();
        int x0 = n, y0 = n, x1 = -1, y1 = -1;
        var pad = (int)MathF.Ceiling(reachPx) + 1;
        foreach (var brow in brows)
        {
            if (!Bounds(brow.Mask, n, out var bx0, out var by0, out var bx1, out var by1))
                continue;
            x0 = Math.Min(x0, bx0 - pad);
            y0 = Math.Min(y0, by0 - pad);
            x1 = Math.Max(x1, bx1 + pad);
            y1 = Math.Max(y1, by1 + pad);
        }
        if (x1 < 0)
            return new BrowFlowField(n, 0, 0, 0, 0);
        x0 = Math.Max(0, x0);
        y0 = Math.Max(0, y0);
        x1 = Math.Min(n - 1, x1);
        y1 = Math.Min(n - 1, y1);
        var field = new BrowFlowField(n, x0, y0, x1 - x0 + 1, y1 - y0 + 1);
        int w = field.Width, h = field.Height;

        // The measurement runs on a crop padded by the filters' reach, so the rectangle's border
        // sees the same neighbourhood as its middle.
        var reach = (int)MathF.Ceiling(Gaussian.RadiusPerSigma * (detailSigma + gradientSigma + integrationSigma)) + 2;
        int px0 = Math.Max(0, x0 - reach), py0 = Math.Max(0, y0 - reach);
        int px1 = Math.Min(n - 1, x1 + reach), py1 = Math.Min(n - 1, y1 + reach);
        int pw = px1 - px0 + 1, ph = py1 - py0 + 1;
        var tensor = Measure(diffuse, maps, px0, py0, pw, ph, detailSigma, gradientSigma, integrationSigma);

        // Distance (texels) to each brow's mask over the rectangle.
        var distances = brows.Select(brow =>
        {
            var crop = new bool[w * h];
            for (var row = 0; row < h; row++)
            {
                for (var col = 0; col < w; col++)
                    crop[row * w + col] = brow.Mask[(y0 + row) * n + x0 + col] > 0.5f;
            }
            return DistanceTransform.Compute(crop, w, h).Distance;
        }).ToArray();

        // Pass 1: owner, template, measured line, coherence and raw strand contrast per texel.
        var distance = new float[w * h];
        Parallel.For(0, h, row =>
        {
            for (var col = 0; col < w; col++)
            {
                var i = row * w + col;
                int tx = x0 + col, ty = y0 + row;
                if (maps.Triangle[ty * n + tx] < 0)
                    continue;
                var owner = -1;
                var best = float.MaxValue;
                for (var b = 0; b < brows.Length; b++)
                {
                    if (distances[b][i] <= reachPx && distances[b][i] < best)
                    {
                        best = distances[b][i];
                        owner = b;
                    }
                }
                if (owner < 0)
                    continue;
                var brow = brows[owner];
                var spine = brow.Spine!;
                var (t, along) = spine.Project(tx, ty);
                var (tanX, tanY, upX, upY) = spine.FrameAt(t);
                var angle = TemplateAngle(options, t, along, spineBlendPx) * (MathF.PI / 180f);
                float cos = MathF.Cos(angle), sin = MathF.Sin(angle);
                var templateX = cos * tanX + sin * upX;
                var templateY = cos * tanY + sin * upY;
                Normalize(ref templateX, ref templateY);

                var j = (ty - py0) * pw + tx - px0;
                var theta = tensor.Orientation[j];
                float mx = MathF.Cos(theta), my = MathF.Sin(theta);
                if (mx * templateX + my * templateY < 0)
                {
                    mx = -mx;
                    my = -my;
                }
                distance[i] = best;
                field.Owner[i] = (sbyte)brow.Side;
                field.TemplateX[i] = templateX;
                field.TemplateY[i] = templateY;
                field.MeasuredX[i] = mx;
                field.MeasuredY[i] = my;
                field.Coherence[i] = tensor.Coherence[j];
                field.Contrast[i] = MathF.Sqrt(Math.Max(0f, tensor.Energy[j]));
            }
        });

        // The skin's own texture contrast per brow: the median over the skin ring between the
        // measured feather and the reach. Strand contrast is judged relative to it, so an upscaled,
        // pale or dark-on-dark skin is judged the same as a crisp one.
        var skinFrom = Math.Max(2 * featherPx, 0.5f * reachPx);
        foreach (var brow in brows)
        {
            var ring = new List<float>();
            for (var i = 0; i < distance.Length; i++)
            {
                if (field.Owner[i] == brow.Side && distance[i] > skinFrom)
                    ring.Add(field.Contrast[i]);
            }
            ring.Sort();
            var median = ring.Count > 0 ? ring[ring.Count / 2] : 0f;
            field.SetSkinContrast(brow.Side, Math.Max(median, options.SkinContrastFloor / scale));
        }

        // Pass 2: relative contrast, the blend weight and the flow.
        Parallel.For(0, h, row =>
        {
            for (var col = 0; col < w; col++)
            {
                var i = row * w + col;
                if (field.Owner[i] == 0)
                    continue;
                var skin = field.SkinContrast(field.Owner[i]);
                var contrast = skin > 1e-6f ? field.Contrast[i] / skin : 0f;
                field.Contrast[i] = contrast;
                float templateX = field.TemplateX[i], templateY = field.TemplateY[i], mx = field.MeasuredX[i], my = field.MeasuredY[i];
                var best = distance[i];
                var near = best <= 0 ? 1f : featherPx > 0 ? Math.Max(0f, 1f - best / featherPx) : 0f;

                // slerp(template, measured, w): turn the template by w times the angle between them.
                // Near 90 degrees the measured line's sign is a coin toss, so w fades out there.
                var delta = MathF.Atan2(templateX * my - templateY * mx, templateX * mx + templateY * my);
                var weight = MeasuredWeight(options, field.Coherence[i], contrast) * near * PerpendicularFade(options, delta);
                var turn = weight * delta;
                float c = MathF.Cos(turn), s = MathF.Sin(turn);
                var dx = c * templateX - s * templateY;
                var dy = s * templateX + c * templateY;
                Normalize(ref dx, ref dy);
                field.Weight[i] = weight;
                field.DirectionX[i] = dx;
                field.DirectionY[i] = dy;
            }
        });
        return field;
    }

    /// <summary>
    /// w before the mask and perpendicular fades: clamp((c − coherenceLow)/coherenceRange, 0, 1) ·
    /// clamp((contrast − contrastLow)/contrastRange, 0, 1) · fidelity, with contrast relative to the
    /// surrounding skin's (1 = as busy as the skin). The contrast factor keeps faint streaks (a soft,
    /// airbrushed brow) on the template: coherence alone doesn't see how faint a pattern is.
    /// </summary>
    public static float MeasuredWeight(BrowFlowOptions options, float coherence, float contrast)
    {
        if (!float.IsFinite(coherence) || !float.IsFinite(contrast))
            return 0f;
        var strands = options.ContrastLow <= 0 && options.ContrastRange <= 0
            ? 1f
            : Math.Clamp((contrast - options.ContrastLow) / Math.Max(options.ContrastRange, 1e-6f), 0f, 1f);
        return Math.Clamp((coherence - options.CoherenceLow) / options.CoherenceRange, 0f, 1f) * strands * options.Fidelity;
    }

    /// <summary>
    /// 1 while the measured line is within 90° − <see cref="BrowFlowOptions.PerpendicularFade"/> of
    /// the template, falling linearly in cos δ to 0 at 90°, where the sign chosen to agree with the
    /// template flips between neighbouring texels.
    /// </summary>
    public static float PerpendicularFade(BrowFlowOptions options, float delta)
    {
        if (options.PerpendicularFade <= 0)
            return 1f;
        var limit = MathF.Sin(options.PerpendicularFade * MathF.PI / 180f);
        return Math.Clamp(MathF.Abs(MathF.Cos(delta)) / limit, 0f, 1f);
    }
    /// <summary>
    /// The template angle in degrees from the spine tangent, positive toward the up side, at
    /// <paramref name="t"/> along the spine and <paramref name="distance"/> texels from it (positive
    /// above). Zones hand over smoothly across <see cref="BrowFlowOptions.ZoneBlend"/>; the body's
    /// below and above angles across ±<paramref name="spineBlend"/> texels.
    /// </summary>
    public static float TemplateAngle(BrowFlowOptions options, float t, float distance, float spineBlend)
    {
        t = Math.Clamp(float.IsFinite(t) ? t : 0f, 0f, 1f);
        var head = Lerp(options.HeadAngleMedial, options.HeadAngleEnd, options.HeadEnd > 0 ? Math.Clamp(t / options.HeadEnd, 0f, 1f) : 1f);
        var tail = Lerp(options.TailAngleStart, options.TailAngleEnd,
            options.TailStart < 1 ? Math.Clamp((t - options.TailStart) / (1 - options.TailStart), 0f, 1f) : 0f);
        var above = spineBlend > 0 ? SmoothStep(-spineBlend, spineBlend, distance) : distance >= 0 ? 1f : 0f;
        var body = Lerp(options.BodyAngleBelow, options.BodyAngleAbove, above);

        var half = options.ZoneBlend / 2;
        var wHead = options.HeadEnd <= 0 ? 0f : 1f - SmoothStep(options.HeadEnd - half, options.HeadEnd + half, t);
        var wTail = options.TailStart >= 1 ? 0f : SmoothStep(options.TailStart - half, options.TailStart + half, t);
        var wBody = Math.Max(0f, 1f - wHead - wTail);
        var sum = wHead + wTail + wBody;
        return (wHead * head + wTail * tail + wBody * body) / sum;
    }

    /// <summary>The structure tensor of the high-passed L over a crop of the tile (island texels only).</summary>
    private static StructureTensorField Measure(PlanarImage diffuse, UvTileMaps maps, int x0, int y0, int w, int h,
        float detailSigma, float gradientSigma, float integrationSigma)
    {
        var n = maps.Resolution;
        var light = new float[w * h];
        var island = new float[w * h];
        var grey = diffuse.Channels < 3;
        Parallel.For(0, h, row =>
        {
            for (var col = 0; col < w; col++)
            {
                int i = row * w + col, j = (y0 + row) * n + x0 + col;
                island[i] = maps.Triangle[j] >= 0 ? 1f : 0f;
                light[i] = grey
                    ? BrowDetector.Lightness(diffuse[0][j], diffuse[0][j], diffuse[0][j])
                    : BrowDetector.Lightness(diffuse[0][j], diffuse[1][j], diffuse[2][j]);
            }
        });
        if (detailSigma > 0)
        {
            var low = MaskedGaussian.Blur(light, island, w, h, detailSigma);
            for (var i = 0; i < light.Length; i++)
                light[i] = island[i] > 0 ? light[i] - low[i] : 0f;
        }
        return StructureTensor.Compute(light, w, h, gradientSigma, integrationSigma, island);
    }

    private static void Normalize(ref float x, ref float y)
    {
        var length = MathF.Sqrt(x * x + y * y);
        if (length > 0)
        {
            x /= length;
            y /= length;
        }
    }

    private static float Lerp(float a, float b, float f) => a + (b - a) * f;

    private static float SmoothStep(float edge0, float edge1, float x)
    {
        if (edge1 <= edge0)
            return x >= edge1 ? 1f : 0f;
        var f = Math.Clamp((x - edge0) / (edge1 - edge0), 0f, 1f);
        return f * f * (3 - 2 * f);
    }

    private static bool Bounds(float[] plane, int n, out int x0, out int y0, out int x1, out int y1)
    {
        x0 = y0 = n;
        x1 = y1 = -1;
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                if (plane[y * n + x] <= 0.5f)
                    continue;
                x0 = Math.Min(x0, x);
                x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y);
                y1 = Math.Max(y1, y);
            }
        }
        return x1 >= 0;
    }
}
