using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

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
public sealed class CleanupTabViewModel : StudioTabViewModel
{
    /// <summary>The clean job's type (<c>Cleanup/CleanJob</c>, T7-4).</summary>
    public const string CleanJobType = "clean";

    /// <summary>The widest the tile is decoded for the screen: 2048 px (16 MB), whatever the tile's size.</summary>
    public const int PreviewSize = 2048;

    public const double MinZoom = 1;

    public const double MaxZoom = 32;

    private CleanupPlan? _plan;
    private CleanupCandidateList? _list;
    private string? _choiceKey;
    private HashSet<string> _disabled = new(StringComparer.OrdinalIgnoreCase);
    private string? _storeError;
    private IReadOnlyList<string> _stale = [];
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

    public CleanupTabViewModel(TextureStudioSectionViewModel studio)
        : base(studio, "cleanup", "Cleanup")
    {
        Tiles = StudioChoice.Group(Refresh,
            new StudioChoice(TextureSlots.Face, "Face", "Leaves the eyes, brows, lips and nostrils alone (face_features)."),
            new StudioChoice(TextureSlots.Torso, "Torso", "Leaves the areolae alone; finds pubic hair as well."),
            new StudioChoice(TextureSlots.Limbs, "Limbs", "Leaves the finger and toe nails alone."));
    }

    public override string Description =>
        "Clean blemishes, moles and pubic hair on one of the look's tiles, on every map together. First find the spots and look at them: untick what should stay, then clean.";

    public IReadOnlyList<StudioChoice> Tiles { get; }

    public string Tile => Tiles.First(t => t.IsSelected).Id;

    /// <summary>Selects a tile by id ("face", "torso", "limbs").</summary>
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

