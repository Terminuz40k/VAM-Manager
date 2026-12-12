using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.SkinBuilder;
using VarManager.Core.TextureSets;
using VarManager.Textures.Cleanup;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>
/// T13-2: Send to Skin Builder. The maps of the tab's last run (its own job, the follow-up and the
/// genitals tile) go to the Skin Builder's tray as one group, as references to the files in the
/// staging folder; a history entry sends its run the same way, and the genitals card sends its tile.
/// Nothing is copied, moved or put into VaM.
/// </summary>
public abstract partial class StudioTabViewModel
{
    private RelayCommand? _sendCommand;
    private string? _sendNotice;

    /// <summary>Sends the last run's maps to the Skin Builder tray.</summary>
    public ICommand SendToSkinBuilderCommand => _sendCommand ??= new RelayCommand(SendToSkinBuilder, () => CanSendToSkinBuilder);

    /// <summary>The last run wrote at least one map (not only review sheets, masks or reports), and no job runs here.</summary>
    public bool CanSendToSkinBuilder => !_isRunning && RunOutputs.Any(o => SkinTrayGather.IsMap(o.Path) || ConvertRecord.IsRecord(o.Path));

    /// <summary>What the last send did ("Sent 7 maps to the Skin Builder tray: Convert · hana."), or null.</summary>
    public string? SendNotice
    {
        get => _sendNotice;
        private set
        {
            if (SetProperty(ref _sendNotice, value))
                OnPropertyChanged(nameof(HasSendNotice));
        }
    }

    public bool HasSendNotice => _sendNotice is not null;

    /// <summary>The tray tool this tab sends as: its key (convert, body-swap, cleanup, brows).</summary>
    protected virtual string SkinTrayTool => Key;

    /// <summary>Sends the last run's maps (<see cref="RunOutputs"/>) as one group.</summary>
    public void SendToSkinBuilder()
    {
        if (!CanSendToSkinBuilder)
            return;
        var outputs = RunOutputs.Select(o => o.Path).ToList();
        var folder = _runFolder ?? Path.GetDirectoryName(outputs[0]) ?? "";
        var gathered = SkinTrayGather.FromRun(SkinTrayTool, SourceLabel(HistorySubject()?.Label, folder), folder, outputs,
            SkinTrayHints(_lastResult?.Job.ToJson()), _lastResult?.Job.ToJson());
        SendNotice = Studio.SkinBuilder.Send(gathered, character: LookCharacter()).Message;
    }

    /// <summary>
    /// U3-2: what the last run made, for the results view: the maps by skin, then the other files. Takes the tab's state now (on the UI thread)
    /// and returns the part that reads the disk, which runs off it.
    /// </summary>
    internal Func<IReadOnlyList<StudioResultFile>> ResultFiles()
    {
        var outputs = RunOutputs.Select(o => o.Path).ToList();
        if (outputs.Count == 0)
            return () => [];
        var folder = _runFolder ?? Path.GetDirectoryName(outputs[0]) ?? "";
        var jobText = _lastResult?.Job.ToJson();
        var skin = SourceLabel(HistorySubject()?.Label, folder);
        var hints = SkinTrayHints(jobText);
        var skinOf = ResultSkinOf();
        return () => StudioResultFile.FromRun(SkinTrayTool, skin, folder, outputs, hints, jobText, skinOf);
    }

    /// <summary>Which skin a map belongs to when a run makes several (Convert's whole set); null puts every map under the look's name.</summary>
    protected virtual Func<string, string?>? ResultSkinOf() => null;

    /// <summary>Sends a history entry's run (<see cref="StudioHistoryItem.SendCommand"/>).</summary>
    internal void SendRun(StudioRun run)
    {
        var tool = string.Equals(run.JobType, GenitalsTileJob.TypeName, StringComparison.OrdinalIgnoreCase) ? SkinTrayTools.Genitals
            : run.Tab.Length > 0 ? run.Tab : SkinTrayGather.ToolOf(run.JobType);
        var gathered = SkinTrayGather.FromRun(tool, SourceLabel(run.SubjectLabel, run.OutputFolder), run.OutputFolder, run.Outputs, SkinTrayHints(run.Job), run.Job);
        SendNotice = Studio.SkinBuilder.Send(gathered, run.Id, RunCharacter(run)).Message;
    }

