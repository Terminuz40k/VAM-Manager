using System.Globalization;
using VarManager.Textures.Daz;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>
/// The rings of one iris disc of VaM's eye map (T11-12), measured from the G2F mesh and UV set at
/// run time (texture rule 7), in UV units within the tile: the disc centre, the visible pupil (the
/// iris mesh's inner hole), the limbus (where the sclera covers the iris) and the iris mesh's outer
/// edge (the part beyond the limbus lies under the sclera).
/// </summary>
public sealed record EyeRings(double U, double V, double Pupil, double Limbus, double Iris)
{
    /// <summary>The same rings in texels of a <paramref name="resolution"/> px map: x = u × res, y = (1 − v) × res, radii × res.</summary>
    public EyeRings ToTexels(int resolution) => new(U * resolution, (1 - V) * resolution, Pupil * resolution, Limbus * resolution, Iris * resolution);

    public override string ToString() => string.Create(CultureInfo.InvariantCulture,
        $"centre ({U:0.0000}, {V:0.0000}), pupil {Pupil:0.0000}, limbus {Limbus:0.0000}, iris {Iris:0.0000}");
}

/// <summary>How the radial fallback converts (T11-12).</summary>
public sealed class RadialEyeOptions
{
    /// <summary>Output size in texels: 2048 by default (VaM's eye textures), 4096 optional.</summary>
    public int Resolution { get; init; } = EyeOptions.DefaultResolution;

    /// <summary>What the sclera half is: an eye image of an unknown layout gives no sclera, so it is always filled.</summary>
    public ScleraFill ScleraFill { get; init; } = ScleraFill.Neutral;

    /// <summary>The neutral sclera colour (sRGB, 0..1).</summary>
    public (float R, float G, float B) ScleraColor { get; init; } = UvWire.ParseColor(EyeOptions.DefaultScleraColor)!.Value;

    public CancellationToken Cancellation { get; init; }

    internal void Validate()
    {
        if (Resolution is < ConversionOptions.MinResolution or > ConversionOptions.MaxResolution)
            throw new ArgumentOutOfRangeException(nameof(Resolution), Resolution, $"The eye map size must be {ConversionOptions.MinResolution} to {ConversionOptions.MaxResolution}.");
        if (!Enum.IsDefined(ScleraFill))
            throw new ArgumentOutOfRangeException(nameof(ScleraFill), ScleraFill, "Unknown sclera fill.");
        foreach (var c in new[] { ScleraColor.R, ScleraColor.G, ScleraColor.B })
        {
            if (!float.IsFinite(c) || c is < 0 or > 1)
                throw new ArgumentOutOfRangeException(nameof(ScleraColor), "The sclera colour's channels are 0 to 1.");
        }
    }
}

/// <summary>A radially converted eye map.</summary>
/// <param name="Image">3 sRGB planes, 0..1 (4 with a transparent sclera half), gutters padded.</param>
/// <param name="Rings">VaM's iris discs, left to right, in texels of the output.</param>
/// <param name="EyeOfDisc">Per disc: the source eye it reads (index into the eyes given).</param>
public sealed record RadialEyes(PlanarImage Image, IReadOnlyList<EyeRings> Rings, IReadOnlyList<int> EyeOfDisc, IReadOnlyList<string> Notes);

/// <summary>
/// T11-12, the radial fallback for eye maps no route knows (Poser, Genesis 1, a loose iris image):
/// each of VaM's iris discs reads a source eye given as circles (<see cref="EyeCircleFit"/>, or the
/// user's), mapped radially: the visible pupil onto the source pupil, the visible iris band onto the
/// band between the source's pupil and iris circles, and past the limbus (the part of the iris disc
/// under the sclera) the source's own ring outside its iris, at the iris band's radial scale. The
/// sclera half is a plain neutral sclera or transparent, as with "convert sclera" off (T11-11).
/// </summary>
/// <remarks>
/// Pupil and iris keep their own centres, so a pupil painted off-centre ends up in the middle of
/// VaM's pupil and the band between is blended along each ray. Every texel is computed on its own
/// (bicubic, float32), so the same inputs give the same bytes; gutters are padded (texture rule 4).
/// </remarks>
public static class EyeRadialConverter
{
    /// <summary>A source shrunk by more than this is blurred first, so the remap doesn't alias.</summary>
    private const double PrefilterAbove = 1.25;

