using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace VarManager.Textures.Daz;

/// <summary>
/// Reads DAZ .dsf files: figure and graft geometry, and UV sets (docs/phase2/SPEC.md 4.1, 15.3).
/// A .dsf is JSON, often gzip-compressed; the gzip magic bytes decide which. Files can be tens of
/// MB, so the JSON is parsed once into a <see cref="JsonDocument"/> (which indexes the raw bytes)
/// and read straight into flat arrays, never into an object per value.
/// </summary>
/// <remarks>
/// Parsing is lenient like the rest of the app's JSON (trailing commas, comments, a BOM, numbers
/// stored as strings). Anything structurally wrong throws <see cref="DsfFormatException"/> naming
/// the file. Only the first entry of each library is read: DAZ figure, graft and UV set files have
/// exactly one.
/// </remarks>
public static class DsfReader
{
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static DsfGeometry LoadGeometry(string path)
    {
        using var stream = OpenFile(path);
        return LoadGeometry(stream, path);
    }

    /// <summary>Loads from a stream (a file, or an entry in a product zip); <paramref name="name"/> is used in errors.</summary>
    public static DsfGeometry LoadGeometry(Stream stream, string name)
    {
        using var document = Parse(stream, name);
        var geometry = FirstOf(document.RootElement, "geometry_library", name);
        return ReadGeometry(geometry, name);
    }

    public static DsfUvSet LoadUvSet(string path)
    {
        using var stream = OpenFile(path);
        return LoadUvSet(stream, path);
    }

    /// <summary>Loads from a stream (a file, or an entry in a product zip); <paramref name="name"/> is used in errors.</summary>
    public static DsfUvSet LoadUvSet(Stream stream, string name)
    {
        using var document = Parse(stream, name);
        var uvSet = FirstOf(document.RootElement, "uv_set_library", name);
        return ReadUvSet(uvSet, name);
    }

    private static FileStream OpenFile(string path)
    {
        if (!File.Exists(path))
            throw new FileNotFoundException($"DSF file not found: {path}", path);
        return File.OpenRead(path);
    }

