using System.Reflection;
using System.Text;
using System.Text.Json;

namespace VarManager.Textures.Converter;

/// <summary>The kinds of source map the converter reads (SPEC 15.7).</summary>
public enum MapType
{
    Diffuse,
    Specular,
    Gloss,
    Roughness,
    Normal,
    Bump,
}

/// <summary>
/// What a file name says about a map: the words that name map types and source maps, per route, and the
/// material preset channels per map type (T11-5). Loaded from <c>source-map-keywords.json</c>, so the
/// lists can grow without code changes.
/// </summary>
public sealed class SourceMapKeywords
{
    private static readonly Lazy<SourceMapKeywords> DefaultKeywords = new(LoadDefault);

    private readonly List<(MapType? Type, HashSet<string> Words, HashSet<string> Codes)> _types;
    private readonly Dictionary<string, Dictionary<string, string>> _routeWords;
    /// <summary>Preset channel names per map type, in priority order: the first one a surface has wins.</summary>
    private readonly List<(MapType Type, List<string> Channels)> _presetChannels;

    private SourceMapKeywords(List<(MapType?, HashSet<string>, HashSet<string>)> types,
        Dictionary<string, Dictionary<string, string>> routeWords, List<(MapType, List<string>)> presetChannels)
    {
        _types = types;
        _routeWords = routeWords;
        _presetChannels = presetChannels;
    }

    /// <summary>The lists from the embedded <c>source-map-keywords.json</c>.</summary>
    public static SourceMapKeywords Default => DefaultKeywords.Value;

    /// <summary>The routes that have map words.</summary>
    public IReadOnlyCollection<string> RouteIds => _routeWords.Keys;

    /// <summary>Word to map, for one route (case-insensitive); empty for an unknown route.</summary>
    public IReadOnlyDictionary<string, string> MapWords(string routeId) =>
        _routeWords.TryGetValue(routeId, out var words) ? words : new Dictionary<string, string>();

