namespace VarManager.Textures.Converter;

/// <summary>One character of a set: the words its files' names start with.</summary>
/// <param name="Label">The name start as written, as a file name stem ("Anna").</param>
public sealed record SetCharacter(string Label, IReadOnlyList<string> Words);

/// <summary>
/// The characters of a texture set that holds several plain heads (T11-10): two characters who share one
/// body, say. Heads whose names differ in the part before the map word (<c>AnnaHeadA</c>, <c>BeaHeadA</c>) are
/// characters of their own; heads named alike there (<c>skin_FACE</c>, <c>skin_FACE_Tan</c>), or whose name
/// starts with the map word, are variants of one character, as in every other set. So is a head that would
/// have no body: every character must come out with the same maps of the rest of the skin, its own or shared.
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

    /// <summary>
    /// The characters, in the order of their first head. One: the set's other heads are variants of it
    /// (<c>AnnHead</c>, <c>GlamHead</c> and <c>AnnTorso</c>: only Ann has a body).
    /// </summary>
    public IReadOnlyList<SetCharacter> All { get; }

    /// <summary>True for two or more characters.</summary>
    public bool IsSeveral => All.Count > 1;

    /// <summary>
    /// True when the characters share the whole body: their heads' names alone can't tell two characters
    /// from one whose second head is a make-up face, so whatever lists the set says so.
    /// </summary>
    public bool MayBeOne { get; private init; }

    /// <summary>What to do when the second head is a make-up face after all (<see cref="MayBeOne"/>), naming it.</summary>
    public static string MayBeOneNote(string head) =>
        $"If {head} is the same face with make-up, class it as make-up instead: it then gets a make-up detail map too.";

    /// <summary>The characters of the heads named <paramref name="heads"/>, or null when their names tell no character from another.</summary>
    /// <param name="maps">The set's other images with their classes: which of the heads have a body.</param>
    public static SetCharacters? Find(TileTable route, IEnumerable<string> heads, IEnumerable<(string Name, SetClass Class)> maps, SourceMapKeywords? keywords = null)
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
        var kept = roots.Order().Select(r => new SetCharacter(Label(names[r], starts[r]), starts[r])).ToList();
        var faceMap = SetClassifier.FaceMap(route, keywords);
        var body = maps.Where(m => m.Class.Map is { } map && m.Class.Kind is not (SetKind.Makeup or SetKind.Lips)
            && !string.Equals(map, faceMap, StringComparison.OrdinalIgnoreCase)).ToList();
        // A head left out gives its files back to the others (as shared ones), so the rest is looked at again.
        while (true)
        {
            var characters = new SetCharacters(kept);
            var left = characters.WithBody(body, out var shared);
            if (left.Count == kept.Count)
                return new SetCharacters(kept) { MayBeOne = kept.Count > 1 && shared };
            kept = left;
        }
    }

    /// <summary>The characters that have every map of the body the others have; <paramref name="shared"/>: none has one of its own.</summary>
    private List<SetCharacter> WithBody(IReadOnlyList<(string Name, SetClass Class)> body, out bool shared)
    {
        var owned = body.Select(m => (Owner: OwnerOf(m.Name), m.Class.Kind, Map: m.Class.Map!.ToLowerInvariant())).ToList();
        var maps = All.Select((_, k) => owned.Where(m => m.Kind == SetKind.Diffuse && (m.Owner is null || m.Owner == k)).Select(m => m.Map).ToHashSet()).ToList();
        var own = All.Select((_, k) => owned.Where(m => m.Kind == SetKind.Diffuse && m.Owner == k).Select(m => m.Map).ToHashSet()).ToList();
        shared = own.All(o => o.Count == 0);
        // The fullest body (the first of them) is what every character must have.
        var full = maps.MaxBy(m => m.Count)!;
        var left = Enumerable.Range(0, All.Count).Where(k => maps[k].SetEquals(full)).ToList();
        // On a shared diffuse map, one's own normal or specular map says whose body it is.
        foreach (var map in full)
        {
            var types = left.Where(k => !own[k].Contains(map)).ToDictionary(k => k,
                k => owned.Where(m => m.Map == map && (m.Owner is null || m.Owner == k)).Select(m => m.Kind).Distinct().Count());
            left.RemoveAll(k => types.TryGetValue(k, out var count) && count < types.Values.Max());
        }
        // "NoBrowsAnn" beside "Ann", without a body map of its own, is Ann's other face.
        left.RemoveAll(k => own[k].Count == 0 && left.Any(o => o != k && Contains(All[k].Words.Skip(_common).ToList(), All[o].Words.Skip(_common).ToList())));
        return left.Select(k => All[k]).ToList();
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
            return own.Any(w => w.Any(char.IsLetter)) && Contains(words, own);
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

    private static bool Contains(IReadOnlyList<string> words, IReadOnlyList<string> part) =>
        part.Count > 0 && Enumerable.Range(0, Math.Max(0, words.Count - part.Count + 1)).Any(at => part.Select((w, k) => Same(words[at + k], w)).All(x => x));

    private static bool StartsWith(IReadOnlyList<string> words, IReadOnlyList<string> start) =>
        words.Count >= start.Count && start.Select((w, i) => Same(words[i], w)).All(x => x);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
