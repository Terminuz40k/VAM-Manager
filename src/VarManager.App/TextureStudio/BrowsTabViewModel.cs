using System.Text.Json.Nodes;
using VarManager.Core.TextureSets;
using VarManager.Textures.Brows;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Brows (SPEC goal 3c, section 9) on the look's face tile: find the brows (<c>brow-detect</c>), show
/// their hair flow (<c>brow-flow</c>), remove them from the normal map (<c>brow-remove</c>), or remove
/// them and grow new strands along the flow (<c>brow-remove</c>, mode <c>generate</c>).
/// </summary>
public sealed class BrowsTabViewModel : StudioTabViewModel
{
    public const string Detect = "detect";
    public const string Flow = "flow";
    public const string Remove = "remove";
    public const string Generate = "generate";

    public BrowsTabViewModel(TextureStudioSectionViewModel studio)
        : base(studio, "brows", "Brows")
    {
        Operations = StudioChoice.Group(OnOperationChanged,
            new StudioChoice(Detect, "Find brows", "Find the brows on the face diffuse and outline them (brow-detect)."),
            new StudioChoice(Flow, "Hair flow", "The direction the brow hairs grow in (brow-flow)."),
            new StudioChoice(Remove, "Remove", "Remove the brows from the normal map; the brow ridge stays (brow-remove)."),
            new StudioChoice(Generate, "Remove and regrow", "Remove the brows, then draw new strands along the hair flow (brow-remove, generate)."));
    }

    public override string Description =>
        "Find, remove or regrow the eyebrows in the look's face normal map, guided by the face diffuse.";

    public IReadOnlyList<StudioChoice> Operations { get; }

    public string Operation => Operations.First(o => o.IsSelected).Id;

    /// <summary>Selects an operation by id ("detect", "flow", "remove", "generate").</summary>
    public void SelectOperation(string id) => Operations.First(o => o.Id == id).IsSelected = true;

    public override string ReviewSheetText => Operation switch
    {
        Detect => "A run writes the brow overlay (face_brow_overlay): the brows found, with their spines.",
        Flow => "A run writes the flow overlay (face_brow_flow_overlay): the hair direction over the brows.",
        _ => "A run writes the edit mask (face_brow_edit) and the new normal map; their relit compare sheet comes with the previews (T9-3).",
    };

    protected override IReadOnlyList<string> ReviewSheetPatterns => Operation switch
    {
        Detect => ["face_brow_overlay*.png"],
        Flow => ["face_brow_flow_overlay*.png"],
        _ => ["face_brow_edit*.png"],
    };

    protected override (bool Available, string Text) Route() => G2fRoute();

    private void OnOperationChanged()
    {
        OnPropertyChanged(nameof(Operation));
        OnPropertyChanged(nameof(ReviewSheetText));
        Refresh();
    }

    protected override Func<List<StudioSourceRow>, List<string>, JobFile?> Plan()
    {
        var look = Studio.Look;
        var operation = Operation;
        var g2f = G2f();
        var cache = Studio.Paths.CacheFolder;
        return (sources, problems) => Build(look, operation, g2f, cache, sources, problems);
    }

    private static JobFile? Build(TextureSetEntry? look, string operation, G2fFiles g2f, string cache, List<StudioSourceRow> sources, List<string> problems)
    {
        var needsNormal = operation is Remove or Generate;
        var (figure, uvSet) = AddG2fSources(sources, g2f);
        var diffuse = MapOf(look, TextureSlots.Face, TextureSlots.Diffuse);
        sources.Add(StudioSourceRow.For("Face diffuse", diffuse, look?.Label));
        TextureSetMap? normal = null;
        if (needsNormal)
        {
            normal = MapOf(look, TextureSlots.Face, TextureSlots.Normal);
            sources.Add(StudioSourceRow.For("Face normal", normal, look?.Label));
        }
        if (look is null)
        {
            problems.Add("Pick a look.");
        }
        else
        {
            if (diffuse is null)
                problems.Add("The look has no face diffuse map; brows are found on it.");
            if (needsNormal && normal is null)
                problems.Add("The look has no face normal map to remove the brows from.");
            if (diffuse?.Width is { } d && normal?.Width is { } n && d != n)
                problems.Add($"The face diffuse ({d} px) and normal map ({n} px) must be one size.");
        }
        if (problems.Count > 0 || figure is null || uvSet is null)
            return null;

        var parameters = new JsonObject { ["cache"] = cache };
        var type = operation switch
        {
            Detect => BrowDetectJob.TypeName,
            Flow => BrowFlowJob.TypeName,
            _ => BrowRemoveJob.TypeName,
        };
        List<string> inputs = [figure, uvSet, diffuse!.Input!];
        if (needsNormal)
        {
            inputs.Add(normal!.Input!);
            parameters["roles"] = "diffuse,normal";
            parameters["mode"] = operation == Generate ? BrowRemoveJob.Generate : BrowRemoveJob.RemoveOnly;
        }
        return new JobFile { Type = type, Inputs = inputs, Parameters = parameters };
    }
}
