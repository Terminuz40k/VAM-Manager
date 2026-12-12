using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using VarManager.Core.Packages;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;
using VarManager.Textures.Looks;
using VarManager.Textures.Tone;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Body swap (SPEC goal 1): keep the look's face, take the body from another set. Two steps, on by
/// default and each switchable: tone match (SPEC 6) and the neck seam (SPEC 7), in one direction:
/// the body set's body to the look's tone (default) or the look's face to the body set's tone (T9-5).
/// Both steps, or the face direction, build one <c>body-swap</c> job (tone match, then the neck seam on
/// the toned maps); one step in the body direction builds <c>tone-match</c> or <c>neck-seam</c> as before,
/// so those jobs and their output folders stay as they were.
/// </summary>
public sealed class BodySwapTabViewModel : StudioTabViewModel
{
    public const string DirectionBody = BodySwapJob.DirectionBody;
    public const string DirectionFace = BodySwapJob.DirectionFace;

    private double _strength = 1;
    private double _faceShareBody = 0.7;
    private double _faceShareFace = BodySwapJob.FaceDirectionFaceShare;
    private bool _toneOn = true;
    private bool _seamOn = true;
    private bool _loadingMaterial;
    private bool _loadingFeatureColour;

    public BodySwapTabViewModel(TextureStudioSectionViewModel studio)
        : base(studio, "body-swap", "Body swap")
    {
        Directions = StudioChoice.Group(OnDirectionChanged,
            new StudioChoice(DirectionBody, "Body to the face's tone", "Match the body set's body maps to the look's face tone; the face stays as it is (the default)."),
            new StudioChoice(DirectionFace, "Face to the body's tone", "Match the look's face map to the body set's tone; the body set's maps stay as they are."));
        Modes = StudioChoice.Group(Refresh,
            new StudioChoice("global", "Global", "One colour transform for the whole body (SPEC 6.1)."),
            new StudioChoice("spatial", "Spatial", "Carry the look's tone map (blush, tan lines) across, island by island (SPEC 6.2). Needs both sets at one size; body direction only."));
        Materials = StudioChoice.Group(OnMaterialChanged,
            new StudioChoice(LookMaterial.FromCharacter, "Look's specular and gloss", "The generated look keeps the look's own specular, gloss and bump settings (the default)."),
            new StudioChoice(LookMaterial.FromSet, "Body set's specular and gloss", "The generated look takes the body set's specular, gloss and bump settings, made for its maps."));
        FeatureColours = StudioChoice.Group(OnFeatureColourChanged,
            new StudioChoice(ToneFeatureStyle.Natural, "Natural", "Soft pink, as real pale skin has (the default)."),
            new StudioChoice(ToneFeatureStyle.Vibrant, "Vibrant pink", "A stronger, pinker colour."),
            new StudioChoice(ToneFeatureStyle.Look, "Like the look's own", "The colours measured on the look's own torso and genitals maps; Natural where the look has none."),
            new StudioChoice(ToneFeatureStyle.Skin, "As the skin", "No colour of their own: they get paler together with the skin, as before."));
        studio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TextureStudioSectionViewModel.BodySet))
            {
                LoadMaterial();
                LoadFeatureColour();
            }
        };
        LoadMaterial();
        LoadFeatureColour();
    }

    public override string Description =>
        "Keep the look's face and take the torso, limbs and genitals from the body set, in one skin tone.";

    public IReadOnlyList<StudioChoice> Directions { get; }

    public IReadOnlyList<StudioChoice> Modes { get; }

    public string Direction => Directions.First(s => s.IsSelected).Id;

    /// <summary>
    /// Where the generated look's specular, gloss and bump settings come from (T6-3, SPEC 7.3): the
    /// look's own (<see cref="LookMaterial.FromCharacter"/>, the default) or the body set's. Remembered
    /// per body set in user.json; skin colour and tint always stay the look's.
    /// </summary>
    public IReadOnlyList<StudioChoice> Materials { get; }

    /// <summary>"character" or "set" (<see cref="LookMaterial"/>).</summary>
    public string Material => Materials.First(s => s.IsSelected).Id;

    /// <summary>One line under the material choice: what it applies to, or why the set has nothing to give.</summary>
    public string MaterialText => Studio.BodySet switch
    {
        null => "Pick a body set: the choice is remembered for each set.",
        { Kind: TextureSetKind.Folder } => "This body set is a folder of maps with no preset, so it has no skin settings of its own: the look's are used.",
        _ => "Used for the generated look's preset, and remembered for this body set. Skin colour and tint always stay the look's.",
    };

    /// <summary>
    /// The body set's specular, gloss and bump settings for the generated look's preset
    /// (<see cref="LookJob.Create"/>'s <c>setMaterial</c>), read from the set's preset or scene. Null
    /// when the look's own are used: chosen so, no body set, a folder set, or a file with no skin settings.
    /// </summary>
    public IReadOnlyDictionary<string, string>? ReadSetMaterial()
    {
        var body = Studio.BodySet;
        if (Material != LookMaterial.FromSet || body is null || body.Kind == TextureSetKind.Folder)
            return null;
        try
        {
            string text;
            if (body.Package is { } package)
            {
                using var stream = PackageEntryReader.Open(package.Path, body.Source);
                text = new StreamReader(stream).ReadToEnd();
            }
            else
            {
                text = File.ReadAllText(body.Source);
            }
            return LookMaterial.ReadSurface(text, body.Atom);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    /// <summary>
    /// The colour of nipples and genitals after the tone match (T5-6): the tone match's
    /// <c>featureColour</c>. Remembered per body set in user.json.
    /// </summary>
    public IReadOnlyList<StudioChoice> FeatureColours { get; }

    /// <summary>"natural" (default), "vibrant", "look" or "skin" (<see cref="ToneFeatureStyle"/>).</summary>
    public string FeatureColour => FeatureColours.First(s => s.IsSelected).Id;

    /// <summary>The choice applies: the tone match is on and edits the body.</summary>
    public bool ShowsFeatureColours => _toneOn && !IsFaceDirection;

    /// <summary>Selects the colour of nipples and genitals ("natural", "vibrant", "look" or "skin").</summary>
    public void SelectFeatureColour(string id) => FeatureColours.First(s => s.Id == id).IsSelected = true;

    private void LoadFeatureColour()
    {
        var stored = Studio.User.TextureSetFeatureColour(Studio.BodySet?.Key);
        var choice = FeatureColours.FirstOrDefault(c => string.Equals(c.Id, stored, StringComparison.OrdinalIgnoreCase)) ?? FeatureColours[0];
        if (choice.IsSelected)
            return;
        _loadingFeatureColour = true;
        try
        {
            choice.IsSelected = true;
        }
        finally
        {
            _loadingFeatureColour = false;
        }
    }

    private void OnFeatureColourChanged()
    {
        OnPropertyChanged(nameof(FeatureColour));
        if (!_loadingFeatureColour && Studio.BodySet is { } body)
            Studio.User.SetTextureSetFeatureColour(body.Key, FeatureColour);
        Refresh();
    }

    private void LoadMaterial()
    {
        var key = Studio.BodySet?.Key;
        var stored = key is null ? null : Studio.User.TextureSetMaterial(key);
        var id = string.Equals(stored, LookMaterial.FromSet, StringComparison.OrdinalIgnoreCase) ? LookMaterial.FromSet : LookMaterial.FromCharacter;
        _loadingMaterial = true;
        try
        {
            Materials.First(m => m.Id == id).IsSelected = true;
        }
        finally
        {
            _loadingMaterial = false;
        }
        OnPropertyChanged(nameof(Material));
        OnPropertyChanged(nameof(MaterialText));
    }

    private void OnMaterialChanged()
    {
        OnPropertyChanged(nameof(Material));
        if (_loadingMaterial || Studio.BodySet is not { } body)
            return;
        Studio.User.SetTextureSetMaterial(body.Key, Material);
    }

    /// <summary>Selects where the generated look's specular, gloss and bump settings come from ("character" or "set").</summary>
    public void SelectMaterial(string id) => Materials.First(s => s.Id == id).IsSelected = true;

    public bool IsFaceDirection => Direction == DirectionFace;

    /// <summary>Run the tone match (on by default).</summary>
    public bool ToneOn
    {
        get => _toneOn;
        set
        {
            if (SetProperty(ref _toneOn, value))
                OnStepsChanged();
        }
    }

    /// <summary>Run the neck seam (on by default).</summary>
    public bool SeamOn
    {
        get => _seamOn;
        set
        {
            if (SetProperty(ref _seamOn, value))
                OnStepsChanged();
        }
    }

    /// <summary>Tone match strength: 0 leaves the maps unchanged, 1 (default) matches fully.</summary>
    public double Strength
    {
        get => _strength;
        set
        {
            if (SetProperty(ref _strength, Math.Clamp(Math.Round(value, 2), 0, 1)))
                Refresh();
        }
    }

    /// <summary>
    /// How much of the neck step the face takes, 0 to 1: 0.7 by default in the body direction, 1 in the
    /// face direction (the body set's maps stay as they are). Each direction keeps its own value.
    /// </summary>
    public double FaceShare
    {
        get => IsFaceDirection ? _faceShareFace : _faceShareBody;
        set
        {
            var v = Math.Clamp(Math.Round(value, 2), 0, 1);
            var changed = IsFaceDirection ? SetProperty(ref _faceShareFace, v) : SetProperty(ref _faceShareBody, v);
            if (changed)
                Refresh();
        }
    }

    /// <summary>Selects a direction by id ("body" or "face").</summary>
    public void SelectDirection(string id) => Directions.First(s => s.Id == id).IsSelected = true;

    /// <summary>Selects a tone match mode by id ("global" or "spatial").</summary>
    public void SelectMode(string id) => Modes.First(s => s.Id == id).IsSelected = true;

    public override string ReviewSheetText => SeamOn
        ? "A run writes the seam strip sheet (neck-seam_strip): the neck band before and after, side by side."
        : "A run writes the toned maps; the preview below shows them before and after.";

    protected override IReadOnlyList<string> ReviewSheetPatterns => SeamOn
        ? ["*neck-seam_strip*.png"]
        : ["*_tone_*.png"];

    protected override (bool Available, string Text) Route() => G2fRoute();

    protected override bool UsesBodySet => true;

    /// <summary>T11-8d: the swapped (and tone-matched) torso gets its genitals tile.</summary>
    protected override bool HasGenitalsStep => true;

    /// <summary>The neck-seam step writes the seam strip sheet (SPEC 7.4); the preview shows the last run's.</summary>
    protected override string? SeamStripPattern => "*neck-seam_strip*.png";

    /// <summary>
    /// The edited set's maps first: the body set's in the body direction, the look's face in the face
    /// direction (a slot both sets fill shows the one the run wrote an output for anyway).
    /// </summary>
    protected override IReadOnlyList<PreviewKnownMap> PreviewMaps()
    {
        var look = KnownMaps(Studio.Look);
        var body = KnownMaps(Studio.BodySet);
        return IsFaceDirection ? [.. look, .. body] : [.. body, .. look];
    }

    private void OnStepsChanged()
    {
        OnPropertyChanged(nameof(ReviewSheetText));
        OnPropertyChanged(nameof(ShowsFeatureColours));
        Refresh();
    }

    private void OnDirectionChanged()
    {
        OnPropertyChanged(nameof(Direction));
        OnPropertyChanged(nameof(IsFaceDirection));
        OnPropertyChanged(nameof(FaceShare));
        OnPropertyChanged(nameof(ShowsFeatureColours));
        Refresh();
    }

    /// <summary>T5-6: the genitals tile built after the swap gets the same colour choice as the body.</summary>
    protected override string GenitalsFeatureColour => ShowsFeatureColours ? FeatureColour : ToneFeatureStyle.Skin;

    protected override Func<List<StudioSourceRow>, List<string>, JobFile?> Plan()
    {
        var look = Studio.Look;
        var body = Studio.BodySet;
        var g2f = G2f();
        var cache = Studio.Paths.CacheFolder;
        var spatial = Modes.First(m => m.IsSelected).Id == "spatial";
        var strength = _strength;
        var faceShare = FaceShare;
        var toFace = IsFaceDirection;
        var (tone, seam) = (_toneOn, _seamOn);
        var featureColour = FeatureColour;
        if (!tone && !seam)
            return (_, problems) => { problems.Add("Switch on tone match, neck seam or both."); return null; };
        if (!toFace && !seam)
            return (sources, problems) => BuildTone(look, body, g2f, spatial, strength, featureColour, cache, sources, problems);
        if (!toFace && !tone)
            return (sources, problems) => BuildSeam(look, body, g2f, faceShare, cache, sources, problems);
        return (sources, problems) => BuildCombined(look, body, g2f, tone, seam, toFace, spatial, strength, featureColour, faceShare, cache, sources, problems);
    }

    /// <summary>
    /// The body-swap job (T9-5): the look's and the body set's body tiles (the ones both have), the
    /// look's face maps and the body set's torso maps (diffuse, plus specular, gloss and normal when
    /// both have them).
    /// </summary>
    private static JobFile? BuildCombined(TextureSetEntry? look, TextureSetEntry? body, G2fFiles g2f, bool tone, bool seam, bool toFace, bool spatial,
        double strength, string featureColour, double faceShare, string cache, List<StudioSourceRow> sources, List<string> problems)
    {
        if (look is null)
            problems.Add("Pick a look: its face is kept.");
        if (body is null)
            problems.Add("Pick a body set: its torso, limbs and genitals are used.");
        if (tone && spatial && toFace)
            problems.Add("Spatial mode works only when matching the body to the face's tone; use Global.");

        var (tiles, newOnly) = ToneTiles(look, body, tone && !toFace, sources);
        if (tone && spatial && !toFace)
            AddSpatialNewOnlyNote(newOnly, sources);
        if (look is not null && body is not null && tiles.Count == 0)
            problems.Add("The look and the body set have no body tile (torso, limbs, genitals) with a diffuse map in common.");
        if (look is not null && body is not null && seam && tiles.Count > 0 && !tiles.Any(t => t.Tile == TextureSlots.Torso))
            problems.Add("The neck seam needs a torso diffuse in both the look and the body set.");

        var maps = new List<(string Map, TextureSetMap Face, TextureSetMap? Torso)>();
        foreach (var map in new[] { TextureSlots.Diffuse, TextureSlots.Specular, TextureSlots.Gloss, TextureSlots.Normal })
        {
            var face = MapOf(look, TextureSlots.Face, map);
            var torso = map == TextureSlots.Diffuse ? null : MapOf(body, TextureSlots.Torso, map);
            if (map == TextureSlots.Diffuse)
            {
                sources.Add(StudioSourceRow.For("Face diffuse (look)", face, look?.Label));
                // Both steps are on by default: say which box to change, so Run isn't blocked without a way out.
                if (look is not null && face is null)
                    problems.Add(toFace
                        ? "The look has no face diffuse map to match to the body's tone: choose \"Body to the face's tone\" and untick Neck seam to tone-match the body only."
                        : "The look has no face diffuse map, so the neck seam can't run: untick Neck seam to tone-match the body only.");
                if (face is not null)
                    maps.Add((map, face, null));
            }
            else if (face is not null && torso is not null)
            {
                sources.Add(StudioSourceRow.For($"Face {map} (look)", face, look?.Label));
                maps.Add((map, face, torso));
            }
        }
        foreach (var (map, _, torso) in maps.Where(m => m.Torso is not null))
            sources.Add(StudioSourceRow.For($"Torso {map} (body set)", torso, body?.Label));
        var (figure, uvSet) = AddG2fSources(sources, g2f);

        if (seam)
        {
            var torsoDiffuse = tiles.Where(t => t.Tile == TextureSlots.Torso).Select(t => t.New).FirstOrDefault();
            var sizes = maps.SelectMany(m => new[] { m.Face.Width, m.Torso?.Width }).Append(torsoDiffuse?.Width).OfType<int>().Distinct().ToList();
            if (sizes.Count > 1)
                problems.Add($"The neck seam needs every face and torso map at one size; these are {string.Join(", ", sizes.Order().Select(s => s.ToString(CultureInfo.InvariantCulture) + " px"))}.");
        }
        if (tone && spatial && !toFace)
        {
            foreach (var (tile, original, incoming) in tiles)
            {
                if (original?.Width is { } a && incoming.Width is { } b && a != b)
                    problems.Add($"Spatial mode needs both {tile} tiles at one size ({a} and {b} px); use Global.");
            }
        }
        if (problems.Count > 0 || figure is null || uvSet is null || maps.Count == 0)
            return null;

        var parameters = new JsonObject
        {
            ["direction"] = toFace ? DirectionFace : DirectionBody,
            ["tiles"] = string.Join(",", tiles.Select(t => t.Tile)),
            ["maps"] = string.Join(",", maps.Select(m => m.Map)),
            ["cache"] = cache,
        };
        if (newOnly.Count > 0)
            parameters["newOnlyTiles"] = string.Join(",", newOnly);
        if (!tone)
            parameters["tone"] = false;
        if (!seam)
            parameters["seam"] = false;
        if (tone)
        {
            parameters["strength"] = strength;
            // Written out (T5-5), so a job built now names its a/b transfer and keeps its meaning (and its
            // hash and output folder) if a default changes again: chroma on the body, separate on the face.
            parameters["abTransfer"] = toFace ? ToneMatchJob.DefaultFaceAbTransfer : ToneMatchJob.DefaultAbTransfer;
            if (spatial)
                parameters["mode"] = "spatial";
        }
        if (tone && !toFace && featureColour != ToneFeatureStyle.Skin)
            parameters["featureColour"] = featureColour; // T5-6; "As the skin" builds the job it always did
        if (seam)
        {
            parameters["faceShare"] = faceShare;
            parameters["strip"] = true;
        }
        return new JobFile
        {
            Type = BodySwapJob.TypeName,
            Inputs = [figure, uvSet, .. tiles.Where(t => t.Original is not null).Select(t => t.Original!.Input!), .. tiles.Select(t => t.New.Input!),
                .. maps.Select(m => m.Face.Input!), .. maps.Where(m => m.Torso is not null).Select(m => m.Torso!.Input!)],
            Parameters = parameters,
        };
    }

    /// <summary>
    /// The body tiles of a tone step: those both sets have a diffuse for, and (T5-6, when
    /// <paramref name="allowNewOnly"/>) those only the body set has, which go in as <c>newOnlyTiles</c> and
    /// get the same transform (a look without a genitals map would otherwise leave the body set's genitals
    /// at its own tone). A tile only the look has is skipped. Adds the source rows.
    /// </summary>
    private static (List<(string Tile, TextureSetMap? Original, TextureSetMap New)> Tiles, List<string> NewOnly) ToneTiles(TextureSetEntry? look, TextureSetEntry? body,
        bool allowNewOnly, List<StudioSourceRow> sources)
    {
        var tiles = new List<(string Tile, TextureSetMap? Original, TextureSetMap New)>();
        var newOnly = new List<string>();
        foreach (var tile in ToneMatchJob.BodyTiles)
        {
            var original = MapOf(look, tile, TextureSlots.Diffuse);
            var incoming = MapOf(body, tile, TextureSlots.Diffuse);
            if (look is null || body is null || incoming is null)
            {
                if (look is not null && body is not null && original is not null)
                    sources.Add(new StudioSourceRow($"{TileTitle(tile)} (skipped)", "The body set has no diffuse for it"));
                continue;
            }
            if (original is null)
            {
                if (!allowNewOnly)
                {
                    sources.Add(new StudioSourceRow($"{TileTitle(tile)} (skipped)", "The look has no diffuse for it"));
                    continue;
                }
                newOnly.Add(tile);
            }
            tiles.Add((tile, original, incoming));
        }
        // Only new-only tiles: nothing to measure the look's tone on.
        if (tiles.All(t => t.Original is null))
        {
            foreach (var tile in newOnly)
                sources.Add(new StudioSourceRow($"{TileTitle(tile)} (skipped)", "The look has no diffuse for it"));
            tiles.Clear();
            newOnly.Clear();
        }
        foreach (var tile in newOnly)
            sources.Add(new StudioSourceRow($"{TileTitle(tile)} (look has none)", "Toned with the same transform as the other body tiles"));
        foreach (var (tile, original, _) in tiles)
        {
            if (original is not null)
                sources.Add(StudioSourceRow.For($"Original {tile} diffuse", original, look?.Label));
        }
        foreach (var (tile, _, incoming) in tiles)
            sources.Add(StudioSourceRow.For($"New {tile} diffuse", incoming, body?.Label));
        return (tiles, newOnly);
    }

    /// <summary>
    /// T5-6: in the spatial mode a tile only the body set has can't carry the look's tone map (there is none);
    /// it gets the global transform, and its seam to the torso isn't checked. Said in the sources, not refused.
    /// </summary>
    private static void AddSpatialNewOnlyNote(List<string> newOnly, List<StudioSourceRow> sources)
    {
        foreach (var tile in newOnly)
            sources.Add(new StudioSourceRow("Note", $"Spatial mode: the look has no {tile} map, so the {tile} gets the global tone match only, and its seam to the torso isn't checked."));
    }

    private static JobFile? BuildTone(TextureSetEntry? look, TextureSetEntry? body, G2fFiles g2f, bool spatial, double strength, string featureColour, string cache,
        List<StudioSourceRow> sources, List<string> problems)
    {
        if (look is null)
            problems.Add("Pick a look: its skin tone is kept.");
        if (body is null)
            problems.Add("Pick a body set: its torso, limbs and genitals are used.");

        // Every body tile both sets have a diffuse for, plus (T5-6) one only the body set has: toned with
        // the same transform. A tile only the look has is left as it is.
        var (tiles, newOnly) = ToneTiles(look, body, true, sources);
        if (spatial)
            AddSpatialNewOnlyNote(newOnly, sources);
        if (look is not null && body is not null && tiles.Count == 0)
            problems.Add("The look and the body set have no body tile (torso, limbs, genitals) with a diffuse map in common.");
        var (figure, uvSet) = AddG2fSources(sources, g2f);

        if (spatial)
        {
            foreach (var (tile, original, incoming) in tiles)
            {
                if (original?.Width is { } a && incoming.Width is { } b && a != b)
                    problems.Add($"Spatial mode needs both {tile} tiles at one size ({a} and {b} px); use Global.");
            }
        }
        if (problems.Count > 0 || figure is null || uvSet is null)
            return null;

        var parameters = new JsonObject
        {
            ["tiles"] = string.Join(",", tiles.Select(t => t.Tile)),
            ["strength"] = strength,
            ["abTransfer"] = ToneMatchJob.DefaultAbTransfer, // written out (T5-5), as in the body-swap job
            ["cache"] = cache,
        };
        if (newOnly.Count > 0)
            parameters["newOnlyTiles"] = string.Join(",", newOnly);
        if (spatial)
            parameters["mode"] = "spatial";
        if (featureColour != ToneFeatureStyle.Skin)
            parameters["featureColour"] = featureColour; // T5-6, as in the body-swap job
        return new JobFile
        {
            Type = ToneMatchJob.TypeName,
            Inputs = [.. tiles.Where(t => t.Original is not null).Select(t => t.Original!.Input!), .. tiles.Select(t => t.New.Input!), figure, uvSet],
            Parameters = parameters,
        };
    }

    private static JobFile? BuildSeam(TextureSetEntry? look, TextureSetEntry? body, G2fFiles g2f, double faceShare, string cache,
        List<StudioSourceRow> sources, List<string> problems)
    {
        if (look is null)
            problems.Add("Pick a look: its face is kept.");
        if (body is null)
            problems.Add("Pick a body set: its torso meets the look's face.");
        var (figure, uvSet) = AddG2fSources(sources, g2f);

        // Diffuse is required; specular, gloss and normal go along when both sets have them (texture rule 6).
        var pairs = new List<(string Map, TextureSetMap Face, TextureSetMap Torso)>();
        foreach (var map in new[] { TextureSlots.Diffuse, TextureSlots.Specular, TextureSlots.Gloss, TextureSlots.Normal })
        {
            var face = MapOf(look, TextureSlots.Face, map);
            var torso = MapOf(body, TextureSlots.Torso, map);
            if (map == TextureSlots.Diffuse)
            {
                sources.Add(StudioSourceRow.For("Face diffuse (look)", face, look?.Label));
                sources.Add(StudioSourceRow.For("Torso diffuse (body set)", torso, body?.Label));
                if (look is not null && face is null)
                    problems.Add("The look has no face diffuse map.");
                if (body is not null && torso is null)
                    problems.Add("The body set has no torso diffuse map.");
            }
            else if (face is not null && torso is not null)
            {
                sources.Add(StudioSourceRow.For($"Face {map} (look)", face, look?.Label));
                sources.Add(StudioSourceRow.For($"Torso {map} (body set)", torso, body?.Label));
            }
            if (face is not null && torso is not null)
                pairs.Add((map, face, torso));
        }
        var sizes = pairs.SelectMany(p => new[] { p.Face.Width, p.Torso.Width }).OfType<int>().Distinct().ToList();
        if (sizes.Count > 1)
            problems.Add($"The neck seam needs every map at one size; these are {string.Join(", ", sizes.Order().Select(s => s.ToString(CultureInfo.InvariantCulture) + " px"))}.");
        if (problems.Count > 0 || figure is null || uvSet is null || pairs.Count == 0)
            return null;

        var inputs = new List<string> { figure, uvSet };
        foreach (var (_, face, torso) in pairs)
        {
            inputs.Add(face.Input!);
            inputs.Add(torso.Input!);
        }
        return new JobFile
        {
            Type = NeckSeamJob.TypeName,
            Inputs = inputs,
            Parameters = new JsonObject
            {
                ["maps"] = string.Join(",", pairs.Select(p => p.Map)),
                ["faceShare"] = faceShare,
                ["strip"] = true,
                ["cache"] = cache,
            },
        };
    }

    private static string TileTitle(string tile) => char.ToUpperInvariant(tile[0]) + tile[1..];
}
