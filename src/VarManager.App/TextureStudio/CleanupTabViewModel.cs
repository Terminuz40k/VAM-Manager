using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.Core.TextureSets;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Genitals;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Cleanup (SPEC goal 2, section 8; T9-2): cleans blemishes, moles and pubic hair on one of the look's
/// tiles with the <c>clean</c> job, every map of the tile together. Detection is only a suggestion
/// (user decision 2026-12-09), so nothing found is changed before the user has seen it: the first run
/// finds the spots (<c>detectOnly</c>) and shows them on the tile and in a list; the user unticks what
/// should stay (in the list, or by clicking the spot on the tile); the next run cleans the rest. What
/// the user unticked is the job's <c>disable</c>, kept per look and tile in
/// <see cref="CleanupChoicesStore"/>, so a re-run, or a new session, keeps the choices.
/// </summary>
public sealed partial class CleanupTabViewModel : StudioTabViewModel
{
    /// <summary>The clean job's type (<c>Cleanup/CleanJob</c>, T7-4).</summary>
    public const string CleanJobType = "clean";

    /// <summary>The clean job's role for a hair layer's generated region: strands are found and filled inside it (T7-6).</summary>
    public const string HairAreaRole = "hairArea";

    /// <summary>The widest the tile is decoded for the screen: 2048 px (16 MB), whatever the tile's size.</summary>
    public const int PreviewSize = 2048;

    public const double MinZoom = 1;

    public const double MaxZoom = 32;

    private CleanupPlan? _plan;
    private CleanupCandidateList? _list;
    private string? _choiceKey;
    private List<CleanupSpot> _spots = [];
    private string? _storeError;
    private IReadOnlyList<CleanupSpot> _stale = [];
    private string? _previewInput;
    private ImageSource? _tileImage;
    private CleanupCandidate? _selected;
    private double _zoom = 1;
    private CleanupChoicesStore? _choices;
    private RelayCommand? _tickAll;
    private RelayCommand? _untickAll;
    private RelayCommand? _zoomIn;
    private RelayCommand? _zoomOut;
    private RelayCommand? _zoomFit;
    private RelayCommand? _undoCommand;
    private RelayCommand? _mirrorCommand;
    private RelayCommand? _clearCommand;
    private int _previewWidth;

    // T9-2b: the painted masks.
    private readonly CleanupMaskLayer[] _layers;
    private CleanupMaskLayer _activeLayer;
    private double _brushSize = 24;
    private readonly List<List<MaskEdit>> _undo = [];
    private List<CleanupMaskLayer>? _strokeLayers;
    private (double X, double Y) _strokeLast;
    private IReadOnlyList<CleanupMask>? _masksToLoad;
    private string? _mirrorRole;
    private string? _maskNotice;
    private IReadOnlyList<string> _regionChoices = [CleanupMaskLayer.NoRegion];
    private bool _loadingLayers;

    // T7-7: sensitivity, reset and the details pane.
    private double _sensitivity = DefaultSensitivity;
    private string? _dismissedList;
    private ResetSnapshot? _resetSnapshot;
    private RelayCommand? _resetCommand;
    private RelayCommand? _undoResetCommand;
    private TileFocus? _focus;

    /// <summary>Generated-region results the plans share: the effective mask file per painting, region and op; region previews.</summary>
    private readonly ConcurrentDictionary<string, string> _effectiveFiles = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte[]> _regionPreviews = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The most undo steps kept, and the most bytes they may hold.</summary>
    private const int MaxUndoSteps = 30;
    private const long MaxUndoBytes = 256L << 20;

    public CleanupTabViewModel(TextureStudioSectionViewModel studio)
        : base(studio, "cleanup", "Cleanup")
    {
        Tiles = StudioChoice.Group(TileChanged,
            new StudioChoice(TextureSlots.Face, "Face", "Leaves the eyes, brows, lips and nostrils alone (face_features)."),
            new StudioChoice(TextureSlots.Torso, "Torso", "Leaves the areolae alone; finds pubic hair as well."),
            new StudioChoice(TextureSlots.Limbs, "Limbs", "Leaves the finger and toe nails alone."),
            new StudioChoice(TextureSlots.Genitals, "Genitals", GenitalsToolTip));
        _layers =
        [
            new CleanupMaskLayer(MaskRoles.Fix, "Fix", MaskColors.Fix, LayerChanged),
            new CleanupMaskLayer(MaskRoles.Hair, "Hair", MaskColors.Hair, LayerChanged),
            new CleanupMaskLayer(MaskRoles.Protect, "Protect", MaskColors.Protect, LayerChanged),
            new CleanupMaskLayer(MaskRoles.Region, "Donor area", MaskColors.Region, LayerChanged),
        ];
        _activeLayer = _layers[0];
        BrushTools = StudioChoice.Group(ToolChanged,
            new StudioChoice(Tools.Spots, "Spots", "Click a spot to tick or untick it; drag to move the tile."),
            new StudioChoice(Tools.Fix, "Fix", "Paint areas to clean, such as a scar or a spot detection missed."),
            new StudioChoice(Tools.Protect, "Protect", "Paint areas that must never change, such as a tattoo or a beauty mark. Protected areas beat everything else."),
            new StudioChoice(Tools.Hair, "Hair", "Paint hair to remove; the normal map keeps the skin's relief there. Over a region picked below, only the hair strands inside it are removed, never the skin or the labia."),
            new StudioChoice(Tools.Region, "Donor area", "Paint where the fill may take skin from. Nothing painted: anywhere nearby."),
            new StudioChoice(Tools.Eraser, "Eraser", "Rubs out every painted mask under it."));
        UpdateGenitalsChoice();
        RefreshRegionChoices();
        Details = new CleanupDetailsViewModel(this);
    }

    /// <summary>The tools on the tile (T9-2b): ids of <see cref="BrushTools"/>.</summary>
    public static class Tools
    {
        public const string Spots = "spots";
        public const string Fix = MaskRoles.Fix;
        public const string Protect = MaskRoles.Protect;
        public const string Hair = MaskRoles.Hair;
        public const string Region = MaskRoles.Region;
        public const string Eraser = "eraser";
    }

    public override string Description =>
        "Clean blemishes, moles and pubic hair on one of the look's tiles, on every map together. First find the spots and look at them: untick what should stay, then clean.";

    public IReadOnlyList<StudioChoice> Tiles { get; }

    public string Tile => Tiles.First(t => t.IsSelected).Id;

    private const string GenitalsToolTip = "Finds hair and spots on the look's genitals map. Leaves the labia, the inner skin and the anus alone unless you paint over them.";

    private string? _genitalsNote;
    private bool _switchingTile;

    /// <summary>Why Genitals can't be picked for this look (T7-8), or what to add before it can be cleaned; null when neither.</summary>
    public string? GenitalsNote
    {
        get => _genitalsNote;
        private set
        {
            if (SetProperty(ref _genitalsNote, value))
                OnPropertyChanged(nameof(HasGenitalsNote));
        }
    }

    public bool HasGenitalsNote => _genitalsNote is not null;

