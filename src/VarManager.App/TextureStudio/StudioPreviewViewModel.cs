using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.Core.TextureSets;
using VarManager.Textures.Review;

namespace VarManager.App.TextureStudio;

/// <summary>
/// The preview panel of a Texture Studio tab (T9-3, docs/phase2/SPEC.md section 11): before and after
/// with a split slider, the normal map relit by a light dragged on the preview, and on Body swap the
/// seam strip. It shows the part of the tile on screen (zoom with the wheel, pan with the right
/// button), rendered at the size on screen (<see cref="PreviewCrop"/>), off the UI thread; a newer
/// render cancels an older one, and only the newest is ever shown. "After" is the last run's output;
/// the preview never runs the job.
/// </summary>
public sealed class StudioPreviewViewModel : ObservableObject
{
    /// <summary>The deepest zoom: the visible part is 1/64 of the tile across.</summary>
    public const double MaxZoom = 64;

    public const double DefaultAzimuth = Relight.CompareAzimuth;
    public const double DefaultElevation = 35;
    public const double MinElevation = 10;

    private readonly Func<PreviewRequest, CancellationToken, PreviewFrame> _render;
    private PreviewSources _sources = PreviewSources.Empty;
    private CancellationTokenSource? _cancel;
    private int _generation;
    private bool _suspended;
    private bool _useAlbedo = true;
    private double _azimuth = DefaultAzimuth;
    private double _elevation = DefaultElevation;
    private double _split = 0.5;
    private double _zoom = 1;
    private double _centerX = 0.5, _centerY = 0.5;
    private int _viewWidth = 512, _viewHeight = 512;
    private BitmapSource? _before;
    private BitmapSource? _after;
    private string? _message;
    private string _status = "";
    private bool _isRendering;

    /// <param name="hasSeamStrip">Whether the tab offers the seam strip mode (Body swap).</param>
    /// <param name="render">Renders a request (off the UI thread); a renderer over a shared cache in the app.</param>
    public StudioPreviewViewModel(bool hasSeamStrip, Func<PreviewRequest, CancellationToken, PreviewFrame> render)
    {
        _render = render;
        var modes = new List<StudioChoice>
        {
            new(PreviewModes.Compare, "Before / after", "One map before and after the run; drag on the preview to move the split."),
            new(PreviewModes.Relit, "Relit", "The normal map lit as a surface; drag on the preview to move the light (towards the edge is lower). The split moves by its handle at the bottom."),
        };
        if (hasSeamStrip)
            modes.Add(new StudioChoice(PreviewModes.SeamStrip, "Seam strip", StudioPreviewRenderer.SeamStripText));
        Modes = StudioChoice.Group(OnModeChanged, [.. modes]);
        ResetViewCommand = new RelayCommand(ResetView);
    }

    public IReadOnlyList<StudioChoice> Modes { get; }

    public string Mode => Modes.First(m => m.IsSelected).Id;

    public bool IsCompare => Mode == PreviewModes.Compare;

    public bool IsRelit => Mode == PreviewModes.Relit;

    public bool IsSeamStrip => Mode == PreviewModes.SeamStrip;

    /// <summary>What the preview can show now (the last <see cref="Update"/>).</summary>
    public PreviewSources Sources => _sources;

    /// <summary>The tiles the job reads (or Convert wrote), one selected.</summary>
    public ObservableCollection<StudioChoice> Tiles { get; } = [];

    /// <summary>The selected tile's maps, for Before / after.</summary>
    public ObservableCollection<StudioChoice> Maps { get; } = [];

    public bool HasTiles => Tiles.Count > 0;

    /// <summary>Whose skin is shown when the run made several, or that the run's record can't be read; null otherwise.</summary>
    public string? Note => _sources.Note;

    public bool HasNote => Note is not null;

    public string? SelectedTile => Tiles.FirstOrDefault(t => t.IsSelected)?.Id;

