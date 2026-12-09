using System.IO;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>One input of a tab's job as the tab shows it: what it is, which file, and whether it is there.</summary>
/// <param name="Role">What the job reads it as: "Original torso diffuse", "Figure (.dsf)".</param>
/// <param name="Value">The file name, or what is missing.</param>
/// <param name="Detail">The full input (tooltip), or null.</param>
/// <param name="IsMissing">True when the job can't be built without it.</param>
public sealed record StudioSourceRow(string Role, string Value, string? Detail = null, bool IsMissing = false)
{
    /// <summary>A row for one map of a texture set; missing when the set has no readable file for it.</summary>
    public static StudioSourceRow For(string role, TextureSetMap? map, string? whose)
    {
        if (map?.Input is { } input)
            return new StudioSourceRow(role, FileName(map.Path) + Size(map), input);
        return new StudioSourceRow(role, whose is null ? "Pick a set first" : $"{whose} has none", null, IsMissing: true);
    }

    /// <summary>The file name of a map's path ("torsoD.png"), whatever form the path has.</summary>
    public static string FileName(string path)
    {
        var p = path.Replace('\\', '/');
        return p[(p.LastIndexOf('/') + 1)..];
    }

    private static string Size(TextureSetMap map) => map.Width is { } w ? $"  ({w} px)" : "";
}

/// <summary>A choice in a tab (a step, a tile, an operation), shown as a toggle button.</summary>
public sealed class StudioChoice : ObservableObject
{
    private bool _isSelected;

    public StudioChoice(string id, string label, string? toolTip = null)
    {
        Id = id;
        Label = label;
        ToolTip = toolTip;
    }

    public string Id { get; }

    public string Label { get; }

    public string? ToolTip { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value) && value)
                Selected?.Invoke(this, EventArgs.Empty);
        }
    }

    internal event EventHandler? Selected;

    /// <summary>A group of choices where exactly one is selected; <paramref name="changed"/> runs when the selection moves.</summary>
    internal static IReadOnlyList<StudioChoice> Group(Action changed, params StudioChoice[] choices)
    {
        choices[0]._isSelected = true;
        foreach (var choice in choices)
        {
            choice.Selected += (_, _) =>
            {
                foreach (var other in choices.Where(c => c != choice))
                    other.IsSelected = false;
                changed();
            };
        }
        return choices;
    }
}

/// <summary>
/// One tab of the Texture Studio (T9-1): Body swap, Cleanup, Brows or Convert. Each shows whether its
/// route is available (the DAZ files it needs), which file goes in as what (source assignment), the job
/// file it builds from the pickers and its own options, and the review sheet of its last run. Running
/// jobs, progress and history are T9-4; until then <see cref="SaveJobCommand"/> saves the job.json for
/// vmtex.
/// </summary>
public abstract class StudioTabViewModel : ObservableObject
{
    private string _routeText = "";
    private bool _isRouteAvailable;
    private IReadOnlyList<string> _problems = [];
    private JobFile? _job;
    private string _jobJson = "";
    private string? _notice;
    private string? _reviewSheetPath;
    private ImageSource? _reviewSheet;
    private bool _suspended;

    protected StudioTabViewModel(TextureStudioSectionViewModel studio, string key, string title)
    {
        Studio = studio;
        Key = key;
        Title = title;
        SaveJobCommand = new RelayCommand(SaveJob, () => _job is not null);
    }

    protected TextureStudioSectionViewModel Studio { get; }

    /// <summary>Stable id: the job output folder's name under the studio folder.</summary>
    public string Key { get; }

    public string Title { get; }

    /// <summary>What the tab does, one line under the tabs.</summary>
    public abstract string Description { get; }

    /// <summary>"Available", or which DAZ files are missing.</summary>
    public string RouteText
    {
        get => _routeText;
        private set => SetProperty(ref _routeText, value);
    }

    public bool IsRouteAvailable
    {
        get => _isRouteAvailable;
        private set => SetProperty(ref _isRouteAvailable, value);
    }

    /// <summary>The job's inputs, in the order the job reads them.</summary>
    public ObservableCollection<StudioSourceRow> Sources { get; } = [];

    /// <summary>Why no job can be built yet; empty when one can.</summary>
    public IReadOnlyList<string> Problems
    {
        get => _problems;
        private set
        {
            if (SetProperty(ref _problems, value))
            {
                OnPropertyChanged(nameof(ProblemsText));
                OnPropertyChanged(nameof(HasProblems));
            }
        }
    }

    public string ProblemsText => string.Join(Environment.NewLine, _problems);

    public bool HasProblems => _problems.Count > 0;

    /// <summary>The job the tab builds now, or null while something is missing.</summary>
    public JobFile? Job
    {
        get => _job;
        private set
        {
            if (SetProperty(ref _job, value))
                OnPropertyChanged(nameof(CanBuild));
        }
    }

    public bool CanBuild => _job is not null;

    /// <summary>The job as job.json text, or empty.</summary>
    public string JobJson
    {
        get => _jobJson;
        private set => SetProperty(ref _jobJson, value);
    }

    /// <summary>Where the tab's job writes: <c>TextureStaging\studio\&lt;tab&gt;</c>, under the output roots.</summary>
    public string OutputFolder => Path.Combine(Studio.Paths.StudioFolder, Key);

    /// <summary>Which review sheet a run of this job writes, for the empty review area.</summary>
    public abstract string ReviewSheetText { get; }

