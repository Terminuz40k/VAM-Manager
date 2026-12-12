using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.TextureSets;
using VarManager.Core.TextureSets;
using VarManager.Textures.Brows;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Brows (SPEC goal 3c, section 9) on the look's face tile, as three steps in plain words (T9-7):
/// (1) find the brows (<c>brow-detect</c>, then <c>brow-flow</c> for the hair flow overlay),
/// (2) choose to remove them, or to remove them and grow new hairs (<c>brow-remove</c>, mode
/// <c>removeOnly</c> or <c>generate</c>), (3) run and compare before and after, zoomed on the brows.
/// Only the face maps are read, so the look picker lists only looks with a face diffuse.
/// For the same choices the jobs are the ones the tab built before T9-7; tool names stay in tooltips and job.json.
/// </summary>
public sealed partial class BrowsTabViewModel : StudioTabViewModel
{
    public const string Detect = "detect";

    /// <summary>The hair flow job (<c>brow-flow</c>): no longer a choice of its own; Find runs it after <c>brow-detect</c>.</summary>
    public const string Flow = "flow";

    public const string Remove = "remove";
    public const string Generate = "generate";

    /// <summary>Step 1, in plain words.</summary>
    public const string FindStepText = "Outlines the brows on the face, so you can check they were found.";

    /// <summary>Step 2, in plain words.</summary>
    public const string ChooseStepText = "Take the brows off, or take them off and grow new hairs in their place.";

    /// <summary>Step 3, in plain words.</summary>
    public const string RunStepText = "Press the button, then compare the face before and after below.";

    /// <summary>The face only: looks are listed when they have a face diffuse, which the brows are found on.</summary>
    public static readonly TextureSetScope FaceScope = new([TextureSlots.Face], TextureSlots.Face, TextureSlots.Diffuse);

    private bool _showHairFlow;
    private string? _outlinePath;
    private string? _flowPath;
    private ImageSource? _resultImage;

    /// <summary>The decoded outline and flow sheets (frozen), by path and write time; only the current ones are kept.</summary>
    private Dictionary<string, ImageSource?> _sheets = new(StringComparer.OrdinalIgnoreCase);
    private string? _outlineKey;
    private string? _flowKey;
    private int _resultVersion;
    private string? _focusedOn;
    private string? _mapPickedFor;

