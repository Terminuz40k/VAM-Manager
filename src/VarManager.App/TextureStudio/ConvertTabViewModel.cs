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
/// <see cref="SourceMapAssigner"/>), shown for the user to check before anything runs. Where several
/// images fit one map and type (two make-up variants of the face), the source row is a picker (T11-10):
/// one of the files, or "Convert all", which converts once per file into output sets of their own.
/// Reading a DAZ material preset comes later (T11-5 has it in vmtex). "Whole set" (T11-13b,
/// ConvertTabViewModel.Set.cs) converts every image of a folder or package as a set job instead.
/// </summary>
public sealed partial class ConvertTabViewModel : StudioTabViewModel
{
    public static readonly IReadOnlyList<int> Resolutions = [2048, 4096, 8192];

    private readonly Func<string?, string?>? _pickFolder;
    private string _sourceFolder = "";
    private IReadOnlyList<ConvertRouteItem> _routes = [];
    private ConvertRouteItem? _selectedRoute;
    private IReadOnlyList<DazUvSet> _uvSets = [];
    private DazUvSet? _selectedUvSet;
    private int _resolution = 4096;

    /// <summary>
    /// The user's picks where several files fit (T11-10): <see cref="ChoiceKey"/> → a file's full path, or
    /// <see cref="ConvertVariants.All"/>. Kept while the app runs, so the same folder (the same
    /// candidate files) shows the last choice again; a different set of candidates asks again.
    /// </summary>
    private readonly Dictionary<string, string> _choices = new(StringComparer.OrdinalIgnoreCase);

    public ConvertTabViewModel(TextureStudioSectionViewModel studio, Func<string?, string?>? pickFolder)
        : base(studio, "convert", "Convert")
    {
        _pickFolder = pickFolder;
        BrowseCommand = new RelayCommand(Browse, () => _pickFolder is not null);
        BrowsePackageCommand = new RelayCommand(BrowsePackage, () => PickPackage is not null);
        SetList = new ConvertSetListViewModel(studio.Work, OnSetListChanged);
        Modes = StudioChoice.Group(OnModeChanged,
            new StudioChoice(MapByMapMode, "Map by map", "One skin: the images are assigned to the route's maps by their names."),
            new StudioChoice(WholeSetMode, "Whole set", "Every image of a folder or package, each with its class (plain map, make-up, lips, eyes, bump, ...) to check before converting."));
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
                LoadSet();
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
                LoadSet();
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

    /// <summary>
    /// The output name stem: the folder's name when it makes a file name, else "converted". A whole set
    /// (T11-13b) is named like <c>vmtex convert-set</c>: the words its plain maps' names share, else the
    /// folder's or package's name.
    /// </summary>
    public string OutputName
    {
        get
        {
            if (IsWholeSet && SetList.Snapshot(out _) is { } set)
                return set.OutputName;
            var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(_sourceFolder));
            return name.Length is > 0 and <= 40 && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not ("." or "..")
                ? name
                : "converted";
        }
    }

    public override string ReviewSheetText =>
        "A run writes the review sheet (<name>_review): each converted tile with its UV islands, and a relit sheet of the normal map.";

    /// <summary>A whole set shows its set review sheet (every file with its class and result) first (T11-13b).</summary>
    protected override IReadOnlyList<string> ReviewSheetPatterns => IsWholeSet ? ["*_set_review_*.png", "*_review_*.png"] : ["*_review_*.png"];

    /// <summary>Convert reads a folder of DAZ skin files, not the look's maps.</summary>
    protected override bool UsesLook => false;