    /// <summary>
    /// Genitals can be picked when the look has a genitals map (T7-8). A look without one puts the part back
    /// to Torso; runs at the start of a refresh, so it doesn't start another.
    /// </summary>
    private void UpdateGenitalsChoice()
    {
        var look = Studio.Look;
        var choice = Tiles.First(t => t.Id == TextureSlots.Genitals);
        var available = MapOf(look, TextureSlots.Genitals, TextureSlots.Diffuse) is not null;
        // A genitals normal map or other map without the diffuse (loose files): say what is missing.
        var others = TextureSlots.Maps.Where(m => m != TextureSlots.Diffuse && MapOf(look, TextureSlots.Genitals, m) is not null).ToList();
        GenitalsNote = available ? null
            : look is null ? "Genitals can't be picked yet: pick a look with a genitals map first."
            : others.Count > 0 ? $"Genitals can't be picked: the genitals diffuse is missing. This look has only the genitals {string.Join(", ", others)} {(others.Count == 1 ? "map" : "maps")}; add the diffuse under the look's maps."
            : "Genitals can't be picked: this look has no genitals map, so VaM makes the genitals from the torso. Clean the torso instead.";
        choice.IsEnabled = available;
        choice.ToolTip = available ? GenitalsToolTip : _genitalsNote;
        if (look is null || available || !choice.IsSelected)
            return;
        _switchingTile = true;
        try
        {
            SelectTile(TextureSlots.Torso);
        }
        finally
        {
            _switchingTile = false;
        }
    }

    /// <summary>The part's own maps only, in the preview: a genitals job reads the torso too, which it doesn't change.</summary>
    protected override IReadOnlyList<PreviewKnownMap> PreviewMaps() => SetMaps().Where(m => m.Zone == Tile).ToList();

    /// <summary>Selects a tile by id ("face", "torso", "limbs", "genitals").</summary>
    public void SelectTile(string id) => Tiles.First(t => t.Id == id).IsSelected = true;

    public override string ReviewSheetText => IsReviewing
        ? "A clean run writes the before and after sheet (<tile>_clean_review)."
        : "Finding the spots writes the overlay (<tile>_clean_overlay): every spot outlined on the tile.";

    protected override IReadOnlyList<string> ReviewSheetPatterns => [$"{Tile}_clean_review*.png", $"{Tile}_clean_overlay*.png"];

    /// <summary>"Find spots" before the spots are on screen, "Clean" once they are.</summary>
    public override string RunLabel => IsReviewing ? "Clean" : "Find spots";

    /// <summary>True once the spots of this job are found and on screen: the next run cleans.</summary>
    public bool IsReviewing => _list is not null;

    /// <summary>The spots found, in the job's order (blemishes by score, then normal-map bumps, then hair).</summary>
    public ObservableCollection<CleanupCandidate> Candidates { get; } = [];

    public bool HasCandidates => Candidates.Count > 0;

    /// <summary>
    /// The tile's size in texels (the diffuse's own width, not the preview's): the masks and the candidates'
    /// coordinates are in these, before and after the spots are found. 0 until the diffuse is read.
    /// </summary>
    public int Resolution => _previewWidth > 0 ? _previewWidth : _list?.Resolution ?? 0;

    /// <summary>The look's diffuse for the tile, decoded at most <see cref="PreviewSize"/> wide; null until loaded.</summary>
    public ImageSource? TileImage
    {
        get => _tileImage;
        private set
        {
            if (SetProperty(ref _tileImage, value))
                OnPropertyChanged(nameof(HasTileImage));
        }
    }

    public bool HasTileImage => _tileImage is not null;

    /// <summary>The spot picked in the list or clicked on the tile; the tile draws it thicker.</summary>
    public CleanupCandidate? SelectedCandidate
    {
        get => _selected;
        set => SetProperty(ref _selected, value);
    }

    /// <summary>The tile view's zoom: 1 fits the tile in the view.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            if (SetProperty(ref _zoom, Math.Clamp(value, MinZoom, MaxZoom)))
            {
                OnPropertyChanged(nameof(ZoomText));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string ZoomText => $"{_zoom * 100:0}%";

    /// <summary>"12 spots found: 10 will be cleaned, 2 stay as they are." or what to do first.</summary>
    public string SummaryText
    {
        get
        {
            if (_list is null)
                return "Find spots first: nothing is cleaned before you have seen what was found.";
            if (Candidates.Count == 0)
                return "No spots found on this tile.";
            var off = Candidates.Count(c => !c.IsEnabled);
            var found = Candidates.Count == 1 ? "1 spot found" : $"{Candidates.Count} spots found";
            return off == 0
                ? $"{found}: all will be cleaned. Untick what should stay, here or by clicking it on the tile."
                : $"{found}: {Candidates.Count - off} will be cleaned, {off} {(off == 1 ? "stays as it is" : "stay as they are")}.";
        }
    }

    /// <summary>A line about the stored choices (they couldn't be read or saved, or some no longer match), or null.</summary>
    public string? ChoicesNotice => _storeError ?? (_stale.Count == 0 ? null
        : $"{Count(_stale.Count)} you unticked earlier {(_stale.Count == 1 ? "isn't" : "aren't")} in this list (another sensitivity, or another version of the look): "
          + $"{Places(_stale)}. The choice is kept in case {(_stale.Count == 1 ? "it is" : "they are")} found there again; Reset forgets it.");

    /// <summary>The first few places, then how many more (T7-7: a list of hundreds was one long line).</summary>
    private static string Places(IReadOnlyList<CleanupSpot> spots)
    {
        const int shown = 3;
        var text = string.Join(", ", spots.Take(shown).Select(Where));
        return spots.Count > shown ? $"{text} and {spots.Count - shown} more" : text;
    }

    private static string Where(CleanupSpot spot) =>
        spot.Resolution > 0 ? $"{spot.Id} at {spot.X:0}, {spot.Y:0}" : spot.Id;

    public bool HasChoicesNotice => ChoicesNotice is not null;

    public ICommand TickAllCommand => _tickAll ??= new RelayCommand(() => SetAll(true), () => HasCandidates && CanRunNow);

    public ICommand UntickAllCommand => _untickAll ??= new RelayCommand(() => SetAll(false), () => HasCandidates && CanRunNow);

    public ICommand ZoomInCommand => _zoomIn ??= new RelayCommand(() => Zoom *= 2, () => _zoom < MaxZoom);

    public ICommand ZoomOutCommand => _zoomOut ??= new RelayCommand(() => Zoom /= 2, () => _zoom > MinZoom);

    public ICommand ZoomFitCommand => _zoomFit ??= new RelayCommand(() => Zoom = 1);

    /// <summary>
    /// A click on the tile at (x, y) in texels (continuous: texel (0, 0) covers 0 to 1): ticks or unticks
    /// the spot there and selects it in the list. Returns the spot, or null when the click wasn't on one.
    /// </summary>
    /// <param name="slack">How far off an outline a click still hits it, in texels.</param>
    /// <param name="minRadius">The smallest circle as the view draws it, in texels.</param>
    public CleanupCandidate? ToggleAt(double x, double y, double slack = 0, double minRadius = 0)
    {
        if (!CanRunNow)
            return null;
        var hit = CleanupCandidateList.HitTest(Candidates.Where(c => c.IsShown), x, y, slack, minRadius);
        if (hit is null)
            return null;
        hit.IsEnabled = !hit.IsEnabled;
        SelectedCandidate = hit;
        return hit;
    }

    // ---- T7-7: sensitivity, reset, the details pane ----------------------------------------------

    /// <summary>The calm default (<see cref="SpotStrength.DefaultSensitivity"/>), as the slider's value.</summary>
    public static readonly double DefaultSensitivity = Math.Round(SpotStrength.DefaultSensitivity, 2);

    /// <summary>The slider's step: a value is rounded to it, so a drag makes few distinct jobs.</summary>
    public const double SensitivityStep = 0.1;

    /// <summary>
    /// How many spots detection lists (T7-7): 0 only the clearest blemishes, 1 every spot detection
    /// finds (skin grain and pores too). The clean job's <c>sensitivity</c>; kept per look and tile.
    /// Another value finds the spots again (another job), so the list on screen always matches the job.
    /// </summary>
    public double Sensitivity
    {
        get => _sensitivity;
        set
        {
            var v = Math.Round(Math.Clamp(value, 0, 1) / SensitivityStep) * SensitivityStep;
            v = Math.Round(v, 2);
            if (!SetProperty(ref _sensitivity, v))
                return;
            OnPropertyChanged(nameof(SensitivityText));
            if (Studio.Look is { } look)
            {
                try
                {
                    Choices.SetSensitivity(look.Key, Tile, Math.Abs(v - DefaultSensitivity) < 1e-9 ? null : v);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    SetStoreError($"Your choices couldn't be saved ({e.Message}); they hold until the app closes.");
                }
            }
            Refresh();
        }
    }

    /// <summary>The slider's words: "Calm: clear blemishes only", "Everything detection finds".</summary>
    public string SensitivityText => _sensitivity switch
    {
        <= 0.15 => "Calmest: only the clearest blemishes",
        <= 0.35 => "Calm: clear blemishes only",
        <= 0.65 => "More: fainter spots too",
        < 0.95 => "Most: faint spots and some skin grain",
        _ => "Everything detection finds, skin grain and pores too",
    };

    /// <summary>The details pane's list of every change the next clean makes (T7-7).</summary>
    public CleanupDetailsViewModel Details { get; }

    /// <summary>Asks the user a yes/no question (Reset's confirmation); yes when null (tests).</summary>
    public Func<string, bool>? Confirm { get; set; }

    /// <summary>A place the tile view centres on (a click in the details pane); a new value each time.</summary>
    public TileFocus? Focus
    {
        get => _focus;
        private set => SetProperty(ref _focus, value);
    }

    /// <summary>Selects a spot and centres the tile on it, zoomed in to see it.</summary>
    public void FocusOn(CleanupCandidate candidate)
    {
        SelectedCandidate = candidate;
        var r = candidate.Kind == CandidateKinds.Hair
            ? Math.Max(candidate.Box.Width, candidate.Box.Height) / 2.0
            : CleanupCandidateList.OutlineRadius(candidate);
        var (x, y) = candidate.Kind == CandidateKinds.Hair
            ? (candidate.Box.X + candidate.Box.Width / 2.0, candidate.Box.Y + candidate.Box.Height / 2.0)
            : (candidate.X + 0.5, candidate.Y + 0.5);
        FocusAt(x, y, r);
    }

    /// <summary>Centres the tile on what a painted layer covers (its painting and generated region); false when it covers nothing.</summary>
    public bool FocusOn(CleanupMaskLayer layer)
    {
        if (layer.Mask is not { } mask || Resolution <= 0)
            return false;
        int p = mask.PreviewSize, x0 = p, y0 = p, x1 = -1, y1 = -1;
        for (var y = 0; y < p; y++)
        {
            for (var x = 0; x < p; x++)
            {
                if (layer.CoverageAt(y * p + x) < 128)
                    continue;
                x0 = Math.Min(x0, x);
                x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y);
                y1 = Math.Max(y1, y);
            }
        }
        if (x1 < 0)
            return false;
        var k = (double)Resolution / p;
        FocusAt((x0 + x1 + 1) / 2.0 * k, (y0 + y1 + 1) / 2.0 * k, Math.Max(x1 - x0 + 1, y1 - y0 + 1) * k / 2);
        return true;
    }

