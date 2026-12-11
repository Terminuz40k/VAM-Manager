using System.Globalization;
using System.Text;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Filters;
using VarManager.Textures.Imaging;
using VarManager.Textures.Review;

namespace VarManager.Textures.Genitals;

/// <summary>The tuning of <see cref="GraftMeshComparison"/> (T11-8e).</summary>
public sealed record GraftCompareOptions
{
    public static readonly GraftCompareOptions Default = new();

    /// <summary>Only polygons of this material are drawn; all polygons when the dump has no material of that name.</summary>
    public string Material { get; init; } = "defaultmat";

    /// <summary>
    /// A texel of one mask within this distance (px at 4096, scaled with the template) of the other
    /// counts as agreeing: the template's islands come from its drawn lines, the mesh's from texel centres.
    /// </summary>
    public double Tolerance { get; init; } = 4;

    /// <summary>The comparison MATCHes when the texels outside the tolerance, both ways, are at most this fraction of the template's graft.</summary>
    public double MaxDifference { get; init; } = 0.01;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Material))
            throw new ArgumentException("material can't be empty.");
        if (!double.IsFinite(Tolerance) || Tolerance < 0 || Tolerance > 256)
            throw new ArgumentException($"tolerance {Tolerance} is out of range (0 to 256).");
        if (!double.IsFinite(MaxDifference) || MaxDifference < 0 || MaxDifference > 1)
            throw new ArgumentException($"maxDifference {MaxDifference} is out of range (0 to 1).");
    }
}

/// <summary>One island of a mask: its texel count, bounds and how much of it the other mask covers.</summary>
public sealed record GraftIsland(int Area, int X0, int Y0, int X1, int Y1, double Covered);

/// <summary>
/// T11-8e (docs/phase2/T11-8-genitals-tile.md 3.5): the genitals graft mesh VaM uses, from the
/// plugin's graft dump, against the graft islands the masks are built from (the template's,
/// <see cref="GenitalMaskBuilder"/>). The mesh's polygons are rasterized in UV space at the
/// template's size; the report lists the islands of both, how much of each the other covers, and
/// the texels where they disagree by more than <see cref="GraftCompareOptions.Tolerance"/>.
/// </summary>
public sealed class GraftMeshComparison
{
    public const string MatchLine = "RESULT: MATCH";
    public const string DifferentLine = "RESULT: DIFFERENT";

    private GraftMeshComparison(MeshDumpFile dump, GraftCompareOptions options, int resolution)
    {
        Dump = dump;
        Options = options;
        Resolution = resolution;
    }

    public MeshDumpFile Dump { get; }

    public GraftCompareOptions Options { get; }

    /// <summary>The template's size: both masks are this square.</summary>
    public int Resolution { get; }

    /// <summary>The mesh's polygons rasterized (0/1).</summary>
    public float[] Mesh { get; private set; } = [];

    /// <summary>The template's graft islands (0/1), as the masks use them.</summary>
    public float[] Template { get; private set; } = [];

    /// <summary>The drawn polygons' UV edges (for the sheet); an edge two polygons share is listed twice.</summary>
    public IReadOnlyList<UvSegment> Wire { get; private set; } = [];

    /// <summary>The UV positions of the welded graft vertices (for the sheet and the report).</summary>
    public IReadOnlyList<(float U, float V)> WeldUvs { get; private set; } = [];

    /// <summary>Polygons drawn (of the material), polygons in the dump, and whether the material was found.</summary>
    public int PolygonsDrawn { get; private set; }

    public bool MaterialFound { get; private set; }

    /// <summary>Polygons whose UVs lay in another UDIM tile and were moved into 0..1.</summary>
    public int PolygonsShifted { get; private set; }

    public int BothTexels { get; private set; }

    public int MeshOnlyTexels { get; private set; }

    public int TemplateOnlyTexels { get; private set; }

    /// <summary>Mesh texels farther than the tolerance from the template's graft.</summary>
    public int MeshOnlyFar { get; private set; }

    /// <summary>Template texels farther than the tolerance from the mesh.</summary>
    public int TemplateOnlyFar { get; private set; }

    public int TemplateTexels => BothTexels + TemplateOnlyTexels;

    public IReadOnlyList<GraftIsland> MeshIslands { get; private set; } = [];

    public IReadOnlyList<GraftIsland> TemplateIslands { get; private set; } = [];

    /// <summary>Welded vertices whose UV lies on the template's graft (within the tolerance).</summary>
    public int WeldsOnTemplate { get; private set; }

    public double Iou => BothTexels + MeshOnlyTexels + TemplateOnlyTexels == 0 ? 0 : BothTexels / (double)(BothTexels + MeshOnlyTexels + TemplateOnlyTexels);

