using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>One input a part of a set reads: its index among the job's inputs, its route map and its map type.</summary>
public sealed record SetPartInput(int Input, string Map, MapType Type);

/// <summary>
/// One conversion of a set job (T11-13): the base set (every plain map, normal, bump, specular, ...),
/// or a variant (one make-up face or lip map in place of its map's plain diffuse, only the tiles that
/// read that map, diffuse only).
/// </summary>
/// <param name="Name">The output name stem: the set's name for the base, the variant file's own name otherwise.</param>
/// <param name="Variant">The input the variant converts, or null for the base set.</param>
public sealed record SetPart(string Name, IReadOnlyList<SetPartInput> Inputs, IReadOnlyList<VamTile> Tiles, int? Variant)
{
    /// <summary>The character whose head the part uses (T11-10), as an index into <see cref="SetPlan.Characters"/>; 0 in a set with one.</summary>
    public int Character { get; init; }

    /// <summary>In a set with several characters, which plain head a make-up face or lip map goes on and why; null otherwise.</summary>
    public string? HeadNote { get; init; }
}

/// <summary>One character of a set with several (T11-10): its name as the files write it, and its plain head among the job's inputs.</summary>
public sealed record SetPlanCharacter(string Label, int Head);

/// <summary>
/// One eye map of a set job (T11-11): converted on its own into VaM's eye layout, named after its file.
/// </summary>
/// <param name="Name">The output name stem: the eye file's own name.</param>
/// <param name="Input">The eye map's index among the job's inputs.</param>
/// <param name="SkinInputs">The set's plain diffuse images of the skin maps the eye surfaces read (the eye socket's head or face map), by map.</param>
public sealed record SetEyePart(string Name, int Input, IReadOnlyList<SetPartInput> SkinInputs)
{
    /// <summary>In a set with several characters, which head the eye socket reads and why; null otherwise or when it reads none.</summary>
    public string? HeadNote { get; init; }
}

/// <summary>
/// What a set job converts, from the class of every input: the parts, and for each input that no part
/// reads why it is left out. Pure: no images are read.
/// </summary>
public sealed record SetPlan(IReadOnlyList<SetPart> Parts, IReadOnlyList<string?> Skipped)
{
    /// <summary>VaM's material group of the lips (in its own tile table, not a DAZ value).</summary>
    public const string LipsGroup = "Lips";

    /// <summary>The eye maps (T11-11), each converted on its own into VaM's eye layout.</summary>
    public IReadOnlyList<SetEyePart> Eyes { get; init; } = [];

    /// <summary>
    /// The characters of a set with several plain heads (T11-10), each with a base part of its own: its head
    /// and the maps the characters share. Empty for a set with one.
    /// </summary>
    public IReadOnlyList<SetPlanCharacter> Characters { get; init; } = [];

    /// <summary>When the names can't tell the characters from one with a make-up face (<see cref="SetCharacters.MayBeOne"/>): what to do then; else null.</summary>
    public string? CharactersNote { get; init; }

    /// <summary>Output sets in all: the skin parts and the eye maps.</summary>
    public int Count => Parts.Count + Eyes.Count;