    private void FocusAt(double x, double y, double radius)
    {
        var res = Resolution;
        if (res <= 0)
            return;
        // Zoom so about 16 radii (at least 128 texels) fill the view, within the zoom limits.
        Zoom = Math.Clamp(res / Math.Max(16 * radius, 128), MinZoom, MaxZoom);
        Focus = new TileFocus(x, y, radius);
    }

    /// <summary>
    /// Clears this look's tile: the spots found, the switched-off spots and every painted mask and
    /// generated region (T7-7), after a yes. The mask files stay in the masks folder (never deleted or
    /// rewritten: a job in the history still reads them); only the choices stop naming them. Undo reset
    /// puts it all back until the next run or another look or tile.
    /// </summary>
    public ICommand ResetCommand => _resetCommand ??= new RelayCommand(Reset, () => CanReset);

    /// <summary>Puts back what Reset cleared; until the next run or another look or tile.</summary>
    public ICommand UndoResetCommand => _undoResetCommand ??= new RelayCommand(UndoReset, () => CanUndoReset);

    /// <summary>True when there is something on the tile to reset.</summary>
    public bool CanReset => CanRunNow && Studio.Look is not null && _strokeLayers is null && _mirrorRole is null
        && (_list is not null || _spots.Count > 0 || _masksToLoad is { Count: > 0 } || _layers.Any(l => l.HasPaint || l.HasRegion || !l.IsOn || l.KeptStored is not null));

    public bool CanUndoReset => _resetSnapshot is not null && _resetSnapshot.Key == _choiceKey && CanRunNow && _strokeLayers is null;

    /// <summary>The line after a reset, with what Undo reset puts back; null otherwise.</summary>
    public string? ResetNotice => _resetSnapshot is { } snap && snap.Key == _choiceKey
        ? "Everything on this tile was reset: the spots found, the spots you unticked and the painted masks. Undo reset puts them back until the next run."
        : null;

    public bool HasResetNotice => ResetNotice is not null;

    private sealed record LayerSnapshot(CleanupMaskLayer Layer, byte[]? Values, string? Region, string Op, bool On, CleanupMask? Kept);

    /// <summary>
    /// What Reset cleared. <paramref name="Stored"/> is the look's stored mask list; <paramref name="Unloaded"/> is set
    /// when Reset came before the first refresh had put the stored paintings on the layers (they are read again on undo).
    /// </summary>
    private sealed record ResetSnapshot(string? Key, List<CleanupSpot> Spots, List<LayerSnapshot> Layers, List<List<MaskEdit>> Undo, string? List,
        IReadOnlyList<CleanupMask> Stored, IReadOnlyList<CleanupMask>? Unloaded);

    private void Reset()
    {
        if (!CanReset)
            return;
        if (Confirm is { } confirm && !confirm("Reset this tile? The spots found, the spots you unticked and every painted mask on it are cleared. Undo reset puts them back until the next run."))
            return;
        _resetSnapshot = new ResetSnapshot(_choiceKey, _spots.ToList(),
            _layers.Select(l => new LayerSnapshot(l, l.Mask is { } m && m.HasPaint ? (byte[])m.Values.Clone() : null, l.Region, l.Op, l.IsOn, l.KeptStored)).ToList(),
            _undo.ToList(), _list?.Path, Studio.Look is { } look ? Choices.Masks(look.Key, Tile) : [], _masksToLoad);
        _spots.Clear();
        SaveChoices();
        // Paintings not on the layers yet (Reset during the first refresh): the next refresh loads none, and the
        // stored list is emptied here, as SaveMasks waits for loaded layers.
        if (_masksToLoad is not null)
            _masksToLoad = [];
        StoreMasks([]);
        _loadingLayers = true;
        try
        {
            foreach (var layer in _layers)
            {
                layer.Mask?.ReplaceAll(new byte[layer.Mask.Values.Length]);
                layer.KeptStored = null;
                layer.Load(null, null);
                layer.RegionPreview = null;
                layer.Touched();
            }
        }
        finally
        {
            _loadingLayers = false;
        }
        _undo.Clear();
        OnPropertyChanged(nameof(CanUndo));
        // The spots found leave the screen until the next run finds them again (the list file stays in the job's folder).
        _dismissedList = _list?.Path;
        if (_list is not null)
            ShowList(null);
        SaveNow(_layers);
        ResetChanged();
        Refresh();
    }