    /// <summary>Converts <paramref name="source"/> (its eyes given left to right) into VaM's eye layout on <paramref name="target"/> (the G2F figure and base UV set).</summary>
    public static RadialEyes Convert(UvMapSource target, PlanarImage source, IReadOnlyList<SourceEye> eyes, RadialEyeOptions options, UvMapCache? uvMaps = null)
    {
        options.Validate();
        var tile = VamTileTable.Default.Eyes ?? throw new InvalidDataException("vam-tiles.json has no eye tile.");
        var rings = MeasureRings(target.Geometry, target.UvSet)
            ?? throw new InvalidDataException("The G2F figure's eye surfaces (Pupils, Irises, Sclera) weren't found as discs in its UV set.");
        var maps = uvMaps?.GetOrBuild(target, tile, options.Resolution)
            ?? UvTileMapBuilder.Build(target.Geometry, target.UvSet, tile, options.Resolution);
        options.Cancellation.ThrowIfCancellationRequested();
        var island = new bool[maps.TexelCount];
        for (var i = 0; i < island.Length; i++)
            island[i] = maps.Triangle[i] >= 0;
        return Remap(source, eyes, rings.Select(r => r.ToTexels(options.Resolution)).ToList(), EyeConverter.IrisTexels(maps), island, options);
    }

    /// <summary>
    /// The remap itself, on any layout: <paramref name="discs"/> (in texels of the output, left to
    /// right) read <paramref name="eyes"/> (left to right; one eye serves every disc), on the texels of
    /// <paramref name="iris"/>; the other <paramref name="island"/> texels are the sclera half.
    /// </summary>
    public static RadialEyes Remap(PlanarImage source, IReadOnlyList<SourceEye> eyes, IReadOnlyList<EyeRings> discs, bool[] iris, bool[] island, RadialEyeOptions options)
    {
        options.Validate();
        if (source.Channels is not (1 or 3 or 4))
            throw new ArgumentException($"The eye image has {source.Channels} channels; an eye image has 1, 3 or 4.", nameof(source));
        if (eyes.Count == 0)
            throw new ArgumentException("No eye circles: give the pupil and iris circles of at least one eye.", nameof(eyes));
        if (discs.Count == 0)
            throw new ArgumentException("VaM's eye map has no iris disc.", nameof(discs));
        foreach (var eye in eyes)
            CheckEye(eye, source);
        var resolution = options.Resolution;
        if (iris.Length != resolution * resolution || island.Length != iris.Length)
            throw new ArgumentException("The texel masks don't match the output size.");
        foreach (var d in discs)
        {
            if (!(d.Pupil > 0 && d.Limbus > d.Pupil && d.Iris >= d.Limbus))
                throw new ArgumentException($"A disc's rings must grow outwards (pupil, limbus, iris): {d}.", nameof(discs));
        }
        var notes = new List<string>();
        var eyeOfDisc = discs.Select((_, k) => eyes.Count == discs.Count ? k : 0).ToList();
        if (eyes.Count != discs.Count && eyes.Count != 1)
            notes.Add($"{eyes.Count} eyes for {discs.Count} discs: every disc reads the first eye.");
        if (eyes.Count == 1 && discs.Count > 1)
            notes.Add("One eye in the image: both of VaM's irises read it.");

        // RGB planes of the source; blurred when the remap shrinks it a lot (one copy per eye scale is
        // overkill: the largest shrink of the job decides).
        var planes = Rgb(source);
        var shrink = eyes.Select((e, k) => e.Iris.R / discs.Where((_, d) => eyeOfDisc[d] == k).Select(d => d.Limbus).DefaultIfEmpty(e.Iris.R).Min()).Max();
        if (shrink > PrefilterAbove)
        {
            var sigma = (float)(0.5 * Math.Sqrt(shrink * shrink - 1));
            planes = planes.Select(p => Gaussian.Blur(p, source.Width, source.Height, sigma)).ToArray();
        }
        var smallest = eyes.Min(e => e.Iris.R);
        var largestDisc = discs.Max(d => d.Limbus);
        if (smallest * 2 < largestDisc)
            notes.Add(string.Create(CultureInfo.InvariantCulture,
                $"The source iris is {2 * smallest:0} texels across, VaM's {2 * largestDisc:0}: the result is no sharper than the source."));

        var image = new PlanarImage(resolution, resolution, 3);
        var known = new bool[iris.Length];
        var neutral = options.ScleraFill == ScleraFill.Neutral;
        var color = options.ScleraColor;
        var cancel = options.Cancellation;
        Parallel.For(0, resolution, new ParallelOptions { CancellationToken = cancel }, y =>
        {
            for (var x = 0; x < resolution; x++)
            {
                var i = y * resolution + x;
                if (!island[i])
                    continue;
                if (!iris[i])
                {
                    if (neutral)
                    {
                        (image[0][i], image[1][i], image[2][i]) = color;
                        known[i] = true;
                    }
                    continue;
                }
                double px = x + 0.5, py = y + 0.5;
                var best = 0;
                var bestDistance = double.MaxValue;
                for (var d = 0; d < discs.Count; d++)
                {
                    var distance = Math.Sqrt((px - discs[d].U) * (px - discs[d].U) + (py - discs[d].V) * (py - discs[d].V));
                    if (distance < bestDistance)
                        (best, bestDistance) = (d, distance);
                }
                var (sx, sy) = SourcePoint(eyes[eyeOfDisc[best]], discs[best], px, py);
                for (var c = 0; c < 3; c++)
                    image[c][i] = Math.Clamp(Bicubic.Sample(planes[c], source.Width, source.Height, sx - 0.5, sy - 0.5), 0f, 1f);
                known[i] = true;
            }
        });
        cancel.ThrowIfCancellationRequested();
        SkinConverter.PadOutput(image, known);
        if (neutral)
            return new RadialEyes(image, discs, eyeOfDisc, notes);
        var alpha = TriangleRaster.Dilate(iris, resolution, resolution, EdgePadding.RadiusFor(resolution));
        var withAlpha = new PlanarImage(resolution, resolution, 4);
        for (var c = 0; c < 3; c++)
            Array.Copy(image[c], withAlpha[c], image.PixelCount);
        for (var i = 0; i < alpha.Length; i++)
            withAlpha[3][i] = alpha[i] ? 1f : 0f;
        return new RadialEyes(withAlpha, discs, eyeOfDisc, notes);
    }

