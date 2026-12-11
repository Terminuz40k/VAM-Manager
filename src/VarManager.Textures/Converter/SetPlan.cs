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
public sealed record SetPart(string Name, IReadOnlyList<SetPartInput> Inputs, IReadOnlyList<VamTile> Tiles, int? Variant);

/// <summary>
/// One eye map of a set job (T11-11): converted on its own into VaM's eye layout, named after its file.
/// </summary>
/// <param name="Name">The output name stem: the eye file's own name.</param>
/// <param name="Input">The eye map's index among the job's inputs.</param>
/// <param name="SkinInputs">The set's plain diffuse images of the skin maps the eye surfaces read (the eye socket's head or face map), by map.</param>
public sealed record SetEyePart(string Name, int Input, IReadOnlyList<SetPartInput> SkinInputs);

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

    /// <summary>Output sets in all: the skin parts and the eye maps.</summary>
    public int Count => Parts.Count + Eyes.Count;

    /// <summary>
    /// Plans the conversion of a set: <paramref name="classes"/> (one per input) on <paramref name="route"/>,
    /// the job's <paramref name="tiles"/>, the base set named <paramref name="name"/>, each variant
    /// after its input's <paramref name="stems"/> (file names without extension).
    /// </summary>
    public static SetPlan Build(TileTable route, IReadOnlyList<SetClass> classes, IReadOnlyList<string> stems, IReadOnlyList<VamTile> tiles, string name)
    {
        if (stems.Count != classes.Count)
            throw new ArgumentException("One stem per class.", nameof(stems));
        var skipped = new string?[classes.Count];
        var parts = new List<SetPart>();
        var plain = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var i in Enumerable.Range(0, classes.Count))
        {
            var c = classes[i];
            if (c.Kind == SetKind.Eyes && route.Eyes is null)
                skipped[i] = $"route {route.RouteId}'s tile table has no eye surfaces";
            else if (c.Kind == SetKind.Skip)
                skipped[i] = "skipped (class skip)";
            else if (c.Kind == SetKind.Diffuse && !plain.TryAdd(c.Map!, i))
                throw new ArgumentException($"Two plain {c.Map} diffuse images ({stems[plain[c.Map!]]} and {stems[i]}); class one of them as makeup.");
        }

        // The base set: every plain diffuse; the other types of the maps with one. Specular, gloss and
        // roughness have no neutral value, so a type some converted map lacks is left out (as vmtex convert does).
        var baseInputs = plain.OrderBy(p => route.MapNames.ToList().FindIndex(m => string.Equals(m, p.Key, StringComparison.OrdinalIgnoreCase)))
            .Select(p => new SetPartInput(p.Value, classes[p.Value].Map!, MapType.Diffuse)).ToList();
        foreach (var type in new[] { MapType.Normal, MapType.Bump, MapType.Specular, MapType.Gloss, MapType.Roughness })
        {
            var kind = SetClass.KindOf(type);
            var given = Enumerable.Range(0, classes.Count).Where(i => classes[i].Kind == kind).ToList();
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
        if (baseInputs.Any(p => p.Type == MapType.Diffuse))
            parts.Add(new SetPart(name, baseInputs, tiles, null));
        else
        {
            foreach (var p in baseInputs)
                skipped[p.Input] = "no plain diffuse image in the set";
        }

        // Variants: a make-up face or lip map in place of its map's plain diffuse.
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
        foreach (var i in Enumerable.Range(0, classes.Count).Where(i => classes[i].Kind is SetKind.Makeup or SetKind.Lips))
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
            var stem = SetClassifier.FileStem(stems[i]);
            if (stem.Length == 0)
                stem = "variant";
            var unique = stem;
            for (var n = 2; !names.Add(unique); n++)
                unique = $"{stem}_{n}";
            parts.Add(new SetPart(unique, inputs, reading, i));
        }

        // Eye maps (T11-11): each on its own, named after its file, with the set's plain images of the
        // skin maps the eye surfaces read (the eye socket, which takes G2F's lacrimals).
        var eyes = new List<SetEyePart>();
        if (route.Eyes is { } surfaces)
        {
            var skin = surfaces.SkinMaps.Where(plain.ContainsKey).Select(m => new SetPartInput(plain[m], m, MapType.Diffuse)).ToList();
            foreach (var i in Enumerable.Range(0, classes.Count).Where(i => classes[i].Kind == SetKind.Eyes))
            {
                var stem = SetClassifier.FileStem(stems[i]);
                if (stem.Length == 0)
                    stem = "eyes";
                var unique = stem;
                for (var n = 2; !names.Add(unique); n++)
                    unique = $"{stem}_{n}";
                eyes.Add(new SetEyePart(unique, i, skin));
            }
        }
        return new SetPlan(parts, skipped) { Eyes = eyes };
    }
}