    private void UndoReset()
    {
        if (_resetSnapshot is not { } snap || snap.Key != _choiceKey)
            return;
        _resetSnapshot = null;
        _spots = snap.Spots.ToList();
        SaveChoices();
        _loadingLayers = true;
        try
        {
            foreach (var s in snap.Layers)
            {
                if (s.Layer.Mask is { } mask)
                    mask.ReplaceAll(s.Values ?? new byte[mask.Values.Length]);
                s.Layer.Load(s.Region, s.Op, s.On);
                s.Layer.KeptStored = s.Kept;
                s.Layer.Touched();
            }
        }
        finally
        {
            _loadingLayers = false;
        }
        _undo.Clear();
        _undo.AddRange(snap.Undo);
        OnPropertyChanged(nameof(CanUndo));
        _dismissedList = null;
        if (snap.Unloaded is not null)
        {
            // Reset came before the paintings were loaded: store the list again and read it on the next refresh.
            foreach (var layer in _layers)
            {
                layer.Mask = null;
                layer.KeptStored = null;
            }
            _masksToLoad = snap.Stored;
            StoreMasks(snap.Stored);
            OnPropertyChanged(nameof(MaskResolution));
            OnPropertyChanged(nameof(CanPaint));
        }
        else
        {
            SaveNow(_layers);
            SaveMasks();
        }
        ResetChanged();
        Refresh();
    }

    private void ResetChanged()
    {
        OnPropertyChanged(nameof(ResetNotice));
        OnPropertyChanged(nameof(HasResetNotice));
        OnPropertyChanged(nameof(CanReset));
        OnPropertyChanged(nameof(SummaryText));
        Details.Rebuild();
        RelayCommand.RaiseCanExecuteChanged();
    }

    /// <summary>The reset can't be undone any more (a run, another look or tile).</summary>
    private void DropResetSnapshot()
    {
        if (_resetSnapshot is null)
            return;
        _resetSnapshot = null;
        ResetChanged();
    }

    // ---- T9-2b: brushes, mirror and painted masks -------------------------------------------

    /// <summary>Spots, the four brushes and the eraser.</summary>
    public IReadOnlyList<StudioChoice> BrushTools { get; }

    /// <summary>The tool picked: one of <see cref="Tools"/>.</summary>
    public string Tool => BrushTools.First(t => t.IsSelected).Id;

    /// <summary>Selects a tool by id.</summary>
    public void SelectTool(string id) => BrushTools.First(t => t.Id == id).IsSelected = true;

    /// <summary>True when a press on the tile paints (a brush or the eraser), not ticks spots.</summary>
    public bool IsBrush => Tool != Tools.Spots;

    /// <summary>The painted layers, in the job's order: fix, hair, protect, donor area.</summary>
    public IReadOnlyList<CleanupMaskLayer> Layers => _layers;

    public CleanupMaskLayer Layer(string role) => _layers.First(l => l.Role == role);

