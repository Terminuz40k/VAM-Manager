using System.IO;
using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Nodes;
using VarManager.App.Mvvm;
using VarManager.Core.TextureSets;
using VarManager.Textures.Genitals;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio;

/// <summary>
/// The genitals step (T11-8d) of the tabs that make a torso: Convert, Body swap and Cleanup on the
/// torso. After the tab's run, Run builds the genitals tile from the torso the run made
/// (<see cref="GenitalsTorsos"/>) as a <c>genitals-tile</c> job of its own, in its own folder and history
/// entry; Re-run does the same. Whether the newest torso has its tile is read from the history.
/// </summary>
public abstract partial class StudioTabViewModel
{
    private StudioGenitalsStepViewModel? _genitals;

    /// <summary>True on the tabs whose runs make a torso (Convert, Body swap, Cleanup).</summary>
    protected virtual bool HasGenitalsStep => false;

    /// <summary>The genitals step card, or null on a tab without one (Brows) or when the app gave no genitals host (tests).</summary>
    public StudioGenitalsStepViewModel? Genitals =>
        HasGenitalsStep && Studio.GenitalDonors is { } list ? _genitals ??= new StudioGenitalsStepViewModel(this, list) : null;

    /// <summary>Why the step doesn't apply to the tab's job now (Cleanup on the face or limbs), or null.</summary>
    protected internal virtual string? GenitalsNotApplicable => null;

    /// <summary>What a donor choice is stored for (user.json): the look, or Convert's skin folder.</summary>
    internal (string Key, string Label)? GenitalsSubject() => HistorySubject();

    /// <summary>Updates the step card (after a refresh, a run or a history load).</summary>
    private void UpdateGenitals()
    {
        if (Genitals is not { } step)
            return;
        step.List.EnsureLoaded();
        step.Update();
    }

    /// <summary>
    /// The newest run of the tab for the subject on screen that made a torso, with its torso sets, or
    /// null. A run whose torso diffuse is gone (outputs deleted) doesn't count.
    /// </summary>
    private (StudioRun Run, IReadOnlyList<IReadOnlyDictionary<string, string>> Torsos)? NewestTorsoRun()
    {
        foreach (var item in History)
        {
            var run = item.Run;
            if (run.Result != StudioRunResults.Done || string.Equals(run.JobType, GenitalsTileJob.TypeName, StringComparison.OrdinalIgnoreCase))
                continue;
            JobFile job;
            try
            {
                job = JobFile.Parse(run.Job);
            }
            catch (Exception e) when (e is JsonException or JobException or NotSupportedException or InvalidOperationException)
            {
                continue;
            }
            var torsos = GenitalsTorsos.Of(job, run.OutputFolder, run.Outputs);
            if (torsos.Count > 0 && torsos.All(t => IsThere(t[TextureSlots.Diffuse])))
                return (run, torsos);
        }
        return null;
    }

    /// <summary>A plain file that exists, or a package entry (its .var is checked by the job).</summary>
    private static bool IsThere(string input) =>
        input.Contains(".var:/", StringComparison.OrdinalIgnoreCase) || File.Exists(input);

    /// <summary>
    /// What the step card says now: whether the newest torso has a genitals tile with <paramref name="donor"/>
    /// (read from the history, so it holds after a restart), whether it needs building, and the newest
    /// matching tile's review sheet.
    /// </summary>
    /// <returns>Also the genitals tile runs built from the newest torso with that donor, for Send to Skin Builder (T13-2).</returns>
    internal (string Status, bool NeedsBuild, string? Sheet, IReadOnlyList<StudioRun> Built) GenitalsState(GenitalDonor? donor)
    {
        if (Genitals is not { } step || step.Problem is not null)
            return ("", false, null, []);
        var newest = NewestTorsoRun();
        if (newest is null)
        {
            return (step.IsOn
                ? "Run builds the genitals tile from the torso this tool makes, and builds it again each time the torso is made again."
                : "Off: VaM blends its own genitals from the torso. Switch it on to build a genitals tile with your donor.", false, null, []);
        }
        if (donor is null)
            return ("", false, null, []);
        string? sheet = null;
        var tiles = new List<StudioRun>();
        var missing = 0;
        bool otherDonor = false, otherColour = false;
        var colour = TryParse(newest.Value.Run.Job) is { } swap ? GenitalsTorsos.ColourOf(swap, Studio.Runs.History.Runs) : null;
        foreach (var torso in newest.Value.Torsos)
        {
            var built = History.Select(h => h.Run)
                .Where(r => r.Result == StudioRunResults.Done && string.Equals(r.JobType, GenitalsTileJob.TypeName, StringComparison.OrdinalIgnoreCase))
                .Select(r => (Run: r, Job: TryParse(r.Job)))
                .Where(r => r.Job is { } j && SameTorso(TorsoOfTile(j), torso))
                .ToList();
            var withDonor = built.Where(r => GenitalDonorKeys.Same(r.Job!.Parameters["donor"]?.GetValue<string>(), donor.Key)).ToList();
            // T5-6: the tile has the colour of nipples and genitals its torso was made with.
            var match = withDonor.FirstOrDefault(r => GenitalsTorsos.TileColour(r.Job!) == GenitalDonorListViewModel.TileColour(colour));
            if (match.Run is null)
            {
                missing++;
                otherDonor |= built.Count > 0 && withDonor.Count == 0;
                otherColour |= withDonor.Count > 0;
                continue;
            }
            tiles.Add(match.Run);
            sheet ??= match.Run.Outputs.FirstOrDefault(o => FileSystemName.MatchesSimpleExpression("*_review_*.png", Path.GetFileName(o)) && File.Exists(o));
        }
        var when = newest.Value.Run.Finished.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        if (missing == 0)
            return ($"Built from the newest torso (the run of {when}) with {donor.Name}.", false, sheet, tiles);
        return (otherDonor
            ? $"The newest torso (the run of {when}) has a genitals tile with another donor; build it with {donor.Name}."
            : otherColour
            ? $"The newest torso (the run of {when}) has a genitals tile in another colour than the torso's; build it again."
            : $"The newest torso (the run of {when}) has no genitals tile yet.", true, null, tiles);
    }