    public string? SelectedMap => Maps.FirstOrDefault(m => m.IsSelected)?.Id;

    /// <summary>Relit: light the diffuse as the surface colour, not grey.</summary>
    public bool UseAlbedo
    {
        get => _useAlbedo;
        set
        {
            if (SetProperty(ref _useAlbedo, value))
                Render();
        }
    }

    /// <summary>The light's direction in the tile's plane, degrees: 0 from the right, 90 from the top (as the review sheets).</summary>
    public double LightAzimuth => _azimuth;

    /// <summary>The light's height above the surface, degrees: 90 straight on, lower grazes.</summary>
    public double LightElevation => _elevation;

    public string LightText => string.Create(CultureInfo.InvariantCulture, $"{Relight.Describe(Math.Round(_azimuth))}, {Math.Round(_elevation)}° up");

    /// <summary>Where before ends and after starts, 0 (all after) to 1 (all before). Moving it never renders again.</summary>
    public double Split
    {
        get => _split;
        set => SetProperty(ref _split, Math.Clamp(double.IsNaN(value) ? 0.5 : value, 0, 1));
    }

    /// <summary>1 shows the whole tile; 2 half of it across, and so on.</summary>
    public double Zoom => _zoom;

    /// <summary>The part of the tile on screen.</summary>
    public PreviewRect Region
    {
        get
        {
            var size = 1 / _zoom;
            return new PreviewRect(_centerX - size / 2, _centerY - size / 2, size, size);
        }
    }

    public string ZoomText => string.Create(CultureInfo.InvariantCulture, $"Zoom {_zoom:0.#}×");

    public BitmapSource? Before
    {
        get => _before;
        private set => SetProperty(ref _before, value);
    }

    public BitmapSource? After
    {
        get => _after;
        private set => SetProperty(ref _after, value);
    }

    /// <summary>Why there is nothing to show (no job yet, no normal map, no run yet for the seam strip), or null.</summary>
    public string? Message
    {
        get => _message;
        private set
        {
            if (SetProperty(ref _message, value))
                OnPropertyChanged(nameof(HasMessage));
        }
    }

    public bool HasMessage => _message is not null;

    /// <summary>"Before only: run the job to see the result", the render's size and time.</summary>
    public string Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public bool IsRendering
    {
        get => _isRendering;
        private set => SetProperty(ref _isRendering, value);
    }

    /// <summary>The newest render (running, or done); tests await it.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>How many renders were put on screen; tests read it.</summary>
    public int FramesShown { get; private set; }

    /// <summary>How long the last render shown took.</summary>
    public TimeSpan LastRenderTime { get; private set; }

    public ICommand ResetViewCommand { get; }

