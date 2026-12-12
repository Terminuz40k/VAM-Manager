using System.Text;
using VarManager.Core.TextureSets;
using VarManager.Textures.Converter;
using VarManager.Textures.Normals;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Jobs;

/// <summary>One output set of a convert job: the inputs it reads, each with its route map and map type.</summary>
/// <param name="Name">The set's name: its review sheet and report, and the maps named after the set.</param>
/// <param name="Label">What tells it from the job's other sets (a variant's suffix, a character), or null for the only one.</param>
/// <param name="Inputs">Indices among the job's inputs, with <paramref name="Maps"/> and <paramref name="Types"/> in the same order.</param>
internal sealed record ConvertSetInputs(string Name, string? Label, IReadOnlyList<int> Inputs, IReadOnlyList<string> Maps, IReadOnlyList<MapType> Types)
{
    public int? Input(string map, MapType type)
    {
        for (var i = 0; i < Inputs.Count; i++)
        {
            if (Types[i] == type && string.Equals(Maps[i], map, StringComparison.OrdinalIgnoreCase))
                return Inputs[i];
        }
        return null;
    }

    public bool Has(MapType type) => Types.Contains(type);

    /// <summary>The maps the set's tiles come out with: diffuse, a normal map from normal or bump maps, and the scalar types.</summary>
    public IReadOnlyList<MapType> Layers =>
        Types.Select(t => t == MapType.Bump ? MapType.Normal : t).Append(MapType.Diffuse).Distinct().Order().ToList();
}

/// <summary>Tiles a set still has to convert, and which of their maps (the rest are shared with an earlier set).</summary>
internal sealed record ConvertWork(IReadOnlyList<VamTile> Tiles, IReadOnlyList<MapType> Layers, IReadOnlyList<string> Maps);

/// <summary>
/// Which map each output file holds, across the sets of one convert job (T11-10): what a tile reads (from
/// its correspondence), so a map whose source files are the same in two sets is converted and written once;
/// and the output's name, after the source file it was made from.
/// </summary>
internal sealed class ConvertLedger(IReadOnlyList<ConvertSetInputs> sets, IReadOnlyList<string> stems)
{
    /// <summary>
    /// A tile is named after one source file when that file's map gives at least this share of its texels.
    /// A V4 tile reads one map; a G3 face or torso nearly so; G3 limbs are half arms, half legs.
    /// </summary>
    public const double MainShare = 0.75;

    private readonly Dictionary<string, IReadOnlyList<string>> _reads = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string?> _main = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (ConvertRecordMap Map, string Set)> _written = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How the normal maps of a set are read, per set of normal maps, with the report's lines about it.</summary>
    public Dictionary<string, (NormalConvention Convention, List<string> Lines)> Conventions { get; } = new(StringComparer.Ordinal);

    private readonly List<(int Input, string File)> _made = [];

    /// <summary>Notes that a file was made from an input (by its index: two inputs can have the same file name).</summary>
    public void Made(int input, string file) => _made.Add((input, file));

    /// <summary>The files made from an input, in the order they were written.</summary>
    public IEnumerable<string> FilesOf(int input) => _made.Where(m => m.Input == input).Select(m => m.File).Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>True once a set has been converted.</summary>
    public bool HasSets => _reads.Count > 0;

    /// <summary>The tiles converted so far that read <paramref name="map"/>.</summary>
    public bool Reads(string tile, string map) => _reads.TryGetValue(tile, out var maps) && maps.Contains(map, StringComparer.OrdinalIgnoreCase);

    /// <summary>Notes which maps a converted tile reads, and the one most of it comes from.</summary>
    public void Learn(ConvertedTile tile)
    {
        var counts = new int[tile.Maps.Count];
        foreach (var m in tile.Map)
        {
            if (m >= 0)
                counts[m]++;
        }
        var total = counts.Sum(c => (long)c);
        _reads[tile.Tile.Name] = tile.Maps.Where((_, m) => counts[m] > 0).ToList();
        var most = counts.Length == 0 ? -1 : Array.IndexOf(counts, counts.Max());
        _main[tile.Tile.Name] = most >= 0 && total > 0 && counts[most] >= MainShare * total ? tile.Maps[most] : null;
    }

