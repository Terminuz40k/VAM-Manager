using System.Text.Json.Nodes;
using VarManager.Core.TextureSets;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Cleanup (SPEC goal 2, section 8): finds blemish candidates on one of the look's diffuse tiles
/// (<c>blemish-detect</c>). Toggling candidates and painting masks is T9-2; the fill runs from there.
/// </summary>
public sealed class CleanupTabViewModel : StudioTabViewModel
{
    public CleanupTabViewModel(TextureStudioSectionViewModel studio)
        : base(studio, "cleanup", "Cleanup")
    {
        Tiles = StudioChoice.Group(Refresh,
            new StudioChoice(TextureSlots.Face, "Face", "Leaves the eyes, brows, lips and nostrils alone (face_features)."),
            new StudioChoice(TextureSlots.Torso, "Torso", "Leaves the areolae and the pubic area alone (the pubic area has its own tool)."),
            new StudioChoice(TextureSlots.Limbs, "Limbs", "Leaves the finger and toe nails alone."));
    }

    public override string Description =>
        "Find blemishes, moles and scars on one of the look's tiles. Choosing which to remove comes with the mask view (T9-2).";

    public IReadOnlyList<StudioChoice> Tiles { get; }

    public string Tile => Tiles.First(t => t.IsSelected).Id;

    /// <summary>Selects a tile by id ("face", "torso", "limbs").</summary>
    public void SelectTile(string id) => Tiles.First(t => t.Id == id).IsSelected = true;

    public override string ReviewSheetText =>
        "A run writes the candidate overlay (<tile>_blemish_overlay): every candidate outlined on the tile.";

    protected override IReadOnlyList<string> ReviewSheetPatterns => [$"{Tile}_blemish_overlay*.png"];

    protected override (bool Available, string Text) Route() => G2fRoute();

    protected override Func<List<StudioSourceRow>, List<string>, JobFile?> Plan()
    {
        var look = Studio.Look;
        var tile = Tile;
        var g2f = G2f();
        var cache = Studio.Paths.CacheFolder;
        return (sources, problems) => Build(look, tile, g2f, cache, sources, problems);
    }

    private static JobFile? Build(TextureSetEntry? look, string tile, G2fFiles g2f, string cache, List<StudioSourceRow> sources, List<string> problems)
    {
        var diffuse = MapOf(look, tile, TextureSlots.Diffuse);
        var (figure, uvSet) = AddG2fSources(sources, g2f);
        sources.Add(StudioSourceRow.For($"{char.ToUpperInvariant(tile[0])}{tile[1..]} diffuse", diffuse, look?.Label));
        if (look is null)
            problems.Add("Pick a look to clean.");
        else if (diffuse is null)
            problems.Add($"The look has no {tile} diffuse map.");
        if (problems.Count > 0 || figure is null || uvSet is null)
            return null;

        return new JobFile
        {
            Type = BlemishDetectJob.TypeName,
            Inputs = [figure, uvSet, diffuse!.Input!],
            Parameters = new JsonObject
            {
                ["tile"] = tile,
                ["cache"] = cache,
            },
        };
    }
}
