using System.IO;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.App.TextureSets;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>One input of a tab's job as the tab shows it: what it is, which file, and whether it is there.</summary>
/// <param name="Role">What the job reads it as: "Original torso diffuse", "Figure (.dsf)".</param>
/// <param name="Value">The file name, or what is missing.</param>
/// <param name="Detail">The full input (tooltip), or null.</param>
/// <param name="IsMissing">True when the job can't be built without it.</param>
/// <param name="IsLoose">True for a loose file picked by hand (T9-6).</param>
/// <param name="Picker">A choice between several files that fit (T11-10, Convert), shown in place of the value; null otherwise.</param>
public sealed record StudioSourceRow(string Role, string Value, string? Detail = null, bool IsMissing = false, bool IsLoose = false,
    StudioSourcePicker? Picker = null)
{
    public bool HasPicker => Picker is not null;

    /// <summary>A row for one map of a texture set; missing when the set has no readable file for it.</summary>
    public static StudioSourceRow For(string role, TextureSetMap? map, string? whose)
    {
        if (map?.Input is { } input)
            return new StudioSourceRow(role, FileName(map.Path) + Size(map) + (map.IsLoose ? "  · loose file" : ""), input, IsLoose: map.IsLoose);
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
    private bool _isEnabled = true;
    private string? _toolTip;

    public StudioChoice(string id, string label, string? toolTip = null)
    {
        Id = id;
        Label = label;
        _toolTip = toolTip;
    }

    public string Id { get; }

    public string Label { get; }

    /// <summary>What the choice does, or why it can't be picked.</summary>
    public string? ToolTip
    {
        get => _toolTip;
        internal set => SetProperty(ref _toolTip, value);
    }

    /// <summary>False when the choice can't be picked now (<see cref="ToolTip"/> says why).</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        internal set => SetProperty(ref _isEnabled, value);
    }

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
/// file it builds from the pickers and its own options, and the review sheet of its last run. The job
/// runs here with progress, cancel and history (T9-4, StudioTabViewModel.Run.cs);
/// <see cref="SaveJobCommand"/> also saves the job.json for <c>vmtex run</c>.
/// </summary>
public abstract partial class StudioTabViewModel : ObservableObject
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
    private string? _outputFolder;
    private int _generation;

    private Tabs.StudioTabPage? _page;

    /// <summary>
    /// U3-2: what the tab puts on the page (source bar, parts, picture, bottom bar), made when the tab is first shown. It reads the
    /// tab's state and changes nothing of what the tab does.
    /// </summary>
    public Tabs.StudioTabPage Page => _page ??= CreatePage();

    /// <summary>The tab's page, in its Layout file.</summary>
    protected abstract Tabs.StudioTabPage CreatePage();

    protected StudioTabViewModel(TextureStudioSectionViewModel studio, string key, string title)
    {
        Studio = studio;
        Key = key;
        Title = title;
        SaveJobCommand = new RelayCommand(SaveJob, () => _job is not null);
        DazFiles = new DazFilesViewModel(studio);
        Studio.Runs.BusyChanged += (_, _) => OnPropertyChanged(nameof(CanRunNow));
    }

    /// <summary>The DAZ files the tab needs, found or missing, and where to put a missing one (T9-1a).</summary>
    public DazFilesViewModel DazFiles { get; }

    /// <summary>The look's loose map files card (T9-6), or null on a tab that takes no look (Convert).</summary>
    public LooseMapsViewModel? LookMaps => UsesLook ? Studio.LookMaps : null;

    /// <summary>The body set's loose map files card (T9-6), on Body swap only.</summary>
    public LooseMapsViewModel? BodyMaps => UsesBodySet ? Studio.BodyMaps : null;

    /// <summary>Whether the tab's job reads the look's maps (every tab but Convert).</summary>
    protected virtual bool UsesLook => true;

    /// <summary>Whether the tab's job reads the body set's maps (Body swap).</summary>
    protected virtual bool UsesBodySet => false;

    /// <summary>
    /// What the tab reads of a look, for the look picker (T9-7): null lists every look with all its zones
    /// (every tab but Brows); Brows lists only looks with a face diffuse, by their face maps.
    /// </summary>
    public virtual TextureSetScope? LookScope => null;

    /// <summary>
    /// True when the tab lays out its own run controls, result and preview (Brows, T9-7); the shared
    /// body then shows only the sources, the job and the history.
    /// </summary>
    public virtual bool HasOwnResultLayout => false;

    /// <summary>The routes whose DAZ files the tab needs (the card adds the routes they build on): the G2F figure and UV set.</summary>
    protected virtual IReadOnlyList<string> DazRouteIds => [StudioDaz.G2fRouteId];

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

    /// <summary>
    /// Where the tab's job writes: <c>TextureStaging\studio\&lt;tab&gt;\&lt;job hash&gt;</c>, under the output
    /// roots. The hash is of the job itself (inputs and parameters), so one folder holds the runs of one
    /// job and nothing else; null while no job can be built.
    /// </summary>
    public string? OutputFolder
    {
        get => _outputFolder;
        private set => SetProperty(ref _outputFolder, value);
    }

    /// <summary>Which review sheet a run of this job writes, for the empty review area.</summary>
    public abstract string ReviewSheetText { get; }

    /// <summary>
    /// The newest review sheet in <see cref="OutputFolder"/>: a sheet a run of exactly this job wrote
    /// (same inputs, same parameters), never one from another look or set. Null before the first run.
    /// </summary>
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

    /// <summary>
    /// The review sheet image, decoded on first read; null when there is none or it can't be read, and on
    /// a tab that lays out its own result (<see cref="HasOwnResultLayout"/>), whose hidden sheet is never decoded.
    /// </summary>
    public ImageSource? ReviewSheet => HasOwnResultLayout ? null : _reviewSheet ??= LoadSheet(_reviewSheetPath);

    /// <summary>A line after Save, or null.</summary>
    public string? Notice
    {
        get => _notice;
        private set => SetProperty(ref _notice, value);
    }

    public ICommand SaveJobCommand { get; }

    /// <summary>The refresh in progress (or the last one, done); tests await it.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Builds the job again from the pickers, the DAZ scan and the tab's options: route, sources,
    /// problems, job file and review sheet. The tab's state is taken on the calling (UI) thread; the
    /// work that touches the disk (a folder's images, the job runner's checks, the review sheet) runs
    /// through <see cref="TextureStudioSectionViewModel.Work"/>, off the UI thread. A refresh started
    /// later wins over one still running.
    /// </summary>
    public void Refresh()
    {
        if (_suspended)
            return;
        Pending = RefreshAsync();
    }

    /// <summary>
    /// True from the moment a refresh starts until the newest one has put its job on screen. Run waits
    /// for it (and is off meanwhile), so a run never sends the job from before a change: an unticked
    /// spot, another look.
    /// </summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set
        {
            if (SetProperty(ref _isRefreshing, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    private bool _isRefreshing;

    private async Task RefreshAsync()
    {
        var generation = ++_generation;
        IsRefreshing = true;
        try
        {
            await RefreshCore(generation);
        }
        finally
        {
            // Only the newest refresh clears it; one a later refresh overtook leaves it to that one.
            if (generation == _generation)
                IsRefreshing = false;
        }
    }

    private async Task RefreshCore(int generation)
    {
        var (available, routeText) = Route();
        IsRouteAvailable = available;
        RouteText = routeText;
        DazFiles.Update(Studio.DazScan, DazRouteIds);

        // Taken before the plan, so a size stored in between makes the check ask for another build, never miss one.
        var loose = LooseFiles();
        var plan = Plan();
        var tabFolder = Path.Combine(Studio.Paths.StudioFolder, Key);
        var roots = Studio.Paths.Roots;
        var patterns = ReviewSheetPatterns;
        var registry = Studio.Runs.Registry;
        var draft = await Studio.Work.Run(() => Draft(plan, available, routeText, tabFolder, roots, patterns, loose, registry));
        if (generation != _generation)
            return;
        if (draft.SizesChanged)
        {
            // A loose file's size was read just now: build the job again with it (sizes are checked between maps).
            Refresh();
            return;
        }

        Sources.Clear();
        foreach (var row in draft.Sources)
            Sources.Add(row);
        Problems = draft.Problems;
        Job = draft.Job;
        JobJson = draft.Job?.ToJson() ?? "";
        OutputFolder = draft.Job?.Output;
        ReviewSheetPath = draft.ReviewSheet;
        LoadHistory(force: true);
        UpdateGenitals();
        Refreshed();
        RelayCommand.RaiseCanExecuteChanged();
        UpdatePreview();
    }

    private StudioPreviewViewModel? _preview;
    private int _previewVersion;

    /// <summary>The preview panel (T9-3): before and after, relit, and on Body swap the seam strip.</summary>
    public StudioPreviewViewModel Preview => _preview ??= new StudioPreviewViewModel(SeamStripPattern is not null, Studio.PreviewRenderer.Render);

    /// <summary>The seam strip sheet's file name pattern when the tab's runs write one (Body swap); null otherwise.</summary>
    protected virtual string? SeamStripPattern => null;

    /// <summary>
    /// The maps the preview may show, best first (for a zone and map type, the first the job reads wins):
    /// the look's maps. Body swap adds the body set's.
    /// </summary>
    protected virtual IReadOnlyList<PreviewKnownMap> PreviewMaps() => SetMaps();

    /// <summary>Every map of the sets picked on this tab, whatever part is on screen.</summary>
    protected virtual IReadOnlyList<PreviewKnownMap> SetMaps() => KnownMaps(Studio.Look);

    /// <summary>A set's maps as the preview knows them.</summary>
    protected static IReadOnlyList<PreviewKnownMap> KnownMaps(TextureSetEntry? set) =>
        set?.Maps.Where(m => m.Input is not null).Select(m => new PreviewKnownMap(m.Input!, m.Zone, m.Map)).ToList() ?? [];

    /// <summary>
    /// Gives the preview the job on screen and what the job's folder holds now (the last run's files),
    /// read off the UI thread; a newer update wins over one still reading.
    /// </summary>
    protected void UpdatePreview()
    {
        var version = ++_previewVersion;
        var job = _job;
        var known = PreviewMaps();
        var folder = job?.Output;
        var pattern = SeamStripPattern;
        _ = UpdatePreviewAsync(version, job, known, folder, pattern);
    }

    private async Task UpdatePreviewAsync(int version, JobFile? job, IReadOnlyList<PreviewKnownMap> known, string? folder, string? pattern)
    {
        PreviewSources sources;
        try
        {
            sources = await Studio.Work.Run(() => PreviewSourceBuilder.Build(job, known, PreviewSourceBuilder.OutputFiles(folder, null), pattern));
        }
        catch (Exception e)
        {
            // Never unobserved and never a crash: the preview says what went wrong.
            if (version == _previewVersion)
            {
                Preview.Update(PreviewSources.Empty);
                Preview.ShowProblem($"The preview couldn't read the job's files: {e.Message}");
            }
            return;
        }
        if (version == _previewVersion)
            Preview.Update(sources);
    }

    /// <summary>Runs on the UI thread after a refresh has put its job on screen (not after one a later refresh overtook).</summary>
    protected virtual void Refreshed()
    {
    }

    private sealed record StudioDraft(IReadOnlyList<StudioSourceRow> Sources, IReadOnlyList<string> Problems, JobFile? Job, string? ReviewSheet, bool SizesChanged = false);

    /// <summary>The loose map files the tab's job would read (T9-6), with who checks them and how the problem line names them.</summary>
    private sealed record LooseCheck(LooseMapsViewModel Owner, IReadOnlyList<(string Label, string Path, (int Width, int Height)? Used)> Files);

    private IReadOnlyList<LooseCheck> LooseFiles()
    {
        var checks = new List<LooseCheck>();
        foreach (var owner in new[] { LookMaps, BodyMaps })
        {
            if (owner is { HasLoose: true })
                checks.Add(new LooseCheck(owner, owner.Files.Select(f => ($"The {owner.Role}'s {f.Zone} {f.Map} file", f.Path, owner.SizeFor(f.Path))).ToList()));
        }
        return checks;
    }

    /// <summary>
    /// Off the UI thread: builds the job from the plan, then puts it through the checks
    /// <see cref="JobRunner.Run"/> makes before a handler starts (<see cref="JobRunner.Check"/>: type,
    /// parameter names, inputs there, output not in an input's folder) and the output roots
    /// (texture rule 2). A job that fails any of them is shown as a problem, never as a job.
    /// </summary>
    private static StudioDraft Draft(
        Func<List<StudioSourceRow>, List<string>, JobFile?> plan,
        bool available,
        string routeText,
        string tabFolder,
        TextureOutputRoots roots,
        IReadOnlyList<string> patterns,
        IReadOnlyList<LooseCheck> loose,
        JobRegistry? registry)
    {
        var sources = new List<StudioSourceRow>();
        var problems = new List<string>();
        JobFile? job = null;

        // Loose files (T9-6) are checked first: one the job reads that is gone or unreadable is a clear line
        // and no job, never a crash.
        var bad = new Dictionary<string, (string Label, string Why)>(StringComparer.OrdinalIgnoreCase);
        var sizesChanged = false;
        foreach (var check in loose)
        {
            var (found, changed) = check.Owner.Check(check.Files.Select(f => (f.Path, f.Used)));
            sizesChanged |= changed;
            foreach (var (label, path, _) in check.Files)
            {
                if (found.TryGetValue(path, out var why) && !bad.ContainsKey(path))
                    bad[path] = (label, why);
            }
        }
        if (sizesChanged)
            return new StudioDraft([], [], null, null, SizesChanged: true);

        try
        {
            job = plan(sources, problems);
        }
        catch (JobException e)
        {
            problems.Add(e.Message);
        }
        // Every row that reads a bad file is marked (the same file can be in both sets); one problem line per file.
        var named = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < sources.Count; i++)
        {
            if (sources[i].Detail is not { } detail || !bad.TryGetValue(detail, out var problem))
                continue;
            sources[i] = sources[i] with { Value = $"{StudioSourceRow.FileName(detail)} {problem.Why}", IsMissing = true };
            if (named.Add(detail))
                problems.Insert(0, $"{problem.Label} {detail} {problem.Why}.");
        }
        if (!available && problems.Count == 0)
            problems.Add(routeText);
        if (problems.Count > 0)
            job = null;
        if (job is not null)
        {
            job.Seed = 0;
            job.Output = "";
            job.Output = Path.Combine(tabFolder, JobHash(job));
            try
            {
                roots.Check(job.Output);
                JobRunner.Check(job, roots.Staging, registry);
            }
            catch (Exception e) when (e is JobException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                problems.Add(e.Message);
                job = null;
            }
        }
        return new StudioDraft(sources, problems, job, job is null ? null : FindReviewSheet(job.Output, patterns));
    }

    /// <summary>The first 8 hex digits of the SHA-256 of the job's text (without its output folder).</summary>
    protected static string JobHash(JobFile job) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(job.ToJson())))[..8];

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
    /// Takes what the job needs from the tab, the pickers and the DAZ scan (on the UI thread) and returns
    /// the function that builds it (run off the UI thread, so it may read the disk but must not touch
    /// the view model). That function returns the job without output or seed (the base fills them in),
    /// adding a row per input to its sources list; null with a reason in its problems list when
    /// something is missing.
    /// </summary>
    protected abstract Func<List<StudioSourceRow>, List<string>, JobFile?> Plan();

    /// <summary>File name patterns of the review sheets the job writes, best first (for example <c>*_review_*.png</c>).</summary>
    protected abstract IReadOnlyList<string> ReviewSheetPatterns { get; }

    /// <summary>The g2f route (the G2F figure and its Base Female UV set) that every tab but Convert reads.</summary>
    protected (bool Available, string Text) G2fRoute()
    {
        var files = StudioDaz.G2f(Studio.DazScan);
        return (files.Available, files.Text);
    }

    /// <summary>The G2F figure and UV set from the DAZ scan now, for a <see cref="Plan"/> to capture.</summary>
    protected G2fFiles G2f() => StudioDaz.G2f(Studio.DazScan);

    /// <summary>Adds the figure and UV set rows; returns their paths, or nulls when they're missing.</summary>
    protected static (string? Figure, string? UvSet) AddG2fSources(List<StudioSourceRow> sources, G2fFiles files)
    {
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

    private static string? FindReviewSheet(string outputFolder, IReadOnlyList<string> patterns)
    {
        try
        {
            if (!Directory.Exists(outputFolder))
                return null;
            foreach (var pattern in patterns)
            {
                var newest = new DirectoryInfo(outputFolder).EnumerateFiles(pattern, SearchOption.AllDirectories)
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

    protected static ImageSource? LoadSheet(string? path)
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
        catch (Exception e) when (e is IOException or FileFormatException or NotSupportedException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Saves the job as <c>TextureStaging\studio\jobs\&lt;tab&gt;_&lt;hash&gt;.json</c> (app data, under the
    /// output roots), so it can be run with <c>vmtex run</c> as well as with Run.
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