    /// <summary>
    /// Splits a file name (without extension) into words: at anything that isn't a letter or digit,
    /// where lower case turns upper (<c>BodyArms</c>), where letters and digits meet (<c>Arms00</c>), and
    /// before the last capital of a capital run followed by lower case (<c>EYEBump</c>).
    /// </summary>
    public static IReadOnlyList<string> Words(string name)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (!char.IsLetterOrDigit(c))
            {
                Flush();
                continue;
            }
            if (word.Length > 0)
            {
                var prev = word[^1];
                var next = i + 1 < name.Length ? name[i + 1] : '\0';
                var boundary = char.IsDigit(prev) != char.IsDigit(c)
                    || (char.IsLower(prev) && char.IsUpper(c))
                    || (char.IsUpper(prev) && char.IsUpper(c) && char.IsLower(next));
                if (boundary)
                    Flush();
            }
            word.Append(c);
        }
        Flush();
        return words;

        void Flush()
        {
            if (word.Length > 0)
                words.Add(word.ToString());
            word.Clear();
        }
    }

    /// <summary>
    /// The map type a file name's words give. The last word that names a type decides (types are
    /// suffixes); a short code such as <c>D</c> or <c>N</c> only counts as the last word before any
    /// numbers, so a prefix like <c>X3D</c> can't make a file diffuse. <paramref name="other"/> is true
    /// when that word names a type the converter leaves out (SSS, makeup, ...). Null and false when no
    /// word names a type.
    /// </summary>
    public MapType? TypeOf(IReadOnlyList<string> words, out bool other)
    {
        other = false;
        var lastText = -1;
        for (var i = words.Count - 1; i >= 0; i--)
            if (!IsNumber(words[i]))
            {
                lastText = i;
                break;
            }

        for (var i = words.Count - 1; i >= 0; i--)
        {
            foreach (var (type, typeWords, codes) in _types)
            {
                if (typeWords.Contains(words[i]) || (i == lastText && codes.Contains(words[i])))
                {
                    other = type is null;
                    return type;
                }
            }
        }
        return null;
    }

    /// <summary>The route map a file name's words name: the last word that names one; null when none does.</summary>
    public string? MapOf(string routeId, IReadOnlyList<string> words)
    {
        var mapWords = MapWords(routeId);
        for (var i = words.Count - 1; i >= 0; i--)
            if (mapWords.TryGetValue(words[i], out var map))
                return map;
        return null;
    }

    /// <summary>The last UDIM tile number (1001-1099) among the words; null when there is none.</summary>
    public static int? UdimOf(IReadOnlyList<string> words)
    {
        for (var i = words.Count - 1; i >= 0; i--)
            if (words[i].Length == 4 && IsNumber(words[i]) && int.Parse(words[i]) is >= 1001 and <= 1099 and var tile)
                return tile;
        return null;
    }

    /// <summary>The map type a material preset channel holds, from any of its names; null for channels the converter doesn't read.</summary>
    public MapType? TypeOfChannel(IEnumerable<string> channelNames)
    {
        var names = channelNames.ToList();
        foreach (var (type, channels) in _presetChannels)
            if (names.Any(n => channels.Contains(n, StringComparer.OrdinalIgnoreCase)))
                return type;
        return null;
    }

    /// <summary>
    /// The rank of a channel within its type's list (0 = preferred). Iray skins fill several channels
    /// of one type (Glossy Layered Weight and Dual Lobe Specular Weight, say); a surface's image of a
    /// type is the one in its best-ranked channel.
    /// </summary>
    public int ChannelRank(MapType type, IEnumerable<string> channelNames)
    {
        var channels = _presetChannels.First(p => p.Type == type).Channels;
        var names = channelNames.ToList();
        var rank = channels.FindIndex(c => names.Contains(c, StringComparer.OrdinalIgnoreCase));
        return rank < 0 ? int.MaxValue : rank;
    }

    /// <summary>Reads keyword lists from a JSON document in the format of <c>source-map-keywords.json</c>.</summary>
    public static SourceMapKeywords Parse(string json)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = doc.RootElement;
        if (!root.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != 1)
            throw new InvalidDataException("Unknown source map keywords schemaVersion.");

        var types = new List<(MapType?, HashSet<string>, HashSet<string>)>();
        foreach (var t in Array(root, "types"))
            types.Add((ParseType(t.GetProperty("type").GetString()), Set(t, "words"), Set(t, "codes")));
        if (root.TryGetProperty("other", out var other))
            types.Add((null, Set(other, "words"), Set(other, "codes")));
        CheckUnique(types.SelectMany(t => t.Item2.Concat(t.Item3).Distinct(StringComparer.OrdinalIgnoreCase)), "type word");

        var routes = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in Array(root, "routes"))
        {
            var id = r.GetProperty("id").GetString() ?? throw new InvalidDataException("A keyword route has no id.");
            var words = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var map in r.GetProperty("maps").EnumerateObject())
                foreach (var word in map.Value.EnumerateArray().Select(w => w.GetString() ?? ""))
                    if (!words.TryAdd(word, map.Name))
                        throw new InvalidDataException($"Route {id}: the word {word} names more than one map.");
            routes[id] = words;
        }

        var presetChannels = new List<(MapType, List<string>)>();
        foreach (var p in Array(root, "presetChannels"))
            presetChannels.Add((ParseType(p.GetProperty("type").GetString()) ?? throw new InvalidDataException("A preset channel list has no type."),
                Array(p, "channels").Select(c => c.GetString() ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList()));
        CheckUnique(presetChannels.SelectMany(p => p.Item2), "preset channel");

        return new SourceMapKeywords(types, routes, presetChannels);
    }

    private static MapType? ParseType(string? name) =>
        Enum.TryParse<MapType>(name, ignoreCase: true, out var type) ? type : throw new InvalidDataException($"Unknown map type {name}.");

    private static void CheckUnique(IEnumerable<string> words, string what)
    {
        var twice = words.GroupBy(w => w, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (twice is not null)
            throw new InvalidDataException($"The {what} {twice.Key} is listed for more than one type.");
    }

    private static bool IsNumber(string word) => word.Length > 0 && word.All(char.IsAsciiDigit);

    private static IEnumerable<JsonElement> Array(JsonElement e, string name) =>
        e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];

    private static HashSet<string> Set(JsonElement e, string name) =>
        new(Array(e, name).Select(s => s.GetString() ?? ""), StringComparer.OrdinalIgnoreCase);

    private static SourceMapKeywords LoadDefault()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("source-map-keywords.json", StringComparison.OrdinalIgnoreCase));
        using var stream = assembly.GetManifestResourceStream(name)!;
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
}
