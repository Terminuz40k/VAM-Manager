using System.ComponentModel;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio.Tabs;

/// <summary>What the Spots view draws: the tile with the spots found and the painted masks, bound to the tab.</summary>
public sealed class CleanupSpotsPane(CleanupTabViewModel tab)
{
    public CleanupTabViewModel Tab { get; } = tab;
}

/// <summary>
/// U3-2: Cleanup on the page: the look worked on, the four parts as tiles with what was found on each, the "Spots" view with
/// its own zoom, and the settings: how much to find, the tools, the spot list. The tab keeps its names, jobs and stored choices.
/// </summary>
public sealed class CleanupPage : StudioTabPage
{
    private readonly CleanupTabViewModel _tab;
    private readonly StudioPictureView _spots;
    private readonly StudioAction _find;
    private readonly StudioAction _undo;
    private readonly Dictionary<string, string> _thumbnails = [];
    private bool _finding;

    public CleanupPage(CleanupTabViewModel tab, TextureStudioSectionViewModel studio)
        : base(tab, studio, () => tab.IsReviewing ? $"Clean the {tab.Tile}" : "Find spots", "Clean again",
            "Find spots shows what was found and changes nothing. Clean cleans the ticked spots on every map of the part.", "CleanupRun",
            StudioSourceCardViewModel.ForStudio("Working on", "look", studio.Looks, studio.LookMaps))
    {
        _tab = tab;
        _find = new StudioAction("Find again", tab.FindAgainCommand, "Searches the part again, with the sensitivity as it is now.", Id: "CleanupFindAgain");
        _undo = new StudioAction("Undo", tab.UndoCommand, "Puts back what the last stroke, mirror or clear changed.", Glyph: "\uE7A7", Id: "CleanupUndo");
        _spots = new StudioPictureView("spots", "Spots", new CleanupSpotsPane(tab), "The spots found on the part. Click one to tick or untick it; paint with a tool.")
        {
            IsFirst = true,
            ZoomStep = 2,
            ZoomBy = factor => tab.Zoom *= factor,
            Fit = () => tab.Zoom = 1,
            Zoom = tab.Zoom,
            Actions = [_undo],
            HasPicture = tab.HasTileImage,
        };
        var picture = new StudioPreviewPicture(tab.Preview, Results, _spots)
        {
            EmptyTitle = "No look chosen yet",
            EmptyText = "Choose the look to clean. The tile shows here, and the spots found on it.",
            BeforeNote = "Before. Press Clean to see the result.",
        };
        Picture = picture;
        Parts = new StudioPartStripViewModel(p =>
        {
            tab.SelectTile(p.Id);
            picture.ShowPart(p.Id);
        });
        Parts.Select(tab.Tile);
        var glyphs = new Dictionary<string, string>
        {
            [CleanupTabViewModel.Tools.Spots] = "\uE8B3",
            [CleanupTabViewModel.Tools.Fix] = "\uE790",
            [CleanupTabViewModel.Tools.Protect] = "\uE72E",
            [CleanupTabViewModel.Tools.Hair] = "\uE7F8",
            [CleanupTabViewModel.Tools.Region] = "\uE8C8",
            [CleanupTabViewModel.Tools.Eraser] = "\uE75C",
        };
        Tools = Plain(tab.BrushTools, id => id switch
        {
            CleanupTabViewModel.Tools.Spots => ("Pick spots", "Click a spot on the tile to tick or untick it; drag to move the tile."),
            CleanupTabViewModel.Tools.Fix => ("Paint to fix", null),
            CleanupTabViewModel.Tools.Hair => ("Mark hair", null),
            CleanupTabViewModel.Tools.Region => ("Copy from", "Paint where the fill may take skin from. Nothing painted: anywhere nearby."),
            _ => null,
        }).Select(c => new StudioToolChoice(c, glyphs.GetValueOrDefault(c.Id, "\uE70F"))).ToList();
        tab.PropertyChanged += OnCleanupChanged;
        tab.Candidates.CollectionChanged += (_, _) => Refreshed();
        foreach (var tile in tab.Tiles)
            tile.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(StudioChoice.IsSelected) && tile.IsSelected)
                    Parts?.Select(tile.Id);
                OnPropertyChanged(nameof(ShowsGenitalsTick));
                OnPropertyChanged(nameof(PartLabel));
                OnPropertyChanged(nameof(FoundTitle));
                OnPropertyChanged(nameof(ShowsGenitalsReason));
                OnPropertyChanged(nameof(GenitalsReason));
            };
        Attach();
    }

    public IReadOnlyList<StudioToolChoice> Tools { get; }

    public override string ToString() => "Cleanup";

    /// <summary>"torso": the part the list and the Clean button are about.</summary>
    public string PartLabel => _tab.Tile;

    public string FoundTitle => $"Found on the {_tab.Tile}";

    /// <summary>"4 of 5 will be cleaned", or empty before anything is found.</summary>
    public string FoundCount => !_tab.HasCandidates ? "" : $"{_tab.Candidates.Count(c => c.IsEnabled)} of {_tab.Candidates.Count} will be cleaned";

    /// <summary>The genitals tile is built from the torso only.</summary>
    public bool ShowsGenitalsTick => _tab.Genitals is not null && _tab.Tile == TextureSlots.Torso;

    public bool ShowsGenitalsReason => _tab.Genitals is not null && _tab.Tile != TextureSlots.Torso;

    public string? GenitalsReason => _tab.GenitalsNotApplicable;

    protected override IReadOnlyList<StudioAction> ExtraActions => _tab.IsReviewing ? [_find] : [];

    protected override bool RunMadeResults => base.RunMadeResults && !_finding;

    protected override string SubjectOf() => $"{Tab.SubjectKey}|{_tab.Tile}";

    protected override string NothingChosenText => "Choose the look to clean.";

    protected override (string Status, string? Detail) ReadyText() =>
        _tab.IsReviewing ? (_tab.SummaryText, "Your original files are never changed, and nothing goes into VaM yet.")
            : ($"Ready: find the spots on the {_tab.Tile}", "Nothing is cleaned until you have seen what was found.");

    protected override string DoneText(int files) => $"The {_tab.Tile} is cleaned: {StudioNames.Count(files, "file")} {(files == 1 ? "is" : "are")} ready.";

    private void OnCleanupChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(StudioTabViewModel.IsRunActive):
                if (_tab.IsRunActive)
                    _finding = !_tab.IsReviewing;
                break;
            case nameof(CleanupTabViewModel.Zoom):
                _spots.Zoom = _tab.Zoom;
                break;
            case nameof(CleanupTabViewModel.HasTileImage):
                _spots.HasPicture = _tab.HasTileImage;
                break;
            case nameof(CleanupTabViewModel.RunLabel) or nameof(CleanupTabViewModel.SummaryText) or nameof(CleanupTabViewModel.GenitalsNote):
                OnPropertyChanged(nameof(FoundCount));
                Refreshed();
                break;
            case nameof(StudioTabViewModel.Genitals):
                OnPropertyChanged(nameof(ShowsGenitalsTick));
                OnPropertyChanged(nameof(ShowsGenitalsReason));
                OnPropertyChanged(nameof(GenitalsReason));
                break;
        }
    }

    private void Refreshed()
    {
        UpdateParts();
        Sync();
    }

    protected override void UpdateParts()
    {
        if (Parts is not { } strip)
            return;
        var look = Studio.Look;
        strip.Update(() =>
        {
            foreach (var part in strip.Parts)
            {
                var thumbnail = look?.Maps.FirstOrDefault(m => m.Zone == part.Id && m.Map == TextureSlots.Diffuse && m.Input is not null)?.Input;
                if (look is null)
                {
                    part.Block("no look yet");
                    continue;
                }
                if (part.Id == TextureSlots.Genitals && !_tab.Tiles.First(t => t.Id == part.Id).IsEnabled)
                    part.Block(_tab.GenitalsNote is { Length: > 0 } ? "not available" : "not in this look");
                else if (thumbnail is null && !look.Maps.Any(m => m.Zone == part.Id))
                    part.Block("not in this look");
                else
                    part.Show(part.Id == _tab.Tile && _tab.IsReviewing ? (_tab.Candidates.Count == 0 ? "nothing found" : $"{_tab.Candidates.Count} found") : "nothing found yet");
                if (thumbnail is not null && _thumbnails.GetValueOrDefault(part.Id) != thumbnail)
                {
                    _thumbnails[part.Id] = thumbnail;
                    part.Thumbnail = StudioThumbnails.ForFile(thumbnail, StudioThumbnails.PartPixels, part.Label[..1]);
                }
            }
        });
    }
}