    public double DifferenceFraction => TemplateTexels == 0 ? 1 : (MeshOnlyFar + TemplateOnlyFar) / (double)TemplateTexels;

    public bool Matches => TemplateTexels > 0 && PolygonsDrawn > 0 && DifferenceFraction <= Options.MaxDifference;

    /// <summary>Compares the dump's polygons with <paramref name="template"/>'s graft islands.</summary>
    public static GraftMeshComparison Compare(MeshDumpFile dump, PlanarImage template, GraftCompareOptions? options = null, GenitalMaskOptions? maskOptions = null)
    {
        options ??= GraftCompareOptions.Default;
        options.Validate();
        maskOptions ??= GenitalMaskOptions.Default;
        maskOptions.Validate();
        if (template.Width != template.Height)
            throw new ArgumentException($"The template is {template.Width}x{template.Height}; it must be square.");
        if (dump.Polygons.Length == 0)
            throw new InvalidDataException($"{dump.Source}: the dump has no polygons; make it with the plugin's \"Dump genitals graft mesh\" button.");

        var n = template.Width;
        var s = n / (double)GenitalMaskBuilder.ReferenceResolution;
        var result = new GraftMeshComparison(dump, options, n);

        // Which polygons: the material's, else all.
        var materials = new HashSet<int>();
        for (var m = 0; m < dump.MaterialNames.Length; m++)
        {
            if (string.Equals(dump.MaterialNames[m], options.Material, StringComparison.OrdinalIgnoreCase))
                materials.Add(m);
        }
        result.MaterialFound = materials.Count > 0;

        var triangles = new List<float>();
        var wire = new List<UvSegment>();
        for (var p = 0; p < dump.Polygons.Length; p++)
        {
            var corners = dump.Polygons[p];
            if (corners.Length < 3 || (result.MaterialFound && !materials.Contains(dump.PolygonMaterial[p])))
                continue;
            // A polygon in another UDIM tile is moved into 0..1 by its centroid's tile.
            double cu = 0, cv = 0;
            foreach (var c in corners)
            {
                cu += dump.Uvs[2 * c];
                cv += dump.Uvs[2 * c + 1];
            }
            float tu = MathF.Floor((float)(cu / corners.Length)), tv = MathF.Floor((float)(cv / corners.Length));
            if (tu != 0 || tv != 0)
                result.PolygonsShifted++;
            float U(int c) => dump.Uvs[2 * c] - tu;
            float V(int c) => dump.Uvs[2 * c + 1] - tv;
            for (var k = 1; k + 1 < corners.Length; k++)
            {
                int a = corners[0], b = corners[k], d = corners[k + 1];
                triangles.AddRange([U(a), V(a), U(b), V(b), U(d), V(d)]);
            }
            for (var k = 0; k < corners.Length; k++)
            {
                int a = corners[k], b = corners[(k + 1) % corners.Length];
                wire.Add(new UvSegment(U(a), V(a), U(b), V(b)));
            }
            result.PolygonsDrawn++;
        }

        var coverage = TriangleRaster.Coverage(triangles.ToArray(), n, n);
        var mesh = new float[n * n];
        for (var i = 0; i < mesh.Length; i++)
            mesh[i] = coverage[i] ? 1f : 0f;
        var graft = GenitalMaskBuilder.GraftFromTemplate(template, maskOptions, s).Graft;
        result.Mesh = mesh;
        result.Template = graft;
        result.Wire = wire;

        var radius = (float)Math.Max(1, options.Tolerance * s);
        var meshNear = options.Tolerance > 0 ? Morphology.Dilate(mesh, n, n, radius) : mesh;
        var templateNear = options.Tolerance > 0 ? Morphology.Dilate(graft, n, n, radius) : graft;
        int both = 0, meshOnly = 0, templateOnly = 0, meshFar = 0, templateFar = 0;
        for (var i = 0; i < mesh.Length; i++)
        {
            bool m = mesh[i] > 0.5f, t = graft[i] > 0.5f;
            if (m && t)
                both++;
            else if (m)
            {
                meshOnly++;
                if (templateNear[i] <= 0.5f)
                    meshFar++;
            }
            else if (t)
            {
                templateOnly++;
                if (meshNear[i] <= 0.5f)
                    templateFar++;
            }
        }
        result.BothTexels = both;
        result.MeshOnlyTexels = meshOnly;
        result.TemplateOnlyTexels = templateOnly;
        result.MeshOnlyFar = meshFar;
        result.TemplateOnlyFar = templateFar;
        result.MeshIslands = Islands(mesh, templateNear, n);
        result.TemplateIslands = Islands(graft, meshNear, n);

        // The welded graft vertices: where their UVs fall.
        var welded = new SortedSet<int>();
        for (var w = 0; w + 1 < dump.Welds.Length; w += 2)
        {
            if (dump.Welds[w] >= 0 && dump.Welds[w] < dump.BaseVertexCount)
                welded.Add(dump.Welds[w]);
        }
        var weldUvs = new List<(float, float)>();
        var onTemplate = 0;
        for (var uv = 0; uv < dump.UvVertexCount; uv++)
        {
            if (!welded.Contains(dump.UvBaseVertex[uv]))
                continue;
            float u = dump.Uvs[2 * uv], v = dump.Uvs[2 * uv + 1];
            u -= MathF.Floor(u);
            v -= MathF.Floor(v);
            weldUvs.Add((u, v));
            int x = Math.Clamp((int)(u * n), 0, n - 1), y = Math.Clamp((int)((1 - v) * n), 0, n - 1);
            if (templateNear[y * n + x] > 0.5f)
                onTemplate++;
        }
        result.WeldUvs = weldUvs;
        result.WeldsOnTemplate = onTemplate;
        return result;
    }

