using System.Numerics;

namespace VarManager.Textures.Brows;

/// <summary>One spine control point: texel coordinates, its t along the spine and its place on the mesh (cm).</summary>
public sealed record BrowSpinePoint(float X, float Y, float T, Vector3 Position);

/// <summary>
/// The spine of one brow (docs/phase2/SPEC.md 9.1): a smooth curve through the D-weighted centroids
/// of slices along the brow's main axis, from t = 0 at the medial end (the head, near the nose) to
/// t = 1 at the lateral end (the tail). Which end is medial is decided on the mesh in 3D, so a
/// mirrored or flipped UV layout gets it right.
/// </summary>
/// <remarks>
/// Coordinates are texel coordinates: texel (x, y) is at (x, y), row 0 is the top of the tile. The
/// curve is kept as <see cref="SampleCount"/> samples evenly spaced in t (arc length), each with its
/// tangent (toward the tail) and its "up" normal (perpendicular to the tangent, on the side that is
/// up on the body, +y in 3D, worked out through the frame map).
/// </remarks>
public sealed class BrowSpine
{
    /// <summary>Samples along the curve, t = 0 .. 1 inclusive.</summary>
    public const int SampleCount = 257;

    internal BrowSpine(int side, IReadOnlyList<BrowSpinePoint> controlPoints, float[] x, float[] y, float[] tangentX, float[] tangentY,
        float[] upX, float[] upY, float lengthPx, float lengthMm)
    {
        Side = side;
        ControlPoints = controlPoints;
        SampleX = x;
        SampleY = y;
        TangentX = tangentX;
        TangentY = tangentY;
        UpX = upX;
        UpY = upY;
        LengthPx = lengthPx;
        LengthMm = lengthMm;
    }

    /// <summary>+1 for the figure's left brow (+x on the mesh), −1 for the right.</summary>
    public int Side { get; }

    /// <summary>The control points, medial first.</summary>
    public IReadOnlyList<BrowSpinePoint> ControlPoints { get; }

    public BrowSpinePoint Medial => ControlPoints[0];

    public BrowSpinePoint Lateral => ControlPoints[^1];

    public float[] SampleX { get; }

    public float[] SampleY { get; }

    /// <summary>Unit tangent per sample, pointing from head to tail.</summary>
    public float[] TangentX { get; }

    public float[] TangentY { get; }

    /// <summary>Unit normal per sample, on the side of the spine that is up on the body.</summary>
    public float[] UpX { get; }

    public float[] UpY { get; }

    /// <summary>Curve length in texels.</summary>
    public float LengthPx { get; }

    /// <summary>Curve length on the mesh in mm (texel size from the frame map).</summary>
    public float LengthMm { get; }

    /// <summary>The point at <paramref name="t"/> (clamped to 0 .. 1).</summary>
    public (float X, float Y) Evaluate(float t)
    {
        var (i, a) = Locate(t);
        return (SampleX[i] + a * (SampleX[i + 1] - SampleX[i]), SampleY[i] + a * (SampleY[i + 1] - SampleY[i]));
    }

    /// <summary>The unit tangent (toward the tail) and the unit up normal at <paramref name="t"/>.</summary>
    public (float Tx, float Ty, float Ux, float Uy) FrameAt(float t)
    {
        var (i, a) = Locate(t);
        var j = a < 0.5f ? i : i + 1;
        return (TangentX[j], TangentY[j], UpX[j], UpY[j]);
    }

    /// <summary>
    /// The nearest point of the spine to texel coordinates (x, y): its t, and the signed distance in
    /// texels, positive on the up side. Beyond the ends the distance is to the end point.
    /// </summary>
    public (float T, float Distance) Project(float x, float y)
    {
        var best = float.MaxValue;
        float bestT = 0, bestSign = 1;
        for (var i = 0; i < SampleCount - 1; i++)
        {
            float ax = SampleX[i], ay = SampleY[i], dx = SampleX[i + 1] - ax, dy = SampleY[i + 1] - ay;
            var len2 = dx * dx + dy * dy;
            var a = len2 > 0 ? Math.Clamp(((x - ax) * dx + (y - ay) * dy) / len2, 0f, 1f) : 0f;
            float px = ax + a * dx - x, py = ay + a * dy - y;
            var d2 = px * px + py * py;
            if (d2 < best)
            {
                best = d2;
                bestT = (i + a) / (SampleCount - 1);
                var j = a < 0.5f ? i : i + 1;
                bestSign = (x - (ax + a * dx)) * UpX[j] + (y - (ay + a * dy)) * UpY[j] >= 0 ? 1 : -1;
            }
        }
        return (bestT, bestSign * MathF.Sqrt(best));
    }

    private static (int Index, float Fraction) Locate(float t)
    {
        var u = Math.Clamp(float.IsNaN(t) ? 0 : t, 0f, 1f) * (SampleCount - 1);
        var i = Math.Min((int)u, SampleCount - 2);
        return (i, u - i);
    }

    /// <summary>
    /// The second derivatives of the natural cubic spline through <paramref name="values"/> at knots
    /// 0, 1, 2 … (zero at both ends), by the tridiagonal (Thomas) solve.
    /// </summary>
    internal static double[] NaturalSplineMoments(double[] values)
    {
        var n = values.Length;
        var m = new double[n];
        if (n < 3)
            return m;
        // Interior equations: M[k-1] + 4 M[k] + M[k+1] = 6 (y[k+1] − 2 y[k] + y[k−1]).
        var c = new double[n];
        var d = new double[n];
        for (var k = 1; k < n - 1; k++)
        {
            var rhs = 6 * (values[k + 1] - 2 * values[k] + values[k - 1]);
            var denominator = 4 - (k > 1 ? c[k - 1] : 0);
            c[k] = 1 / denominator;
            d[k] = (rhs - (k > 1 ? d[k - 1] : 0)) / denominator;
        }
        for (var k = n - 2; k >= 1; k--)
            m[k] = d[k] - c[k] * m[k + 1];
        return m;
    }

    /// <summary>The natural cubic spline through values at integer knots, evaluated at <paramref name="u"/> (0 .. n − 1).</summary>
    internal static double EvaluateSpline(double[] values, double[] moments, double u)
    {
        var n = values.Length;
        var k = Math.Clamp((int)Math.Floor(u), 0, n - 2);
        var a = u - k;
        var b = 1 - a;
        return b * values[k] + a * values[k + 1] + ((b * b * b - b) * moments[k] + (a * a * a - a) * moments[k + 1]) / 6;
    }
}