    /// <summary>The layer the last brush painted on: Mirror, Clear and the region picker act on it.</summary>
    public CleanupMaskLayer ActiveLayer
    {
        get => _activeLayer;
        private set
        {
            if (SetProperty(ref _activeLayer, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The brush's diameter in texels of the tile.</summary>
    public double BrushSize
    {
        get => _brushSize;
        set
        {
            if (SetProperty(ref _brushSize, Math.Clamp(Math.Round(value), MinBrush, MaxBrush)))
                OnPropertyChanged(nameof(BrushSizeText));
        }
    }

    public const double MinBrush = 1;

    public const double MaxBrush = 256;

    public string BrushSizeText => $"{_brushSize:0} px";

    /// <summary>The tile's size in texels for painting (the diffuse's width); 0 until it is read.</summary>
    public int MaskResolution => _layers[0].Mask?.Resolution ?? 0;

    /// <summary>True when the layers are ready and a brush is picked.</summary>
    public bool CanPaint => IsBrush && _layers[0].Mask is not null && CanRunNow;

    /// <summary>"None" and the tile's generated region masks, for the region picker.</summary>
    public IReadOnlyList<string> RegionChoices
    {
        get => _regionChoices;
        private set => SetProperty(ref _regionChoices, value);
    }

    /// <summary>add, subtract, replace: how the active layer's painting changes its region.</summary>
    public IReadOnlyList<string> RegionOps => MaskOps.All;

    /// <summary>A line about the painted masks (couldn't be read, saved or mirrored; mirroring), or null.</summary>
    public string? MaskNotice
    {
        get => _maskNotice;
        private set
        {
            if (SetProperty(ref _maskNotice, value))
                OnPropertyChanged(nameof(HasMaskNotice));
        }
    }

    public bool HasMaskNotice => _maskNotice is not null;

    /// <summary>
    /// The region rules (a <c>region-masks.json</c>) the generated regions under a layer come from; the
    /// rules shipped with the app when null. Not on screen: tests set it for a synthetic figure.
    /// </summary>
    public string? RegionRules
    {
        get => _regionRules;
        set
        {
            _regionRules = value;
            RefreshRegionChoices();
        }
    }

    private string? _regionRules;

    public bool CanUndo => _undo.Count > 0;

    /// <summary>Puts back what the last stroke (or mirror, or clear) changed.</summary>
    public ICommand UndoCommand => _undoCommand ??= new RelayCommand(Undo, () => CanUndo && CanRunNow && _strokeLayers is null);

    /// <summary>Copies the active layer's painting to the other side of the body, through the 3D surface (SPEC 4.3).</summary>
    public ICommand MirrorCommand => _mirrorCommand ??= new RelayCommand(Mirror, () => _activeLayer.HasPaint && CanRunNow && _mirrorRole is null && _strokeLayers is null);

    /// <summary>Rubs out the active layer's painting.</summary>
    public ICommand ClearCommand => _clearCommand ??= new RelayCommand(Clear, () => _activeLayer.HasPaint && CanRunNow && _strokeLayers is null);

    /// <summary>Starts a stroke at (x, y) in texels (continuous) with the picked brush; false when nothing can be painted now.</summary>
    public bool BeginStroke(double x, double y)
    {
        if (!CanPaint || _strokeLayers is not null || _mirrorRole is not null)
            return false;
        var erase = Tool == Tools.Eraser;
        _strokeLayers = erase ? _layers.Where(l => l.Mask is not null).ToList() : [Layer(Tool)];
        foreach (var layer in _strokeLayers)
        {
            layer.Mask!.BeginStroke();
            layer.Mask.Stamp(x, y, _brushSize / 2, erase);
            layer.Touched();
        }
        _strokeLast = (x, y);
        return true;
    }

    /// <summary>Paints from the last point of the stroke to (x, y).</summary>
    public void StrokeTo(double x, double y)
    {
        if (_strokeLayers is null)
            return;
        var erase = Tool == Tools.Eraser;
        foreach (var layer in _strokeLayers)
        {
            layer.Mask!.Line(_strokeLast.X, _strokeLast.Y, x, y, _brushSize / 2, erase);
            layer.Touched();
        }
        _strokeLast = (x, y);
    }

    /// <summary>Ends the stroke: it can be undone, and the job is built again with it (Run waits for that).</summary>
    public void EndStroke()
    {
        if (_strokeLayers is not { } layers)
            return;
        _strokeLayers = null;
        var edits = layers.Select(l => l.Mask!.EndStroke()).OfType<MaskEdit>().ToList();
        if (edits.Count == 0)
            return;
        PushUndo(edits);
        SaveNow(layers);
        Refresh();
    }

    /// <summary>Paints a stroke through the points with the picked tool (a press, moves and a release).</summary>
    public void Paint(params (double X, double Y)[] points)
    {
        if (points.Length == 0 || !BeginStroke(points[0].X, points[0].Y))
            return;
        foreach (var (x, y) in points.Skip(1))
            StrokeTo(x, y);
        EndStroke();
    }

    private void PushUndo(List<MaskEdit> edits)
    {
        _undo.Add(edits);
        while (_undo.Count > MaxUndoSteps || (_undo.Count > 1 && _undo.Sum(step => step.Sum(e => e.Bytes)) > MaxUndoBytes))
            _undo.RemoveAt(0);
        OnPropertyChanged(nameof(CanUndo));
        RelayCommand.RaiseCanExecuteChanged();
    }

    private void Undo()
    {
        if (_undo.Count == 0)
            return;
        var step = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        foreach (var edit in Enumerable.Reverse(step))
            edit.Undo();
        var undone = _layers.Where(l => step.Any(e => ReferenceEquals(e.Mask, l.Mask))).ToList();
        foreach (var layer in undone)
            layer.Touched();
        OnPropertyChanged(nameof(CanUndo));
        RelayCommand.RaiseCanExecuteChanged();
        SaveNow(undone);
        Refresh();
    }

    /// <summary>
    /// Removes a painted layer from the changes (the details pane, T7-7): its painting is rubbed out
    /// (Undo puts it back) and its generated region dropped. The mask files stay where they are.
    /// </summary>
    internal void RemoveLayer(CleanupMaskLayer layer)
    {
        if (!CanRunNow || _strokeLayers is not null)
            return;
        if (layer.Mask is { } mask && mask.ReplaceAll(new byte[mask.Values.Length]) is { } edit)
        {
            layer.KeptStored = null;
            layer.Touched();
            PushUndo([edit]);
            SaveNow([layer]);
        }
        // Region's setter stores the choices and builds the job again.
        layer.Region = null;
        Refresh();
    }

    private void Clear()
    {
        if (_activeLayer.Mask is not { } mask || mask.ReplaceAll(new byte[mask.Values.Length]) is not { } edit)
            return;
        _activeLayer.Touched();
        PushUndo([edit]);
        SaveNow([_activeLayer]);
        Refresh();
    }

    private void Mirror()
    {
        if (_activeLayer.Mask is null)
            return;
        _mirrorRole = _activeLayer.Role;
        MaskNotice = $"Mirroring the {_activeLayer.Label.ToLowerInvariant()} mask to the other side of the body…";
        RelayCommand.RaiseCanExecuteChanged();
        Refresh();
    }

    private void ToolChanged()
    {
        if (IsBrush && Tool != Tools.Eraser)
            ActiveLayer = Layer(Tool);
        OnPropertyChanged(nameof(Tool));
        OnPropertyChanged(nameof(IsBrush));
        OnPropertyChanged(nameof(CanPaint));
    }

    private void TileChanged()
    {
        RefreshRegionChoices();
        if (!_switchingTile)
            Refresh();
    }

    private void LayerChanged()
    {
        if (_loadingLayers)
            return;
        SaveMasks();
        Refresh();
    }

    private void RefreshRegionChoices()
    {
        if (Tile == TextureSlots.Genitals)
        {
            RegionChoices = [CleanupMaskLayer.NoRegion, .. GenitalCleanLayout.RegionNames];
            return;
        }
        try
        {
            var rules = _regionRules is null ? MaskRuleSet.Default : MaskRuleSet.Load(_regionRules);
            RegionChoices = [CleanupMaskLayer.NoRegion, .. rules.Masks.Where(m => m.Skip is null && m.Tiles.Contains(Tile, StringComparer.OrdinalIgnoreCase))
                .SelectMany(m => m.OutputNames).Order(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            RegionChoices = [CleanupMaskLayer.NoRegion];
        }
    }

    /// <summary>
    /// Detection values for the job's <c>blemish</c> object (<c>deltaL</c>, <c>exclude</c>, …), or null for
    /// the job's defaults. Not on screen: tests set it to run the real job on a figure without landmarks.
    /// </summary>
    public JsonObject? BlemishParameters { get; set; }

    /// <summary>The choices file, loaded on first use.</summary>
    private CleanupChoicesStore Choices
    {
        get
        {
            if (_choices is null)
            {
                _choices = new CleanupChoicesStore(Studio.Paths.ChoicesFile);
                try
                {
                    var result = _choices.Load();
                    if (result.Status == Core.Data.DataFileLoadStatus.LoadedFromBackup)
                        SetStoreError($"Your cleanup choices file couldn't be read, so the previous copy (.bak) was used; the last change may be missing.{Aside(result.PreservedFile)}");
                    else if (result.Status == Core.Data.DataFileLoadStatus.Unreadable)
                        SetStoreError($"Your cleanup choices file couldn't be read, so the choices start empty.{Aside(result.PreservedFile)}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    SetStoreError($"Your earlier choices couldn't be read: {e.Message}");
                }
            }
            return _choices;
        }
    }

    private static string Aside(string? file) => file is null ? "" : $" The damaged file is kept as {file}.";

    /// <summary>The genitals map needs no DAZ figure (T7-8): what its layout needs is checked by the plan.</summary>
    protected override (bool Available, string Text) Route()
    {
        UpdateGenitalsChoice();
        return Tile == TextureSlots.Genitals
            ? (true, "The genitals map is read with the genitals UV template and VaM's own FemaleBase maps.")
            : G2fRoute();
    }

    /// <summary>T11-8d: a cleaned torso gets its genitals tile again, from the cleaned torso.</summary>
    protected override bool HasGenitalsStep => true;

    protected internal override string? GenitalsNotApplicable =>
        Tile == TextureSlots.Torso ? null
            : Tile == TextureSlots.Genitals ? "You are cleaning the look's own genitals map. To build a new one from the torso instead, pick the torso tile."
            : "The genitals tile is built from the torso: pick the torso tile to clean it with the genitals.";

    protected override Func<List<StudioSourceRow>, List<string>, JobFile?> Plan()
    {
        var look = Studio.Look;
        var tile = Tile;
        LoadChoices(look, tile);
        var masks = new MaskPlan(
            _choiceKey,
            Studio.Paths.CleanupMasksFolder,
            _masksToLoad,
            _layers.Select(l => new LayerState(l.Role, l.Mask?.Resolution ?? 0, l.Mask?.Version ?? -1,
                l.Mask is { } m && (m.Version != l.SavedVersion || l.SavedFile is null || _mirrorRole == l.Role) ? (byte[])m.Values.Clone() : null,
                l.SavedFile, l.Region, l.Op, l.RegionPreview is null)).ToList(),
            _mirrorRole,
            _regionRules,
            _effectiveFiles,
            _regionPreviews);
        var plan = new CleanupPlan(look, tile, G2f(), Studio.Paths.CacheFolder, Path.Combine(Studio.Paths.StudioFolder, Key),
            _list, _spots.ToList(), _previewInput, _tileImage, _previewWidth, (JsonObject?)BlemishParameters?.DeepClone(), masks,
            Studio.GenitalDonors?.VamRoot, Studio.Paths.DazFilesFolder,
            _sensitivity, _layers.Where(l => !l.IsOn).Select(l => l.Role).ToHashSet(StringComparer.OrdinalIgnoreCase), _dismissedList);
        _plan = plan;
        return plan.Build;
    }

    protected override void Refreshed()
    {
        var plan = _plan;
        if (plan is null)
            return;
        // Next to the part buttons too: the problem line itself is far down, under the look's maps.
        if (plan.LayoutProblem is { } missing)
            GenitalsNote = missing;
        _previewInput = plan.PreviewInput;
        if (_previewWidth != plan.PreviewWidth)
        {
            _previewWidth = plan.PreviewWidth;
            OnPropertyChanged(nameof(Resolution));
        }
        TileImage = plan.PreviewImage;
        if (!ReferenceEquals(plan.List, _list))
            ShowList(plan.List);
        ApplyMasks(plan.Masks);
        _stale = plan.Stale;
        OnPropertyChanged(nameof(ChoicesNotice));
        OnPropertyChanged(nameof(HasChoicesNotice));
        OnPropertyChanged(nameof(RunLabel));
        OnPropertyChanged(nameof(ReviewSheetText));
        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(CanReset));
        Details.Rebuild();
    }

    protected override void RunFinished(JobResult result)
    {
        // T7-7: a run ends what Reset can undo, and a list it dismissed is shown again (the run found it anew).
        _dismissedList = null;
        DropResetSnapshot();
        // A detect-only run wrote the spot list: build the job again, which now finds it and cleans.
        if (!IsReviewing)
            Refresh();
    }

    private static string Count(int n) => n == 1 ? "1 spot" : $"{n} spots";

    private void SetStoreError(string? text)
    {
        _storeError = text;
        OnPropertyChanged(nameof(ChoicesNotice));
        OnPropertyChanged(nameof(HasChoicesNotice));
    }

    private void ShowList(CleanupCandidateList? list)
    {
        foreach (var c in Candidates)
            c.Toggled -= OnToggled;
        Candidates.Clear();
        _list = list;
        SelectedCandidate = null;
        if (list is not null)
        {
            var matched = list.Match(_spots).Matched;
            var off = matched.Values.ToHashSet(ReferenceEqualityComparer.Instance);
            var removed = matched.Where(m => m.Key.Removed == true).Select(m => m.Value).ToHashSet(ReferenceEqualityComparer.Instance);
            foreach (var c in list.Candidates)
            {
                if (removed.Contains(c))
                    c.LoadRemoved();
                else
                    c.Load(!off.Contains(c));
                c.Toggled += OnToggled;
                Candidates.Add(c);
            }
        }
        OnPropertyChanged(nameof(HasCandidates));
        OnPropertyChanged(nameof(Resolution));
        OnPropertyChanged(nameof(IsReviewing));
        RelayCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Loads the stored choices when the look or tile changed; the other look's spots leave the screen.</summary>
    private void LoadChoices(TextureSetEntry? look, string tile)
    {
        var key = look is null ? null : $"{look.Key}\n{tile}";
        if (key == _choiceKey)
            return;
        _choiceKey = key;
        _spots = look is null ? [] : Choices.Spots(look.Key, tile).ToList();
        _dismissedList = null;
        _resetSnapshot = null;
        var sensitivity = look is null ? null : Choices.Sensitivity(look.Key, tile);
        if (SetProperty(ref _sensitivity, sensitivity ?? DefaultSensitivity, nameof(Sensitivity)))
            OnPropertyChanged(nameof(SensitivityText));
        if (_list is not null)
            ShowList(null);

        // The painted masks of this look and tile: read off the UI thread by the plan, put on the layers after it.
        var stored = look is null ? [] : Choices.Masks(look.Key, tile);
        _loadingLayers = true;
        try
        {
            foreach (var layer in _layers)
            {
                var mask = stored.FirstOrDefault(m => string.Equals(m.Role, layer.Role, StringComparison.OrdinalIgnoreCase));
                layer.Mask = null;
                layer.KeptStored = null;
                layer.Load(mask?.Region, mask?.Op, mask?.Off != true);
            }
        }
        finally
        {
            _loadingLayers = false;
        }
        _masksToLoad = look is null ? null : stored;
        _mirrorRole = null;
        _undo.Clear();
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(MaskResolution));
        OnPropertyChanged(nameof(CanPaint));
        MaskNotice = null;
        ResetChanged();
    }

    /// <summary>
    /// After a refresh, on the UI thread: puts the masks the plan read on the layers, applies a mirror it
    /// made, keeps the files it saved and stores them with the look's choices.
    /// </summary>
    private void ApplyMasks(MaskResult? result)
    {
        if (result is null || result.Key != _choiceKey)
            return;
        if (result.Resolution > 0 && _layers[0].Mask is { } current && current.Resolution != result.Resolution && _masksToLoad is null)
        {
            // The look's maps are another size now (a package update): read the stored masks again at this size.
            _masksToLoad = Studio.Look is { } look ? Choices.Masks(look.Key, Tile) : null;
            foreach (var layer in _layers)
                layer.Mask = null;
            Refresh();
            return;
        }
        var loaded = false;
        foreach (var layer in _layers)
        {
            if (!result.Layers.TryGetValue(layer.Role, out var done))
                continue;
            if (done.Loaded is { } values)
            {
                layer.Mask = new PaintedMask(result.Resolution, values);
                layer.KeptStored = done.Unreadable;
                loaded = true;
            }
            if (layer.Mask is not { } mask)
                continue;
            if (done.Mirrored is { } mirrored && _mirrorRole == layer.Role && (done.Loaded is not null || mask.Version == done.Version))
            {
                if (mask.ReplaceAll(mirrored) is { } edit)
                    PushUndo([edit]);
                layer.KeptStored = null;
                _mirrorRole = null;
                MaskNotice = null;
                RelayCommand.RaiseCanExecuteChanged();
            }
            if (done.File is not null && (done.Loaded is not null || done.Mirrored is not null || mask.Version == done.Version))
            {
                layer.SavedFile = done.File;
                layer.SavedVersion = mask.Version;
            }
            if (done.RegionPreview is not null || layer.Region is null)
                layer.RegionPreview = done.RegionPreview;
            layer.Touched();
        }
        if (loaded)
        {
            _masksToLoad = null;
            OnPropertyChanged(nameof(MaskResolution));
            OnPropertyChanged(nameof(CanPaint));
            OnPropertyChanged(nameof(CanReset));
            RelayCommand.RaiseCanExecuteChanged();
        }
        if (_mirrorRole is not null && result.MirrorProblem is { } why)
        {
            _mirrorRole = null;
            MaskNotice = why;
            RelayCommand.RaiseCanExecuteChanged();
        }
        else if (result.Notice is { } notice)
        {
            // Stays until another look or tile is picked.
            MaskNotice = notice;
        }
        SaveMasks();
    }

    /// <summary>
    /// Saves the changed layers' PNGs and stores them with the look's choices at once, on the UI thread,
    /// so a stroke is kept even when the look changes or the app closes before the refresh has run.
    /// </summary>
    private void SaveNow(IEnumerable<CleanupMaskLayer> layers)
    {
        try
        {
            foreach (var layer in layers)
            {
                if (layer.Mask is not { } mask || mask.Version == layer.SavedVersion)
                    continue;
                layer.KeptStored = null;
                layer.SavedFile = mask.HasPaint ? MaskFiles.Save(Studio.Paths.CleanupMasksFolder, layer.Role, mask.Resolution, mask.Values) : "";
                layer.SavedVersion = mask.Version;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MaskNotice = $"Your painting couldn't be saved ({e.Message}); it is tried again with the next change.";
            return;
        }
        SaveMasks();
    }

    /// <summary>Stores the layers' files, regions and ops with the look's choices (only what was saved).</summary>
    private void SaveMasks()
    {
        if (Studio.Look is not { } look || _layers.Any(l => l.Mask is not null && l.SavedFile is null))
            return;
        if (_layers[0].Mask is null)
            return;
        // A stored painting that couldn't be read stays named until the user paints or clears that layer.
        static CleanupMask? Kept(CleanupMaskLayer l) => l.KeptStored is { } kept && !l.HasPaint ? kept : null;
        var masks = _layers.Where(l => !string.IsNullOrEmpty(l.SavedFile) || l.Region is not null || Kept(l) is not null)
            .Select(l => new CleanupMask
            {
                Role = l.Role,
                File = Kept(l)?.File ?? l.SavedFile ?? "",
                Resolution = Kept(l)?.Resolution ?? l.Mask!.Resolution,
                Region = l.Region,
                Op = l.Region is null ? null : l.Op,
                Off = l.IsOn ? null : true,
            }).ToList();
        try
        {
            Choices.SetMasks(look.Key, Tile, masks);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MaskNotice = $"Your painted masks couldn't be stored with the look ({e.Message}); they hold until the app closes.";
        }
    }

    /// <summary>Stores a mask list with the look's choices as given (Reset and its undo).</summary>
    private void StoreMasks(IReadOnlyList<CleanupMask> masks)
    {
        if (Studio.Look is not { } look)
            return;
        try
        {
            Choices.SetMasks(look.Key, Tile, masks.ToList());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            MaskNotice = $"Your painted masks couldn't be stored with the look ({e.Message}); they hold until the app closes.";
        }
    }

    private void OnToggled(object? sender, EventArgs e)
    {
        if (sender is not CleanupCandidate c || _list is null)
            return;
        SetOff(_list, c, !c.IsEnabled);
        SaveChoices();
        OnPropertyChanged(nameof(SummaryText));
        Details.Rebuild();
        Refresh();
    }

    private void SetAll(bool enabled)
    {
        Batch(() =>
        {
            foreach (var c in Candidates)
            {
                c.Load(enabled);
                if (_list is not null)
                    SetOff(_list, c, !enabled);
            }
            SaveChoices();
        });
        OnPropertyChanged(nameof(SummaryText));
        Details.Rebuild();
    }

    /// <summary>Stores a spot as switched off (by its place), or drops the stored spots matched to it.</summary>
    private void SetOff(CleanupCandidateList list, CleanupCandidate c, bool off)
    {
        var matched = list.Match(_spots).Matched;
        var mine = matched.Where(m => ReferenceEquals(m.Value, c)).Select(m => m.Key).ToList();
        if (off && mine.Count == 0)
            _spots.Add(list.SpotOf(c));
        else if (!off)
            _spots.RemoveAll(s => mine.Contains(s));
        if (off)
        {
            // T7-7: a spot removed in the details pane is stored as removed, so it stays out of the list after a restart.
            foreach (var spot in list.Match(_spots).Matched.Where(m => ReferenceEquals(m.Value, c)).Select(m => m.Key))
                spot.Removed = c.IsRemoved ? true : null;
        }
    }

    /// <summary>
    /// Removes a spot in the details pane (T7-7): switched off, hidden and out of the pane's list, and
    /// stored so (<see cref="CleanupSpot.Removed"/>). Ticking it again in the tab's list brings it back.
    /// </summary>
    internal void RemoveSpot(CleanupCandidate c)
    {
        c.Remove();
        if (_list is null)
            return;
        SetOff(_list, c, true);
        SaveChoices();
        OnPropertyChanged(nameof(SummaryText));
        Details.Rebuild();
    }

    private void SaveChoices()
    {
        if (Studio.Look is not { } look)
            return;
        try
        {
            Choices.SetSpots(look.Key, Tile, _spots);
            if (_storeError?.StartsWith("Your choices couldn't be saved", StringComparison.Ordinal) == true)
                SetStoreError(null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetStoreError($"Your choices couldn't be saved ({e.Message}); they hold until the app closes.");
        }
    }

    /// <summary>
    /// What one refresh builds, off the UI thread: the job (find the spots, or clean them), the spot list
    /// when a detect-only run of this job has written one, and the tile's preview image.
    /// </summary>
    private sealed class CleanupPlan(
        TextureSetEntry? look,
        string tile,
        G2fFiles g2f,
        string cache,
        string tabFolder,
        CleanupCandidateList? shown,
        IReadOnlyList<CleanupSpot> spots,
        string? previewInput,
        ImageSource? previewImage,
        int previewWidth,
        JsonObject? blemish,
        MaskPlan masks,
        string? vam,
        string? dazFiles,
        double sensitivity,
        IReadOnlySet<string> offRoles,
        string? dismissedList)
    {
        /// <summary>The painted masks as this refresh left them (read, saved, mirrored), or null when it didn't get to them.</summary>
        public MaskResult? Masks { get; private set; }

        /// <summary>The diffuse's width in texels: the tile's size, the masks' size.</summary>
        public int PreviewWidth { get; private set; } = previewWidth;

        /// <summary>The spot list of this job's detect-only run, or null when the spots aren't found yet.</summary>
        public CleanupCandidateList? List { get; private set; }

        /// <summary>Switched-off spots with no spot at their place in the list (choices made on another package version).</summary>
        public IReadOnlyList<CleanupSpot> Stale { get; private set; } = [];

        /// <summary>What to add before a genitals map can be cleaned, or null.</summary>
        public string? LayoutProblem { get; private set; }

        public string? PreviewInput { get; private set; } = previewInput;

        public ImageSource? PreviewImage { get; private set; } = previewImage;

        public JobFile? Build(List<StudioSourceRow> sources, List<string> problems)
        {
            var diffuse = MapOf(look, tile, TextureSlots.Diffuse);
            var onGenitals = tile == TextureSlots.Genitals;
            string? layoutProblem = null;
            var layout = onGenitals ? GenitalLayoutFiles.Find(vam, dazFiles, sources, out layoutProblem) : null;
            LayoutProblem = layoutProblem;
            var (figure, uvSet) = onGenitals ? (null, null) : AddG2fSources(sources, g2f);
            var name = $"{char.ToUpperInvariant(tile[0])}{tile[1..]}";
            sources.Add(StudioSourceRow.For($"{name} diffuse", diffuse, look?.Label));
            var roles = new List<string> { "diffuse" };
            var inputs = new List<string>();
            if (diffuse?.Input is { } d)
            {
                inputs.Add(d);
                // Every map of the tile is cleaned together (texture rule 6); the job takes maps of one size.
                foreach (var (slot, label) in new[] { (TextureSlots.Normal, "normal map"), (TextureSlots.Specular, "specular"), (TextureSlots.Gloss, "gloss") })
                {
                    if (MapOf(look, tile, slot) is not { Input: { } input } map)
                        continue;
                    if (map.Width is { } w && diffuse.Width is { } dw && w != dw)
                    {
                        sources.Add(new StudioSourceRow($"{name} {label}", $"{StudioSourceRow.FileName(map.Path)} is {w} px and the diffuse {dw} px: left out", null));
                        continue;
                    }
                    sources.Add(StudioSourceRow.For($"{name} {label}", map, look?.Label));
                    roles.Add(slot);
                    inputs.Add(input);
                }
                // The torso next to it is read, never changed (T7-8): hair that crosses the border is found on both sides.
                if (onGenitals && MapOf(look, TextureSlots.Torso, TextureSlots.Diffuse) is { Input: { } torsoInput } torso)
                {
                    if (torso.Width is { } tw && diffuse.Width is { } gw && tw != gw)
                    {
                        sources.Add(new StudioSourceRow("Torso next to it", $"{StudioSourceRow.FileName(torso.Path)} is {tw} px and the genitals map {gw} px: left out, so hair crossing the border is judged on the genitals map alone", null));
                    }
                    else
                    {
                        sources.Add(StudioSourceRow.For("Torso next to it (read only)", torso, look?.Label));
                        roles.Add(CleanJob.TorsoRole);
                        inputs.Add(torsoInput);
                    }
                }
            }
            if (look is null)
                problems.Add("Pick a look to clean.");
            else if (diffuse is null)
                problems.Add($"The look has no {tile} diffuse map.");
            else if (layoutProblem is not null)
                problems.Add(layoutProblem);
            if (diffuse?.Input is { } preview)
                LoadPreview(preview);
            else
                (PreviewInput, PreviewImage, PreviewWidth) = (null, null, 0);
            if (problems.Count > 0 || (onGenitals ? layout is null : figure is null || uvSet is null))
                return null;

            // The painted masks (T9-2b): read, saved, mirrored, and the generated regions under them made.
            var maskProblems = new List<string>();
            if (PreviewWidth >= MaskPlan.MinResolution)
                Masks = masks.Run(PreviewWidth, figure ?? "", uvSet ?? "", tile, cache, maskProblems, layout);

            var detect = new JobFile
            {
                Type = CleanJobType,
                Inputs = layout is not null ? [layout.Template, .. inputs] : [figure!, uvSet!, .. inputs],
                Parameters = new JsonObject
                {
                    ["tile"] = tile,
                    ["roles"] = string.Join(",", roles),
                    ["cache"] = cache,
                    ["detectOnly"] = true,
                    // T7-7: written always, so the tab's jobs never fall back to every spot found.
                    ["sensitivity"] = Math.Round(sensitivity, 2),
                },
            };
            if (layout is not null)
                detect.Parameters["femaleBase"] = layout.FemaleBase;
            if (blemish is not null)
                detect.Parameters["blemish"] = blemish;
            List = FindList(detect);
            if (List is null)
                return detect;

            // The spots are on screen: the job cleans them, leaving out what the user unticked.
            var clean = detect.Clone();
            clean.Parameters.Remove("detectOnly");
            // The stored choices are matched by place: the ids are those of this run's list.
            var (matched, unmatched) = List.Match(spots);
            var off = matched.Values.Select(c => c.Id).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
            Stale = unmatched;
            if (off.Count > 0)
                clean.Parameters["disable"] = string.Join(",", off);

            // The painted masks go into the clean job only, so painting never makes the spots be found again.
            var cleanRoles = new List<string> { clean.Parameters["roles"]!.GetValue<string>() };
            var painted = false;
            foreach (var role in MaskRoles.All)
            {
                // A layer switched off in the details pane (T7-7) stays painted but doesn't go into the job.
                if (offRoles.Contains(role) || Masks?.Layers.GetValueOrDefault(role) is not { } done)
                    continue;
                foreach (var (jobRole, file) in JobMasks(role, done, masks.State(role)))
                {
                    clean.Inputs.Add(Path.Combine(masks.Folder, file));
                    var label = jobRole == HairAreaRole ? "hair area" : MaskPlan.LabelOf(role);
                    sources.Add(new StudioSourceRow($"{char.ToUpperInvariant(label[0])}{label[1..]}{(role == MaskRoles.Region || jobRole == HairAreaRole ? "" : " mask")} (painted)", file, Path.Combine(masks.Folder, file)));
                    cleanRoles.Add(jobRole);
                    painted |= jobRole is MaskRoles.Fix or MaskRoles.Hair or HairAreaRole;
                }
            }
            clean.Parameters["roles"] = string.Join(",", cleanRoles);
            problems.AddRange(maskProblems);
            if (List.Candidates.Count == 0 && !painted)
                problems.Add("No spots were found on this tile, so there is nothing to clean. Paint with the fix or hair brush to clean by hand.");
            else if (List.Candidates.Count > 0 && off.Count == List.Candidates.Count && !painted)
                problems.Add("Every spot is unticked, so there is nothing to clean. Tick the spots to remove, or paint with the fix or hair brush.");
            return problems.Count > 0 ? null : clean;
        }

        /// <summary>
        /// The clean job's mask inputs for one painted layer: (job role, file in the masks folder).
        /// A hair layer over a generated region (T7-6) never makes the region the fill mask: the
        /// region, with the painting applied by the op, is a <c>hairArea</c>, where the job finds and
        /// fills only the strands, and with op add the painting itself is a <c>hair</c> mask, filled as
        /// painted. With op replace the painting stands alone and is the hair mask. Other layers send
        /// their effective mask as before.
        /// </summary>
        internal static IEnumerable<(string Role, string File)> JobMasks(string role, LayerDone done, LayerState? state)
        {
            if (role == MaskRoles.Hair && state?.Region is not null && !string.Equals(state.Op, MaskOps.Replace, StringComparison.OrdinalIgnoreCase))
            {
                if (string.Equals(state.Op, MaskOps.Add, StringComparison.OrdinalIgnoreCase) && done.File is { Length: > 0 } paintedFile)
                    yield return (MaskRoles.Hair, paintedFile);
                if (done.Effective is { Length: > 0 } area)
                    yield return (HairAreaRole, area);
                yield break;
            }
            if (done.Effective is { Length: > 0 } file)
                yield return (role, file);
        }

        /// <summary>The newest spot list in the detect job's output folder (named by the job's hash, as the tab names it).</summary>
        private CleanupCandidateList? FindList(JobFile detect)
        {
            var probe = detect.Clone();
            probe.Seed = 0;
            probe.Output = "";
            var folder = Path.Combine(tabFolder, JobHash(probe));
            try
            {
                if (!Directory.Exists(folder))
                    return null;
                var file = new DirectoryInfo(folder).EnumerateFiles($"{tile}_clean_candidates*.json")
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (file is null)
                    return null;
                // T7-7: a list Reset cleared stays off the screen until the next run.
                if (dismissedList is not null && string.Equals(dismissedList, file.FullName, StringComparison.OrdinalIgnoreCase))
                    return null;
                if (shown is not null && string.Equals(shown.Path, file.FullName, StringComparison.OrdinalIgnoreCase))
                    return shown;
                return CleanupCandidateList.Load(file.FullName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return null;
            }
        }

        /// <summary>Decodes the diffuse for the tile view once per input (at most <see cref="PreviewSize"/> wide).</summary>
        private void LoadPreview(string input)
        {
            if (string.Equals(input, PreviewInput, StringComparison.OrdinalIgnoreCase) && PreviewImage is not null && PreviewWidth > 0)
                return;
            PreviewInput = input;
            PreviewImage = Decode(input, out var width);
            PreviewWidth = width;
        }
    }

    /// <summary>A map decoded for the screen, frozen (usable from any thread); null when it can't be read.</summary>
    internal static ImageSource? Decode(string input) => Decode(input, out _);

    /// <summary>A map decoded for the screen, and the map's own width in pixels (0 when it can't be read).</summary>
    internal static ImageSource? Decode(string input, out int width)
    {
        width = 0;
        try
        {
            using var memory = new MemoryStream();
            using (var stream = JobInput.Resolve(input, Path.GetTempPath(), null).OpenRead())
                stream.CopyTo(memory);
            memory.Position = 0;
            var frame = BitmapDecoder.Create(memory, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            var pixelWidth = frame.PixelWidth;
            var square = frame.PixelHeight == pixelWidth;
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (pixelWidth > PreviewSize)
                image.DecodePixelWidth = PreviewSize;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            // A tile is square; the masks are painted at its size.
            width = square ? pixelWidth : 0;
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or JobException or FileFormatException)
        {
            return null;
        }
    }
}