    /// <summary>
    /// Plans the conversion of a set: <paramref name="classes"/> (one per input) on <paramref name="route"/>,
    /// the job's <paramref name="tiles"/>, the base set named <paramref name="name"/>, each variant
    /// after its input's <paramref name="stems"/> (file names without extension).
    /// </summary>
    /// <remarks>
    /// Several plain heads named for different characters (<see cref="SetCharacters"/>) make a base part each:
    /// the character's own maps, and for the rest the ones the characters share. A make-up face, lip map or
    /// eye map goes with the character its name names. One that names none goes on the head it is most alike
    /// (when <paramref name="stats"/> are given), else on the first, and its part says so.
    /// </remarks>
    /// <param name="outputNames">The name each input's variant or eye part takes, in place of one made from its stem.</param>
    /// <param name="stats">The images' layout statistics, when they were measured.</param>
    public static SetPlan Build(TileTable route, IReadOnlyList<SetClass> classes, IReadOnlyList<string> stems, IReadOnlyList<VamTile> tiles, string name,
        IReadOnlyList<string>? outputNames = null, IReadOnlyList<SetImageStats?>? stats = null)
    {
        if (stems.Count != classes.Count)
            throw new ArgumentException("One stem per class.", nameof(stems));
        var all = Enumerable.Range(0, classes.Count).ToList();
        var skipped = new string?[classes.Count];
        var faceMap = SetClassifier.FaceMap(route);
        var heads = all.Where(i => classes[i].Kind == SetKind.Diffuse && string.Equals(classes[i].Map, faceMap, StringComparison.OrdinalIgnoreCase)).ToList();
        var characters = SetCharacters.Find(route, heads.Select(i => stems[i]), all.Select(i => (stems[i], classes[i]))) is { IsSeveral: true } several ? several : null;
        int? OwnerOf(int i) => characters?.OwnerOf(stems[i]);

        // Every plain diffuse image, per map and owner (a character, or -1: shared).
        var plains = new Dictionary<(string Map, int Owner), int>();
        foreach (var i in all)
        {
            var c = classes[i];
            if (c.Kind == SetKind.Eyes && route.Eyes is null)
                skipped[i] = $"route {route.RouteId}'s tile table has no eye surfaces";
            else if (c.Kind == SetKind.Skip)
                skipped[i] = "skipped (class skip)";
            else if (c.Kind == SetKind.Diffuse && !plains.TryAdd((c.Map!.ToLowerInvariant(), OwnerOf(i) ?? -1), i))
                throw new ArgumentException($"Two plain {c.Map} diffuse images ({stems[plains[(c.Map!.ToLowerInvariant(), OwnerOf(i) ?? -1)]]} and {stems[i]}); class one of them as makeup.");
        }

        // Per character: its own plain maps, the shared ones for the rest.
        var bases = new List<CharacterBase>();
        for (var k = 0; k < (characters?.All.Count ?? 1); k++)
        {
            var plain = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var ((map, owner), i) in plains.OrderBy(p => p.Key.Owner == k ? 0 : 1))
            {
                if (owner == k || owner < 0)
                    plain.TryAdd(map, i);
            }
            bases.Add(BaseOf(route, classes, plain, i => characters is null || OwnerOf(i) is not { } o || o == k,
                i => characters is not null && OwnerOf(i) == k));
        }
        foreach (var i in all.Where(i => classes[i].Kind is not (SetKind.Makeup or SetKind.Lips or SetKind.Eyes or SetKind.Skip)))
        {
            // Left out only when no character's set reads it.
            if (!bases.Any(b => b.Inputs.Any(p => p.Input == i)))
                skipped[i] = bases.Select(b => b.Skipped.GetValueOrDefault(i)).FirstOrDefault(why => why is not null)
                    ?? "every character has its own image of this map";
        }

        var parts = new List<SetPart>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        var planned = characters?.All.Select((c, k) => new SetPlanCharacter(c.Label, bases[k].Plain[faceMap])).ToList() ?? [];
        for (var k = 0; k < bases.Count; k++)
        {
            var b = bases[k];
            if (!b.Inputs.Any(p => p.Type == MapType.Diffuse))
            {
                foreach (var p in b.Inputs)
                    skipped[p.Input] = "no plain diffuse image in the set";
                continue;
            }
            var own = characters is null ? name
                : characters.All[k].Label.StartsWith(name, StringComparison.OrdinalIgnoreCase) ? characters.All[k].Label : $"{name}_{characters.All[k].Label}";
            if (characters is not null)
                own = Unique(own);
            parts.Add(new SetPart(own, b.Inputs, tiles, null) { Character = k });
        }

        // Variants: a make-up face or lip map in place of its map's plain diffuse.
        foreach (var i in all.Where(i => classes[i].Kind is SetKind.Makeup or SetKind.Lips))
        {
            var map = classes[i].Map!;
            // A route that places its maps by UDIM tile only (g81) has no figure groups to tell which
            // tile reads which map: every tile is tried, and the job drops a variant tile none of whose
            // texels read the map.
            var reading = tiles.Where(t => SkinConverter.MapsOf(route, t) is var read && (read.Count == 0 || read.Contains(map, StringComparer.OrdinalIgnoreCase))).ToList();
            // A lip map is black but round the mouth: only the tile holding VaM's Lips surface is worth
            // writing (on g3 the torso tile reads the head map too, for the ears, which would come out black).
            if (classes[i].Kind == SetKind.Lips)
                reading = reading.Where(t => t.MaterialGroups.Contains(LipsGroup, StringComparer.OrdinalIgnoreCase)).ToList();
            if (reading.Count == 0)
            {
                skipped[i] = classes[i].Kind == SetKind.Lips
                    ? $"the job's tiles leave out the one with the lips (the {map} map's lip area)"
                    : $"none of the job's tiles reads the {map} map";
                continue;
            }
            var (character, note) = HeadFor(i);
            var plain = bases[character].Plain;
            var inputs = new List<SetPartInput> { new(i, map, MapType.Diffuse) };
            // Every other plain map: the tile table names the maps a tile's own groups read, but a graft
            // can read more (the g3 torso tile reads the arms and legs maps at the shoulders and hips),
            // and a tile lacking one isn't converted.
            var others = route.MapNames;
            foreach (var other in others.Where(m => !string.Equals(m, map, StringComparison.OrdinalIgnoreCase)))
            {
                if (plain.TryGetValue(other, out var k))
                    inputs.Add(new SetPartInput(k, other, MapType.Diffuse));
            }
            parts.Add(new SetPart(NameOf(i, "variant"), inputs, reading, i) { Character = character, HeadNote = note });
        }
        // Each character's variants after its base set, so one plain face is compared with at a time.
        if (characters is not null)
            parts = parts.OrderBy(p => p.Character).ToList();