    private static JobFile? TryParse(string text)
    {
        try
        {
            return JobFile.Parse(text);
        }
        catch (Exception e) when (e is JsonException or JobException or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// The torso maps a genitals-tile job was built from (its <c>maps</c>, inputs 1..n after the template),
    /// or null when the job can't say. Every map counts: a torso made again with the same diffuse but
    /// another normal (a clean of more maps, another neck seam) needs a new tile too.
    /// </summary>
    private static Dictionary<string, string>? TorsoOfTile(JobFile job)
    {
        var maps = (job.Parameters["maps"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : TextureSlots.Diffuse)
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (maps.Length == 0 || job.Inputs.Count < 1 + maps.Length)
            return null;
        var torso = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var k = 0; k < maps.Length; k++)
            torso[maps[k]] = job.Inputs[1 + k];
        return torso;
    }

    /// <summary>True when the tile's torso maps are exactly the run's torso maps (same types, same files).</summary>
    private static bool SameTorso(Dictionary<string, string>? tile, IReadOnlyDictionary<string, string> torso) =>
        tile is not null && tile.Count == torso.Count
        && torso.All(m => tile.TryGetValue(m.Key, out var path) && SamePath(path, m.Value));

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Replace('\\', '/'), b.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Builds the genitals tile for the newest torso of the look on screen (Build now on the card).</summary>
    public Task BuildGenitalsNowAsync() => Active(BuildGenitalsNowCore);

    private async Task BuildGenitalsNowCore()
    {
        if (Studio.Runs.IsBusy || NewestTorsoRun() is not { } newest)
            return;
        JobFile job;
        try
        {
            job = JobFile.Parse(newest.Run.Job);
        }
        catch (Exception e) when (e is JsonException or JobException or NotSupportedException or InvalidOperationException)
        {
            return;
        }
        RunFailed = false;
        OnPropertyChanged(nameof(RunFailed));
        RunOutputs.Clear();
        OnPropertyChanged(nameof(HasRunOutputs));
        RunStatus = null;
        await RunGenitalsAsync(job, newest.Run.OutputFolder, newest.Run.Outputs, HistorySubject(), force: true);
    }

    /// <summary>
    /// After a run that made a torso: builds the genitals tile of each torso set with the donor for the
    /// look, when the step is on (or <paramref name="force"/>), one job at a time. A step that can't run
    /// (no template, no donor) says why in the status and leaves the run's own results as they are.
    /// </summary>
    private async Task RunGenitalsAsync(JobFile ran, string outputFolder, IReadOnlyList<string> files, (string Key, string Label)? subject, bool force = false)
    {
        if (Genitals is not { } step || (!step.IsOn && !force) || GenitalsNotApplicable is not null)
            return;
        var torsos = GenitalsTorsos.Of(ran, outputFolder, files);
        if (torsos.Count == 0)
            return;
        step.List.EnsureLoaded();
        await step.List.Pending;
        var prefix = (RunStatus ?? "").TrimEnd('.');
        var notBuilt = prefix.Length == 0 ? "Genitals tile not built" : $"{prefix}; genitals tile not built";
        if (step.List.Problem is { } problem)
        {
            RunStatus = $"{notBuilt}: {problem}";
            step.Update();
            return;
        }
        if (step.Donor(out var note) is not { } donor)
        {
            RunStatus = $"{notBuilt}: {note ?? "no donor can be used."}";
            step.Update();
            return;
        }
        // The colour the torso was made with, not the one on screen: this may be a re-run or an older run (T5-6).
        var colour = GenitalsTorsos.ColourOf(ran, Studio.Runs.History.Runs);
        foreach (var torso in torsos)
        {
            if (step.List.CreateJob(torso, donor, colour) is not { } job)
                break;
            job.Output = Path.Combine(Studio.Paths.StudioFolder, Key, JobHash(job));
            if (!await RunJobAsync(job, subject, followUp: true, text: (prefix, "genitals tile"), sideJob: true))
                break;
        }
        step.Update();
        RelayCommand.RaiseCanExecuteChanged();
    }
}