    public BrowsTabViewModel(TextureStudioSectionViewModel studio)
        : base(studio, "brows", "Brows")
    {
        Operations = StudioChoice.Group(OnOperationChanged,
            new StudioChoice(Detect, "Find the brows", "Finds the brows on the face diffuse and outlines them (brow-detect), then draws their hair flow (brow-flow)."),
            new StudioChoice(Remove, "Remove the brows", "Removes the brows from the face normal map; the brow ridge stays (brow-remove)."),
            new StudioChoice(Generate, "Remove and regrow", "Removes the brows, then draws new hairs along the hair flow (brow-remove, mode generate)."));
        Studio.Looks.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(TextureSetPickerViewModel.HiddenCount) or nameof(TextureSetPickerViewModel.Scope))
            {
                OnPropertyChanged(nameof(LookListNote));
                OnPropertyChanged(nameof(HasLookListNote));
            }
        };
        Preview.PropertyChanged += OnPreviewChanged;
    }

    public override string Description =>
        "Take the eyebrows off a look's face, or replace them with new hairs. Only the face maps are used.";

    public override TextureSetScope? LookScope => FaceScope;

    public override bool HasOwnResultLayout => true;

    /// <summary>The status after Find: "Brows found; hair flow: done".</summary>
    protected override (string Done, string Name) FollowUpText => ("Brows found", "hair flow");

    /// <summary>Find, Remove, Remove and regrow: exactly one is selected.</summary>
    public IReadOnlyList<StudioChoice> Operations { get; }

    /// <summary>Step 1's choice.</summary>
    public StudioChoice FindChoice => Operations[0];

    /// <summary>Step 2's choices: Remove the brows, Remove and regrow.</summary>
    public IReadOnlyList<StudioChoice> ActionChoices => [Operations[1], Operations[2]];

    public string Operation => Operations.First(o => o.IsSelected).Id;

    /// <summary>Step 1 is what Run does now; otherwise step 2's choice is.</summary>
    public bool IsFindStep => Operation == Detect;

    /// <summary>Selects an operation by id ("detect", "remove", "generate").</summary>
    public void SelectOperation(string id) => Operations.First(o => o.Id == id).IsSelected = true;

    /// <summary>"Run: find the brows": what the run does, distinct from the step buttons that choose it.</summary>
    public override string RunLabel => Operation switch
    {
        Detect => "Run: find the brows",
        Remove => "Run: remove the brows",
        _ => "Run: remove and regrow",
    };

    /// <summary>"Only looks with a face diffuse map are listed; 3 others are hidden on this tab." Empty when none is hidden.</summary>
    public string LookListNote => Studio.Looks.HiddenCount switch
    {
        0 => "",
        1 => "Only looks with a face diffuse map are listed; 1 other is hidden on this tab.",
        var hidden => $"Only looks with a face diffuse map are listed; {hidden:N0} others are hidden on this tab.",
    };

    public bool HasLookListNote => Studio.Looks.HiddenCount > 0;

    public override string ReviewSheetText => Operation switch
    {
        Detect => "A run writes the brow overlay (face_brow_overlay): the brows found, with their spines.",
        _ => "A run writes the edit mask (face_brow_edit) and the new normal map; compare them in the preview.",
    };

    protected override IReadOnlyList<string> ReviewSheetPatterns => Operation switch
    {
        Detect => ["face_brow_overlay*.png"],
        _ => ["face_brow_edit*.png"],
    };

    /// <summary>The result shows the hair flow (from Find's <c>brow-flow</c> run) instead of the outline.</summary>
    public bool ShowHairFlow
    {
        get => _showHairFlow;
        set
        {
            if (SetProperty(ref _showHairFlow, value))
                ShowResult();
        }
    }

    /// <summary>The outline of the brows found (Find's <c>face_brow_overlay</c>), or null before Find has run for this look.</summary>
    public string? OutlinePath => _outlinePath;

    /// <summary>The hair flow over the brows (Find's <c>face_brow_flow_overlay</c>), or null.</summary>
    public string? FlowPath => _flowPath;

    /// <summary>The outline or the hair flow, as the toggle says; null when that one isn't there yet.</summary>
    public ImageSource? ResultImage => _resultImage;

    /// <summary>The file <see cref="ResultImage"/> shows (its tooltip), or null.</summary>
    public string? ResultPath => _showHairFlow ? _flowPath : _outlinePath;

    public bool HasResultImage => _resultImage is not null;

    /// <summary>What the result area says while it has no image.</summary>
    public string ResultText => _showHairFlow
        ? "The hair flow is drawn when you find the brows (step 1)."
        : "The brows found are outlined here once you have found them (step 1).";

    /// <summary>The last result update (tests await it).</summary>
    public Task ResultPending { get; private set; } = Task.CompletedTask;

    protected override (bool Available, string Text) Route() => G2fRoute();

    private void OnOperationChanged()
    {
        OnPropertyChanged(nameof(Operation));
        OnPropertyChanged(nameof(IsFindStep));
        OnPropertyChanged(nameof(RunLabel));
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

    /// <summary>The job for an operation, as the tab built it before T9-7, so old jobs, folders and history stay the same.</summary>
    internal static JobFile? Build(TextureSetEntry? look, string operation, G2fFiles g2f, string cache, List<StudioSourceRow> sources, List<string> problems)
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

    /// <summary>After Find (<c>brow-detect</c>), Run draws the hair flow (<c>brow-flow</c>) for the same face.</summary>
    protected override JobFile? FollowUpJob(JobFile ran) =>
        ran.Type == BrowDetectJob.TypeName ? Companion(ran, BrowFlowJob.TypeName) : null;

    /// <summary>
    /// The <c>brow-detect</c> or <c>brow-flow</c> job for the same face as <paramref name="job"/> (any brow
    /// job the tab builds): its figure, UV set, face diffuse and cache, in its own folder named by its
    /// hash, exactly as the tab builds that job (<see cref="Build"/>).
    /// </summary>
    public JobFile Companion(JobFile job, string type)
    {
        var companion = new JobFile
        {
            Type = type,
            Inputs = job.Inputs.Take(3).ToList(),
            Parameters = new JsonObject { ["cache"] = job.Parameters["cache"]?.DeepClone() },
            Seed = 0,
            Output = "",
        };
        companion.Output = Path.Combine(Studio.Paths.StudioFolder, Key, JobHash(companion));
        return companion;
    }

    protected override void Refreshed() => ResultPending = UpdateResultAsync();

    protected override void RunFinished(JobResult result) => ResultPending = UpdateResultAsync();

    [GeneratedRegex(@"^face_brow_[0-9a-f]+\.json$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrowRecordName();

    /// <summary>
    /// Finds Find's outline and hair flow sheets for the look on screen, and where its brows are (Find's
    /// <c>face_brow.json</c>, else the edit mask of the job's last run), off the UI thread; then shows the
    /// result and zooms the preview on the brows, once for each new record or mask.
    /// </summary>
    private async Task UpdateResultAsync()
    {
        var version = ++_resultVersion;
        var job = Job;
        var detect = job is null ? null : Companion(job, BrowDetectJob.TypeName).Output;
        var flow = job is null ? null : Companion(job, BrowFlowJob.TypeName).Output;
        var own = job?.Output;
        var known = _sheets;
        (string? Outline, string? Flow, PreviewRect? Area, string? AreaKey, string? OutlineKey, string? FlowKey, Dictionary<string, ImageSource?> Sheets) found;
        try
        {
            found = await Studio.Work.Run(() =>
            {
                var outline = Newest(detect, "face_brow_overlay*.png");
                var flowSheet = Newest(flow, "face_brow_flow_overlay*.png");
                // The sheets are decoded here, off the UI thread, frozen; one already decoded is reused.
                var sheets = new Dictionary<string, ImageSource?>(StringComparer.OrdinalIgnoreCase);
                string? Decode(string? path)
                {
                    if (path is null)
                        return null;
                    var key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks;
                    sheets[key] = known.TryGetValue(key, out var image) ? image : LoadSheet(path);
                    return key;
                }
                var outlineKey = Decode(outline);
                var flowKey = Decode(flowSheet);
                var record = Newest(detect, "face_brow_*.json", f => BrowRecordName().IsMatch(f.Name));
                var edit = Newest(own, "face_brow_edit*.png");
                PreviewRect? area = null;
                string? source = null;
                if (record is not null && BrowArea.FromRecord(File.ReadAllText(record)) is { } fromRecord)
                    (area, source) = (fromRecord, record);
                else if (edit is not null && BrowArea.FromMask(edit) is { } fromMask)
                    (area, source) = (fromMask, edit);
                return (outline, flowSheet, area, source is null ? null : source + "|" + File.GetLastWriteTimeUtc(source).Ticks, outlineKey, flowKey, sheets);
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            // A sheet or record that can't be read leaves the result empty; never a crash.
            found = (null, null, null, null, null, null, new(StringComparer.OrdinalIgnoreCase));
        }
        if (version != _resultVersion)
            return;
        _outlinePath = found.Outline;
        _flowPath = found.Flow;
        _outlineKey = found.OutlineKey;
        _flowKey = found.FlowKey;
        _sheets = found.Sheets;
        OnPropertyChanged(nameof(OutlinePath));
        OnPropertyChanged(nameof(FlowPath));
        ShowResult();
        if (found.Area is { } brows && found.AreaKey != _focusedOn)
        {
            _focusedOn = found.AreaKey;
            Preview.ShowRegion(brows);
        }
        else if (found.Area is null && _focusedOn is not null)
        {
            // Another look (or one not found yet): don't keep the last look's brows in view.
            _focusedOn = null;
            Preview.ResetView();
        }
    }

    /// <summary>Shows the decoded outline or flow sheet, as the toggle says; never decodes on the UI thread.</summary>
    private void ShowResult()
    {
        var key = _showHairFlow ? _flowKey : _outlineKey;
        _resultImage = key is not null ? _sheets.GetValueOrDefault(key) : null;
        OnPropertyChanged(nameof(ResultImage));
        OnPropertyChanged(nameof(ResultPath));
        OnPropertyChanged(nameof(HasResultImage));
        OnPropertyChanged(nameof(ResultText));
        OnPropertyChanged(nameof(OutlineImage));
        OnPropertyChanged(nameof(FlowImage));
    }

    /// <summary>
    /// Remove and Remove and regrow change the normal map: when the preview gets the job's tiles (another
    /// job, or a new run), it shows the face normal map, lit, before and after; a map the user picks
    /// afterwards stays until the next job or run.
    /// </summary>
    private void OnPreviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(StudioPreviewViewModel.HasTiles) || IsFindStep || Job?.Output is not { } output)
            return;
        var after = Preview.Sources.Tiles.FirstOrDefault(t => t.Zone == TextureSlots.Face)?.Map(TextureSlots.Normal)?.After;
        var key = output + "|" + after;
        if (key == _mapPickedFor || !Preview.Tiles.Any(t => t.Id == TextureSlots.Face))
            return;
        _mapPickedFor = key;
        Preview.SelectTile(TextureSlots.Face);
        if (Preview.Maps.FirstOrDefault(m => m.Id == TextureSlots.Normal) is { } normal)
            normal.IsSelected = true;
    }

    /// <summary>The newest file in a folder (and its subfolders) matching a pattern and a test, or null.</summary>
    private static string? Newest(string? folder, string pattern, Func<FileInfo, bool>? keep = null)
    {
        if (folder is null || !Directory.Exists(folder))
            return null;
        return new DirectoryInfo(folder).EnumerateFiles(pattern, SearchOption.AllDirectories)
            .Where(f => keep?.Invoke(f) ?? true)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .FirstOrDefault()?.FullName;
    }
}

/// <summary>
/// Where to look at the brows on the face tile (T9-7), as a part of the tile for the preview to zoom on:
/// a square round one brow (the one on the tile's left, so its hairs show at a size to judge; the
/// outline above shows both), with a margin, from Find's <c>face_brow.json</c> (the spine samples) or
/// from an edit mask image (<c>face_brow_edit</c>). Null when neither shows a brow.
/// </summary>
public static class BrowArea
{
    /// <summary>The margin round the brow on each side, as a share of the box's larger side.</summary>
    public const double Margin = 0.2;

    /// <summary>From <c>face_brow.json</c>: the spine samples of the brow found furthest left, in texels of a tile <c>resolution</c> wide.</summary>
    public static PreviewRect? FromRecord(string json)
    {
        var root = JsonNode.Parse(json);
        var resolution = root?["resolution"]?.GetValue<double>() ?? 0;
        if (resolution <= 0 || root!["brows"] is not JsonArray brows)
            return null;
        (double X0, double Y0, double X1, double Y1)? best = null;
        foreach (var brow in brows)
        {
            if (brow?["samples"] is not JsonArray samples)
                continue;
            double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
            foreach (var sample in samples)
            {
                if (sample?["x"] is not JsonValue xv || sample["y"] is not JsonValue yv)
                    continue;
                var x = xv.GetValue<double>();
                var y = yv.GetValue<double>();
                x0 = Math.Min(x0, x);
                x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y);
                y1 = Math.Max(y1, y);
            }
            if (x1 >= x0 && (best is null || x0 + x1 < best.Value.X0 + best.Value.X1))
                best = (x0, y0, x1, y1);
        }
        return best is { } b ? Around(b.X0 / resolution, b.Y0 / resolution, b.X1 / resolution, b.Y1 / resolution) : null;
    }

    /// <summary>From a mask image: the box of its texels above half in the tile's left half (or anywhere, when none is there), read at a reduced size.</summary>
    public static PreviewRect? FromMask(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.DecodePixelWidth = 512;
        image.UriSource = new Uri(path);
        image.EndInit();
        var grey = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
        int w = grey.PixelWidth, h = grey.PixelHeight;
        var pixels = new byte[w * h];
        grey.CopyPixels(pixels, w, 0);
        return Box(pixels, w, h, w / 2) ?? Box(pixels, w, h, w);
    }

    private static PreviewRect? Box(byte[] pixels, int w, int h, int width)
    {
        int x0 = w, y0 = h, x1 = -1, y1 = -1;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < width; x++)
            {
                if (pixels[y * w + x] < 128)
                    continue;
                x0 = Math.Min(x0, x);
                x1 = Math.Max(x1, x);
                y0 = Math.Min(y0, y);
                y1 = Math.Max(y1, y);
            }
        }
        return x1 < 0 ? null : Around(x0 / (double)w, y0 / (double)h, (x1 + 1) / (double)w, (y1 + 1) / (double)h);
    }

    /// <summary>A square round the box (0 to 1 across the tile), with the margin, inside the tile.</summary>
    public static PreviewRect Around(double x0, double y0, double x1, double y1)
    {
        var side = Math.Clamp(Math.Max(x1 - x0, y1 - y0) * (1 + 2 * Margin), 1.0 / 64, 1);
        var x = Math.Clamp((x0 + x1) / 2 - side / 2, 0, 1 - side);
        var y = Math.Clamp((y0 + y1) / 2 - side / 2, 0, 1 - side);
        return new PreviewRect(x, y, side, side);
    }
}