    /// <summary>Reads the whole stream, gunzips it if it starts with 1F 8B, and parses the JSON.</summary>
    private static JsonDocument Parse(Stream stream, string name)
    {
        byte[] bytes;
        try
        {
            using var raw = new MemoryStream();
            stream.CopyTo(raw);
            bytes = raw.ToArray();
            if (bytes.Length >= 2 && bytes[0] == 0x1F && bytes[1] == 0x8B)
            {
                using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                using var plain = new MemoryStream();
                gzip.CopyTo(plain);
                bytes = plain.ToArray();
            }
        }
        catch (InvalidDataException e)
        {
            throw new DsfFormatException(name, "the data is damaged", e);
        }

        var json = bytes.AsMemory();
        if (json.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            json = json[3..];
        try
        {
            return JsonDocument.Parse(json, Options);
        }
        catch (JsonException e)
        {
            throw new DsfFormatException(name, "not valid JSON: " + e.Message, e);
        }
    }

    private static JsonElement FirstOf(JsonElement root, string library, string name)
    {
        if (root.ValueKind != JsonValueKind.Object
            || !root.TryGetProperty(library, out var list)
            || list.ValueKind != JsonValueKind.Array
            || list.GetArrayLength() == 0)
            throw new DsfFormatException(name, $"has no {library}");
        var first = list[0];
        if (first.ValueKind != JsonValueKind.Object)
            throw new DsfFormatException(name, $"{library}[0] is not an object");
        return first;
    }

    private static DsfGeometry ReadGeometry(JsonElement g, string name)
    {
        var id = OptionalString(g, "id") ?? "";

        var vertexValues = Values(g, "vertices", name);
        var positions = new float[checked(vertexValues.GetArrayLength() * 3)];
        var i = 0;
        foreach (var vertex in vertexValues.EnumerateArray())
        {
            if (vertex.ValueKind != JsonValueKind.Array || vertex.GetArrayLength() < 3)
                throw new DsfFormatException(name, $"vertex {i / 3} is not [x, y, z]");
            positions[i++] = Float(vertex[0], name);
            positions[i++] = Float(vertex[1], name);
            positions[i++] = Float(vertex[2], name);
        }
        var vertexCount = positions.Length / 3;

        var materialGroups = Strings(Values(g, "polygon_material_groups", name), name);
        var polygonGroups = g.TryGetProperty("polygon_groups", out _)
            ? Strings(Values(g, "polygon_groups", name), name)
            : [];

        var polyValues = Values(g, "polylist", name);
        var polygonCount = polyValues.GetArrayLength();
        var polygonStart = new int[polygonCount + 1];
        var polygonGroup = new int[polygonCount];
        var materialGroup = new int[polygonCount];
        var corners = new List<int>(polygonCount * 4);
        var p = 0;
        foreach (var poly in polyValues.EnumerateArray())
        {
            if (poly.ValueKind != JsonValueKind.Array || poly.GetArrayLength() < 5)
                throw new DsfFormatException(name, $"polygon {p} is not [group, material, v0, v1, v2(, v3)]");
            polygonStart[p] = corners.Count;
            var k = 0;
            foreach (var value in poly.EnumerateArray())
            {
                var n = Int(value, name);
                if (k == 0)
                    polygonGroup[p] = n;
                else if (k == 1)
                    materialGroup[p] = n;
                else
                {
                    if ((uint)n >= (uint)vertexCount)
                        throw new DsfFormatException(name, $"polygon {p} uses vertex {n}; the mesh has {vertexCount}");
                    corners.Add(n);
                }
                k++;
            }
            if ((uint)materialGroup[p] >= (uint)materialGroups.Length)
                throw new DsfFormatException(name, $"polygon {p} uses material group {materialGroup[p]}; there are {materialGroups.Length}");
            p++;
        }
        polygonStart[polygonCount] = corners.Count;

        var defaultUvSet = OptionalString(g, "default_uv_set");
        DsfGraft? graft = null;
        if (g.TryGetProperty("graft", out var graftElement) && graftElement.ValueKind == JsonValueKind.Object)
            graft = ReadGraft(graftElement, vertexCount, name);

        return new DsfGeometry(id, positions, polygonStart, corners.ToArray(), polygonGroup, materialGroup,
            polygonGroups, materialGroups, defaultUvSet, graft);
    }

    private static DsfGraft ReadGraft(JsonElement graft, int graftVertexCount, string name)
    {
        var targetVertices = graft.TryGetProperty("vertex_count", out var vc) ? Int(vc, name) : 0;
        var targetPolygons = graft.TryGetProperty("poly_count", out var pc) ? Int(pc, name) : 0;

        int[] graftVertices = [], figureVertices = [], hidden = [];
        if (graft.TryGetProperty("vertex_pairs", out _))
        {
            var pairs = Values(graft, "vertex_pairs", name);
            graftVertices = new int[pairs.GetArrayLength()];
            figureVertices = new int[graftVertices.Length];
            var i = 0;
            foreach (var pair in pairs.EnumerateArray())
            {
                if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() < 2)
                    throw new DsfFormatException(name, $"graft vertex pair {i} is not [graft, figure]");
                graftVertices[i] = Int(pair[0], name);
                figureVertices[i] = Int(pair[1], name);
                if ((uint)graftVertices[i] >= (uint)graftVertexCount)
                    throw new DsfFormatException(name, $"graft vertex pair {i} uses graft vertex {graftVertices[i]}; the graft has {graftVertexCount}");
                i++;
            }
        }
        if (graft.TryGetProperty("hidden_polys", out _))
        {
            var values = Values(graft, "hidden_polys", name);
            hidden = new int[values.GetArrayLength()];
            var i = 0;
            foreach (var value in values.EnumerateArray())
                hidden[i++] = Int(value, name);
        }
        // Indices into the target figure must fit it, so a damaged graft fails here, naming the
        // file, and not later with an index error.
        if (figureVertices.FirstOrDefault(v => (uint)v >= (uint)targetVertices, -1) is var badVertex and >= 0)
            throw new DsfFormatException(name, $"a vertex pair names figure vertex {badVertex}; the target has {targetVertices}");
        if (hidden.FirstOrDefault(p => (uint)p >= (uint)targetPolygons, -1) is var badPolygon and >= 0)
            throw new DsfFormatException(name, $"hidden_polys names polygon {badPolygon}; the target has {targetPolygons}");
        return new DsfGraft(targetVertices, targetPolygons, graftVertices, figureVertices, hidden);
    }