    /// <summary>The tab's job or last run changed: new tiles and files. Keeps the tile, map and view when they are still there.</summary>
    public void Update(PreviewSources sources)
    {
        _sources = sources;
        var tile = SelectedTile;
        _suspended = true;
        try
        {
            Tiles.Clear();
            foreach (var t in sources.Tiles)
                Tiles.Add(new StudioChoice(t.Zone, t.Label, t.HasAfter ? "Before and after" : "Before only: run the job to see the result"));
            if (Tiles.Count > 0)
            {
                Group(Tiles, OnTileChanged);
                var keep = Tiles.FirstOrDefault(t => t.Id == tile)
                    ?? Tiles.FirstOrDefault(t => sources.Tiles.First(s => s.Zone == t.Id).HasAfter)
                    ?? Tiles[0];
                keep.IsSelected = true;
            }
            FillMaps();
        }
        finally
        {
            _suspended = false;
        }
        OnPropertyChanged(nameof(HasTiles));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(HasNote));
        OnPropertyChanged(nameof(SelectedTile));
        Render();
    }

    /// <summary>
    /// Shows a problem in place of the preview (the job's folder couldn't be read, say): the frame is
    /// cleared and the line says why. A render still running is dropped.
    /// </summary>
    public void ShowProblem(string text)
    {
        _cancel?.Cancel();
        ++_generation;
        IsRendering = false;
        Before = null;
        After = null;
        Message = text;
        Status = text;
    }

    /// <summary>Selects a mode by id (tests, and the view's buttons through the choices).</summary>
    public void SelectMode(string id) => Modes.First(m => m.Id == id).IsSelected = true;

    public void SelectTile(string zone) => Tiles.First(t => t.Id == zone).IsSelected = true;

    public void SelectMap(string map) => Maps.First(m => m.Id == map).IsSelected = true;

    /// <summary>Sets the light (degrees); renders the relit views again.</summary>
    public void SetLight(double azimuth, double elevation)
    {
        azimuth = ((azimuth % 360) + 360) % 360;
        elevation = Math.Clamp(elevation, MinElevation, 90);
        if (azimuth == _azimuth && elevation == _elevation)
            return;
        _azimuth = azimuth;
        _elevation = elevation;
        OnPropertyChanged(nameof(LightAzimuth));
        OnPropertyChanged(nameof(LightElevation));
        OnPropertyChanged(nameof(LightText));
        if (IsRelit || SelectedMap == TextureSlots.Normal)
            Render();
    }

    /// <summary>The view's size in device pixels: renders are never larger (and at most <see cref="PreviewCrop.MaxSize"/>).</summary>
    public void SetViewSize(int width, int height)
    {
        width = Math.Max(1, width);
        height = Math.Max(1, height);
        if (width == _viewWidth && height == _viewHeight)
            return;
        _viewWidth = width;
        _viewHeight = height;
        Render();
    }

    /// <summary>Zooms by <paramref name="factor"/> keeping the tile point under (fx, fy) (0 to 1 across the view) in place.</summary>
    public void ZoomAt(double factor, double fx, double fy)
    {
        var region = Region;
        var u = region.X + fx * region.Width;
        var v = region.Y + fy * region.Height;
        var zoom = Math.Clamp(_zoom * factor, 1, MaxZoom);
        if (zoom == _zoom)
            return;
        _zoom = zoom;
        var size = 1 / zoom;
        SetCenter(u - fx * size + size / 2, v - fy * size + size / 2);
    }

    /// <summary>Moves the view by a fraction of its own size (a drag of the whole width is 1).</summary>
    public void Pan(double dx, double dy)
    {
        var size = 1 / _zoom;
        SetCenter(_centerX - dx * size, _centerY - dy * size);
    }

    /// <summary>
    /// Shows a part of the tile (T9-7: the brows): zoomed so the larger side of <paramref name="area"/>
    /// fills the view, centred on it, within the zoom limits.
    /// </summary>
    public void ShowRegion(PreviewRect area)
    {
        var side = Math.Max(area.Width, area.Height);
        if (!(side > 0) || double.IsNaN(area.X) || double.IsNaN(area.Y))
            return;
        _zoom = Math.Clamp(1 / side, 1, MaxZoom);
        SetCenter(area.X + area.Width / 2, area.Y + area.Height / 2);
    }

    public void ResetView()
    {
        _zoom = 1;
        SetCenter(0.5, 0.5);
    }

    private void SetCenter(double x, double y)
    {
        var half = 0.5 / _zoom;
        _centerX = Math.Clamp(x, half, 1 - half);
        _centerY = Math.Clamp(y, half, 1 - half);
        OnPropertyChanged(nameof(Zoom));
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(Region));
        Render();
    }

    private void OnModeChanged()
    {
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(IsCompare));
        OnPropertyChanged(nameof(IsRelit));
        OnPropertyChanged(nameof(IsSeamStrip));
        Render();
    }

    private void OnTileChanged()
    {
        OnPropertyChanged(nameof(SelectedTile));
        if (_suspended)
            return;
        _suspended = true;
        try
        {
            FillMaps();
        }
        finally
        {
            _suspended = false;
        }
        Render();
    }

    private void FillMaps()
    {
        var map = SelectedMap;
        Maps.Clear();
        if (_sources.Tiles.FirstOrDefault(t => t.Zone == SelectedTile) is { } tile)
        {
            foreach (var m in tile.Maps)
                Maps.Add(new StudioChoice(m.Map, char.ToUpperInvariant(m.Map[0]) + m.Map[1..], m.Map == TextureSlots.Normal ? "Shown lit by the light set in Relit" : null));
            if (Maps.Count > 0)
            {
                Group(Maps, OnMapChanged);
                (Maps.FirstOrDefault(m => m.Id == map) ?? Maps.FirstOrDefault(m => m.Id == TextureSlots.Diffuse) ?? Maps[0]).IsSelected = true;
            }
        }
        OnPropertyChanged(nameof(SelectedMap));
    }

    private void OnMapChanged()
    {
        OnPropertyChanged(nameof(SelectedMap));
        if (!_suspended)
            Render();
    }

    /// <summary>Makes the choices a group where one is selected; none is selected yet.</summary>
    private static void Group(IReadOnlyList<StudioChoice> choices, Action changed)
    {
        foreach (var choice in choices)
        {
            choice.Selected += (_, _) =>
            {
                foreach (var other in choices.Where(c => c != choice))
                    other.IsSelected = false;
                changed();
            };
        }
    }

    /// <summary>The request for the preview's state now.</summary>
    public PreviewRequest Request() => new(
        _sources.Tiles.FirstOrDefault(t => t.Zone == SelectedTile),
        Mode,
        SelectedMap ?? TextureSlots.Diffuse,
        Region,
        _viewWidth,
        _viewHeight,
        _azimuth,
        _elevation,
        _useAlbedo,
        _sources.Convention,
        _sources.SeamStrip);

    /// <summary>
    /// Starts a render of the state now, off the UI thread. A render still running is cancelled and its
    /// result dropped even if it finishes: only the newest request is ever shown.
    /// </summary>
    public void Render()
    {
        if (_suspended)
            return;
        _cancel?.Cancel();
        var cancel = new CancellationTokenSource();
        _cancel = cancel;
        var generation = ++_generation;
        Pending = RenderAsync(Request(), cancel, generation);
    }

    private async Task RenderAsync(PreviewRequest request, CancellationTokenSource cancel, int generation)
    {
        IsRendering = true;
        PreviewFrame frame;
        try
        {
            var token = cancel.Token;
            frame = await Task.Run(() => _render(request, token), token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e)
        {
            // A map that can't be read (gone, not an image) is a line on the preview, never a crash.
            frame = PreviewFrame.Note($"The preview couldn't be made: {e.Message}");
        }
        finally
        {
            if (generation == _generation)
                IsRendering = false;
        }
        if (generation != _generation || cancel.IsCancellationRequested)
            return;
        cancel.Dispose();
        if (_cancel == cancel)
            _cancel = null;
        Show(request, frame);
    }

    private void Show(PreviewRequest request, PreviewFrame frame)
    {
        Before = frame.Before;
        After = frame.After;
        Message = frame.Message;
        LastRenderTime = frame.Elapsed;
        FramesShown++;
        var shown = frame.After ?? frame.Before;
        if (frame.Message is not null || shown is null)
            Status = "";
        else if (request.Mode == PreviewModes.SeamStrip)
            Status = frame.Detail ?? StudioPreviewRenderer.SeamStripText;
        else
        {
            var what = frame.Detail
                ?? (frame.Before is null ? "After only (Convert writes new tiles)"
                : frame.After is null ? "Before only: run the job to see the result"
                : "Before on the left, after on the right");
            Status = string.Create(CultureInfo.InvariantCulture,
                $"{what}. {shown.PixelWidth} × {shown.PixelHeight} px, {Math.Max(1, (int)Math.Round(frame.Elapsed.TotalMilliseconds))} ms.");
        }
    }
}