    /// <summary>The tile's size in texels: the candidates' coordinates are in these. 0 before the spots are found.</summary>
    public int Resolution => _list?.Resolution ?? 0;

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
        : $"{Count(_stale.Count)} you unticked earlier {(_stale.Count == 1 ? "wasn't" : "weren't")} found this time ({string.Join(", ", _stale)}). The choice is kept in case {(_stale.Count == 1 ? "it is" : "they are")} found again.");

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
    public CleanupCandidate? ToggleAt(double x, double y, double slack = 0)
    {
        if (!CanRunNow)
            return null;
        var hit = CleanupCandidateList.HitTest(Candidates, x - 0.5, y - 0.5, slack);
        if (hit is null)
            return null;
        hit.IsEnabled = !hit.IsEnabled;
        SelectedCandidate = hit;
        return hit;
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
                    _choices.Load();
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    SetStoreError($"Your earlier choices couldn't be read: {e.Message}");
                }
            }
            return _choices;
        }
    }

    protected override (bool Available, string Text) Route() => G2fRoute();

    protected override Func<List<StudioSourceRow>, List<string>, JobFile?> Plan()
    {
        var look = Studio.Look;
        var tile = Tile;
        LoadChoices(look, tile);
        var plan = new CleanupPlan(look, tile, G2f(), Studio.Paths.CacheFolder, Path.Combine(Studio.Paths.StudioFolder, Key),
            _list, _disabled.ToList(), _previewInput, _tileImage, (JsonObject?)BlemishParameters?.DeepClone());
        _plan = plan;
        return plan.Build;
    }

    protected override void Refreshed()
    {
        var plan = _plan;
        if (plan is null)
            return;
        _previewInput = plan.PreviewInput;
        TileImage = plan.PreviewImage;
        if (!ReferenceEquals(plan.List, _list))
            ShowList(plan.List);
        _stale = plan.Stale;
        OnPropertyChanged(nameof(ChoicesNotice));
        OnPropertyChanged(nameof(HasChoicesNotice));
        OnPropertyChanged(nameof(RunLabel));
        OnPropertyChanged(nameof(ReviewSheetText));
        OnPropertyChanged(nameof(SummaryText));
    }

    protected override void RunFinished(JobResult result)
    {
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
            foreach (var c in list.Candidates)
            {
                c.Load(!_disabled.Contains(c.Id));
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
        _disabled = look is null
            ? new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(Choices.Disabled(look.Key, tile), StringComparer.OrdinalIgnoreCase);
        if (_list is not null)
            ShowList(null);
    }

    private void OnToggled(object? sender, EventArgs e)
    {
        if (sender is not CleanupCandidate c)
            return;
        if (c.IsEnabled)
            _disabled.Remove(c.Id);
        else
            _disabled.Add(c.Id);
        SaveChoices();
        OnPropertyChanged(nameof(SummaryText));
        Refresh();
    }

    private void SetAll(bool enabled)
    {
        Batch(() =>
        {
            foreach (var c in Candidates)
            {
                c.Load(enabled);
                if (enabled)
                    _disabled.Remove(c.Id);
                else
                    _disabled.Add(c.Id);
            }
            SaveChoices();
        });
        OnPropertyChanged(nameof(SummaryText));
    }

    private void SaveChoices()
    {
        if (Studio.Look is not { } look)
            return;
        try
        {
            Choices.SetDisabled(look.Key, Tile, _disabled);
            if (_storeError is not null)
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
        IReadOnlyList<string> disabled,
        string? previewInput,
        ImageSource? previewImage,
        JsonObject? blemish)
    {
        /// <summary>The spot list of this job's detect-only run, or null when the spots aren't found yet.</summary>
        public CleanupCandidateList? List { get; private set; }

        /// <summary>Unticked ids the list doesn't have (choices made on another package version).</summary>
        public IReadOnlyList<string> Stale { get; private set; } = [];

        public string? PreviewInput { get; private set; } = previewInput;

        public ImageSource? PreviewImage { get; private set; } = previewImage;

        public JobFile? Build(List<StudioSourceRow> sources, List<string> problems)
        {
            var diffuse = MapOf(look, tile, TextureSlots.Diffuse);
            var (figure, uvSet) = AddG2fSources(sources, g2f);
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
            }
            if (look is null)
                problems.Add("Pick a look to clean.");
            else if (diffuse is null)
                problems.Add($"The look has no {tile} diffuse map.");
            if (diffuse?.Input is { } preview)
                LoadPreview(preview);
            else
                (PreviewInput, PreviewImage) = (null, null);
            if (problems.Count > 0 || figure is null || uvSet is null)
                return null;

            var detect = new JobFile
            {
                Type = CleanJobType,
                Inputs = [figure, uvSet, .. inputs],
                Parameters = new JsonObject
                {
                    ["tile"] = tile,
                    ["roles"] = string.Join(",", roles),
                    ["cache"] = cache,
                    ["detectOnly"] = true,
                },
            };
            if (blemish is not null)
                detect.Parameters["blemish"] = blemish;
            List = FindList(detect);
            if (List is null)
                return detect;

            // The spots are on screen: the job cleans them, leaving out what the user unticked.
            var clean = detect.Clone();
            clean.Parameters.Remove("detectOnly");
            var ids = List.Candidates.Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var off = disabled.Where(ids.Contains).Order(StringComparer.OrdinalIgnoreCase).ToList();
            Stale = disabled.Where(id => !ids.Contains(id)).Order(StringComparer.OrdinalIgnoreCase).ToList();
            if (off.Count > 0)
                clean.Parameters["disable"] = string.Join(",", off);
            if (List.Candidates.Count == 0)
                problems.Add("No spots were found on this tile, so there is nothing to clean.");
            else if (off.Count == List.Candidates.Count)
                problems.Add("Every spot is unticked, so there is nothing to clean. Tick the spots to remove.");
            return problems.Count > 0 ? null : clean;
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
            if (string.Equals(input, PreviewInput, StringComparison.OrdinalIgnoreCase) && PreviewImage is not null)
                return;
            PreviewInput = input;
            PreviewImage = Decode(input);
        }
    }

    /// <summary>A map decoded for the screen, frozen (usable from any thread); null when it can't be read.</summary>
    internal static ImageSource? Decode(string input)
    {
        try
        {
            using var memory = new MemoryStream();
            using (var stream = JobInput.Resolve(input, Path.GetTempPath(), null).OpenRead())
                stream.CopyTo(memory);
            memory.Position = 0;
            var width = BitmapDecoder.Create(memory, BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;
            memory.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (width > PreviewSize)
                image.DecodePixelWidth = PreviewSize;
            image.StreamSource = memory;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException
            or JobException or FileFormatException)
        {
            return null;
        }
    }
}