    private static DsfUvSet ReadUvSet(JsonElement u, string name)
    {
        var id = OptionalString(u, "id") ?? name;
        var uvValues = Values(u, "uvs", name);
        var uvs = new float[checked(uvValues.GetArrayLength() * 2)];
        var i = 0;
        foreach (var uv in uvValues.EnumerateArray())
        {
            if (uv.ValueKind != JsonValueKind.Array || uv.GetArrayLength() < 2)
                throw new DsfFormatException(name, $"UV {i / 2} is not [u, v]");
            uvs[i++] = Float(uv[0], name);
            uvs[i++] = Float(uv[1], name);
        }
        var vertexCount = u.TryGetProperty("vertex_count", out var vc) ? Int(vc, name) : uvs.Length / 2;

        int[] polygons = [], vertices = [], indices = [];
        if (u.TryGetProperty("polygon_vertex_indices", out _))
        {
            var overrides = Values(u, "polygon_vertex_indices", name);
            var count = overrides.GetArrayLength();
            polygons = new int[count];
            vertices = new int[count];
            indices = new int[count];
            var k = 0;
            foreach (var entry in overrides.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Array || entry.GetArrayLength() < 3)
                    throw new DsfFormatException(name, $"polygon_vertex_indices entry {k} is not [polygon, vertex, uv]");
                polygons[k] = Int(entry[0], name);
                vertices[k] = Int(entry[1], name);
                indices[k] = Int(entry[2], name);
                k++;
            }
        }
        return new DsfUvSet(id, name, vertexCount, uvs, polygons, vertices, indices);
    }

    /// <summary>
    /// The array under <paramref name="property"/>: DAZ wraps most lists as { count, values }, but
    /// some (polygon_vertex_indices in many UV sets) are bare arrays.
    /// </summary>
    private static JsonElement Values(JsonElement parent, string property, string name)
    {
        if (!parent.TryGetProperty(property, out var element))
            throw new DsfFormatException(name, $"has no {property}");
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty("values", out var values))
            element = values;
        if (element.ValueKind != JsonValueKind.Array)
            throw new DsfFormatException(name, $"{property} is not a list");
        return element;
    }

    private static string[] Strings(JsonElement array, string name) =>
        array.EnumerateArray().Select(e => e.ValueKind == JsonValueKind.String
            ? e.GetString()!
            : throw new DsfFormatException(name, "a group name is not a string")).ToArray();

    private static string? OptionalString(JsonElement parent, string property) =>
        parent.TryGetProperty(property, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    private static float Float(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Number && float.IsFinite((float)e.GetDouble()))
            return (float)e.GetDouble();
        if (e.ValueKind == JsonValueKind.String
            && double.TryParse(e.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
            return float.IsFinite((float)parsed) ? (float)parsed : throw new DsfFormatException(name, $"\"{e.GetString()}\" is not a finite number");
        throw new DsfFormatException(name, $"expected a number, found {e.ValueKind}");
    }

    private static int Int(JsonElement e, string name)
    {
        if (e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out var n))
            return n;
        if (e.ValueKind == JsonValueKind.String
            && int.TryParse(e.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
            return n;
        throw new DsfFormatException(name, $"expected an integer, found {e}");
    }
}
