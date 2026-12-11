using System.Globalization;
using System.Text.Json;
using VarManager.Core.Shared;

namespace VarManager.Textures.Daz;

/// <summary>
/// A mesh dump the VaM plugin wrote (T2-5, <c>Saves/PluginData/VarManager/meshdump-&lt;uvset&gt;.json</c>,
/// format in docs/bridge.md and <see cref="MeshDump"/>). Read leniently: the plugin writes it, so a
/// BOM, comments, trailing commas and numbers written as strings are all accepted.
/// </summary>
public sealed class MeshDumpFile
{
    private MeshDumpFile(string source)
    {
        Source = source;
    }

    /// <summary>The file it was read from, for messages.</summary>
    public string Source { get; }

    public int SchemaVersion { get; private set; }

    public string? Atom { get; private set; }

    public string? Character { get; private set; }

    /// <summary>The UV set name VaM gives the character (DAZCharacter.UVname).</summary>
    public string? UvSet { get; private set; }

    /// <summary>"targetMesh" (the figure alone) or "dazMesh" (the character's mesh as is).</summary>
    public string? Mesh { get; private set; }

    public string? DumpedAt { get; private set; }

    /// <summary>Base vertex positions in VaM's units and axes, x, y, z interleaved.</summary>
    public float[] Positions { get; private set; } = [];

    public int BaseVertexCount => Positions.Length / 3;

    /// <summary>U, v per UV vertex, interleaved.</summary>
    public float[] Uvs { get; private set; } = [];

    public int UvVertexCount => Uvs.Length / 2;

    /// <summary>The base vertex of each UV vertex; -1 where the dump doesn't know.</summary>
    public int[] UvBaseVertex { get; private set; } = [];

    // Optional (T11-8e graft dump); empty when the dump has none.

    /// <summary>The mesh's material names, in VaM's order.</summary>
    public string[] MaterialNames { get; private set; } = [];

    /// <summary>Every polygon's corners as UV vertex indices (3 or 4 each).</summary>
    public int[][] Polygons { get; private set; } = [];

    /// <summary>Every polygon's material number (an index into <see cref="MaterialNames"/>), -1 when unknown; as long as <see cref="Polygons"/>.</summary>
    public int[] PolygonMaterial { get; private set; } = [];

    /// <summary>A graft's welds: (graft base vertex, base vertex of the mesh it is grafted to) pairs, interleaved.</summary>
    public int[] Welds { get; private set; } = [];

    /// <summary>The polygons of the mesh grafted to that the graft hides.</summary>
    public int[] HiddenPolygons { get; private set; } = [];

    /// <summary>The base vertex count of the mesh the graft is welded to; 0 when unknown.</summary>
    public int GraftToBaseVertexCount { get; private set; }

    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static MeshDumpFile Load(string path) => Parse(File.ReadAllText(path), path);

