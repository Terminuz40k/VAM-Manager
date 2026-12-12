using System.IO;
using System.Text.Json.Nodes;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Convert's "Whole set" mode (T11-13b): every image of a folder or a package, classed by the set
/// classifier (T11-13a) and shown in a review list (<see cref="ConvertSetListViewModel"/>), one row per
/// image with its thumbnail and a class picker. Run converts the set with the set job (a convert job
/// with <c>classes</c>); a class changed in the list goes into <c>classes</c>, the others are classed the
/// same way at run time. Outputs and history are those of any Convert run.
/// </summary>
public sealed partial class ConvertTabViewModel
{
    /// <summary>The id of the map-by-map mode (one skin, images assigned to maps by name).</summary>
    public const string MapByMapMode = "map";

    /// <summary>The id of the whole-set mode (T11-13b).</summary>
    public const string WholeSetMode = "set";

    private Func<string?, string?>? _pickPackage;

    /// <summary>"Map by map" or "Whole set".</summary>
    public IReadOnlyList<StudioChoice> Modes { get; }

    /// <summary>True in "Whole set" mode.</summary>
    public bool IsWholeSet => Modes[1].IsSelected;

    /// <summary>Switches between "Map by map" and "Whole set".</summary>
    public void SelectMode(string id) => Modes.First(m => m.Id == id).IsSelected = true;

    /// <summary>The review list of the set (whole-set mode).</summary>
    public ConvertSetListViewModel SetList { get; }

    /// <summary>The label of the source box: a whole set may be a package too.</summary>
    public string SourceLabel => IsWholeSet ? "Folder or package" : "Skin folder";

