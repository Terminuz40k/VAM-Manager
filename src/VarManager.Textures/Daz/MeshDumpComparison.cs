using System.Globalization;
using System.Text;

namespace VarManager.Textures.Daz;

/// <summary>
/// Compares a plugin mesh dump (<see cref="MeshDumpFile"/>) with a .dsf figure and UV set (T2-5):
/// the largest position difference per vertex, and the largest UV difference both ways (every UV
/// VaM has is in the .dsf set, and every UV the .dsf set gives a corner is in VaM's).
/// </summary>
/// <remarks>
/// VaM holds the mesh in Unity's units and axes, the .dsf in cm. The comparison tries the plain
/// conversions (1 or 100 units per cm, each axis as is or mirrored) and uses the one that fits
/// best, and says which. UVs are compared as they are and with v flipped, the same way. Vertices
/// are matched by index: VaM keeps the .dsf vertex order, and if it doesn't, the position
/// difference shows it.
/// </remarks>
public static class MeshDumpComparison
{
    /// <summary>The report line that starts a failed comparison.</summary>
    public const string DifferentLine = "RESULT: DIFFERENT";

    public const double DefaultMaxPositionCm = 0.01;
    public const double DefaultMaxUv = 0.0001;

    public static MeshDumpComparisonResult Compare(MeshDumpFile dump, DsfGeometry figure, DsfUvSet uvSet)
    {
        var vertexCount = figure.VertexCount;
        if (dump.BaseVertexCount < vertexCount)
            throw new InvalidDataException($"{Path.GetFileName(dump.Source)} has {dump.BaseVertexCount} vertices and {figure.Id} has {vertexCount}: "
                + "not the same mesh. Dump a Person with this figure, or compare with the figure the character is built on.");
        var notes = new List<string>();
        if (dump.BaseVertexCount > vertexCount)
            notes.Add($"the dump has {dump.BaseVertexCount} vertices, the figure {vertexCount}; compared the first {vertexCount} (grafts come after the figure)");

        var (mapping, maxPosition, meanPosition, worstVertex) = ComparePositions(dump.Positions, figure.Positions, vertexCount);

        // The UVs .dsf corners actually use, per vertex (a seam vertex has more than one).
        var cornerUvs = uvSet.CornerUvIndices(figure);
        var dsfUvs = new List<int>[vertexCount];
        for (var c = 0; c < cornerUvs.Length; c++)
        {
            var v = figure.CornerVertices[c];
            var list = dsfUvs[v] ??= [];
            if (!list.Contains(cornerUvs[c]))
                list.Add(cornerUvs[c]);
        }
        var dumpUvs = new List<int>[vertexCount];
        var unmapped = 0;
        for (var i = 0; i < dump.UvVertexCount; i++)
        {
            var b = dump.UvBaseVertex[i];
            if (b < 0)
                unmapped++;
            else if (b < vertexCount)
                (dumpUvs[b] ??= []).Add(i);
        }

        var plain = CompareUvs(dump.Uvs, uvSet, dsfUvs, dumpUvs, flipV: false);
        var flipped = CompareUvs(dump.Uvs, uvSet, dsfUvs, dumpUvs, flipV: true);
        // Pick by the worse of the two directions, so a flip can't hide a missing seam.
        var uv = Math.Max(flipped.Max, flipped.MaxMissing) < Math.Max(plain.Max, plain.MaxMissing) ? flipped : plain;

        return new MeshDumpComparisonResult
        {
            DumpName = Path.GetFileName(dump.Source),
            Character = dump.Character,
            VamUvSet = dump.UvSet,
            Mesh = dump.Mesh,
            DumpVertexCount = dump.BaseVertexCount,
            DumpUvVertexCount = dump.UvVertexCount,
            FigureId = figure.Id,
            FigureVertexCount = vertexCount,
            UvSetId = uvSet.Id,
            UvSetName = Path.GetFileName(uvSet.Source),
            PositionMapping = mapping,
            MaxPositionDifference = maxPosition,
            MeanPositionDifference = meanPosition,
            WorstVertex = worstVertex,
            UvFlipped = uv.FlipV,
            MaxUvDifference = uv.Max,
            WorstUvVertex = uv.WorstDumpUv,
            MaxUvMissing = uv.MaxMissing,
            WorstMissingVertex = uv.WorstMissingVertex,
            ComparedUvVertices = uv.Compared,
            UnmappedUvVertices = unmapped,
            Notes = notes,
        };
    }

