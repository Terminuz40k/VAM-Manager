using System.ComponentModel;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>
/// The picture area over the existing preview (U3-1): <see cref="StudioPreviewViewModel"/> keeps the state; this
/// gives its modes and maps plain names, puts its zoom and messages in the picture area's form, and adds
/// "Finished maps" once the run has results. The part strip picks the part (<see cref="ShowPart"/>).
/// </summary>
public sealed class StudioPreviewPicture : StudioPictureViewModel
{
    /// <summary>The id of the extra view that shows the results.</summary>
    public const string ResultsView = "results";

    private readonly StudioPreviewViewModel _preview;
    private readonly StudioResultsViewModel? _results;
    private bool _syncing;

    /// <param name="results">The run's results, for the "Finished maps" view; null leaves it out.</param>
    public StudioPreviewPicture(StudioPreviewViewModel preview, StudioResultsViewModel? results = null)
    {
        _preview = preview;
        _results = results;
        BuildViews();
        preview.PropertyChanged += OnPreviewChanged;
        if (results is not null)
        {
            results.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(StudioResultsViewModel.HasResults))
                    BuildViews();
            };
        }
    }

    /// <summary>The finished maps are shown in place of the preview.</summary>
    public bool ShowsResults => Views.Any(v => v.IsSelected && v.Id == ResultsView);

    /// <summary>Shows a part, when the preview has it.</summary>
    public void ShowPart(string zone)
    {
        if (_preview.SelectedTile != zone && _preview.Tiles.Any(t => t.Id == zone))
            _preview.SelectTile(zone);
    }

    /// <summary>Opens a view by its id (a <see cref="PreviewModes"/> value or <see cref="ResultsView"/>), when it is there.</summary>
    public void ShowView(string id)
    {
        if (Views.FirstOrDefault(v => v.Id == id) is { } view)
            view.IsSelected = true;
    }

    protected override void ZoomBy(double factor) => _preview.ZoomAt(factor, 0.5, 0.5);

    protected override void Fit() => _preview.ResetView();

    /// <summary>The plain name of a preview mode: "Light it" for Relit, "Neck border" for the seam strip.</summary>
    private static string ViewName(StudioChoice mode) => mode.Id switch
    {
        PreviewModes.Relit => "Light it",
        PreviewModes.SeamStrip => "Neck border",
        _ => mode.Label,
    };

    /// <summary>The preview's modes, with "Finished maps" last while there are results. Keeps the view on screen when it is still there.</summary>
    private void BuildViews()
    {
        var hasResults = _results?.HasResults == true;
        if (Views.Count > 0 && Views.Any(v => v.Id == ResultsView) == hasResults)
            return;
        var views = _preview.Modes.Select(m => new StudioChoice(m.Id, ViewName(m), m.ToolTip)).ToList();
        if (hasResults)
            views.Add(new StudioChoice(ResultsView, "Finished maps", "Every map the last run made, as pictures."));
        StudioChoice.Group(OnViewPicked, [.. views]);
        Quietly(() => views.First(v => v.Id == _preview.Mode).IsSelected = true);
        Views = views;
        Refresh();
    }

    private void OnViewPicked()
    {
        if (_syncing)
            return;
        if (Views.FirstOrDefault(v => v.IsSelected) is { } view && view.Id != ResultsView && view.Id != _preview.Mode)
            _preview.SelectMode(view.Id);
        Refresh();
    }

    private void BuildMaps()
    {
        // "Light it" always lights the relief, and the neck border is a sheet of its own: the choice is for before and after.
        if (_preview.Maps.Count == 0 || !_preview.IsCompare || ShowsResults)
        {
            Maps = [];
            return;
        }
        if (!Maps.Select(m => m.Id).SequenceEqual(_preview.Maps.Select(m => m.Id)))
        {
            var maps = _preview.Maps.Select(m => new StudioChoice(m.Id, StudioNames.Map(m.Id), m.ToolTip)).ToArray();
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
                if (!ShowsResults && Views.FirstOrDefault(v => v.Id == _preview.Mode) is { } view)
                    Quietly(() => view.IsSelected = true);
                Refresh();
                break;
            // SelectedMap is raised when the preview has refilled its maps for another part, so it covers both.
            case nameof(StudioPreviewViewModel.SelectedMap) or nameof(StudioPreviewViewModel.HasTiles)
                or nameof(StudioPreviewViewModel.Before) or nameof(StudioPreviewViewModel.After) or nameof(StudioPreviewViewModel.Message)
                or nameof(StudioPreviewViewModel.Zoom) or nameof(StudioPreviewViewModel.IsRendering):
                Refresh();
                break;
        }
    }

    private void Refresh()
    {
        var results = ShowsResults;
        var parts = _preview.HasTiles;
        Content = results ? _results : _preview;
        HasPicture = results || (parts && (_preview.Before ?? _preview.After) is not null);
        // The neck border is a sheet that scrolls and the results are a list: neither zooms.
        Zoom = results || _preview.IsSeamStrip ? null : _preview.Zoom;
        // Without a part the preview speaks of jobs; the tab's own empty text says it better.
        Problem = results || !parts ? null : _preview.Message;
        IsLoading = !results && parts && _preview.IsRendering;
        BuildMaps();
        OnPropertyChanged(nameof(ShowsResults));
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