    /// <summary>The newest review sheet in <see cref="OutputFolder"/>, or null before the first run.</summary>
    public string? ReviewSheetPath
    {
        get => _reviewSheetPath;
        private set
        {
            if (SetProperty(ref _reviewSheetPath, value))
            {
                _reviewSheet = null;
                OnPropertyChanged(nameof(ReviewSheet));
                OnPropertyChanged(nameof(HasReviewSheet));
            }
        }
    }

    public bool HasReviewSheet => _reviewSheetPath is not null;

    /// <summary>The review sheet image, decoded on first read; null when there is none or it can't be read.</summary>
    public ImageSource? ReviewSheet => _reviewSheet ??= LoadSheet(_reviewSheetPath);

    /// <summary>A line after Save, or null.</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    public ICommand SaveJobCommand { get; }

    /// <summary>
    /// Builds the job again from the pickers, the DAZ scan and the tab's options: route, sources,
    /// problems, job file and review sheet.
    /// </summary>
    public void Refresh()
    {
        if (_suspended)
            return;
        var (available, routeText) = Route();
        IsRouteAvailable = available;
        RouteText = routeText;

        var sources = new List<StudioSourceRow>();
        var problems = new List<string>();
        JobFile? job = null;
        try
        {
            job = Build(sources, problems);
        }
        catch (JobException e)
        {
            problems.Add(e.Message);
        }
        if (!available && problems.Count == 0)
            problems.Add(routeText);
        if (problems.Count > 0)
            job = null;
        if (job is not null)
        {
            job.Output = OutputFolder;
            job.Seed = 0;
        }

        Sources.Clear();
        foreach (var row in sources)
            Sources.Add(row);
        Problems = problems;
        Job = job;
        JobJson = job?.ToJson() ?? "";
        ReviewSheetPath = FindReviewSheet();
        RelayCommand.RaiseCanExecuteChanged();
    }

    /// <summary>Runs <paramref name="change"/> without refreshing in between, then refreshes once.</summary>
    protected void Batch(Action change)
    {
        _suspended = true;
        try
        {
            change();
        }
        finally
        {
            _suspended = false;
        }
        Refresh();
    }

    /// <summary>Whether the route is there, and a line saying so (or what to install).</summary>
    protected abstract (bool Available, string Text) Route();

    /// <summary>
    /// The job, without output or seed (the base fills them in), adding a row per input to
    /// <paramref name="sources"/>; null with a reason in <paramref name="problems"/> when something is missing.
    /// </summary>
    protected abstract JobFile? Build(List<StudioSourceRow> sources, List<string> problems);

    /// <summary>File name patterns of the review sheets the job writes, best first (for example <c>*_review_*.png</c>).</summary>
    protected abstract IReadOnlyList<string> ReviewSheetPatterns { get; }

    /// <summary>The g2f route (the G2F figure and its Base Female UV set) that every tab but Convert reads.</summary>
    protected (bool Available, string Text) G2fRoute()
    {
        var files = StudioDaz.G2f(Studio.DazScan);
        return (files.Available, files.Text);
    }

    /// <summary>Adds the figure and UV set rows; returns their paths, or nulls when they're missing.</summary>
    protected (string? Figure, string? UvSet) AddG2fSources(List<StudioSourceRow> sources)
    {
        var files = StudioDaz.G2f(Studio.DazScan);
        sources.Add(files.Figure is { } f
            ? new StudioSourceRow("Figure (.dsf)", Path.GetFileName(f), f)
            : new StudioSourceRow("Figure (.dsf)", "Genesis2Female.dsf not found", null, IsMissing: true));
        sources.Add(files.UvSet is { } u
            ? new StudioSourceRow("UV set (.dsf)", Path.GetFileName(u), u)
            : new StudioSourceRow("UV set (.dsf)", "Base Female.dsf not found", null, IsMissing: true));
        return (files.Figure, files.UvSet);
    }

    /// <summary>The first readable map of a set for a zone and map type.</summary>
    protected static TextureSetMap? MapOf(TextureSetEntry? set, string zone, string map) =>
        set?.Maps.FirstOrDefault(m => m.Input is not null && m.Zone == zone && m.Map == map);

    private string? FindReviewSheet()
    {
        try
        {
            if (!Directory.Exists(OutputFolder))
                return null;
            foreach (var pattern in ReviewSheetPatterns)
            {
                var newest = new DirectoryInfo(OutputFolder).EnumerateFiles(pattern, SearchOption.AllDirectories)
                    .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
                if (newest is not null)
                    return newest.FullName;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
        return null;
    }

    private static ImageSource? LoadSheet(string? path)
    {
        if (path is null)
            return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 1024;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Saves the job as <c>TextureStaging\studio\jobs\&lt;tab&gt;_&lt;hash&gt;.json</c> (app data, under the
    /// output roots), so it can be run with <c>vmtex run</c> until T9-4 runs it here.
    /// </summary>
    private void SaveJob()
    {
        if (_job is null)
            return;
        var json = _job.ToJson();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)))[..8];
        var path = Path.Combine(Studio.Paths.JobsFolder, $"{Key}_{hash}.json");
        try
        {
            if (!File.Exists(path))
                _job.Save(path);
            SavedJobPath = path;
            Notice = $"Saved {path}";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = $"The job couldn't be saved: {e.Message}";
        }
    }

    /// <summary>The last job file saved, or null.</summary>
    public string? SavedJobPath { get; private set; }
}