    /// <summary>Opens a .var file dialog (the current file or null); null in tests and until the app sets it.</summary>
    public Func<string?, string?>? PickPackage
    {
        get => _pickPackage;
        set
        {
            _pickPackage = value;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public ICommand BrowsePackageCommand { get; }

    private void BrowsePackage()
    {
        if (_pickPackage?.Invoke(File.Exists(_sourceFolder) ? _sourceFolder : null) is { } package)
            SourceFolder = package;
    }

    private void OnModeChanged()
    {
        OnPropertyChanged(nameof(IsWholeSet));
        OnPropertyChanged(nameof(SourceLabel));
        OnPropertyChanged(nameof(OutputName));
        LoadSet();
        Refresh();
    }

    /// <summary>In whole-set mode, the list shows the source for the route (read again only when the source changed).</summary>
    private void LoadSet()
    {
        if (Modes is null || !IsWholeSet)
            return;
        SetList.Load(_sourceFolder, _selectedRoute is null ? null : RouteRegistry.TilesFor(_selectedRoute.Id));
    }

    private void OnSetListChanged()
    {
        OnPropertyChanged(nameof(OutputName));
        Refresh();
    }

    /// <summary>
    /// A whole set's run finished: each row of the list shows its file's result from the set report
    /// (<c>&lt;name&gt;_set_&lt;hash&gt;.txt</c>: converted into which set, or skipped and why).
    /// </summary>
    protected override void RunFinished(JobResult result)
    {
        if (!IsWholeSet)
            return;
        var prefix = OutputName + "_set_";
        var report = result.Files.Select(f => f.Path).FirstOrDefault(p => Path.GetFileName(p).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            && !Path.GetFileName(p).StartsWith(prefix + "review_", StringComparison.OrdinalIgnoreCase)
            && p.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
        if (report is null)
            return;
        try
        {
            SetList.ShowResults(ConvertSetListViewModel.ReportResults(File.ReadAllText(report)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // The report is in the run's files either way; the list just shows no results.
        }
    }

    private Func<List<StudioSourceRow>, List<string>, JobFile?> PlanSet()
    {
        var route = _selectedRoute;
        var set = SetList.Snapshot(out var notReady);
        var needsUvSet = NeedsUvSet;
        var uvSet = _selectedUvSet;
        var scan = Studio.DazScan;
        var resolution = _resolution;
        var cache = Studio.Paths.CacheFolder;
        return (sources, problems) => BuildSet(route, set, notReady, needsUvSet, uvSet, scan, resolution, cache, sources, problems);
    }

    /// <summary>
    /// The set job from the list on screen: the readable images as inputs, the classes the user changed in
    /// <c>classes</c> (the others empty, classed at run time as the list shows them), and Sources rows saying
    /// which output sets the run makes and what is left out.
    /// </summary>
    private static JobFile? BuildSet(ConvertRouteItem? route, ConvertSetSnapshot? set, string? notReady, bool needsUvSet, DazUvSet? uvSet,
        DazLibraryScan? scan, int resolution, string cache, List<StudioSourceRow> sources, List<string> problems)
    {
        var table = route is null ? null : RouteRegistry.TilesFor(route.Id);
        if (route is null || table is null)
        {
            problems.Add("Pick the route the skin was made for.");
            return null;
        }
        if (set is null)
        {
            problems.Add(notReady ?? "Choose the folder or package with the set's images.");
            return null;
        }

        SetPlan plan;
        try
        {
            plan = SetPlan.Build(table, set.Classes, set.Names, ConversionOptions.FigureTiles, set.OutputName,
                SourceFileNames.Of(set.Sources), set.Stats);
        }
        catch (ArgumentException e)
        {
            problems.Add($"{e.Message} Change a class in the list.");
            return null;
        }
        var changed = set.Given.Count(c => c is not null);
        sources.Add(new StudioSourceRow("Set", $"{Images(set.Sources.Count)} classed{(changed > 0 ? $", {changed} by you" : "")}"));
        if (plan.Characters.Count > 0)
            sources.Add(new StudioSourceRow("Characters", $"{string.Join(", ", plan.Characters.Select(c => $"{c.Label} ({set.Names[c.Head]})"))}: each converts with its own head; the maps they share are saved once"));
        if (plan.CharactersNote is { } hint)
            sources.Add(new StudioSourceRow("Note", hint));
        foreach (var part in plan.Parts)
        {
            var what = part.Variant is { } v
                ? $"{set.Classes[v].Label}, diffuse only{(part.HeadNote is { } note ? $", {note}" : "")}"
                : "the base set";
            sources.Add(new StudioSourceRow("Output set", $"{part.Name}: {what}; tiles {string.Join(", ", part.Tiles.Select(t => t.Name))}"));
        }
        foreach (var eye in plan.Eyes)
            sources.Add(new StudioSourceRow("Output set", $"{eye.Name}: the eye map {set.Names[eye.Input]}, in VaM's eye layout{(eye.HeadNote is { } note ? $", {note}" : "")}"));
        for (var i = 0; i < set.Sources.Count; i++)
        {
            // A skipped image says why it was classed so (the list's reason); another says why the plan leaves it out.
            if (plan.Skipped[i] is { } why)
                sources.Add(new StudioSourceRow("Left out", $"{set.Names[i]}: {(set.Classes[i].Kind == SetKind.Skip ? set.Reasons[i] : why)}", set.Sources[i]));
        }
        foreach (var (name, why) in set.Unreadable)
            sources.Add(new StudioSourceRow("Left out", $"{name}: can't be read ({why})", IsMissing: true));
        if (plan.Count == 0)
            problems.Add("Nothing in the set converts: no plain map, make-up face, lip map or eye map. Change the classes in the list.");
        if (needsUvSet && uvSet is null)
            problems.Add("Pick the character's UV set the skin was painted on.");
        if (!route.Available || scan is null || problems.Count > 0)
            return null;

        var parameters = new JsonObject
        {
            ["route"] = table.RouteId,
            ["classes"] = string.Join(",", set.Given.Select(c => c?.ToString() ?? "")),
            ["daz"] = new JsonArray([.. scan.Roots.Select(r => (JsonNode)JsonValue.Create(r)!)]),
            ["resolution"] = resolution,
            ["name"] = set.OutputName,
            ["cache"] = cache,
            ["names"] = ConvertJob.NamesSource,
            ["shareMaps"] = true,
            ["classRules"] = SetClassifier.LatestRules,
        };
        if (needsUvSet)
            parameters["uvSet"] = uvSet!.Path;
        return new JobFile
        {
            Type = ConvertJob.TypeName,
            Inputs = [.. set.Sources],
            Parameters = parameters,
        };
    }

    private static string Images(int count) => count == 1 ? "1 image" : $"{count} images";
}