    /// <summary>Reads a dump from its text; throws <see cref="InvalidDataException"/> naming <paramref name="source"/> when it can't be used.</summary>
    public static MeshDumpFile Parse(string json, string source)
    {
        json = json.TrimStart('\uFEFF');
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, Options);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{source}: not a readable mesh dump ({e.Message})", e);
        }
        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new InvalidDataException($"{source}: not a mesh dump (no JSON object).");
            var dump = new MeshDumpFile(source)
            {
                SchemaVersion = Get(root, "schemaVersion") is { } v ? (int)Number(v, source, "schemaVersion") : 0,
            };
            if (dump.SchemaVersion < 1)
                throw new InvalidDataException($"{source}: not a mesh dump (no schemaVersion).");
            if (dump.SchemaVersion > MeshDump.SchemaVersion)
                throw new InvalidDataException($"{source}: a mesh dump of schema version {dump.SchemaVersion}; this version reads up to {MeshDump.SchemaVersion}. Update Var Manager.");
            dump.Atom = Text(root, "atom");
            dump.Character = Text(root, "character");
            dump.UvSet = Text(root, "uvSet");
            dump.Mesh = Text(root, "mesh");
            dump.DumpedAt = Text(root, "dumpedAt");

            dump.Positions = Floats(root, "positions", source);
            dump.Uvs = Floats(root, "uvs", source);
            if (dump.Positions.Length == 0 || dump.Positions.Length % 3 != 0)
                throw new InvalidDataException($"{source}: \"positions\" must hold x, y, z for every vertex ({dump.Positions.Length} numbers).");
            if (dump.Uvs.Length % 2 != 0)
                throw new InvalidDataException($"{source}: \"uvs\" must hold u, v for every UV vertex ({dump.Uvs.Length} numbers).");
            if (Get(root, "baseVertexCount") is { } count && (int)Number(count, source, "baseVertexCount") != dump.BaseVertexCount)
                throw new InvalidDataException($"{source}: baseVertexCount says {(int)Number(count, source, "baseVertexCount")}, \"positions\" holds {dump.BaseVertexCount}; the file is cut short or damaged.");

            if (Get(root, "uvVertexCount") is { } uvCount && (int)Number(uvCount, source, "uvVertexCount") != dump.UvVertexCount)
                throw new InvalidDataException($"{source}: uvVertexCount says {(int)Number(uvCount, source, "uvVertexCount")}, \"uvs\" holds {dump.UvVertexCount}; the file is cut short or damaged.");

            // Missing or short: the first BaseVertexCount UV vertices are the base vertices themselves.
            var bases = Get(root, "uvBaseVertex") is { } b ? FloatList(b, source, "uvBaseVertex") : [];
            dump.UvBaseVertex = new int[dump.UvVertexCount];
            for (var i = 0; i < dump.UvBaseVertex.Length; i++)
            {
                var value = i < bases.Length ? (int)bases[i] : (i < dump.BaseVertexCount ? i : -1);
                dump.UvBaseVertex[i] = value >= 0 && value < dump.BaseVertexCount ? value : -1;
            }
            ReadGraftFields(root, dump, source);
            return dump;
        }
    }

    /// <summary>The optional polygon, material and weld fields (T11-8e); each checked against the counts it indexes.</summary>
    private static void ReadGraftFields(JsonElement root, MeshDumpFile dump, string source)
    {
        if (Get(root, "materialNames") is { } names)
        {
            if (names.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"{source}: \"materialNames\" isn't a list.");
            dump.MaterialNames = names.EnumerateArray().Select(n => n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : n.GetRawText()).ToArray();
        }
        if (Get(root, "polygons") is { } polygons)
        {
            if (polygons.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"{source}: \"polygons\" isn't a list.");
            var list = new int[polygons.GetArrayLength()][];
            var i = 0;
            foreach (var polygon in polygons.EnumerateArray())
            {
                var corners = FloatList(polygon, source, "polygons");
                var indices = new int[corners.Length];
                for (var c = 0; c < corners.Length; c++)
                {
                    indices[c] = (int)corners[c];
                    if (indices[c] < 0 || indices[c] >= dump.UvVertexCount)
                        throw new InvalidDataException($"{source}: polygon {i} uses UV vertex {indices[c]}; the dump has {dump.UvVertexCount}.");
                }
                list[i++] = indices;
            }
            dump.Polygons = list;
        }
        dump.PolygonMaterial = Get(root, "polygonMaterial") is { } materials
            ? FloatList(materials, source, "polygonMaterial").Select(m => (int)m).ToArray()
            : [];
        if (dump.PolygonMaterial.Length != 0 && dump.PolygonMaterial.Length != dump.Polygons.Length)
            throw new InvalidDataException($"{source}: \"polygonMaterial\" holds {dump.PolygonMaterial.Length} values for {dump.Polygons.Length} polygons.");
        if (dump.PolygonMaterial.Length == 0)
            dump.PolygonMaterial = Enumerable.Repeat(-1, dump.Polygons.Length).ToArray();
        dump.Welds = Get(root, "welds") is { } welds ? FloatList(welds, source, "welds").Select(w => (int)w).ToArray() : [];
        if (dump.Welds.Length % 2 != 0)
            throw new InvalidDataException($"{source}: \"welds\" must hold pairs ({dump.Welds.Length} numbers).");
        dump.HiddenPolygons = Get(root, "hiddenPolygons") is { } hidden ? FloatList(hidden, source, "hiddenPolygons").Select(h => (int)h).ToArray() : [];
        dump.GraftToBaseVertexCount = Get(root, "graftToBaseVertexCount") is { } graftTo ? (int)Number(graftTo, source, "graftToBaseVertexCount") : 0;
    }

    private static JsonElement? Get(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind != JsonValueKind.Null)
                return property.Value;
        }
        return null;
    }

    private static string? Text(JsonElement root, string name) =>
        Get(root, name) is { } value ? (value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()) : null;

    private static float[] Floats(JsonElement root, string name, string source) =>
        Get(root, name) is { } value ? FloatList(value, source, name) : throw new InvalidDataException($"{source}: no \"{name}\" in the mesh dump.");

    private static float[] FloatList(JsonElement array, string source, string name)
    {
        if (array.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{source}: \"{name}\" isn't a list.");
        var result = new float[array.GetArrayLength()];
        var i = 0;
        foreach (var item in array.EnumerateArray())
            result[i++] = (float)Number(item, source, name);
        return result;
    }

    /// <summary>A JSON number, or a number written as a string the way VaM's SimpleJSON does.</summary>
    private static double Number(JsonElement value, string source, string name)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d))
            return d;
        if (value.ValueKind == JsonValueKind.String
            && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out d) && double.IsFinite(d))
            return d;
        throw new InvalidDataException($"{source}: \"{name}\" holds {value.GetRawText()}, not a number.");
    }
}
