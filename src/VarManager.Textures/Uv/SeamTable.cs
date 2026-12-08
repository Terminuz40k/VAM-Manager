namespace VarManager.Textures.Uv;

/// <summary>
/// One named seam: a connected chain of seam edges with the same name and part. Its samples are
/// <see cref="SeamTable"/> samples <c>SampleStart .. SampleStart + SampleCount − 1</c>, in walk order
/// (arc length rises along a branch; a branch point starts the next branch at its own arc length).
/// </summary>
/// <param name="Id">Index in <see cref="SeamTable.Seams"/>, stored in each sample.</param>
/// <param name="Label">Unique: name, part and side joined by '/', plus #2, #3… when a label repeats.</param>
/// <param name="Name">From the naming rules, for example <c>face|torso</c>.</param>
/// <param name="Part">From the naming rules, for example <c>neck</c>, or null.</param>
/// <param name="Side">left (+x on the DAZ figure, the character's left), right, or center.</param>
/// <param name="TileA">Index into <see cref="SeamTable.TileNames"/> of side A (the tile listed first in the tile table).</param>
/// <param name="TileB">Side B's tile; equal to <paramref name="TileA"/> for a seam inside one tile.</param>
/// <param name="EdgeCount">Mesh edges in the chain.</param>
/// <param name="LengthMm">Total 3D length of those edges.</param>
/// <param name="Color">Overlay color from the rules (#rrggbb), or null.</param>
public sealed record Seam(int Id, string Label, string Name, string? Part, string Side, int TileA, int TileB,
    int SampleStart, int SampleCount, int EdgeCount, float LengthMm, string? Color)
{
    public const string Left = "left";
    public const string Right = "right";
    public const string Center = "center";

    public bool CrossTile => TileA != TileB;
}

/// <summary>One sample pair: the same surface point on both sides of a seam.</summary>
/// <param name="PositionCm">3D position on the mesh (x, y, z in cm), from side A.</param>
public readonly record struct SeamSample(int Seam, int TileA, float UA, float VA, int TileB, float UB, float VB,
    float ArcLengthMm, int SurfaceA, int SurfaceB, int IslandA, int IslandB, float X, float Y, float Z);

/// <summary>
/// The seam table of one UV set (docs/phase2/SPEC.md 4.2): every mesh edge where the texture is cut
/// (the two polygons on it use different UVs, different tiles or different meshes), sampled at about
/// one texel spacing as pairs (tileA, uvA, tileB, uvB, arcLength, seamId). Seam leveling (SPEC 7),
/// tone checks across seams and the uv-wire overlay read it. Built by <see cref="SeamTableBuilder"/>,
/// cached by <see cref="SeamTableCache"/>.
/// </summary>
/// <remarks>
/// Samples are stored as parallel arrays (structure of arrays): a full G2F table has tens of
/// thousands of samples and consumers loop over one or two fields at a time. UVs are raw UV-set
/// coordinates in the tile (v up), the same as <see cref="UvTileMaps.TriangleUv"/>; island ids are
/// the same as <see cref="UvTileMaps.TriangleIsland"/> of that tile.
/// </remarks>
public sealed class SeamTable
{
    internal SeamTable(int resolution, string[] tileNames, string[] surfaceNames, IReadOnlyList<Seam> seams, int sampleCount)
    {
        Resolution = resolution;
        TileNames = tileNames;
        SurfaceNames = surfaceNames;
        Seams = seams;
        SampleSeam = new int[sampleCount];
        TileA = new int[sampleCount];
        TileB = new int[sampleCount];
        UvA = new float[2 * sampleCount];
        UvB = new float[2 * sampleCount];
        ArcLengthMm = new float[sampleCount];
        SurfaceA = new int[sampleCount];
        SurfaceB = new int[sampleCount];
        IslandA = new int[sampleCount];
        IslandB = new int[sampleCount];
        PositionCm = new float[3 * sampleCount];
    }

    /// <summary>The tile resolution the sample spacing was chosen for (about one texel).</summary>
    public int Resolution { get; }