    /// <summary>
    /// Where output point (px, py) of disc <paramref name="d"/> reads in the source (texels): inside
    /// the pupil scaled onto the source pupil; across the iris band blended along the ray from the
    /// source's pupil circle to its iris circle; past the limbus outwards from the iris circle at the
    /// band's radial scale.
    /// </summary>
    public static (double X, double Y) SourcePoint(SourceEye eye, EyeRings d, double px, double py)
    {
        double dx = px - d.U, dy = py - d.V;
        var r = Math.Sqrt(dx * dx + dy * dy);
        if (r == 0)
            return (eye.Pupil.X, eye.Pupil.Y);
        (dx, dy) = (dx / r, dy / r);
        var (p, q) = (eye.Pupil, eye.Iris);
        if (r <= d.Pupil)
        {
            var s = r / d.Pupil * p.R;
            return (p.X + dx * s, p.Y + dy * s);
        }
        if (r <= d.Limbus)
        {
            var t = (r - d.Pupil) / (d.Limbus - d.Pupil);
            return ((1 - t) * (p.X + dx * p.R) + t * (q.X + dx * q.R), (1 - t) * (p.Y + dy * p.R) + t * (q.Y + dy * q.R));
        }
        var scale = (q.R - p.R) / (d.Limbus - d.Pupil);
        var radius = q.R + (r - d.Limbus) * scale;
        return (q.X + dx * radius, q.Y + dy * radius);
    }

    private static void CheckEye(SourceEye eye, PlanarImage source)
    {
        foreach (var c in new[] { eye.Pupil, eye.Iris })
        {
            if (!double.IsFinite(c.X) || !double.IsFinite(c.Y) || !double.IsFinite(c.R) || c.R <= 0)
                throw new ArgumentException($"An eye circle needs a finite centre and a radius above 0: {c}.");
        }
        if (eye.Pupil.R >= eye.Iris.R)
            throw new ArgumentException($"The pupil must be smaller than its iris: {eye}.");
        var distance = Math.Sqrt((eye.Pupil.X - eye.Iris.X) * (eye.Pupil.X - eye.Iris.X) + (eye.Pupil.Y - eye.Iris.Y) * (eye.Pupil.Y - eye.Iris.Y));
        if (distance + eye.Pupil.R > eye.Iris.R)
            throw new ArgumentException($"The pupil must lie inside its iris: {eye}.");
        if (eye.Iris.X < 0 || eye.Iris.Y < 0 || eye.Iris.X > source.Width || eye.Iris.Y > source.Height)
            throw new ArgumentException($"The iris centre lies outside the {source.Width}x{source.Height} image: {eye}.");
    }

