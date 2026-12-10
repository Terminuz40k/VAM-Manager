using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>A converter route in the Convert tab: its name and whether the DAZ files for it are there.</summary>
public sealed record ConvertRouteItem(string Id, string Name, bool Available, string Text)
{
    public string Label => Available ? Name : $"{Name} (missing files)";
}

/// <summary>
/// Convert (SPEC goal 4, section 15): a legacy DAZ skin's maps into VaM's G2F tiles (<c>convert</c>).
/// The skin is a folder of images; which image is which map comes from the file names (SPEC 15.6,
/// <see cref="SourceMapAssigner"/>), shown for the user to check before anything runs. Correcting an
/// assignment by hand and reading a DAZ material preset come later (T11-5 has them in vmtex).
/// </summary>
public sealed class ConvertTabViewModel : StudioTabViewModel
{
    public static readonly IReadOnlyList<int> Resolutions = [2048, 4096, 8192];

    private readonly Func<string?, string?>? _pickFolder;
    private string _sourceFolder = "";
    private IReadOnlyList<ConvertRouteItem> _routes = [];
    private ConvertRouteItem? _selectedRoute;
    private IReadOnlyList<DazUvSet> _uvSets = [];
    private DazUvSet? _selectedUvSet;
    private int _resolution = 4096;

    public ConvertTabViewModel(TextureStudioSectionViewModel studio, Func<string?, string?>? pickFolder)
        : base(studio, "convert", "Convert")
    {
        _pickFolder = pickFolder;
        BrowseCommand = new RelayCommand(Browse, () => _pickFolder is not null);
        LoadRoutes();
    }

    public override string Description =>
        "Convert a skin made for Victoria 4, Genesis 3, 8, 8.1 or 9, or a G2F character's UV set, into VaM's G2F layout.";

    /// <summary>The folder holding the skin's images.</summary>
    public string SourceFolder
    {
        get => _sourceFolder;
        set
        {
            if (SetProperty(ref _sourceFolder, value?.Trim().Trim('"') ?? ""))
            {
                OnPropertyChanged(nameof(OutputName));
                Refresh();
            }
        }
    }

    public ICommand BrowseCommand { get; }

    /// <summary>Every route, with what the DAZ scan found for it.</summary>
    public IReadOnlyList<ConvertRouteItem> Routes
    {
        get => _routes;
        private set => SetProperty(ref _routes, value);
    }

    public ConvertRouteItem? SelectedRoute
    {
        get => _selectedRoute;
        set
        {
            if (SetProperty(ref _selectedRoute, value))
            {
                OnPropertyChanged(nameof(NeedsUvSet));
                Refresh();
            }
        }
    }

    /// <summary>Selects a route by id ("v4", "g3", "g81", "g9", "g2f").</summary>
    public void SelectRoute(string id) => SelectedRoute = _routes.FirstOrDefault(r => string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The g2f route converts from a character's own UV set, which the user picks.</summary>
    public bool NeedsUvSet => string.Equals(_selectedRoute?.Id, "g2f", StringComparison.OrdinalIgnoreCase);

    /// <summary>The G2F UV sets the scan found (for the g2f route).</summary>
    public IReadOnlyList<DazUvSet> UvSets
    {
        get => _uvSets;
        private set => SetProperty(ref _uvSets, value);
    }

    public DazUvSet? SelectedUvSet
    {
        get => _selectedUvSet;
        set
        {
            if (SetProperty(ref _selectedUvSet, value))
                Refresh();
        }
    }

    /// <summary>The output tile size: 2048, 4096 (default) or 8192.</summary>
    public int Resolution
    {
        get => _resolution;
        set
        {
            if (Resolutions.Contains(value) && SetProperty(ref _resolution, value))
                Refresh();
        }
    }

    /// <summary>The output name stem: the folder's name when it makes a file name, else "converted".</summary>
    public string OutputName
    {
        get
        {
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(_sourceFolder));
            return name.Length is > 0 and <= 40 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not ("." or "..")
                ? name
                : "converted";
        }
    }

    public override string ReviewSheetText =>
        "A run writes the review sheet (<name>_review): each converted tile with its UV islands, and a relit sheet of the normal map.";

    protected override IReadOnlyList<string> ReviewSheetPatterns => ["*_review_*.png"];

    /// <summary>Convert reads a folder of DAZ skin files, not the look's maps.</summary>
    protected override bool UsesLook => false;

