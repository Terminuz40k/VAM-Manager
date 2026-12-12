namespace VarManager.Textures.Converter;

/// <summary>One character of a set: the words its files' names start with.</summary>
/// <param name="Label">The name start as written, as a file name stem ("Anna").</param>
public sealed record SetCharacter(string Label, IReadOnlyList<string> Words);

/// <summary>
/// The characters of a texture set that holds several plain heads (T11-10): two characters who share one
/// body, say. Heads whose names differ in the part before the map word (<c>AnnaHeadA</c>, <c>BeaHeadA</c>) are
/// characters of their own; heads named alike there (<c>skin_FACE</c>, <c>skin_FACE_Tan</c>), or whose name
/// starts with the map word, are variants of one character, as in every other set.
/// </summary>
public sealed class SetCharacters
{
    private readonly int _common;

    private SetCharacters(IReadOnlyList<SetCharacter> all)
    {
        All = all;
        var common = 0;
        while (all.All(c => c.Words.Count > common && Same(c.Words[common], all[0].Words[common])))
            common++;
        _common = common;
    }

    /// <summary>Two or more characters, in the order of their first head.</summary>
    public IReadOnlyList<SetCharacter> All { get; }

    /// <summary>The characters of the heads named <paramref name="heads"/>, or null when they are all one character's.</summary>
    public static SetCharacters? Find(TileTable route, IEnumerable<string> heads, SourceMapKeywords? keywords = null)
    {
        keywords ??= SourceMapKeywords.Default;
        var starts = heads.Select(h => Start(route, h, keywords)).ToList();
        // A head without a name of its own before the map word (Face.jpg, 01_Face.jpg) says nothing about characters.
        if (starts.Count < 2 || starts.Any(s => !s.Any(w => w.Any(char.IsLetter))))
            return null;
        var roots = new List<int>();
        foreach (var i in Enumerable.Range(0, starts.Count).OrderBy(i => starts[i].Count).ThenBy(i => i))
        {
            if (!roots.Any(r => StartsWith(starts[i], starts[r])))
                roots.Add(i);
        }
        if (roots.Count < 2)
            return null;
        var names = heads.ToList();
        return new SetCharacters(roots.Order().Select(r => new SetCharacter(Label(names[r], starts[r]), starts[r])).ToList());
    }

    /// <summary>
    /// The character a file belongs to, as an index into <see cref="All"/>: the one whose name start it has,
    /// else the only one whose own words are in its name; null for a file the characters share.
    /// </summary>
    public int? OwnerOf(string name)
    {
        var words = SourceMapKeywords.Words(name);
        var start = Enumerable.Range(0, All.Count).Where(i => StartsWith(words, All[i].Words)).OrderByDescending(i => All[i].Words.Count).ToList();
        if (start.Count > 0)
            return start[0];
        var named = Enumerable.Range(0, All.Count).Where(i =>
        {
            var own = All[i].Words.Skip(_common).ToList();
            return own.Any(w => w.Any(char.IsLetter))
                && Enumerable.Range(0, Math.Max(0, words.Count - own.Count + 1)).Any(at => own.Select((w, k) => Same(words[at + k], w)).All(x => x));
        }).ToList();
        return named.Count == 1 ? named[0] : null;
    }

    /// <summary>The words of a file name before the first word (or UDIM number) that names a map; all of them when none does.</summary>
    private static IReadOnlyList<string> Start(TileTable route, string name, SourceMapKeywords keywords)
    {
        var words = SourceMapKeywords.Words(name);
        var map = keywords.MapWords(route.RouteId);
        var udim = route.Udim.Count > 0 || route.IgnoredUdim.Count > 0;
        for (var i = 0; i < words.Count; i++)
        {
            if (map.ContainsKey(words[i]) || (udim && SourceMapKeywords.UdimOf([words[i]]) is not null))
                return words.Take(i).ToList();
        }
        return words;
    }

    /// <summary>The name's text up to the end of its last start word, as a file name stem.</summary>
    private static string Label(string name, IReadOnlyList<string> start)
    {
        var end = 0;
        foreach (var word in start)
            end = name.IndexOf(word, end, StringComparison.Ordinal) + word.Length;
        var label = SetClassifier.FileStem(name[..end]);
        return label.Length > 0 ? label : "character";
    }

    private static bool StartsWith(IReadOnlyList<string> words, IReadOnlyList<string> start) =>
        words.Count >= start.Count && start.Select((w, i) => Same(words[i], w)).All(x => x);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
