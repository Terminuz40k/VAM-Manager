using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VarManager.Core.TextureSets;

namespace VarManager.Core.SkinBuilder;

/// <summary>A map a tool's input is, for naming its outputs: the input's file stem and its zone and map type.</summary>
/// <param name="Stem">The input's file name without extension ("Hana_TorsoD").</param>
/// <param name="Zone">"face", "torso", "limbs" or "genitals" (<see cref="TextureSlots"/>).</param>
/// <param name="Map">"diffuse", "specular", "gloss", "normal", "decal" or "detail".</param>
public sealed record SkinTrayHint(string Stem, string Zone, string Map);

/// <summary>A send, ready for the tray: the tool, a short source label, the folder, and the maps with their kinds.</summary>
public sealed record SkinTrayGathered(string Tool, string Source, string Folder, bool IsSet, IReadOnlyList<SkinTrayItem> Items)
{
    /// <summary>What to tell the user about the send (a convert run's record that can't be read), or null.</summary>
    public string? Problem { get; init; }
}

/// <summary>
/// Picks the maps out of a tool's outputs and says what each is (T13-2). A run writes maps and also
/// review sheets, overlays, masks and reports; only the maps go to the tray. What a map is comes from,
/// in order: the job's own records (a set job's set report, a merge job's <c>_merge_</c> record, the
/// genitals tile's report), the tool's inputs (an output is named after the input it was made from),
/// then the words in the file name. The user can change a kind in the tray.
/// </summary>
public static class SkinTrayGather
{
    /// <summary>Image types a skin slot can take.</summary>
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".tif", ".tiff", ".tga", ".bmp"];

    /// <summary>Words in a file name that mark a review or debugging image, never a map.</summary>
    private static readonly HashSet<string> NotMapWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "review", "overlay", "mask", "alpha", "edit", "footprint", "density", "score", "donors", "donor", "offsets", "seamfix",
        "strip", "flow", "template", "strands", "relit", "sheet", "report", "candidates", "wire", "uvwire", "brow", "exclusion",
        "debug", "preview", "log",
    };

    private static readonly Dictionary<string, string> ZoneWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["face"] = TextureSlots.Face, ["head"] = TextureSlots.Face,
        ["torso"] = TextureSlots.Torso, ["body"] = TextureSlots.Torso,
        ["limbs"] = TextureSlots.Limbs, ["limb"] = TextureSlots.Limbs, ["arms"] = TextureSlots.Limbs, ["arm"] = TextureSlots.Limbs,
        ["legs"] = TextureSlots.Limbs, ["leg"] = TextureSlots.Limbs,
        ["genitals"] = TextureSlots.Genitals, ["genital"] = TextureSlots.Genitals, ["gens"] = TextureSlots.Genitals, ["gen"] = TextureSlots.Genitals,
        ["eyes"] = Eye, ["eye"] = Eye, ["iris"] = Eye, ["sclera"] = Eye,
    };

    private const string Eye = "eye";

    private static readonly Dictionary<string, string> MapWords = new(StringComparer.OrdinalIgnoreCase)
    {
        ["d"] = TextureSlots.Diffuse, ["diff"] = TextureSlots.Diffuse, ["diffuse"] = TextureSlots.Diffuse, ["col"] = TextureSlots.Diffuse,
        ["color"] = TextureSlots.Diffuse, ["colour"] = TextureSlots.Diffuse, ["albedo"] = TextureSlots.Diffuse, ["basecolor"] = TextureSlots.Diffuse,
        ["n"] = TextureSlots.Normal, ["nm"] = TextureSlots.Normal, ["nrm"] = TextureSlots.Normal, ["normal"] = TextureSlots.Normal, ["bump"] = TextureSlots.Normal,
        ["s"] = TextureSlots.Specular, ["spec"] = TextureSlots.Specular, ["specular"] = TextureSlots.Specular,
        ["g"] = TextureSlots.Gloss, ["gloss"] = TextureSlots.Gloss, ["glossiness"] = TextureSlots.Gloss,
        ["r"] = Rough, ["rough"] = Rough, ["roughness"] = Rough,
    };

    private const string Rough = "roughness";

    /// <summary>The <c>_3fa91c</c> content hash every Texture Studio output ends with.</summary>
    private static readonly Regex HashSuffix = new("_[0-9a-f]{6}$", RegexOptions.CultureInvariant);

    /// <summary>True when the file is an image that can be a map (not a review sheet, overlay, mask or report).</summary>
    public static bool IsMap(string path)
    {
        var extension = System.IO.Path.GetExtension(path);
        if (!ImageExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            return false;
        return !Words(Stem(path)).Any(NotMapWords.Contains);
    }

    /// <summary>The file name without extension and without its content hash: <c>hana_face_D_3fa91c.png</c> → <c>hana_face_D</c>.</summary>
    public static string Stem(string path)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path.Replace('\\', '/').Split('/')[^1]);
        return HashSuffix.Replace(name, "");
    }

    /// <summary>What a map is, from its file name and (when given) the tool's inputs it was named after.</summary>
    public static string Guess(string path, IReadOnlyList<SkinTrayHint>? hints = null)
    {
        var stem = Stem(path);
        var words = Words(stem);
        var hint = BestHint(stem, hints);

        var makeup = words.Any(IsMakeupWord);
        var lips = words.Any(w => w.Equals("lip", StringComparison.OrdinalIgnoreCase) || w.Equals("lips", StringComparison.OrdinalIgnoreCase));
        var detail = words.Any(w => w.Equals("detail", StringComparison.OrdinalIgnoreCase));
        var decal = words.Any(w => w.Equals("decal", StringComparison.OrdinalIgnoreCase));
        if (detail || decal)
        {
            // The kinds have no torso, limbs or genitals detail or decal: such a map is "Other", never a face one.
            if (words.Select(w => ZoneWords.TryGetValue(w, out var z) ? z : null).LastOrDefault(z => z is not null) is { } named
                && named != TextureSlots.Face)
                return SkinTrayKinds.Other;
            if (words.Any(w => w.Equals("merge", StringComparison.OrdinalIgnoreCase) || w.Equals("merged", StringComparison.OrdinalIgnoreCase)))
                return SkinTrayKinds.FaceDetailMerged;
            if (lips)
                return decal ? SkinTrayKinds.LipDecal : SkinTrayKinds.LipDetail;
            if (makeup && detail)
                return SkinTrayKinds.MakeupDetail;
            return decal ? SkinTrayKinds.FaceDecal : SkinTrayKinds.FaceDetail;
        }

        string? zone = null, map = null;
        foreach (var word in words)
        {
            if (ZoneWords.TryGetValue(word, out var z))
                zone = z;
            else if (MapWords.TryGetValue(word, out var m))
                map = m;
            else if (Compact(word) is { } compact)
                (zone, map) = compact;
        }
        if (hint is not null)
        {
            // The input it was made from knows better than words in a name the source's maker chose.
            zone = hint.Zone;
            map = hint.Map;
        }
        if (zone == Eye)
            return SkinTrayKinds.Eye;
        if (map is TextureSlots.Detail or TextureSlots.Decal)
            return zone == TextureSlots.Face || zone is null ? (map == TextureSlots.Detail ? SkinTrayKinds.FaceDetail : SkinTrayKinds.FaceDecal) : SkinTrayKinds.Other;
        if (map == Rough)
            return SkinTrayKinds.Other;
        if (zone is null)
            return makeup ? SkinTrayKinds.MakeupFace : lips ? SkinTrayKinds.LipMap : SkinTrayKinds.Other;
        map ??= TextureSlots.Diffuse;
        if (zone == TextureSlots.Face && map == TextureSlots.Diffuse)
        {
            if (makeup)
                return SkinTrayKinds.MakeupFace;
            if (lips)
                return SkinTrayKinds.LipMap;
        }
        return SkinTrayKinds.Tile(zone, map);
    }

    /// <summary>The maps among <paramref name="files"/> with their kinds, in tray order (tile maps first).</summary>
    /// <param name="skip">Files that are maps by name but only a step on the way (a body swap's tone step, when its report names the neck seam's maps).</param>
    public static IReadOnlyList<SkinTrayItem> Items(IEnumerable<string> files, IReadOnlyList<SkinTrayHint>? hints = null,
        IReadOnlyDictionary<string, string>? known = null, IReadOnlySet<string>? skip = null)
    {
        var items = new List<SkinTrayItem>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            // A map the run's own records name is one, whatever words its source file's name has.
            string? k = null;
            var isKnown = known is not null && known.TryGetValue(System.IO.Path.GetFileName(file), out k);
            if ((!isKnown && !IsMap(file)) || !seen.Add(file) || (skip is not null && skip.Contains(file)))
                continue;
            var kind = isKnown ? k! : Guess(file, hints);
            items.Add(new SkinTrayItem { Path = file, Kind = kind });
        }
        return [.. items.Select((item, index) => (item, index))
            .OrderBy(x => SkinTrayKinds.Order(x.item.Kind)).ThenBy(x => x.index).Select(x => x.item)];
    }

    /// <summary>
    /// A run's outputs as a send: the maps, with kinds from the records the run wrote (a set report, a
    /// merge record, the genitals tile's report, a body swap's report) and the tool's inputs. A convert job with classes is a
    /// set job and arrives as one group.
    /// </summary>
    public static SkinTrayGathered FromRun(string tool, string source, string folder, IReadOnlyList<string> outputs,
        IReadOnlyList<SkinTrayHint>? hints = null, string? jobText = null)
    {
        var job = TryParse(jobText);
        var type = job?["type"]?.GetValueKind() == JsonValueKind.String ? job["type"]!.GetValue<string>() : null;
        var isSet = IsSetJob(job);
        if (isSet)
            tool = SkinTrayTools.SetJob;
        var known = KnownKinds(outputs, out var skip);
        if (string.Equals(type, "merge-layers", StringComparison.OrdinalIgnoreCase) && tool != SkinTrayTools.SetJob)
            tool = SkinTrayTools.MergeLayers;
        return new SkinTrayGathered(tool, source, folder, isSet, Items(outputs, hints, known, skip))
        {
            Problem = ConvertRecord.HasUnreadable(outputs) ? ConvertRecord.UnreadableText : null,
        };
    }

    /// <summary>
    /// A job output folder as a send (the tray's "Add from a job folder", for <c>vmtex</c> runs and for
    /// the merge and set jobs, which have no Texture Studio tab): the tool from the job copy the run wrote
    /// next to its outputs (<c>job_&lt;hash&gt;.json</c>), the source from the job's output name, every map in
    /// the folder (not its subfolders) with its kind. Null when the folder holds no map.
    /// </summary>
    public static SkinTrayGathered? FromFolder(string folder)
    {
        string[] files;
        try
        {
            files = Directory.GetFiles(folder, "*", SearchOption.TopDirectoryOnly);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        var jobFile = files.Where(f => Regex.IsMatch(System.IO.Path.GetFileName(f), @"^job(_[0-9a-f]{6})?\.json$", RegexOptions.IgnoreCase))
            .OrderByDescending(SafeTime).FirstOrDefault();
        var jobText = jobFile is null ? null : SafeRead(jobFile);
        var job = TryParse(jobText);
        var type = job?["type"]?.GetValueKind() == JsonValueKind.String ? job["type"]!.GetValue<string>() : null;
        // Read leniently: a job copy from another tool, or a hand-edited one, may hold anything ("parameters": []).
        var name = job?["parameters"] is JsonObject parameters && parameters["name"]?.GetValueKind() == JsonValueKind.String
            ? parameters["name"]!.GetValue<string>() : null;
        var tool = ToolOf(type);
        var source = SetName(files) ?? (string.IsNullOrWhiteSpace(name) ? System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(folder)) : name);
        var gathered = FromRun(tool, source, System.IO.Path.GetFullPath(folder), files, null, jobText);
        // A set report without a job copy (moved by hand) still marks a set.
        if (!gathered.IsSet && SetReports(files).Any())
            gathered = gathered with { Tool = SkinTrayTools.SetJob, IsSet = true };
        return gathered.Items.Count == 0 ? null : gathered;
    }

    /// <summary>The tray tool for a job type: the tab that runs it, or the job type itself.</summary>
    public static string ToolOf(string? jobType) => jobType?.ToLowerInvariant() switch
    {
        "convert" => SkinTrayTools.Convert,
        "merge-layers" => SkinTrayTools.MergeLayers,
        "tone-match" or "neck-seam" or "body-swap" => SkinTrayTools.BodySwap,
        "clean" or "cleanup-fill" or "blemish-detect" or "pubic-hair-detect" or "fill" => SkinTrayTools.Cleanup,
        "brow-detect" or "brow-flow" or "brow-remove" => SkinTrayTools.Brows,
        "genitals-tile" => SkinTrayTools.Genitals,
        null or "" => "",
        _ => jobType,
    };

    /// <summary>A convert job with <c>classes</c> is a set job (T11-13).</summary>
    private static bool IsSetJob(JsonObject? job) =>
        job?["type"]?.GetValueKind() == JsonValueKind.String
        && string.Equals(job["type"]!.GetValue<string>(), "convert", StringComparison.OrdinalIgnoreCase)
        && job["parameters"] is JsonObject parameters && parameters["classes"] is not null;

    /// <summary>
    /// Kinds the run's own records give, by output file name: the set report (each make-up face, lip map
    /// and eye map with its output name), merge records (<c>_merge_*.json</c>, T11-16: its <c>output</c> is a
    /// merged face detail), the genitals tile's report (<c>slots</c>) and a body swap's report (<c>maps</c>:
    /// each tile's final maps; <paramref name="skip"/> is then the other images in the report's folder, as
    /// the tone step's maps are only a step on the way to the neck seam's).
    /// </summary>
    public static IReadOnlyDictionary<string, string> KnownKinds(IReadOnlyList<string> outputs, out IReadOnlySet<string>? skip)
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? skipped = null;
        var names = outputs.Select(System.IO.Path.GetFileName).Where(n => n is not null).Select(n => n!).ToList();

        // A convert run's record (T11-10): every set with the file of each map. Its names are the sources', so
        // nothing is read from them. It wins over the set report below, which says it for the files of an
        // older run in the same folder.
        foreach (var (_, record) in ConvertRecord.ReadAll(outputs))
        {
            foreach (var set in record.Sets)
            {
                foreach (var map in set.Maps)
                    known.TryAdd(map.File, RecordKind(set.Kind, map));
            }
        }

        var recorded = new HashSet<string>(known.Keys, StringComparer.OrdinalIgnoreCase);

        // Set report: which output names are make-up faces, lip maps and eye maps.
        foreach (var report in SetReports(outputs))
        {
            foreach (var (part, cls) in ReadSetReport(report))
            {
                foreach (var name in names.Where(n => !recorded.Contains(n) && IsMap(n) && Stem(n).StartsWith(part + "_", StringComparison.OrdinalIgnoreCase)))
                {
                    var rest = Stem(name)[(part.Length + 1)..];
                    var kind = SetKind(cls, rest);
                    if (kind is not null)
                        known[name] = kind;
                }
            }
        }

        // Merge records (T11-16): "kind": "faceDetail" (or none, from a first version), "output": the merged map.
        foreach (var record in outputs.Where(o => Regex.IsMatch(System.IO.Path.GetFileName(o), @"_merge(_[0-9a-f]{6})?\.json$", RegexOptions.IgnoreCase)))
        {
            var json = TryParse(SafeRead(record));
            if (json?["output"]?.GetValueKind() != JsonValueKind.String)
                continue;
            var kind = json["kind"]?.GetValueKind() == JsonValueKind.String ? json["kind"]!.GetValue<string>() : "faceDetail";
            if (string.Equals(kind, "faceDetail", StringComparison.OrdinalIgnoreCase))
                known[FileNameOf(json["output"]!.GetValue<string>())] = SkinTrayKinds.FaceDetailMerged;
        }

        // The genitals tile's report: "slots": { "genitalsDiffuseUrl": "<file>", … }.
        foreach (var report in outputs.Where(o => Regex.IsMatch(System.IO.Path.GetFileName(o), @"_report(_[0-9a-f]{6})?\.json$", RegexOptions.IgnoreCase)))
        {
            if (TryParse(SafeRead(report))?["slots"] is not JsonObject slots)
                continue;
            foreach (var (key, value) in slots)
            {
                if (value?.GetValueKind() == JsonValueKind.String && TextureSlots.TryParseKey(key, out var zone, out var map)
                    && SkinTrayKinds.TileMapTypes.Contains(map))
                    known[FileNameOf(value.GetValue<string>())] = SkinTrayKinds.Tile(zone, map);
            }
        }

        // A body swap's report: "maps": { "face": { "diffuse": { "output": "<file>" } | { "input": … } }, … }.
        foreach (var report in outputs.Where(o => Regex.IsMatch(System.IO.Path.GetFileName(o), @"^body-swap_report(_[0-9a-f]{6})?\.json$", RegexOptions.IgnoreCase)))
        {
            if (TryParse(SafeRead(report))?["maps"] is not JsonObject maps)
                continue;
            var finals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (tile, node) in maps)
            {
                if (node is not JsonObject types || !TextureSlots.Zones.Contains(tile, StringComparer.OrdinalIgnoreCase))
                    continue;
                foreach (var (map, entry) in types)
                {
                    if (entry is JsonObject o && o["output"]?.GetValueKind() == JsonValueKind.String
                        && SkinTrayKinds.TileMapTypes.Contains(map, StringComparer.OrdinalIgnoreCase))
                    {
                        var file = FileNameOf(o["output"]!.GetValue<string>());
                        finals.Add(file);
                        known[file] = SkinTrayKinds.Tile(tile.ToLowerInvariant(), map.ToLowerInvariant());
                    }
                }
            }
            // The report's own folder: every other image there is a step on the way.
            var folder = System.IO.Path.GetDirectoryName(report);
            skipped ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var other in outputs.Where(o => string.Equals(System.IO.Path.GetDirectoryName(o), folder, StringComparison.OrdinalIgnoreCase)
                && !finals.Contains(System.IO.Path.GetFileName(o))))
                skipped.Add(other);
        }
        skip = skipped;
        return known;
    }

    /// <summary>A set report's output set name and class per variant part: ("FACE_MU1", "makeup"), ("lips2", "lips"), ("blue_eyes", "eyes").</summary>
    public static IReadOnlyList<(string Part, string Class)> ReadSetReport(string path)
    {
        var parts = new List<(string, string)>();
        var text = SafeRead(path);
        if (text is null)
            return parts;
        string? cls = null;
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("class:", StringComparison.Ordinal))
            {
                var value = line["class:".Length..].Trim();
                var end = value.IndexOfAny([':', ' ', '(']);
                cls = (end < 0 ? value : value[..end]).ToLowerInvariant();
            }
            else if (line.StartsWith("result:", StringComparison.Ordinal) && cls is not null)
            {
                var value = line["result:".Length..].Trim();
                const string converted = "converted: ";
                if (value.StartsWith(converted, StringComparison.Ordinal) && cls is "makeup" or "lips" or "eyes")
                {
                    var rest = value[converted.Length..];
                    var comma = rest.IndexOf(',');
                    var part = (comma < 0 ? rest : rest[..comma]).Trim();
                    if (part.Length > 0)
                        parts.Add((part, cls));
                }
                cls = null;
            }
        }
        return parts;
    }

    /// <summary>The kind of a map a convert record names.</summary>
    private static string RecordKind(string set, ConvertRecordMap map)
    {
        if (set == ConvertRecord.Eyes || map.Tile == ConvertRecord.EyeTile)
            return SkinTrayKinds.Eye;
        var face = map.Tile == TextureSlots.Face;
        if (face && map.Map == TextureSlots.Detail)
            return set == ConvertRecord.Lips ? SkinTrayKinds.LipDetail : set == ConvertRecord.Makeup ? SkinTrayKinds.MakeupDetail : SkinTrayKinds.FaceDetail;
        if (face && map.Map == TextureSlots.Decal)
            return set == ConvertRecord.Lips ? SkinTrayKinds.LipDecal : SkinTrayKinds.FaceDecal;
        if (face && map.Map == TextureSlots.Diffuse && set != ConvertRecord.Skin)
            return set == ConvertRecord.Lips ? SkinTrayKinds.LipMap : SkinTrayKinds.MakeupFace;
        return SkinTrayKinds.TileMapTypes.Contains(map.Map) && TextureSlots.Zones.Contains(map.Tile) ? SkinTrayKinds.Tile(map.Tile, map.Map) : SkinTrayKinds.Other;
    }

    /// <summary>The kind of a variant part's output from its class and the rest of its name ("face_D", "face_detail", "eyes_D").</summary>
    private static string? SetKind(string cls, string rest)
    {
        var words = Words(rest);
        var isDetail = words.Any(w => w.Equals("detail", StringComparison.OrdinalIgnoreCase));
        var isDecal = words.Any(w => w.Equals("decal", StringComparison.OrdinalIgnoreCase));
        switch (cls)
        {
            case "makeup":
                if (isDetail)
                    return SkinTrayKinds.MakeupDetail;
                return Guess(rest) == SkinTrayKinds.Tile(TextureSlots.Face, TextureSlots.Diffuse) ? SkinTrayKinds.MakeupFace : null;
            case "lips":
                if (isDetail)
                    return SkinTrayKinds.LipDetail;
                if (isDecal)
                    return SkinTrayKinds.LipDecal;
                return Guess(rest) == SkinTrayKinds.Tile(TextureSlots.Face, TextureSlots.Diffuse) ? SkinTrayKinds.LipMap : null;
            case "eyes":
                return SkinTrayKinds.Eye;
        }
        return null;
    }

    private static IEnumerable<string> SetReports(IEnumerable<string> files) =>
        files.Where(f => Regex.IsMatch(System.IO.Path.GetFileName(f), @"_set(_[0-9a-f]{6})?\.txt$", RegexOptions.IgnoreCase));

    /// <summary>The set name a set report gives in its first line ("…, name hana"), or null.</summary>
    private static string? SetName(IEnumerable<string> files)
    {
        foreach (var report in SetReports(files))
        {
            var first = SafeRead(report)?.Replace("\r\n", "\n").Split('\n')[0];
            var at = first?.LastIndexOf(", name ", StringComparison.Ordinal) ?? -1;
            if (at >= 0)
                return first![(at + ", name ".Length)..].Trim();
        }
        return null;
    }

    private static SkinTrayHint? BestHint(string stem, IReadOnlyList<SkinTrayHint>? hints)
    {
        if (hints is null)
            return null;
        SkinTrayHint? best = null;
        foreach (var hint in hints)
        {
            if (hint.Stem.Length == 0)
                continue;
            var match = string.Equals(stem, hint.Stem, StringComparison.OrdinalIgnoreCase)
                || stem.StartsWith(hint.Stem + "_", StringComparison.OrdinalIgnoreCase);
            if (match && (best is null || hint.Stem.Length > best.Stem.Length))
                best = hint;
        }
        return best;
    }

    /// <summary>"faceD", "torsoN", "limbsSpec": a zone word with a map word stuck to it.</summary>
    private static (string Zone, string Map)? Compact(string word)
    {
        foreach (var (zoneWord, zone) in ZoneWords)
        {
            if (word.Length > zoneWord.Length && word.StartsWith(zoneWord, StringComparison.OrdinalIgnoreCase)
                && MapWords.TryGetValue(word[zoneWord.Length..], out var map))
                return (zone, map);
        }
        return null;
    }

    private static bool IsMakeupWord(string word) =>
        word.Equals("makeup", StringComparison.OrdinalIgnoreCase) || word.Equals("mu", StringComparison.OrdinalIgnoreCase)
        || (word.Length > 2 && word.StartsWith("mu", StringComparison.OrdinalIgnoreCase) && word[2..].All(char.IsAsciiDigit))
        || (word.Length > 6 && word.StartsWith("makeup", StringComparison.OrdinalIgnoreCase) && word[6..].All(char.IsAsciiDigit));

    private static string[] Words(string stem) =>
        stem.Split(['_', '-', ' ', '.'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>A JSON object, or null for anything else (an array, broken text): records are read leniently.</summary>
    private static JsonObject? TryParse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        try
        {
            return JsonNode.Parse(text, null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip }) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A record's file name: records name their outputs by file name, but a path is read as its file name.</summary>
    private static string FileNameOf(string value)
    {
        var name = System.IO.Path.GetFileName(value);
        return string.IsNullOrEmpty(name) ? value : name;
    }

    private static string? SafeRead(string path)
    {
        try
        {
            return File.ReadAllText(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static DateTime SafeTime(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return DateTime.MinValue;
        }
    }
}