    private static readonly (string Name, float Scale, float X, float Y, float Z)[] Mappings = BuildMappings();

    private static (string, float, float, float, float)[] BuildMappings()
    {
        var list = new List<(string, float, float, float, float)>();
        foreach (var scale in new[] { 1f, 100f })
        {
            for (var flips = 0; flips < 8; flips++)
            {
                float x = (flips & 1) != 0 ? -1 : 1, y = (flips & 2) != 0 ? -1 : 1, z = (flips & 4) != 0 ? -1 : 1;
                var mirrored = string.Join(", ", new[] { (x, "x"), (y, "y"), (z, "z") }.Where(a => a.Item1 < 0).Select(a => a.Item2));
                var name = (scale == 1 ? "dump in cm" : "dump in m, times 100") + (mirrored.Length == 0 ? "" : ", " + mirrored + " mirrored");
                list.Add((name, scale, x * scale, y * scale, z * scale));
            }
        }
        return [.. list];
    }

    private static (string Mapping, double Max, double Mean, int Worst) ComparePositions(float[] dump, float[] dsf, int count)
    {
        var best = (Mapping: "", Max: double.MaxValue, Mean: double.MaxValue, Worst: -1);
        foreach (var m in Mappings)
        {
            double max = 0, sum = 0;
            var worst = 0;
            for (var v = 0; v < count; v++)
            {
                double dx = dump[3 * v] * m.X - dsf[3 * v], dy = dump[3 * v + 1] * m.Y - dsf[3 * v + 1], dz = dump[3 * v + 2] * m.Z - dsf[3 * v + 2];
                var d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                sum += d;
                if (d > max)
                {
                    max = d;
                    worst = v;
                }
            }
            var mean = count == 0 ? 0 : sum / count;
            if (mean < best.Mean)
                best = (m.Name, max, mean, worst);
        }
        return best;
    }

    private sealed record UvResult(bool FlipV, double Max, int WorstDumpUv, double MaxMissing, int WorstMissingVertex, int Compared);

    private static UvResult CompareUvs(float[] dumpUvs, DsfUvSet uvSet, List<int>[] dsfUvs, List<int>[] dumpByVertex, bool flipV)
    {
        double Distance(int dumpUv, int dsfUv)
        {
            double du = dumpUvs[2 * dumpUv] - uvSet.U(dsfUv);
            double dv = (flipV ? 1 - dumpUvs[2 * dumpUv + 1] : dumpUvs[2 * dumpUv + 1]) - uvSet.V(dsfUv);
            return Math.Sqrt(du * du + dv * dv);
        }

        double max = 0, maxMissing = 0;
        int worst = -1, worstMissing = -1, compared = 0;
        for (var v = 0; v < dsfUvs.Length; v++)
        {
            var mine = dumpByVertex[v];
            var theirs = dsfUvs[v];
            if (mine is null || theirs is null)
            {
                // A vertex no polygon uses has no UV in the .dsf; one VaM has no UV for is missing.
                if (theirs is not null && maxMissing < double.PositiveInfinity)
                {
                    maxMissing = double.PositiveInfinity;
                    worstMissing = v;
                }
                continue;
            }
            foreach (var i in mine)
            {
                compared++;
                var d = theirs.Min(t => Distance(i, t));
                if (d > max)
                {
                    max = d;
                    worst = i;
                }
            }
            foreach (var t in theirs)
            {
                var d = mine.Min(i => Distance(i, t));
                if (d > maxMissing)
                {
                    maxMissing = d;
                    worstMissing = v;
                }
            }
        }
        return new UvResult(flipV, max, worst, maxMissing, worstMissing, compared);
    }
}

/// <summary>What <see cref="MeshDumpComparison.Compare"/> found.</summary>
public sealed class MeshDumpComparisonResult
{
    public string DumpName { get; init; } = "";
    public string? Character { get; init; }
    public string? VamUvSet { get; init; }
    public string? Mesh { get; init; }
    public int DumpVertexCount { get; init; }
    public int DumpUvVertexCount { get; init; }
    public string FigureId { get; init; } = "";
    public int FigureVertexCount { get; init; }
    public string UvSetId { get; init; } = "";
    public string UvSetName { get; init; } = "";

    /// <summary>How the dump's positions were turned into cm: "dump in m, times 100, x mirrored".</summary>
    public string PositionMapping { get; init; } = "";

