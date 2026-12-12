using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VarManager.Core.TextureSets;

/// <summary>One map of a converted set: the tile and map type it is, and the file that holds it.</summary>
/// <param name="Tile">"face", "torso", "limbs", or "eyes" for an eye map.</param>
/// <param name="Map">"diffuse", "specular", "gloss", "normal", "roughness", "detail" or "decal".</param>
/// <param name="File">The file's name, in the record's folder. Sets that share a map name the same file.</param>
/// <param name="From">The source files it was made from, the main one first.</param>
public sealed record ConvertRecordMap(string Tile, string Map, string File, IReadOnlyList<string> From);

/// <summary>One converted set, complete: every map of it, the ones it shares with other sets included.</summary>
/// <param name="Name">The set's name ("hana", "hana_Pale"), or the make-up, lip or eye file's own name.</param>
/// <param name="Kind"><see cref="ConvertRecord.Skin"/>, <see cref="ConvertRecord.Makeup"/>, <see cref="ConvertRecord.Lips"/> or <see cref="ConvertRecord.Eyes"/>.</param>
public sealed record ConvertRecordSet(string Name, string Kind, IReadOnlyList<ConvertRecordMap> Maps);

/// <summary>
/// What a convert run wrote (T11-10): <c>&lt;name&gt;_outputs_&lt;hash&gt;.json</c>, every set with the file of each of its
/// maps. Outputs are named after their source files, so a name no longer says which tile and map it is, and
/// a map several sets share is one file: whatever uses a run's outputs reads this record. Runs of older
/// jobs have none; their names (<c>&lt;name&gt;_face_D_&lt;hash&gt;.png</c>) still say it.
/// </summary>
public sealed partial record ConvertRecord(IReadOnlyList<ConvertRecordSet> Sets)
{
    public const int SchemaVersion = 1;

    /// <summary>The set kinds: a skin's tiles, a make-up face, a lip map, an eye map.</summary>
    public const string Skin = "skin", Makeup = "makeup", Lips = "lips", Eyes = "eyes";

    /// <summary>The tile name of an eye map.</summary>
    public const string EyeTile = "eyes";

    /// <summary>The map type a converted roughness map has; VaM has no slot for it.</summary>
    public const string Roughness = "roughness";

    /// <summary>A record's file name is <c>&lt;name&gt;_outputs_&lt;hash&gt;.json</c>.</summary>
    public const string FileStem = "_outputs";

    [GeneratedRegex(@"_outputs_[0-9a-f]{6}\.json$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RecordName();

    public static bool IsRecord(string path) => RecordName().IsMatch(Path.GetFileName(path));

    /// <summary>The skin sets, in the order the run made them.</summary>
    public IEnumerable<ConvertRecordSet> SkinSets => Sets.Where(s => s.Kind == Skin);

    /// <summary>The set kind and map of a file by its name, or null when the run didn't write it as a map.</summary>
    public (ConvertRecordSet Set, ConvertRecordMap Map)? Find(string file)
    {
        var name = Path.GetFileName(file);
        foreach (var set in Sets)
        {
            foreach (var map in set.Maps)
            {
                if (string.Equals(map.File, name, StringComparison.OrdinalIgnoreCase))
                    return (set, map);
            }
        }
        return null;
    }

    public string ToJson()
    {
        var sets = new JsonArray();
        foreach (var set in Sets)
        {
            var maps = new JsonArray();
            foreach (var m in set.Maps)
                maps.Add(new JsonObject { ["tile"] = m.Tile, ["map"] = m.Map, ["file"] = m.File, ["from"] = new JsonArray([.. m.From.Select(f => (JsonNode)JsonValue.Create(f))]) });
            sets.Add(new JsonObject { ["name"] = set.Name, ["kind"] = set.Kind, ["maps"] = maps });
        }
        return new JsonObject { ["schemaVersion"] = SchemaVersion, ["sets"] = sets }
            .ToJsonString(new JsonSerializerOptions { WriteIndented = true }).Replace("\r\n", "\n");
    }

    /// <summary>What to tell the user when a run's record is there but can't be read.</summary>
    public const string UnreadableText = "The _outputs file can't be read, so which file is which map isn't known. Run the conversion again.";

    /// <summary>True when a record among a run's files is there but can't be read (a damaged file).</summary>
    public static bool HasUnreadable(IEnumerable<string> files) => files.Any(f => IsRecord(f) && System.IO.File.Exists(f) && Read(f) is null);

    /// <summary>
    /// Short names of the skin sets for a line to the user: the sets' names without the start they share
    /// ("pair_Ann", "pair_Bea" give "Ann", "Bea").
    /// </summary>
    public IReadOnlyList<string> SkinLabels()
    {
        var names = SkinSets.Select(s => s.Name).ToList();
        if (names.Count < 2)
            return names;
        var start = names.Min(n => n.Length);
        for (var i = 0; i < start; i++)
        {
            if (names.Any(n => char.ToLowerInvariant(n[i]) != char.ToLowerInvariant(names[0][i])))
                start = i;
        }
        // Back to a word's start in every name, and never a whole name.
        while (start > 0 && (names[0][start - 1] is not ('_' or ' ' or '-') || names.Any(n => n.Length <= start)))
            start--;
        return names.Select(n => n[start..]).ToList();
    }

    /// <summary>"2 skins (Ann, Bea)" when the run made several, for a notice; null when it made one.</summary>
    public string? SeveralSkins() => SkinLabels() is { Count: > 1 } labels ? $"{labels.Count} skins ({string.Join(", ", labels)})" : null;

    /// <summary>The records among a run's files, each with its folder; files that can't be read are passed over.</summary>
    public static IReadOnlyList<(string Folder, ConvertRecord Record)> ReadAll(IEnumerable<string> files)
    {
        var found = new List<(string, ConvertRecord)>();
        foreach (var file in files.Where(IsRecord))
        {
            if (Read(file) is { } record)
                found.Add((Path.GetDirectoryName(file) ?? "", record));
        }
        return found;
    }

    /// <summary>Reads a record leniently: null for a file that can't be read or isn't one; entries that lack something are left out.</summary>
    public static ConvertRecord? Read(string path)
    {
        try
        {
            return Parse(File.ReadAllText(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static ConvertRecord? Parse(string text)
    {
        JsonObject? root;
        try
        {
            root = JsonNode.Parse(text, null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
        if (root?["sets"] is not JsonArray array)
            return null;
        var sets = new List<ConvertRecordSet>();
        foreach (var s in array.OfType<JsonObject>())
        {
            if (Text(s["name"]) is not { } name || Text(s["kind"]) is not { } kind || s["maps"] is not JsonArray mapArray)
                continue;
            var maps = new List<ConvertRecordMap>();
            foreach (var m in mapArray.OfType<JsonObject>())
            {
                // Only a plain file name: a record never points outside its own folder.
                if (Text(m["tile"]) is { } tile && Text(m["map"]) is { } map && Text(m["file"]) is { Length: > 0 } file && file.IndexOfAny(['/', '\\', ':']) < 0)
                    maps.Add(new ConvertRecordMap(tile, map, file, m["from"] is JsonArray from ? from.Select(Text).OfType<string>().ToList() : []));
            }
            sets.Add(new ConvertRecordSet(name, kind, maps));
        }
        return new ConvertRecord(sets);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
