using System.Globalization;
using System.Text.Json.Nodes;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Body swap (SPEC goal 1): keep the look's face, take the body from another set. Two steps, each a
/// job: <c>tone-match</c> (the new body in the look's skin tone, SPEC 6) and <c>neck-seam</c> (level the
/// step where the face meets the torso, SPEC 7). Chaining the steps (the seam on the tone-matched
/// torso) and generating the look are T9-4.
/// </summary>
public sealed class BodySwapTabViewModel : StudioTabViewModel
{
    public const string ToneStep = "tone";
    public const string SeamStep = "seam";

    private double _strength = 1;
    private double _faceShare = 0.7;

    public BodySwapTabViewModel(TextureStudioSectionViewModel studio)
        : base(studio, "body-swap", "Body swap")
    {
        Steps = StudioChoice.Group(OnStepChanged,
            new StudioChoice(ToneStep, "Tone match", "The new body's diffuse maps in the look's skin tone (tone-match)."),
            new StudioChoice(SeamStep, "Neck seam", "Level the colour step where the look's face meets the new torso (neck-seam)."));
        Modes = StudioChoice.Group(Refresh,
            new StudioChoice("global", "Global", "One colour transform for the whole body (SPEC 6.1)."),
            new StudioChoice("spatial", "Spatial", "Carry the look's tone map (blush, tan lines) across, island by island (SPEC 6.2). Needs both sets at one size."));
    }

    public override string Description =>
        "Keep the look's face and take the torso, limbs and genitals from the body set, in the look's skin tone.";

    public IReadOnlyList<StudioChoice> Steps { get; }

    public IReadOnlyList<StudioChoice> Modes { get; }

    public string Step => Steps.First(s => s.IsSelected).Id;

    public bool IsToneStep => Step == ToneStep;

    public bool IsSeamStep => Step == SeamStep;

    /// <summary>Tone match strength: 0 leaves the new set unchanged, 1 (default) matches fully.</summary>
    public double Strength
    {
        get => _strength;
        set
        {
            if (SetProperty(ref _strength, Math.Clamp(Math.Round(value, 2), 0, 1)))
                Refresh();
        }
    }

    /// <summary>How much of the neck step the face takes, 0 to 1 (default 0.7).</summary>
    public double FaceShare
    {
        get => _faceShare;
        set
        {
            if (SetProperty(ref _faceShare, Math.Clamp(Math.Round(value, 2), 0, 1)))
                Refresh();
        }
    }

    /// <summary>Selects a step by id ("tone" or "seam").</summary>
    public void SelectStep(string id) => Steps.First(s => s.Id == id).IsSelected = true;

    /// <summary>Selects a tone match mode by id ("global" or "spatial").</summary>
    public void SelectMode(string id) => Modes.First(s => s.Id == id).IsSelected = true;

    public override string ReviewSheetText => IsSeamStep
        ? "A run writes the seam strip sheet (neck-seam_strip): the neck band before and after, side by side."
        : "A run writes the toned body tiles; their compare sheet comes with the previews (T9-3).";

    protected override IReadOnlyList<string> ReviewSheetPatterns => IsSeamStep
        ? ["*neck-seam_strip*.png"]
        : ["*_tone_*.png"];

    protected override (bool Available, string Text) Route() => G2fRoute();

    private void OnStepChanged()
    {
        OnPropertyChanged(nameof(Step));
        OnPropertyChanged(nameof(IsToneStep));
        OnPropertyChanged(nameof(IsSeamStep));
        OnPropertyChanged(nameof(ReviewSheetText));
        Refresh();
    }

    protected override Func<List<StudioSourceRow>, List<string>, JobFile?> Plan()
    {
        var look = Studio.Look;
        var body = Studio.BodySet;
        var g2f = G2f();
        var cache = Studio.Paths.CacheFolder;
        if (IsSeamStep)
        {
            var faceShare = _faceShare;
            return (sources, problems) => BuildSeam(look, body, g2f, faceShare, cache, sources, problems);
        }
        var spatial = Modes.First(m => m.IsSelected).Id == "spatial";
        var strength = _strength;
        return (sources, problems) => BuildTone(look, body, g2f, spatial, strength, cache, sources, problems);
    }

    private static JobFile? BuildTone(TextureSetEntry? look, TextureSetEntry? body, G2fFiles g2f, bool spatial, double strength, string cache,
        List<StudioSourceRow> sources, List<string> problems)
    {
        if (look is null)
            problems.Add("Pick a look: its skin tone is kept.");
        if (body is null)
            problems.Add("Pick a body set: its torso, limbs and genitals are used.");

        // Every body tile both sets have a diffuse for; the others are left as they are.
        var tiles = new List<(string Tile, TextureSetMap Original, TextureSetMap New)>();
        foreach (var tile in ToneMatchJob.BodyTiles)
        {
            var original = MapOf(look, tile, TextureSlots.Diffuse);
            var incoming = MapOf(body, tile, TextureSlots.Diffuse);
            if (look is not null && body is not null && (original is null || incoming is null))
            {
                // A tile only one set has can't be matched; say so without blocking the rest.
                if (original is not null || incoming is not null)
                    sources.Add(new StudioSourceRow($"{TileTitle(tile)} (skipped)", original is null ? "The look has no diffuse for it" : "The body set has no diffuse for it"));
                continue;
            }
            if (original is null || incoming is null)
                continue;
            tiles.Add((tile, original, incoming));
        }
        foreach (var (tile, original, _) in tiles)
            sources.Add(StudioSourceRow.For($"Original {tile} diffuse", original, look?.Label));
        foreach (var (tile, _, incoming) in tiles)
            sources.Add(StudioSourceRow.For($"New {tile} diffuse", incoming, body?.Label));
        if (look is not null && body is not null && tiles.Count == 0)
            problems.Add("The look and the body set have no body tile (torso, limbs, genitals) with a diffuse map in common.");
        var (figure, uvSet) = AddG2fSources(sources, g2f);

        if (spatial)
        {
            foreach (var (tile, original, incoming) in tiles)
            {
                if (original.Width is { } a && incoming.Width is { } b && a != b)
                    problems.Add($"Spatial mode needs both {tile} tiles at one size ({a} and {b} px); use Global.");
            }
        }
        if (problems.Count > 0 || figure is null || uvSet is null)
            return null;

        var parameters = new JsonObject
        {
            ["tiles"] = string.Join(",", tiles.Select(t => t.Tile)),
            ["strength"] = strength,
            ["cache"] = cache,
        };
        if (spatial)
            parameters["mode"] = "spatial";
        return new JobFile
        {
            Type = ToneMatchJob.TypeName,
            Inputs = [.. tiles.Select(t => t.Original.Input!), .. tiles.Select(t => t.New.Input!), figure, uvSet],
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

        // Diffuse is required; specular and gloss go along when both sets have them (texture rule 6).
        var pairs = new List<(string Map, TextureSetMap Face, TextureSetMap Torso)>();
        foreach (var map in new[] { TextureSlots.Diffuse, TextureSlots.Specular, TextureSlots.Gloss })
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