    private static List<GraftIsland> Islands(float[] mask, float[] other, int n)
    {
        var labels = Morphology.Label(mask, n, n);
        var count = labels.Count;
        var covered = new int[count + 1];
        int[] x0 = Enumerable.Repeat(int.MaxValue, count + 1).ToArray(), y0 = (int[])x0.Clone();
        int[] x1 = new int[count + 1], y1 = new int[count + 1];
        for (var i = 0; i < mask.Length; i++)
        {
            var label = labels.Labels[i];
            if (label == 0)
                continue;
            if (other[i] > 0.5f)
                covered[label]++;
            int x = i % n, y = i / n;
            x0[label] = Math.Min(x0[label], x);
            y0[label] = Math.Min(y0[label], y);
            x1[label] = Math.Max(x1[label], x);
            y1[label] = Math.Max(y1[label], y);
        }
        var list = new List<GraftIsland>();
        for (var label = 1; label <= count; label++)
            list.Add(new GraftIsland(labels.Sizes[label], x0[label], y0[label], x1[label], y1[label], covered[label] / (double)labels.Sizes[label]));
        return list;
    }

    /// <summary>The report: what was compared, the islands of both, the differences and a RESULT line.</summary>
    public string Describe()
    {
        var c = CultureInfo.InvariantCulture;
        var text = new StringBuilder();
        text.AppendLine("graft-compare (T11-8e): VaM's genitals graft mesh (plugin dump) against the genitals UV template's graft islands");
        text.AppendLine(c, $"dump: {Path.GetFileName(Dump.Source)}, mesh {Dump.Mesh ?? "?"}, UV set {Dump.UvSet ?? "?"}, dumped {Dump.DumpedAt ?? "?"}");
        text.AppendLine(c, $"mesh: {Dump.BaseVertexCount} vertices, {Dump.UvVertexCount} UV vertices, {Dump.Polygons.Length} polygons, materials {(Dump.MaterialNames.Length == 0 ? "(none named)" : string.Join(", ", Dump.MaterialNames))}");
        text.AppendLine(MaterialFound
            ? string.Create(c, $"drawn: {PolygonsDrawn} polygons of material {Options.Material}")
            : string.Create(c, $"drawn: all {PolygonsDrawn} polygons (no material named {Options.Material})"));
        if (PolygonsShifted > 0)
            text.AppendLine(c, $"note: {PolygonsShifted} polygons lay in another UV tile and were moved into 0..1");
        text.AppendLine(c, $"welds: {Dump.Welds.Length / 2} (graft vertex to body vertex){(Dump.GraftToBaseVertexCount > 0 ? $", body has {Dump.GraftToBaseVertexCount} vertices" : "")}; hidden body polygons: {Dump.HiddenPolygons.Length}");
        if (WeldUvs.Count > 0)
            text.AppendLine(c, $"welded UV vertices on the template's graft: {WeldsOnTemplate} of {WeldUvs.Count}");
        text.AppendLine(c, $"resolution: {Resolution} px, tolerance {Options.Tolerance} px at 4096");
        text.AppendLine();
        text.AppendLine(c, $"template graft: {TemplateTexels} texels in {TemplateIslands.Count} islands");
        text.AppendLine(c, $"mesh:           {BothTexels + MeshOnlyTexels} texels in {MeshIslands.Count} islands");
        text.AppendLine(c, $"both: {BothTexels}, mesh only: {MeshOnlyTexels} ({MeshOnlyFar} beyond the tolerance), template only: {TemplateOnlyTexels} ({TemplateOnlyFar} beyond the tolerance)");
        text.AppendLine(c, $"overlap (IoU): {Iou:0.0000}; differences beyond the tolerance: {DifferenceFraction:P2} of the template's graft (limit {Options.MaxDifference:P2})");
        text.AppendLine();
        text.AppendLine("template islands (bounds in px, share the mesh covers within the tolerance):");
        foreach (var i in TemplateIslands)
            text.AppendLine(c, $"  {i.Area,9} px  x {i.X0}-{i.X1}, y {i.Y0}-{i.Y1}  covered {i.Covered:P1}");
        text.AppendLine("mesh islands (share on the template within the tolerance):");
        foreach (var i in MeshIslands)
            text.AppendLine(c, $"  {i.Area,9} px  x {i.X0}-{i.X1}, y {i.Y0}-{i.Y1}  on template {i.Covered:P1}");
        text.AppendLine();
        text.AppendLine(Matches ? MatchLine : DifferentLine);
        return text.ToString();
    }