    /// <summary>Tile names in tile-table order; samples and seams index into it.</summary>
    public string[] TileNames { get; }

    /// <summary>
    /// Surface (material group) names: the figure's groups, then the genitalia mesh's groups when it
    /// was included. Samples index into it.
    /// </summary>
    public string[] SurfaceNames { get; }

    public IReadOnlyList<Seam> Seams { get; }

    public int SampleCount => SampleSeam.Length;

    public int[] SampleSeam { get; }

    public int[] TileA { get; }

    public int[] TileB { get; }

    /// <summary>u, v of side A per sample (2 values).</summary>
    public float[] UvA { get; }

    /// <summary>u, v of side B per sample (2 values).</summary>
    public float[] UvB { get; }

    /// <summary>Distance along the seam from its start, in mm on the mesh.</summary>
    public float[] ArcLengthMm { get; }

    public int[] SurfaceA { get; }

    public int[] SurfaceB { get; }

    public int[] IslandA { get; }

    public int[] IslandB { get; }

    /// <summary>x, y, z in cm per sample (3 values).</summary>
    public float[] PositionCm { get; }

    public SeamSample this[int i] => new(SampleSeam[i], TileA[i], UvA[2 * i], UvA[2 * i + 1], TileB[i], UvB[2 * i], UvB[2 * i + 1],
        ArcLengthMm[i], SurfaceA[i], SurfaceB[i], IslandA[i], IslandB[i], PositionCm[3 * i], PositionCm[3 * i + 1], PositionCm[3 * i + 2]);

    /// <summary>The tile index named <paramref name="tile"/> (case-insensitive), or −1.</summary>
    public int TileIndex(string tile) =>
        Array.FindIndex(TileNames, t => string.Equals(t, tile, StringComparison.OrdinalIgnoreCase));