    /// <summary>
    /// The source files a tile's map is made from in a set, as a key: the same key, the same bytes. A normal
    /// map also depends on how the set's normal maps are read and on which of the two types the set has.
    /// </summary>
    private string Key(ConvertSetInputs set, string tile, MapType layer, string convention)
    {
        var types = layer == MapType.Normal ? new[] { MapType.Normal, MapType.Bump } : [layer];
        var key = new StringBuilder($"{tile}:{layer}");
        foreach (var map in _reads[tile])
        {
            foreach (var type in types)
                key.Append($"|{set.Input(map, type)}");
        }
        if (layer == MapType.Normal && set.Has(MapType.Normal))
            key.Append('|').Append(convention);
        return key.ToString();
    }

    /// <summary>
    /// What <paramref name="set"/> has to convert of <paramref name="tiles"/>, by the maps wanted; the tiles whose
    /// maps all exist already are left out, and so are the ones that read a map the set lacks (<paramref name="skipped"/>).
    /// </summary>
    public IReadOnlyList<ConvertWork> Work(ConvertSetInputs set, IReadOnlyList<VamTile> tiles, TileTable table, string convention, out IReadOnlyList<SkippedTile> skipped)
    {
        var have = set.Maps.Where((_, i) => set.Types[i] == MapType.Diffuse).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var left = new List<SkippedTile>();
        var work = new List<(VamTile Tile, IReadOnlyList<MapType> Layers)>();
        foreach (var tile in tiles)
        {
            var known = _reads.TryGetValue(tile.Name, out var reads);
            var lacking = (known ? reads! : SkinConverter.MapsOf(table, tile)).Where(m => !have.Contains(m)).ToList();
            if (lacking.Count > 0)
            {
                left.Add(new SkippedTile(tile.Name, lacking));
                continue;
            }
            var wanted = set.Layers.Where(l => !known || !_written.ContainsKey(Key(set, tile.Name, l, convention))).ToList();
            if (wanted.Count > 0)
                work.Add((tile, wanted));
        }
        skipped = left;
        // Tiles that want the same maps convert together. Their images: what the tiles read, or all of the
        // set's when a tile's reads aren't known yet.
        return work.GroupBy(w => string.Join(",", w.Layers)).Select(g =>
        {
            var groupTiles = g.Select(w => w.Tile).ToList();
            var maps = groupTiles.All(t => _reads.ContainsKey(t.Name))
                ? groupTiles.SelectMany(t => _reads[t.Name].Concat(SkinConverter.MapsOf(table, t))).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                : table.MapNames;
            return new ConvertWork(groupTiles, g.First().Layers, maps);
        }).ToList();
    }

    /// <summary>The source files of a tile's map in a set, the main one first; the main one is null when no single file is.</summary>
    private (int? Main, IReadOnlyList<int> All) Sources(ConvertSetInputs set, string tile, MapType layer)
    {
        var types = layer == MapType.Normal ? new[] { MapType.Normal, MapType.Bump } : [layer];
        var reads = _reads[tile];
        var all = reads.SelectMany(m => types.Select(t => set.Input(m, t))).OfType<int>().ToList();
        if (_main[tile] is not { } map)
            return (null, all);
        var main = types.Select(t => set.Input(map, t)).OfType<int>().ToList();
        // A normal map made of a normal and a bump map together has two sources.
        return main.Count == 1 ? (main[0], [main[0], .. all.Where(i => i != main[0])]) : (null, all);
    }

    /// <summary>
    /// The name of a tile's map, without its hash: <c>&lt;source file&gt;</c> for a diffuse,
    /// <c>&lt;source file&gt;_N</c>, <c>_S</c>, <c>_G</c>, <c>_R</c> for the others. The tile is added when the source
    /// gives two tiles, and the set when the job's sets make different maps from it. Without a single
    /// source: <c>&lt;set name&gt;_&lt;tile&gt;_&lt;type&gt;</c>.
    /// </summary>
    /// <param name="only">A variant's own input (a make-up face): a tile mostly made from another file is named after the set.</param>
    public string NameOf(ConvertSetInputs set, string tile, MapType layer, int? only = null)
    {
        var suffix = SkinMaps.Suffix(layer);
        if (Sources(set, tile, layer).Main is not { } main || (only is { } o && o != main))
            return $"{set.Name}_{tile}_{suffix}";
        var name = stems[main];
        if (_main.Any(m => !string.Equals(m.Key, tile, StringComparison.OrdinalIgnoreCase) && string.Equals(m.Value, _main[tile], StringComparison.OrdinalIgnoreCase)))
            name += "_" + tile;
        var key = Key(set, tile, layer, "");
        if (set.Label is { } label && sets.Any(other => Sources(other, tile, layer).Main == main && Key(other, tile, layer, "") != key))
            name += "_" + label;
        return layer == MapType.Diffuse || name.EndsWith("_" + suffix, StringComparison.OrdinalIgnoreCase) ? name : $"{name}_{suffix}";
    }

