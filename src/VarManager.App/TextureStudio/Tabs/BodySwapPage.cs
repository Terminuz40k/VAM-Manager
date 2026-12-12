using System.ComponentModel;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.TextureSets;
using VarManager.Textures.Looks;

namespace VarManager.App.TextureStudio.Tabs;

/// <summary>
/// U3-2: Body swap on the page: the look whose face is kept and the body used, the four parts, the picture with "Neck border",
/// and the settings in plain words. The tab's choices keep their names; the page shows them as "The body" or "Overall".
/// </summary>
public sealed class BodySwapPage : StudioTabPage
{
    private readonly BodySwapTabViewModel _tab;
    private readonly Dictionary<string, string> _thumbnails = [];

    public BodySwapPage(BodySwapTabViewModel tab, TextureStudioSectionViewModel studio)
        : base(tab, studio, () => "Swap the body", "Swap again",
            "Swaps the body. The new maps go to the staging folder in VarManagerData; nothing goes into VaM.", "RunJob",
            StudioSourceCardViewModel.ForStudio("Keep the face of", "look", studio.Looks, studio.LookMaps),
            StudioSourceCardViewModel.ForStudio("Use the body of", "body", studio.BodySets, studio.BodyMaps))
    {
        _tab = tab;
        var picture = new StudioPreviewPicture(tab.Preview, Results)
        {
            EmptyTitle = "No look chosen yet",
            EmptyText = "Choose the look whose face you keep, and the body you want to give it.",
            BeforeNote = "Before. Press Swap the body to see the result.",
        };
        Picture = picture;
        Parts = new StudioPartStripViewModel(p => picture.ShowPart(p.Id));
        Parts.Select(TextureSlots.Torso);
        Directions = Plain(tab.Directions, id => id == BodySwapTabViewModel.DirectionFace
            ? ("The face", "Match the look's face to the body's tone; the body stays as it is.")
            : ("The body", "Match the body to the look's face tone; the face stays as it is (the usual way)."));
        Modes = Plain(tab.Modes, id => id == "spatial"
            ? ("Area by area", "Carries the look's tone across island by island, blush and tan lines included. Needs both at one size, and works only when the body is matched to the face.")
            : ("Overall", "One colour change for the whole body."));
        Materials = Plain(tab.Materials, id => id == LookMaterial.FromSet
            ? ("The body", "The new look uses the body's shine and bump settings, made for its maps.")
            : ("The look", "The new look keeps the look's own shine and bump settings (the usual way)."));
        tab.PropertyChanged += OnTabChanged;
        studio.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TextureStudioSectionViewModel.BodySet))
                OnPropertyChanged(nameof(CanChooseMaterial));
        };
        Attach();
    }

    public IReadOnlyList<StudioChoice> Directions { get; }

    public IReadOnlyList<StudioChoice> Modes { get; }

    public IReadOnlyList<StudioChoice> Materials { get; }

    /// <summary>The direction is a choice while the tone is matched, and when the face is the one that changes (it can't stay hidden then).</summary>
    public bool ShowsDirection => _tab.ToneOn || _tab.IsFaceDirection;

    /// <summary>Spatial matching only exists when the body is matched to the face.</summary>
    public bool ShowsMode => _tab.ToneOn;

    /// <summary>A body that is a folder of maps has no skin settings of its own to give.</summary>
    public bool CanChooseMaterial => Studio.BodySet is { Kind: not TextureSetKind.Folder };

    /// <summary>The colour of the nipples and genitals as the drop-down's choice; picking one selects it on the tab.</summary>
    public StudioChoice? FeatureColour
    {
        get => _tab.FeatureColours.FirstOrDefault(c => c.IsSelected);
        set
        {
            if (value is not null)
                value.IsSelected = true;
        }
    }

    public bool ShowsGenitalsTick => _tab.Genitals is not null;

    public override string ToString() => "Body swap";

    protected override (string Status, string? Detail) ReadyText() =>
        (_tab.ToneOn && _tab.SeamOn ? "Ready: match the tone and smooth the neck" : _tab.ToneOn ? "Ready: match the tone" : "Ready: smooth the neck", null);

    protected override string NothingChosenText => "Choose the look whose face you keep, and the body to use.";

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BodySwapTabViewModel.ToneOn) or nameof(BodySwapTabViewModel.IsFaceDirection):
                OnPropertyChanged(nameof(ShowsDirection));
                OnPropertyChanged(nameof(ShowsMode));
                break;
            case nameof(BodySwapTabViewModel.Material):
                OnPropertyChanged(nameof(CanChooseMaterial));
                break;
            case nameof(BodySwapTabViewModel.FeatureColour):
                OnPropertyChanged(nameof(FeatureColour));
                break;
        }
    }

    protected override string SubjectOf() => $"{Tab.SubjectKey}|{Studio.BodySet?.Key}";

    /// <summary>The map the part's chip shows: the face from the look, the rest from the body (the other way round when the face is the one that changes).</summary>
    private TextureSetMap? ChipMap(string zone)
    {
        var look = Studio.Look?.Maps.FirstOrDefault(m => m.Zone == zone && m.Map == TextureSlots.Diffuse && m.Input is not null);
        var body = Studio.BodySet?.Maps.FirstOrDefault(m => m.Zone == zone && m.Map == TextureSlots.Diffuse && m.Input is not null);
        return (zone == TextureSlots.Face) != _tab.IsFaceDirection ? look ?? body : body ?? look;
    }

    protected override void UpdateParts()
    {
        if (Parts is not { } strip)
            return;
        var tiles = _tab.Preview.Sources.Tiles;
        var nothing = Studio.Look is null && Studio.BodySet is null;
        strip.Update(() =>
        {
            foreach (var part in strip.Parts)
            {
                var chip = ChipMap(part.Id);
                var has = (Studio.Look?.Maps.Any(m => m.Zone == part.Id) ?? false) || (Studio.BodySet?.Maps.Any(m => m.Zone == part.Id) ?? false);
                if (nothing)
                {
                    part.Block("no look yet");
                    continue;
                }
                if (!has)
                {
                    part.Block(part.Id == TextureSlots.Face ? "not in this look" : "not in the look or body");
                    continue;
                }
                var made = tiles.FirstOrDefault(t => t.Zone == part.Id)?.HasAfter == true;
                var stays = _tab.IsFaceDirection ? part.Id != TextureSlots.Face : part.Id == TextureSlots.Face;
                part.Show(made ? (stays ? "kept" : "new") : stays ? "stays" : "will change");
                var thumbnail = tiles.FirstOrDefault(t => t.Zone == part.Id)?.Map(TextureSlots.Diffuse) is { } shown ? shown.After ?? shown.Before : chip?.Input;
                if (thumbnail is not null && _thumbnails.GetValueOrDefault(part.Id) != thumbnail)
                {
                    _thumbnails[part.Id] = thumbnail;
                    part.Thumbnail = StudioThumbnails.ForFile(thumbnail, StudioThumbnails.PartPixels, part.Label[..1]);
                }
            }
        });
    }
}