    private static readonly float[] BothColour = [0.75f, 0.75f, 0.75f];
    private static readonly float[] MeshOnlyColour = [1f, 0.15f, 0.1f];
    private static readonly float[] TemplateOnlyColour = [0.15f, 0.45f, 1f];
    private static readonly float[] WireColour = [1f, 0.95f, 0.1f];
    private static readonly float[] WeldColour = [1f, 0.2f, 1f];

    /// <summary>
    /// The review sheet: the masks compared (grey both, red mesh only, blue template only), the
    /// mesh's UV wire (yellow) over the template, and the welded vertices (magenta); then a close-up
    /// of the islands' area.
    /// </summary>
    public PlanarImage RenderSheet(PlanarImage template, int cellSize = 1024)
    {
        var n = Resolution;
        var diff = new PlanarImage(n, n, 3);
        for (var i = 0; i < n * n; i++)
        {
            bool m = Mesh[i] > 0.5f, t = Template[i] > 0.5f;
            var colour = m && t ? BothColour : m ? MeshOnlyColour : t ? TemplateOnlyColour : null;
            for (var ch = 0; ch < 3; ch++)
                diff[ch][i] = colour is null ? 0.08f : colour[ch];
        }
        var wire = UvWireframe.Overlay(template, Wire, (WireColour[0], WireColour[1], WireColour[2]), 0.8f);
        Dots(diff);
        Dots(wire);

        var sheet = new ReviewSheet("T11-8e graft mesh vs template: grey both, red mesh only, blue template only, yellow mesh wire, magenta welds", 2, cellSize);
        sheet.Add("masks compared", diff);
        sheet.Add("mesh UV wire over the template", wire);
        if (Bounds(n) is { } box)
        {
            sheet.Add("islands, close-up", SheetImages.Crop(diff, box.X, box.Y, box.W, box.H));
            sheet.Add("wire, close-up", SheetImages.Crop(wire, box.X, box.Y, box.W, box.H));
        }
        return sheet.Render();
    }

    private void Dots(PlanarImage image)
    {
        var n = Resolution;
        var r = Math.Max(1, n / 512);
        foreach (var (u, v) in WeldUvs)
        {
            int cx = (int)(u * n), cy = (int)((1 - v) * n);
            for (var y = Math.Max(0, cy - r); y <= Math.Min(n - 1, cy + r); y++)
            {
                for (var x = Math.Max(0, cx - r); x <= Math.Min(n - 1, cx + r); x++)
                {
                    for (var ch = 0; ch < 3; ch++)
                        image[ch][y * n + x] = WeldColour[ch];
                }
            }
        }
    }

    /// <summary>The bounds of both masks with a margin, or null when both are empty.</summary>
    private (int X, int Y, int W, int H)? Bounds(int n)
    {
        int x0 = n, y0 = n, x1 = -1, y1 = -1;
        for (var i = 0; i < n * n; i++)
        {
            if (Mesh[i] <= 0.5f && Template[i] <= 0.5f)
                continue;
            int x = i % n, y = i / n;
            x0 = Math.Min(x0, x);
            y0 = Math.Min(y0, y);
            x1 = Math.Max(x1, x);
            y1 = Math.Max(y1, y);
        }
        if (x1 < 0)
            return null;
        var margin = Math.Max(4, n / 64);
        x0 = Math.Max(0, x0 - margin);
        y0 = Math.Max(0, y0 - margin);
        x1 = Math.Min(n - 1, x1 + margin);
        y1 = Math.Min(n - 1, y1 + margin);
        return (x0, y0, x1 - x0 + 1, y1 - y0 + 1);
    }
}