    private static float[][] Rgb(PlanarImage source) =>
        source.Channels == 1 ? [source[0], source[0], source[0]] : [source[0], source[1], source[2]];

    /// <summary>
    /// The iris discs of a figure's eyes in a UV layout, left to right: centre and outer edge from
    /// <see cref="EyeDiscRegistration.Measure"/>, then the visible pupil and the limbus from the 3D
    /// mesh: each iris corner's distance from its eye's axis (the centroid of that eye's iris
    /// vertices, looking along z) against its UV distance from the disc centre gives the radius in
    /// UV of any 3D ring. The visible pupil is the iris mesh's inner hole; the limbus is the sclera
    /// mesh's front opening. Null when the mesh has no such eyes.
    /// </summary>
    public static List<EyeRings>? MeasureRings(DsfGeometry geometry, DsfUvSet uvSet, string irisGroup = "Irises", string scleraGroup = "Sclera")
    {
        var discs = EyeDiscRegistration.Measure(geometry, uvSet, irisGroup: irisGroup);
        var iris = geometry.MaterialGroupIndex(irisGroup);
        var sclera = geometry.MaterialGroupIndex(scleraGroup);
        if (discs is null || iris < 0 || sclera < 0)
            return null;
        var corners = uvSet.CornerUvIndices(geometry);
        var positions = geometry.Positions;
        // Each eye's axis: the centroid (x, y) of its iris vertices, eyes split at x = 0.
        var axis = new (double X, double Y, double Z, int N)[2];
        var seen = new HashSet<int>();
        for (var p = 0; p < geometry.PolygonCount; p++)
        {
            if (geometry.MaterialGroup[p] != iris)
                continue;
            for (var k = geometry.PolygonStart[p]; k < geometry.PolygonStart[p + 1]; k++)
            {
                var v = geometry.CornerVertices[k];
                if (!seen.Add(v))
                    continue;
                var side = positions[3 * v] < 0 ? 0 : 1;
                axis[side] = (axis[side].X + positions[3 * v], axis[side].Y + positions[3 * v + 1], axis[side].Z + positions[3 * v + 2], axis[side].N + 1);
            }
        }
        if (axis[0].N == 0 || axis[1].N == 0)
            return null;
        for (var s = 0; s < 2; s++)
            axis[s] = (axis[s].X / axis[s].N, axis[s].Y / axis[s].N, axis[s].Z / axis[s].N, axis[s].N);
        double Radius3(int v)
        {
            var s = positions[3 * v] < 0 ? 0 : 1;
            double dx = positions[3 * v] - axis[s].X, dy = positions[3 * v + 1] - axis[s].Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }

        // Per disc: (3D radius, UV radius) of every iris corner nearest it in UV.
        var pairs = discs.Select(_ => new List<(double R3, double Ruv)>()).ToList();
        var outer3 = new double[2];
        for (var p = 0; p < geometry.PolygonCount; p++)
        {
            if (geometry.MaterialGroup[p] != iris)
                continue;
            for (var k = geometry.PolygonStart[p]; k < geometry.PolygonStart[p + 1]; k++)
            {
                double u = uvSet.U(corners[k]), v = uvSet.V(corners[k]);
                u -= Math.Floor(u);
                var nearest = 0;
                for (var d = 1; d < discs.Count; d++)
                {
                    if (Sq(u - discs[d].U) + Sq(v - discs[d].V) < Sq(u - discs[nearest].U) + Sq(v - discs[nearest].V))
                        nearest = d;
                }
                var vertex = geometry.CornerVertices[k];
                var r3 = Radius3(vertex);
                pairs[nearest].Add((r3, Math.Sqrt(Sq(u - discs[nearest].U) + Sq(v - discs[nearest].V))));
                var side = positions[3 * vertex] < 0 ? 0 : 1;
                outer3[side] = Math.Max(outer3[side], r3);
            }
        }
        // The limbus: the sclera's front opening, the smallest axis distance of a sclera vertex in
        // front of the iris's back (the eyeball's far side lies behind it).
        var irisBack = new[] { double.MaxValue, double.MaxValue };
        foreach (var v in seen)
        {
            var s = positions[3 * v] < 0 ? 0 : 1;
            irisBack[s] = Math.Min(irisBack[s], positions[3 * v + 2]);
        }
        var limbus3 = new[] { double.MaxValue, double.MaxValue };
        for (var p = 0; p < geometry.PolygonCount; p++)
        {
            if (geometry.MaterialGroup[p] != sclera)
                continue;
            for (var k = geometry.PolygonStart[p]; k < geometry.PolygonStart[p + 1]; k++)
            {
                var v = geometry.CornerVertices[k];
                var s = positions[3 * v] < 0 ? 0 : 1;
                if (positions[3 * v + 2] < irisBack[s] - 0.25 * outer3[s])
                    continue;
                limbus3[s] = Math.Min(limbus3[s], Radius3(v));
            }
        }
        if (limbus3.Any(l => l == double.MaxValue))
            return null;

        var result = new List<EyeRings>();
        for (var d = 0; d < discs.Count; d++)
        {
            var list = pairs[d];
            if (list.Count < 3)
                return null;
            var rings = Rings(list);
            var inner = rings[0].Ruv;
            // The disc's eye: the side most of its corners lie on (the limbus is the same on both).
            var limbus = Interpolate(rings, Math.Min(limbus3[0], limbus3[1]));
            if (!(inner > 0 && limbus > inner && discs[d].Iris >= limbus))
                return null;
            result.Add(new EyeRings(discs[d].U, discs[d].V, inner, limbus, discs[d].Iris));
        }
        return result;
    }