    /// <summary>Every seam with this name (for example <c>torso|limbs</c>: shoulders and hips, both sides).</summary>
    public IEnumerable<Seam> Named(string name) =>
        Seams.Where(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The seam with this label, or null.</summary>
    public Seam? Find(string label) =>
        Seams.FirstOrDefault(s => string.Equals(s.Label, label, StringComparison.OrdinalIgnoreCase));

    /// <summary>The sample indices of one seam.</summary>
    public IEnumerable<int> SamplesOf(Seam seam) => Enumerable.Range(seam.SampleStart, seam.SampleCount);

    internal void Write(BinaryWriter writer)
    {
        writer.Write(Resolution);
        CacheFile.WriteStrings(writer, TileNames);
        CacheFile.WriteStrings(writer, SurfaceNames);
        writer.Write(Seams.Count);
        foreach (var s in Seams)
        {
            writer.Write(s.Label);
            writer.Write(s.Name);
            writer.Write(s.Part ?? "");
            writer.Write(s.Side);
            writer.Write(s.TileA);
            writer.Write(s.TileB);
            writer.Write(s.SampleStart);
            writer.Write(s.SampleCount);
            writer.Write(s.EdgeCount);
            writer.Write(s.LengthMm);
            writer.Write(s.Color ?? "");
        }
        writer.Write(SampleCount);
        CacheFile.WriteInts(writer, SampleSeam);
        CacheFile.WriteInts(writer, TileA);
        CacheFile.WriteInts(writer, TileB);
        CacheFile.WriteFloats(writer, UvA);
        CacheFile.WriteFloats(writer, UvB);
        CacheFile.WriteFloats(writer, ArcLengthMm);
        CacheFile.WriteInts(writer, SurfaceA);
        CacheFile.WriteInts(writer, SurfaceB);
        CacheFile.WriteInts(writer, IslandA);
        CacheFile.WriteInts(writer, IslandB);
        CacheFile.WriteFloats(writer, PositionCm);
    }

    internal static SeamTable Read(BinaryReader reader)
    {
        var resolution = reader.ReadInt32();
        var tiles = CacheFile.ReadStrings(reader);
        var surfaces = CacheFile.ReadStrings(reader);
        if (resolution is < 1 or > 1 << 16)
            throw new InvalidDataException($"Resolution {resolution} is out of range.");
        var seamCount = reader.ReadInt32();
        if (seamCount is < 0 or > 1 << 20)
            throw new InvalidDataException($"Seam count {seamCount} is out of range.");
        var seams = new Seam[seamCount];
        for (var i = 0; i < seams.Length; i++)
        {
            var label = reader.ReadString();
            var name = reader.ReadString();
            var part = reader.ReadString();
            var side = reader.ReadString();
            int tileA = reader.ReadInt32(), tileB = reader.ReadInt32(), start = reader.ReadInt32(), count = reader.ReadInt32(), edges = reader.ReadInt32();
            var length = reader.ReadSingle();
            var color = reader.ReadString();
            seams[i] = new Seam(i, label, name, part.Length == 0 ? null : part, side, tileA, tileB, start, count, edges, length,
                color.Length == 0 ? null : color);
        }
        var sampleCount = reader.ReadInt32();
        if (sampleCount is < 0 or > 1 << 26)
            throw new InvalidDataException($"Sample count {sampleCount} is out of range.");
        var table = new SeamTable(resolution, tiles, surfaces, seams, sampleCount);
        CacheFile.ReadInto(reader, table.SampleSeam);
        CacheFile.ReadInto(reader, table.TileA);
        CacheFile.ReadInto(reader, table.TileB);
        CacheFile.ReadInto(reader, table.UvA);
        CacheFile.ReadInto(reader, table.UvB);
        CacheFile.ReadInto(reader, table.ArcLengthMm);
        CacheFile.ReadInto(reader, table.SurfaceA);
        CacheFile.ReadInto(reader, table.SurfaceB);
        CacheFile.ReadInto(reader, table.IslandA);
        CacheFile.ReadInto(reader, table.IslandB);
        CacheFile.ReadInto(reader, table.PositionCm);
        table.Validate();
        return table;
    }

    /// <summary>
    /// Throws when an index points outside its array or a seam's samples don't line up, so a damaged
    /// cache file is rebuilt instead of crashing a consumer later.
    /// </summary>
    internal void Validate()
    {
        var next = 0;
        foreach (var seam in Seams)
        {
            if (!InRange(seam.TileA, TileNames.Length) || !InRange(seam.TileB, TileNames.Length))
                throw new InvalidDataException($"Seam {seam.Id}: tile index out of range.");
            if (seam.SampleStart != next || seam.SampleCount < 0 || seam.SampleCount > SampleCount - next)
                throw new InvalidDataException($"Seam {seam.Id}: samples {seam.SampleStart}+{seam.SampleCount} don't follow on.");
            if (seam.EdgeCount < 0 || !float.IsFinite(seam.LengthMm) || seam.Side is not (Seam.Left or Seam.Right or Seam.Center))
                throw new InvalidDataException($"Seam {seam.Id}: bad edge count, length or side.");
            for (var i = seam.SampleStart; i < seam.SampleStart + seam.SampleCount; i++)
            {
                if (SampleSeam[i] != seam.Id)
                    throw new InvalidDataException($"Sample {i} names seam {SampleSeam[i]}, not {seam.Id}.");
            }
            next += seam.SampleCount;
        }
        if (next != SampleCount)
            throw new InvalidDataException($"The seams cover {next} of {SampleCount} samples.");
        for (var i = 0; i < SampleCount; i++)
        {
            if (!InRange(TileA[i], TileNames.Length) || !InRange(TileB[i], TileNames.Length)
                || !InRange(SurfaceA[i], SurfaceNames.Length) || !InRange(SurfaceB[i], SurfaceNames.Length)
                || IslandA[i] < 0 || IslandB[i] < 0 || !float.IsFinite(ArcLengthMm[i]))
                throw new InvalidDataException($"Sample {i}: index out of range.");
        }
        if (!AllFinite(UvA) || !AllFinite(UvB) || !AllFinite(PositionCm))
            throw new InvalidDataException("A UV or position is not a finite number.");
    }

    private static bool InRange(int index, int length) => index >= 0 && index < length;

    private static bool AllFinite(float[] values) => Array.TrueForAll(values, float.IsFinite);
}