    /// <summary>T11-8d: a converted torso gets its genitals tile.</summary>
    protected override bool HasGenitalsStep => true;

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
    internal void OnDazScanChanged()
    {
        LoadRoutes();
        LoadSet();
    }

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
        if (IsWholeSet)
            return PlanSet();
        var route = _selectedRoute;
        var folder = _sourceFolder;
        var needsUvSet = NeedsUvSet;
        var uvSet = _selectedUvSet;
        var scan = Studio.DazScan;
        var resolution = _resolution;
        var name = OutputName;
        var cache = Studio.Paths.CacheFolder;
        var choices = new Dictionary<string, string>(_choices, StringComparer.OrdinalIgnoreCase);
        // The folder is read (its images assigned to maps) off the UI thread, with the rest of the build.
        return (sources, problems) => Build(route, folder, needsUvSet, uvSet, scan, resolution, name, cache, choices, Choose, sources, problems);
    }

    /// <summary>The key of a choice: the map, the type and the candidate files, so other files ask again.</summary>
    internal static string ChoiceKey(string map, MapType type, IEnumerable<string> candidates) =>
        $"{map}:{SkinMaps.Name(type)}|" + string.Join("|", candidates.Order(StringComparer.OrdinalIgnoreCase));

    /// <summary>Keeps a pick (a file, or <see cref="ConvertVariants.All"/>) and builds the job again.</summary>
    private void Choose(string key, string value)
    {
        _choices[key] = value;
        Refresh();
    }

    /// <summary>A slot several files fit: the assigner's issue, the files, the choice's key and the choice (null: none yet).</summary>
    private sealed record PickSlot(string Map, MapType Type, IReadOnlyList<string> Files, string Key, string? Choice);

    private static JobFile? Build(ConvertRouteItem? route, string sourceFolder, bool needsUvSet, DazUvSet? uvSet, DazLibraryScan? scan,
        int resolution, string name, string cache, IReadOnlyDictionary<string, string> choices, Action<string, string> choose,
        List<StudioSourceRow> sources, List<string> problems)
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
        var picks = new List<PickSlot>();
        try
        {
            assignment = SourceMapAssigner.AssignFolder(table, sourceFolder);
            // T11-10: where several files fit, the user's pick goes in as an override; "convert all" stays
            // ambiguous here and becomes the job's variants below.
            var overrides = new List<SourceMapOverride>();
            foreach (var issue in assignment.Issues.Where(i => i.Kind == AssignmentIssueKind.Ambiguous && i.Map is not null && i.Type is not null))
            {
                var files = issue.Candidates.Where(File.Exists).ToList();
                if (files.Count == 0)
                    continue;
                var key = ChoiceKey(issue.Map!, issue.Type!.Value, files);
                var choice = choices.GetValueOrDefault(key);
                if (choice == ConvertVariants.All && files.Count >= 2)
                    picks.Add(new PickSlot(issue.Map!, issue.Type.Value, files, key, choice));
                else if (choice is not null && files.Contains(choice, StringComparer.OrdinalIgnoreCase))
                {
                    picks.Add(new PickSlot(issue.Map!, issue.Type.Value, files, key, choice));
                    overrides.Add(new SourceMapOverride(issue.Map!, issue.Type.Value, choice));
                }
                else
                {
                    picks.Add(new PickSlot(issue.Map!, issue.Type.Value, files, key, null));
                }
            }
            if (overrides.Count > 0)
                assignment = SourceMapAssigner.AssignFolder(table, sourceFolder, new SourceMapOptions { Overrides = overrides });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problems.Add($"The folder couldn't be read: {e.Message}");
            return null;
        }

        // The assignment for the user to check (SPEC 15.6): map by map, in the route's order; a picker
        // where several files fit (T11-10).
        var assigned = new List<AssignedMap>();
        foreach (var map in assignment.Maps)
        {
            var forMap = assignment.Assigned.Where(a => string.Equals(a.Map, map, StringComparison.OrdinalIgnoreCase)).OrderBy(a => a.Type).ToList();
            foreach (var type in Enum.GetValues<MapType>())
            {
                var pick = picks.FirstOrDefault(p => p.Type == type && string.Equals(p.Map, map, StringComparison.OrdinalIgnoreCase));
                var a = forMap.FirstOrDefault(m => m.Type == type);
                if (pick is not null)
                    sources.Add(PickerRow(pick, a, choose));
                else if (a is not null)
                    sources.Add(new StudioSourceRow($"{map} {SkinMaps.Name(a.Type)}", Path.GetFileName(a.File), $"{a.File} ({a.Reason})"));
                else if (type == MapType.Diffuse)
                    sources.Add(new StudioSourceRow($"{map} diffuse", "No image: not converted"));
            }
            assigned.AddRange(forMap);
        }
        if (LeftOutNote(table, assignment) is { } leftOutNote)
            sources.Add(new StudioSourceRow("Left out", leftOutNote));
        var convertAll = picks.Where(p => p.Choice == ConvertVariants.All).ToList();
        foreach (var issue in assignment.Issues)
        {
            var pick = issue.Kind == AssignmentIssueKind.Ambiguous
                ? picks.FirstOrDefault(p => p.Type == issue.Type && string.Equals(p.Map, issue.Map, StringComparison.OrdinalIgnoreCase))
                : null;
            if (pick?.Choice == ConvertVariants.All)
                continue;
            if (pick is not null)
                problems.Add(pick.Files.Count > 1
                    ? $"{pick.Files.Count} files could be the {SkinMaps.Name(pick.Type)} {pick.Map} map: choose one in Sources, or Convert all."
                    : $"Confirm the {SkinMaps.Name(pick.Type)} {pick.Map} map in Sources: {issue.Message}");
            else if (issue.Blocking)
                problems.Add(issue.Message);
            else
                sources.Add(new StudioSourceRow("Note", issue.Message));
        }
        // T11-10: a skin with only some maps (a face only) converts the tiles those maps cover.
        var withDiffuse = assignment.Maps.Where(m => assigned.Any(a => a.Type == MapType.Diffuse && string.Equals(a.Map, m, StringComparison.OrdinalIgnoreCase))
            || picks.Any(p => p.Type == MapType.Diffuse && p.Choice is not null && string.Equals(p.Map, m, StringComparison.OrdinalIgnoreCase))).ToList();
        if (withDiffuse.Count > 0 && withDiffuse.Count < assignment.Maps.Count)
        {
            var (converted, leftOut) = SkinConverter.TilesFor(table, withDiffuse, ConversionOptions.FigureTiles);
            if (converted.Count == 0)
                problems.Add($"No tile can be converted from these images: {string.Join("; ", leftOut)}.");
            else
                sources.Add(new StudioSourceRow("Tiles", $"Converts {string.Join(", ", converted.Select(t => t.Name))}; not "
                    + string.Join(", ", leftOut.Select(t => $"{t.Tile} (no {string.Join(", ", t.MissingMaps)} image)"))));
        }
        // Specular, gloss and roughness need an image for every converted map (the job refuses a partial
        // one): a type some converted map lacks, picked, assigned or "convert all", is left out with a
        // note, as vmtex convert does, so Run never fails on it.
        foreach (var scalar in Enum.GetValues<MapType>().Where(SkinMaps.IsScalar))
        {
            bool Has(string m) => assigned.Any(a => a.Type == scalar && string.Equals(a.Map, m, StringComparison.OrdinalIgnoreCase))
                || convertAll.Any(p => p.Type == scalar && string.Equals(p.Map, m, StringComparison.OrdinalIgnoreCase));
            var lacking = withDiffuse.Where(m => !Has(m)).ToList();
            if (lacking.Count == 0 || lacking.Count == withDiffuse.Count)
                continue;
            assigned.RemoveAll(a => a.Type == scalar);
            convertAll.RemoveAll(p => p.Type == scalar);
            sources.Add(new StudioSourceRow("Note", $"No {SkinMaps.Name(scalar)} image for {string.Join(", ", lacking)}, so the {SkinMaps.Name(scalar)} maps are not converted."));
        }
        var plan = ConvertVariants.Plan(convertAll.Select(p => new VariantSlot(p.Map, p.Type, p.Files)).ToList());
        if (plan.Problem is { } tooMany)
            problems.Add(tooMany);
        else if (plan.Variants.Count > 0)
            sources.Add(new StudioSourceRow("Output sets", plan.Describe(name) + " Maps the sets have in common are converted and saved once."));
        if (needsUvSet && uvSet is null)
            problems.Add("Pick the character's UV set the skin was painted on.");
        if (!route.Available || scan is null || problems.Count > 0)
            return null;

        var inputs = assigned.Select(a => (a.Map, a.Type, a.File)).ToList();
        var variants = ConvertVariants.AddTo(inputs, plan);
        var parameters = new JsonObject
        {
            ["route"] = route.Id,
            ["maps"] = string.Join(",", inputs.Select(a => a.Map)),
            ["types"] = string.Join(",", inputs.Select(a => SkinMaps.Name(a.Type))),
            ["daz"] = new JsonArray([.. scan.Roots.Select(r => (JsonNode)JsonValue.Create(r)!)]),
            ["resolution"] = resolution,
            ["name"] = name,
            ["cache"] = cache,
            ["names"] = ConvertJob.NamesSource,
            ["shareMaps"] = true,
        };
        if (needsUvSet)
            parameters["uvSet"] = uvSet!.Path;
        if (variants is not null)
            parameters["variants"] = variants;
        return new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = inputs.Select(a => a.File).ToList(),
            Parameters = parameters,
        };
    }

    /// <summary>
    /// The make-up, lip and eye files of the folder this mode doesn't convert, in one line that points to the
    /// mode that does (T11-10); null when there are none. Told by name only, as the set classifier names them.
    /// </summary>
    private static string? LeftOutNote(TileTable table, SourceMapAssignment assignment)
    {
        var kinds = SetClassifier.Classify(table, assignment.Unused.Select(u => new SetImage(u.File, Path.GetFileNameWithoutExtension(u.File), null)).ToList())
            .GroupBy(c => c.Class.Kind).ToDictionary(g => g.Key, g => g.Count());
        var parts = new[] { (SetKind.Makeup, "make-up"), (SetKind.Lips, "lip"), (SetKind.Eyes, "eye") }
            .Where(k => kinds.ContainsKey(k.Item1)).Select(k => (Count: kinds[k.Item1], Name: k.Item2)).ToList();
        if (parts.Count == 0)
            return null;
        var list = string.Join(", ", parts.Select(p => $"{p.Count} {p.Name}"));
        if (parts.Count > 1)
            list = list[..list.LastIndexOf(", ", StringComparison.Ordinal)] + " and " + list[(list.LastIndexOf(", ", StringComparison.Ordinal) + 2)..];
        var total = parts.Sum(p => p.Count);
        return $"{list} {(total == 1 ? "file isn't" : "files aren't")} converted here. To convert {(total == 1 ? "it" : "them")} too, choose Whole set at the top.";
    }

    /// <summary>
    /// The row of a slot several files fit: a picker of the files (thumbnails) and, for two or more,
    /// "Convert all"; the last choice for the same files is shown chosen.
    /// </summary>
    private static StudioSourceRow PickerRow(PickSlot pick, AssignedMap? assigned, Action<string, string> choose)
    {
        var items = pick.Files.Select(f => new StudioPickerItem(f, Path.GetFileName(f), f, f)).ToList();
        if (pick.Files.Count >= 2)
            items.Add(new StudioPickerItem(ConvertVariants.All, $"Convert all ({pick.Files.Count})",
                "Convert once per file: each makes its own skin. Maps they have in common are saved once.", null));
        var selected = pick.Choice is null ? null : items.FirstOrDefault(i => string.Equals(i.Value, pick.Choice, StringComparison.OrdinalIgnoreCase));
        var picker = new StudioSourcePicker(items, selected, item => choose(pick.Key, item.Value));
        var role = $"{pick.Map} {SkinMaps.Name(pick.Type)}";
        return selected switch
        {
            null => new StudioSourceRow(role, $"Choose: {pick.Files.Count} files fit", null, IsMissing: true, Picker: picker),
            { File: null } => new StudioSourceRow(role, selected.Label, null, Picker: picker),
            _ => new StudioSourceRow(role, selected.Label, assigned is null ? selected.Value : $"{assigned.File} ({assigned.Reason})", Picker: picker),
        };
    }
}