    /// <summary>Sends the genitals tiles of the newest torso (the genitals card), as one group.</summary>
    internal void SendGenitals(IReadOnlyList<StudioRun> runs)
    {
        if (runs.Count == 0)
            return;
        var outputs = runs.SelectMany(r => r.Outputs).ToList();
        var folder = runs.Select(r => r.OutputFolder).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 1 ? runs[0].OutputFolder : "";
        var gathered = SkinTrayGather.FromRun(SkinTrayTools.Genitals, SourceLabel(runs[0].SubjectLabel, runs[0].OutputFolder), folder, outputs);
        var message = Studio.SkinBuilder.Send(gathered, runs.Count == 1 ? runs[0].Id : "", RunCharacter(runs[0])).Message;
        SendNotice = message;
        Genitals?.ShowSendNotice(message);
    }

    /// <summary>
    /// The maps the run read, by file stem, zone and map type: an output named after its input
    /// ("Hana_TorsoD_clean") is that input's kind of map, whatever words the input's name has. A clean job
    /// says itself which part and maps it read; the maps on screen add the rest.
    /// </summary>
    private IReadOnlyList<SkinTrayHint> SkinTrayHints(string? jobText) =>
        [.. CleanHints(jobText), .. SetMaps().Select(m => new SkinTrayHint(SkinTrayGather.Stem(m.Input), m.Zone, m.Map))];

    /// <summary>A clean job's images by its tile and roles: the tab may show another part, or another look, by now.</summary>
    private static IEnumerable<SkinTrayHint> CleanHints(string? jobText)
    {
        if (string.IsNullOrEmpty(jobText))
            return [];
        try
        {
            var job = JobFile.Parse(jobText);
            if (!string.Equals(job.Type, CleanJob.TypeName, StringComparison.OrdinalIgnoreCase)
                || job.Parameters["tile"]?.GetValue<string>() is not { Length: > 0 } tile || job.Parameters["roles"]?.GetValue<string>() is not { } roles)
                return [];
            // The roles name the last inputs; the layout's files come before them.
            var names = roles.Split(',', StringSplitOptions.TrimEntries);
            var images = job.Inputs.Skip(job.Inputs.Count - names.Length);
            return names.Zip(images).Where(p => p.First is TextureSlots.Diffuse or TextureSlots.Normal or TextureSlots.Specular or TextureSlots.Gloss)
                .Select(p => new SkinTrayHint(SkinTrayGather.Stem(p.Second), tile.ToLowerInvariant(), p.First)).ToList();
        }
        catch (Exception e) when (e is JobException or System.Text.Json.JsonException or InvalidOperationException or FormatException)
        {
            return [];
        }
    }

    /// <summary>A short source label: the look's (or skin's) name, else the output folder's name. Never a long path.</summary>
    private static string SourceLabel(string? label, string folder) =>
        !string.IsNullOrWhiteSpace(label) ? label : Path.GetFileName(Path.TrimEndingDirectorySeparator(folder));

    /// <summary>
    /// The VaM character of the look on screen, which tells the Skin Builder the maps' UV set (T13-3). Empty
    /// when it can't be relied on: none named, a Convert run, loose map files, or a body from another character.
    /// </summary>
    private string LookCharacter()
    {
        if (this == Studio.Convert || Studio.LookMaps.HasLoose)
            return "";
        var look = Studio.Look?.Character ?? "";
        if (this != Studio.BodySwap)
            return look;
        return !Studio.BodyMaps.HasLoose && string.Equals(Studio.BodySet?.Character, look, StringComparison.OrdinalIgnoreCase) ? look : "";
    }

    /// <summary>As <see cref="LookCharacter"/> for an earlier run: its look's character, when the library still has the look. A body swap doesn't say which body it used.</summary>
    private string RunCharacter(StudioRun run) =>
        run.Tab is SkinTrayTools.Convert or SkinTrayTools.BodySwap ? ""
            : Studio.Sets.FirstOrDefault(s => string.Equals(s.Key, run.Subject, StringComparison.OrdinalIgnoreCase))?.Character ?? "";

    private void ClearSendNotice() => SendNotice = null;
}
