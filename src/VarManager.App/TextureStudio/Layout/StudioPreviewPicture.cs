using System.ComponentModel;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>
/// The picture area over the existing preview (U3-1): <see cref="StudioPreviewViewModel"/> keeps the state; this
/// gives its modes and maps plain names, puts its zoom, its notes and messages in the picture area's form, and adds
/// the tab's own views (<see cref="StudioPictureView"/>) and "Finished maps" once the run has results.
/// The part strip picks the part (<see cref="ShowPart"/>).
/// </summary>
public sealed class StudioPreviewPicture : StudioPictureViewModel
{
    /// <summary>The id of the extra view that shows the results.</summary>
    public const string ResultsView = "results";

    private readonly StudioPreviewViewModel _preview;
    private readonly StudioResultsViewModel? _results;
    private readonly IReadOnlyList<StudioPictureView> _own;
    private readonly StudioToggle _skinColour;
    private string? _part;
    private string? _view;
    private bool _syncing;

    /// <param name="results">The run's results, for the "Finished maps" view; null leaves it out.</param>
    /// <param name="own">The tab's own views, in order.</param>
    public StudioPreviewPicture(StudioPreviewViewModel preview, StudioResultsViewModel? results = null, params StudioPictureView[] own)
    {
        _preview = preview;
        _results = results;
        _own = own;
        _skinColour = new StudioToggle("Skin colour", () => preview.UseAlbedo, on => preview.UseAlbedo = on,
            "On: the relief is lit over the skin's colour. Off: the relief alone, in grey.");
        BuildViews();
        preview.PropertyChanged += OnPreviewChanged;
        foreach (var view in own)
            view.PropertyChanged += OnOwnChanged;
        if (results is not null)
        {
            results.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(StudioResultsViewModel.HasResults))
                    BuildViews();
            };
        }
    }

    /// <summary>
    /// False hides the preview's own views ("Before / after", "Light it", "Neck border") for now: a tab that has nothing to compare
    /// until a run has made it (Convert). Call <see cref="Rebuild"/> when the answer may have changed.
    /// </summary>
    public Func<bool>? ModesReady { get; set; }

    /// <summary>Makes the list of views again, after <see cref="ModesReady"/> changed its mind.</summary>
    public void Rebuild() => BuildViews();

    /// <summary>The note while there is only a before: say which button makes the result ("Press Swap the body to see the result.").</summary>
    public string BeforeNote { get; init; } = "This is how it is now. The result shows after a run.";

    /// <summary>The id of the view on screen: a <see cref="PreviewModes"/> value, <see cref="ResultsView"/> or one of the tab's own.</summary>
    public string? View => Views.FirstOrDefault(v => v.IsSelected)?.Id;

    /// <summary>The finished maps are shown in place of the preview.</summary>
    public bool ShowsResults => View == ResultsView;

    private StudioPictureView? OwnView => View is { } id ? _own.FirstOrDefault(v => v.Id == id) : null;

    /// <summary>
    /// The part to show, also when the preview gets its pictures later; until then, and when it has none of this part,
    /// the picture says so and never shows another part. Null shows whatever the preview shows (a tab without a part strip).
    /// From "Finished maps", or another view that isn't of one part, it goes back to the preview.
    /// </summary>
    public void ShowPart(string? zone)
    {
        _part = zone;
        ApplyPart();
        if (zone is not null && (ShowsResults || OwnView is { IsOfPart: false }))
            ShowView(Views.FirstOrDefault(v => v.Id == _view)?.Id ?? _preview.Mode);
        Refresh();
    }

    /// <summary>Opens a view by its id, when it is there.</summary>
    public void ShowView(string id)
    {
        if (Views.FirstOrDefault(v => v.Id == id) is { } view)
            view.IsSelected = true;
    }

    protected override double ZoomStep => OwnView?.ZoomStep ?? base.ZoomStep;

    protected override void ZoomBy(double factor)
    {
        if (OwnView is { } own)
            own.ZoomBy?.Invoke(factor);
        else
            _preview.ZoomAt(factor, 0.5, 0.5);
    }

    protected override void Fit()
    {
        if (OwnView is { } own)
            own.Fit?.Invoke();
        else
            _preview.ResetView();
    }

    /// <summary>The plain name of a preview mode: "Light it" for Relit, "Neck border" for the seam strip.</summary>
    private static StudioChoice ViewOf(StudioChoice mode) => mode.Id switch
    {
        PreviewModes.Compare => new(mode.Id, mode.Label, "One map before and after the run. Drag, or use the Left and Right keys, to move the line between them."),
        PreviewModes.Relit => new(mode.Id, "Light it", "The relief lit like a real surface. Drag to move the light."),
        PreviewModes.SeamStrip => new(mode.Id, "Neck border", "The border between face and torso, before and after."),
        _ => new(mode.Id, mode.Label, mode.ToolTip),
    };

    /// <summary>The tab's first views, the preview's modes, the tab's other views and "Finished maps". Keeps the view on screen when it is still there.</summary>
    private void BuildViews()
    {
        var views = _own.Where(v => v is { IsAvailable: true, IsFirst: true }).Select(Choice)
            .Concat(ModesReady is null || ModesReady() ? _preview.Modes.Select(ViewOf) : [])
            .Concat(_own.Where(v => v is { IsAvailable: true, IsFirst: false }).Select(Choice)).ToList();
        if (_results?.HasResults == true)
            views.Add(new StudioChoice(ResultsView, "Finished maps", "Every map the last run made, as pictures."));
        if (Views.Select(v => v.Id).SequenceEqual(views.Select(v => v.Id)))
            return;
        if (views.Count == 0)
        {
            Views = [];
            OnViewPicked();
            return;
        }
        var shown = views.FirstOrDefault(v => v.Id == View) ?? views.FirstOrDefault(v => v.Id == _view)
            ?? (_view is null || views.All(v => v.Id != _preview.Mode) ? views[0] : views.First(v => v.Id == _preview.Mode));
        StudioChoice.Group(OnViewPicked, [.. views]);
        Quietly(() => shown.IsSelected = true);
        Views = views;
        OnViewPicked();

        static StudioChoice Choice(StudioPictureView view) => new(view.Id, view.Label, view.ToolTip);
    }

    private void OnViewPicked()
    {
        if (_syncing)
            return;
        if (View is { } id)
        {
            // Where a part picked from the results goes back to.
            if (id != ResultsView && OwnView is not { IsOfPart: false })
                _view = id;
            if (id != _preview.Mode && _preview.Modes.Any(m => m.Id == id))
                _preview.SelectMode(id);
        }
        Refresh();
    }

    private void BuildMaps()
    {
        // "Light it" always lights the relief, and the neck border is a sheet of its own: the choice is for before and after.
        if (_preview.Maps.Count == 0 || View != PreviewModes.Compare || PartIsMissing)
        {
            Maps = [];
            return;
        }
        if (!Maps.Select(m => m.Id).SequenceEqual(_preview.Maps.Select(m => m.Id)))
        {
            var maps = _preview.Maps.Select(m => new StudioChoice(m.Id, StudioNames.Map(m.Id), m.Id == TextureSlots.Normal ? "The small bumps of the skin, lit so they show" : null)).ToArray();
            StudioChoice.Group(() =>
            {
                if (!_syncing && maps.FirstOrDefault(m => m.IsSelected) is { } map && _preview.Maps.Any(m => m.Id == map.Id))
                    _preview.SelectMap(map.Id);
            }, maps);
            Maps = maps;
        }
        if (Maps.FirstOrDefault(m => m.Id == _preview.SelectedMap) is { } shown)
            Quietly(() => shown.IsSelected = true);
    }

    private void OnPreviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(StudioPreviewViewModel.Mode):
                if (_preview.Modes.Any(m => m.Id == View) && Views.FirstOrDefault(v => v.Id == _preview.Mode) is { } view)
                {
                    Quietly(() => view.IsSelected = true);
                    _view = view.Id;
                }
                Refresh();
                break;
            // Every update of the preview raises this, with its new parts in place.
            case nameof(StudioPreviewViewModel.HasTiles):
                ApplyPart();
                Refresh();
                break;
            case nameof(StudioPreviewViewModel.UseAlbedo):
                _skinColour.Refresh();
                Refresh();
                break;
            // SelectedMap is raised when the preview has refilled its maps for another part, so it covers both.
            case nameof(StudioPreviewViewModel.SelectedMap) or nameof(StudioPreviewViewModel.Before) or nameof(StudioPreviewViewModel.After)
                or nameof(StudioPreviewViewModel.Message) or nameof(StudioPreviewViewModel.Status) or nameof(StudioPreviewViewModel.LightText)
                or nameof(StudioPreviewViewModel.Zoom) or nameof(StudioPreviewViewModel.IsRendering):
                Refresh();
                break;
        }
    }

    private void OnOwnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StudioPictureView.IsAvailable))
            BuildViews();
        else if (sender == OwnView)
            Refresh();
    }

    private void ApplyPart()
    {
        if (_part is { } part && _preview.SelectedTile != part && _preview.Tiles.Any(t => t.Id == part))
            _preview.SelectTile(part);
    }

    /// <summary>The preview has pictures, but none of the part the strip shows.</summary>
    private bool PartIsMissing => _part is not null && _preview.HasTiles && _preview.SelectedTile != _part;

    private void Refresh()
    {
        if (_syncing)
            return;
        BuildMaps();
        if (OwnView is { } own)
        {
            Content = own.Content;
            OwnNote = own.Note;
            Toggles = own.Toggles;
            Actions = own.Actions;
            Show(own.HasPicture, own.Problem, own.Zoom);
        }
        else if (ShowsResults)
        {
            Content = _results;
            OwnNote = null;
            Toggles = [];
            Actions = [];
            Show(true, null, null);
        }
        else
        {
            Content = _preview;
            OwnNote = PreviewNote();
            Toggles = _preview.IsRelit && _preview.HasTiles ? SkinColour : [];
            Actions = [];
            // The neck border is a sheet that scrolls: it doesn't zoom.
            var hasPicture = !PartIsMissing && _preview.HasTiles && (_preview.Before ?? _preview.After) is not null;
            Show(hasPicture, PreviewProblem(), _preview.IsSeamStrip ? null : _preview.Zoom, _preview.HasTiles && !PartIsMissing && _preview.IsRendering);
        }
        OnPropertyChanged(nameof(View));
        OnPropertyChanged(nameof(ShowsResults));
    }

    private IReadOnlyList<StudioToggle> SkinColour => Toggles is [var shown] && shown == _skinColour ? Toggles : [_skinColour];

    private void Show(bool hasPicture, string? problem, double? zoom, bool isLoading = false)
    {
        HasPicture = hasPicture;
        Zoom = zoom;
        Problem = problem;
        IsLoading = isLoading;
    }

    /// <summary>Why the preview has nothing to show, in plain words, or null.</summary>
    private string? PreviewProblem()
    {
        if (PartIsMissing)
            return $"There is no picture of the {_part} here.";
        if (_preview.Message is not { } message)
            return null;
        // A problem the tab reported counts with or without pictures. The preview's other lines only ask for a run,
        // and while nothing is loaded the tab's own empty text says that better.
        var reported = _preview.Status == message;
        if (!_preview.HasTiles)
            return reported ? message : null;
        if (reported)
            return message;
        var part = _preview.SelectedTile;
        if (_preview.IsSeamStrip && _preview.Sources.SeamStrip is null)
            return "The neck border shows here after a run that smooths it.";
        if (_preview.IsRelit && _preview.Sources.Tiles.FirstOrDefault(t => t.Zone == part) is { } tile && tile.Map(TextureSlots.Normal) is null)
            return $"The {part} has no relief map to light.";
        return message;
    }

    /// <summary>What the picture needs said about itself: the light, and why a side is missing. Before and after are labelled on the picture.</summary>
    private string? PreviewNote()
    {
        if (_preview.IsSeamStrip || (_preview.Before ?? _preview.After) is null)
            return null;
        var runMadeThisPart = _preview.Sources.Tiles.FirstOrDefault(t => t.Zone == _preview.SelectedTile)?.HasAfter == true;
        var side =
            _preview.Before is null ? "New map: there is no earlier one to compare with."
            : _preview.After is not null ? null
            : !runMadeThisPart ? BeforeNote
            : _preview is { IsRelit: true, UseAlbedo: false } ? "The run changed the colour only. Turn on Skin colour to see it."
            : "The run left this map as it was.";
        return _preview.IsRelit ? string.Join(" ", new[] { "L" + _preview.LightText[1..] + ".", side }.Where(t => t is not null)) : side;
    }

    private void Quietly(Action change)
    {
        var before = _syncing;
        _syncing = true;
        try
        {
            change();
        }
        finally
        {
            _syncing = before;
        }
    }
}