        // Eye maps (T11-11): each on its own, named after its file, with the set's plain images of the
        // skin maps the eye surfaces read (the eye socket, which takes G2F's lacrimals).
        var eyes = new List<SetEyePart>();
        if (route.Eyes is { } surfaces)
        {
            foreach (var i in all.Where(i => classes[i].Kind == SetKind.Eyes))
            {
                // An eye map looks like no head: one that names no character takes the first head.
                var (character, note) = HeadFor(i);
                var plain = bases[character].Plain;
                var skin = surfaces.SkinMaps.Where(plain.ContainsKey).Select(m => new SetPartInput(plain[m], m, MapType.Diffuse)).ToList();
                eyes.Add(new SetEyePart(NameOf(i, "eyes"), i, skin) { HeadNote = skin.Count > 0 ? note : null });
            }
        }
        return new SetPlan(parts, skipped) 
        {
            Eyes = eyes,
            Characters = planned,
            CharactersNote = characters is { MayBeOne: true } ? SetCharacters.MayBeOneNote(stems[planned[1].Head]) : null,
        };

        string NameOf(int i, string fallback)
        {
            var stem = outputNames?[i] ?? SetClassifier.FileStem(stems[i]);
            return Unique(stem.Length == 0 ? fallback : stem);
        }

        string Unique(string stem)
        {
            var unique = stem;
            for (var n = 2; !names.Add(unique); n++)
                unique = $"{stem}_{n}";
            return unique;
        }

        (int Character, string? Note) HeadFor(int i)
        {
            if (characters is null)
                return (0, null);
            if (OwnerOf(i) is { } owner)
                return (owner, $"on {stems[planned[owner].Head]}, the head of the same name");
            if (classes[i].Kind != SetKind.Eyes && stats?[i] is { } own
                && planned.Select((c, k) => (k, Difference: stats[c.Head] is { } head ? own.Difference(head) : double.PositiveInfinity)).MinBy(x => x.Difference) is var best
                && double.IsFinite(best.Difference))
                return (best.k, $"its name names no character: on {stems[planned[best.k].Head]}, the head it is most alike");
            return (0, $"its name names no character: on {stems[planned[0].Head]}, the first head");
        }
    }

    /// <summary>One character's base: its plain diffuse images by map, the inputs its set reads, and why others aren't used.</summary>
    private sealed record CharacterBase(Dictionary<string, int> Plain, List<SetPartInput> Inputs, Dictionary<int, string> Skipped);

    /// <summary>
    /// The base set over <paramref name="plain"/>: every plain diffuse, and the other types of the maps with
    /// one, among the inputs <paramref name="may"/> allows (a character's own, <paramref name="own"/>, first).
    /// Specular, gloss and roughness have no neutral value, so a type some converted map lacks is left out
    /// (as vmtex convert does).
    /// </summary>
    private static CharacterBase BaseOf(TileTable route, IReadOnlyList<SetClass> classes, Dictionary<string, int> plain, Func<int, bool> may, Func<int, bool> own)
    {
        var skipped = new Dictionary<int, string>();
        var baseInputs = plain.OrderBy(p => route.MapNames.ToList().FindIndex(m => string.Equals(m, p.Key, StringComparison.OrdinalIgnoreCase)))
            .Select(p => new SetPartInput(p.Value, classes[p.Value].Map!, MapType.Diffuse)).ToList();
        foreach (var type in new[] { MapType.Normal, MapType.Bump, MapType.Specular, MapType.Gloss, MapType.Roughness })
        {
            var kind = SetClass.KindOf(type);
            var given = Enumerable.Range(0, classes.Count).Where(i => classes[i].Kind == kind && may(i)).OrderBy(i => own(i) ? 0 : 1).ToList();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var usable = new List<int>();
            foreach (var i in given)
            {
                var map = classes[i].Map!;
                if (!plain.ContainsKey(map))
                    skipped[i] = $"no plain {map} diffuse image in the set, so its {SkinMaps.Name(type)} map isn't used";
                else if (!seen.Add(map))
                    skipped[i] = $"another {SkinMaps.Name(type)} image for {map} comes first";
                else
                    usable.Add(i);
            }
            if (SkinMaps.IsScalar(type) && usable.Count > 0)
            {
                var lacking = plain.Keys.Where(m => !seen.Contains(m)).Order(StringComparer.OrdinalIgnoreCase).ToList();
                if (lacking.Count > 0)
                {
                    foreach (var i in usable)
                        skipped[i] = $"no {SkinMaps.Name(type)} image for {string.Join(", ", lacking)}; {SkinMaps.Name(type)} maps convert only with one for every converted map";
                    continue;
                }
            }
            baseInputs.AddRange(usable.Select(i => new SetPartInput(i, classes[i].Map!, type)));
        }
        return new CharacterBase(plain, baseInputs, skipped);
    }
}