    /// <summary>Corners grouped into rings (3D radius within 1 % of the largest), averaged, by radius.</summary>
    private static List<(double R3, double Ruv)> Rings(List<(double R3, double Ruv)> corners)
    {
        var max = corners.Max(c => c.R3);
        var sorted = corners.OrderBy(c => c.R3).ThenBy(c => c.Ruv).ToList();
        var rings = new List<(double R3, double Ruv)>();
        var start = 0;
        for (var i = 1; i <= sorted.Count; i++)
        {
            if (i < sorted.Count && sorted[i].R3 - sorted[start].R3 <= 0.01 * max)
                continue;
            var group = sorted.GetRange(start, i - start);
            rings.Add((group.Average(g => g.R3), group.Average(g => g.Ruv)));
            start = i;
        }
        return rings;
    }

    /// <summary>The UV radius at 3D radius <paramref name="r3"/>, linear between rings (clamped at the ends).</summary>
    private static double Interpolate(List<(double R3, double Ruv)> rings, double r3)
    {
        if (r3 <= rings[0].R3)
            return rings[0].Ruv;
        for (var i = 1; i < rings.Count; i++)
        {
            if (r3 <= rings[i].R3)
            {
                var t = (r3 - rings[i - 1].R3) / (rings[i].R3 - rings[i - 1].R3);
                return rings[i - 1].Ruv + t * (rings[i].Ruv - rings[i - 1].Ruv);
            }
        }
        return rings[^1].Ruv;
    }

    private static double Sq(double x) => x * x;

    /// <summary>The review picture: the converted map with VaM's eye wireframe and the measured rings (pupil red, limbus green, iris edge yellow).</summary>
    public static PlanarImage Overlay(UvMapSource target, PlanarImage converted, IReadOnlyList<EyeRings> rings, int size, UvMapCache? uvMaps = null)
    {
        var tile = VamTileTable.Default.Eyes ?? throw new InvalidDataException("vam-tiles.json has no eye tile.");
        var picture = SheetImages.ToRgb(SheetImages.Fit(converted, size, size));
        var maps = uvMaps?.GetOrBuild(target, tile, picture.Width)
            ?? UvTileMapBuilder.Build(target.Geometry, target.UvSet, tile, picture.Width);
        var overlay = UvWire.Render(maps, null, picture, new UvWireStyle { WireColor = (0.2f, 0.9f, 0.3f), OutlineColor = (1f, 0.85f, 0.1f) });
        var scale = (double)overlay.Width / converted.Width;
        var marked = rings.SelectMany(r => new[]
        {
            new SourceEye(new EyeCircle(r.U * scale, r.V * scale, r.Pupil * scale), new EyeCircle(r.U * scale, r.V * scale, r.Limbus * scale)),
        }).ToList();
        return EyeCircleFit.Overlay(overlay, marked, overlay.Width);
    }
}