    /// <summary>Convert's history (T9-4) is per source folder: <c>folder:&lt;full path&gt;</c>.</summary>
    protected override (string Key, string Label)? HistorySubject()
    {
        if (_sourceFolder.Length == 0)
            return null;
        try
        {
            return ("folder:" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(_sourceFolder)), OutputName);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    /// <summary>The DAZ scan changed: routes and UV sets again, keeping what was chosen.</summary>
    internal void OnDazScanChanged() => LoadRoutes();

    private void LoadRoutes()
    {
        var scan = Studio.DazScan;
        var selected = _selectedRoute?.Id;
        Routes = scan is null
            ? DazLibraryScanner.Routes.Select(r => new ConvertRouteItem(r.Id, r.Name, false, "Looking for the DAZ files… (Settings > DAZ library)")).ToList()
            : RouteRegistry.Routes(scan).Select(r => new ConvertRouteItem(r.Id, r.Name, r.Available, Available(r))).ToList();
        _selectedRoute = _routes.FirstOrDefault(r => string.Equals(r.Id, selected, StringComparison.OrdinalIgnoreCase))
            ?? _routes.FirstOrDefault(r => r.Id != "g2f" && r.Available)
            ?? _routes.FirstOrDefault(r => r.Id != "g2f");
        OnPropertyChanged(nameof(SelectedRoute));
        OnPropertyChanged(nameof(NeedsUvSet));

        var uvSet = _selectedUvSet?.Path;
        UvSets = scan?.G2fUvSets ?? [];
        _selectedUvSet = _uvSets.FirstOrDefault(u => string.Equals(u.Path, uvSet, StringComparison.OrdinalIgnoreCase));
        OnPropertyChanged(nameof(SelectedUvSet));
    }

    private static string Available(ConverterRoute route) =>
        route.Available ? $"Available: {route.Name}." : $"Not available: {route.Describe()}. {StudioDaz.SeeList}";

    /// <summary>The chosen route's files, with the routes it builds on (the DAZ files card adds those).</summary>
    protected override IReadOnlyList<string> DazRouteIds => _selectedRoute is null ? [] : [_selectedRoute.Id];

    private void Browse()
    {
        if (_pickFolder?.Invoke(Directory.Exists(_sourceFolder) ? _sourceFolder : null) is { } folder)
            SourceFolder = folder;
    }

    protected override (bool Available, string Text) Route() =>
        _selectedRoute is null ? (false, "Pick a route.") : (_selectedRoute.Available, _selectedRoute.Text);

    protected override Func<List<StudioSourceRow>, List<string>, JobFile?> Plan()
    {
        var route = _selectedRoute;
        var folder = _sourceFolder;
        var needsUvSet = NeedsUvSet;
        var uvSet = _selectedUvSet;
        var scan = Studio.DazScan;
        var resolution = _resolution;
        var name = OutputName;
        var cache = Studio.Paths.CacheFolder;
        // The folder is read (its images assigned to maps) off the UI thread, with the rest of the build.
        return (sources, problems) => Build(route, folder, needsUvSet, uvSet, scan, resolution, name, cache, sources, problems);
    }

    private static JobFile? Build(ConvertRouteItem? route, string sourceFolder, bool needsUvSet, DazUvSet? uvSet, DazLibraryScan? scan,
        int resolution, string name, string cache, List<StudioSourceRow> sources, List<string> problems)
    {
        var table = route is null ? null : RouteRegistry.TilesFor(route.Id);
        if (route is null || table is null)
        {
            problems.Add("Pick the route the skin was made for.");
            return null;
        }
        if (sourceFolder.Length == 0)
        {
            problems.Add("Choose the folder with the skin's images.");
            return null;
        }
        if (!Directory.Exists(sourceFolder))
        {
            problems.Add($"The folder \"{sourceFolder}\" doesn't exist.");
            return null;
        }

        SourceMapAssignment assignment;
        try
        {
            assignment = SourceMapAssigner.AssignFolder(table, sourceFolder);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problems.Add($"The folder couldn't be read: {e.Message}");
            return null;
        }

        // The assignment for the user to check (SPEC 15.6): map by map, in the route's order.
        var assigned = new List<AssignedMap>();
        foreach (var map in assignment.Maps)
        {
            var forMap = assignment.Assigned.Where(a => string.Equals(a.Map, map, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Type).ToList();
            if (forMap.All(a => a.Type != MapType.Diffuse))
                sources.Add(new StudioSourceRow($"{map} diffuse", "No image found", null, IsMissing: true));
            foreach (var a in forMap)
                sources.Add(new StudioSourceRow($"{map} {SkinMaps.Name(a.Type)}", Path.GetFileName(a.File), $"{a.File} ({a.Reason})"));
            assigned.AddRange(forMap);
        }
        foreach (var issue in assignment.Issues)
        {
            if (issue.Blocking)
                problems.Add(issue.Message);
            else
                sources.Add(new StudioSourceRow("Note", issue.Message));
        }
        if (needsUvSet && uvSet is null)
            problems.Add("Pick the character's UV set the skin was painted on.");
        if (!route.Available || scan is null || problems.Count > 0)
            return null;

        var parameters = new JsonObject
        {
            ["route"] = route.Id,
            ["maps"] = string.Join(",", assigned.Select(a => a.Map)),
            ["types"] = string.Join(",", assigned.Select(a => SkinMaps.Name(a.Type))),
            ["daz"] = new JsonArray([.. scan.Roots.Select(r => (JsonNode)JsonValue.Create(r)!)]),
            ["resolution"] = resolution,
            ["name"] = name,
            ["cache"] = cache,
        };
        if (needsUvSet)
            parameters["uvSet"] = uvSet!.Path;
        return new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = assigned.Select(a => a.File).ToList(),
            Parameters = parameters,
        };
    }
}