    /// <summary>The largest distance between a dump vertex and the same .dsf vertex, in cm.</summary>
    public double MaxPositionDifference { get; init; }

    public double MeanPositionDifference { get; init; }

    public int WorstVertex { get; init; }

    /// <summary>True when the dump's v had to be flipped (1 − v) to fit.</summary>
    public bool UvFlipped { get; init; }

    /// <summary>The largest distance, in UV units, from a dump UV to the nearest .dsf UV of the same vertex.</summary>
    public double MaxUvDifference { get; init; }

    public int WorstUvVertex { get; init; }

    /// <summary>
    /// The largest distance from a UV the .dsf gives a corner to the nearest dump UV of the same
    /// vertex: catches a seam VaM doesn't have. Infinity when a used vertex has no UV in the dump.
    /// </summary>
    public double MaxUvMissing { get; init; }

    public int WorstMissingVertex { get; init; }

    public int ComparedUvVertices { get; init; }

    /// <summary>UV vertices in the dump without a base vertex: they can't be compared, so the result is DIFFERENT.</summary>
    public int UnmappedUvVertices { get; init; }

    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>The larger of the two UV differences.</summary>
    public double MaxUvBothWays => Math.Max(MaxUvDifference, MaxUvMissing);

    public bool Matches(double maxPositionCm, double maxUv) =>
        MaxPositionDifference <= maxPositionCm && MaxUvBothWays <= maxUv && UnmappedUvVertices == 0 && ComparedUvVertices > 0;

    /// <summary>Why the result is DIFFERENT, or null when it matches.</summary>
    public string? DifferenceReason(double maxPositionCm, double maxUv)
    {
        var reasons = new List<string>();
        if (MaxPositionDifference > maxPositionCm)
            reasons.Add("positions differ");
        if (ComparedUvVertices == 0)
            reasons.Add("the dump has no UVs to compare");
        else if (MaxUvBothWays > maxUv)
            reasons.Add("UVs differ");
        if (UnmappedUvVertices > 0)
            reasons.Add($"{UnmappedUvVertices} UV vertices in the dump have no base vertex and could not be compared");
        return reasons.Count == 0 ? null : string.Join("; ", reasons);
    }

    /// <summary>The report: what was compared, the differences, and a RESULT line.</summary>
    public string Describe(double maxPositionCm = MeshDumpComparison.DefaultMaxPositionCm, double maxUv = MeshDumpComparison.DefaultMaxUv)
    {
        var text = new StringBuilder();
        void Line(FormattableString line) => text.Append(line.ToString(CultureInfo.InvariantCulture)).Append('\n');
        Line($"Mesh dump: {DumpName} (character {Character ?? "?"}, VaM UV set {VamUvSet ?? "?"}, mesh {Mesh ?? "?"})");
        Line($"  {DumpVertexCount} vertices, {DumpUvVertexCount} UV vertices");
        Line($"Figure: {FigureId}, {FigureVertexCount} vertices; UV set: {UvSetId} ({UvSetName})");
        Line($"Positions: {PositionMapping}");
        Line($"Max position difference: {MaxPositionDifference:0.######} cm (vertex {WorstVertex}); mean {MeanPositionDifference:0.######} cm");
        Line($"UVs: {(UvFlipped ? "v flipped (1 - v)" : "as is")}, {ComparedUvVertices} UV vertices compared");
        Line($"Max UV difference: {MaxUvDifference:0.########}{(WorstUvVertex < 0 ? "" : $" (dump UV vertex {WorstUvVertex})")}");
        Line($"Max UV difference, .dsf to dump: {(double.IsPositiveInfinity(MaxUvMissing) ? "a vertex has no UV in the dump" : MaxUvMissing.ToString("0.########", CultureInfo.InvariantCulture))}{(WorstMissingVertex < 0 ? "" : $" (vertex {WorstMissingVertex})")}");
        foreach (var note in Notes)
            Line($"note: {note}");
        Line($"(The check compares the UVs at each vertex, not which face uses which UV. A flipped v or mirrored axes still count as a match; they are named above.)");
        var reason = DifferenceReason(maxPositionCm, maxUv);
        Line(reason is null
            ? (FormattableString)$"RESULT: MATCH (limits: position {maxPositionCm} cm, UV {maxUv})"
            : $"{MeshDumpComparison.DifferentLine} (limits: position {maxPositionCm} cm, UV {maxUv}): {reason}");
        return text.ToString();
    }
}