    /// <summary>Notes the file a tile's map was written to.</summary>
    public ConvertRecordMap Wrote(ConvertSetInputs set, string tile, MapType layer, string convention, string file, IReadOnlyList<JobInput> inputs)
    {
        var sources = Sources(set, tile, layer).All;
        if (sources.Count > 0)
            Made(sources[0], file);
        var map = new ConvertRecordMap(tile, MapName(layer), file, sources.Select(i => Path.GetFileName(inputs[i].Source)).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        _written.TryAdd(Key(set, tile, layer, convention), (map, set.Name));
        return map;
    }

    /// <summary>A map an earlier set wrote that is this set's too, and that set's name; null when there is none.</summary>
    public (ConvertRecordMap Map, string Set)? Shared(ConvertSetInputs set, string tile, MapType layer, string convention) =>
        _reads.ContainsKey(tile) && _written.TryGetValue(Key(set, tile, layer, convention), out var found) ? found : null;

    private static string MapName(MapType layer) => layer switch
    {
        MapType.Diffuse => TextureSlots.Diffuse,
        MapType.Normal or MapType.Bump => TextureSlots.Normal,
        MapType.Specular => TextureSlots.Specular,
        MapType.Gloss => TextureSlots.Gloss,
        _ => ConvertRecord.Roughness,
    };
}

/// <summary>Names for outputs from the names of the files they are made from (T11-10).</summary>
public static class SourceFileNames
{
    /// <summary>The longest name taken from a source file, so a set's deepest path stays within Windows' limits.</summary>
    public const int MaxLength = 80;

    /// <summary>
    /// One name per input: its file name as it is, without what a Windows file name can't hold. Inputs of
    /// the same name get their folder's name in front (<c>Tan_Face</c>), or a number when that doesn't tell them apart.
    /// </summary>
    /// <param name="sources">Full paths, or package entries (<c>...\Creator.Package.1.var:/Custom/...</c>).</param>
    public static IReadOnlyList<string> Of(IEnumerable<string> sources) => Of(sources.Select(s =>
    {
        var path = s.Replace('\\', '/');
        var parts = path[(path.LastIndexOf(":/", StringComparison.Ordinal) + 1)..].Split('/', StringSplitOptions.RemoveEmptyEntries);
        return (SetSources.NameOf(s), parts.Length > 1 ? parts[^2] : "");
    }).ToList());

    internal static IReadOnlyList<string> Of(IReadOnlyList<(string Name, string Folder)> files)
    {
        var names = files.Select(f => Clean(f.Name) is { Length: > 0 } clean ? clean : "image").ToList();
        var taken = new HashSet<string>(names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() == 1).Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
        var result = names.ToArray();
        foreach (var group in Enumerable.Range(0, names.Count).GroupBy(i => names[i], StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            var members = group.ToList();
            var withFolder = members.Select(i => Clean(files[i].Folder) is { Length: > 0 } folder ? Clean($"{folder}_{names[i]}") : names[i]).ToList();
            var useFolder = withFolder.Distinct(StringComparer.OrdinalIgnoreCase).Count() == members.Count && !withFolder.Any(taken.Contains);
            for (var k = 0; k < members.Count; k++)
            {
                var name = useFolder ? withFolder[k] : names[members[k]];
                var unique = name;
                for (var n = 2; !taken.Add(unique); n++)
                    unique = $"{name}_{n}";
                result[members[k]] = unique;
            }
        }
        return result;
    }

    /// <summary>The text with every character a file name can't hold as '-', without dots and spaces at its ends, at most <see cref="MaxLength"/> long.</summary>
    internal static string Clean(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(text.Select(c => invalid.Contains(c) || char.IsControl(c) ? '-' : c).ToArray()).Trim(' ', '.');
        if (clean.Length <= MaxLength)
            return clean;
        var length = char.IsHighSurrogate(clean[MaxLength - 1]) ? MaxLength - 1 : MaxLength;
        return clean[..length].TrimEnd(' ', '.');
    }
}
