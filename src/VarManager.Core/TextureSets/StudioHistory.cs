using VarManager.Core.Data;

namespace VarManager.Core.TextureSets;

/// <summary>What became of one Texture Studio run (T9-4). Strings, not an enum, so a newer value reads in an older app.</summary>
public static class StudioRunResults
{
    public const string Done = "done";
    public const string Cancelled = "cancelled";
    public const string Failed = "failed";
}

/// <summary>One run of a Texture Studio job (T9-4): the job as run, when, how it ended and what it wrote.</summary>
public sealed class StudioRun
{
    /// <summary>A unique id for the run.</summary>
    public string Id { get; set; } = "";

    /// <summary>The tab that ran it: "body-swap", "cleanup", "brows", "convert".</summary>
    public string Tab { get; set; } = "";

    /// <summary>
    /// What the run belongs to: the look's texture set key (version-independent, <see cref="TextureSetKey"/>),
    /// or <c>folder:&lt;full path&gt;</c> for a Convert source folder.
    /// </summary>
    public string Subject { get; set; } = "";

    /// <summary>What the list shows for the subject: the look's name, or the folder's.</summary>
    public string SubjectLabel { get; set; } = "";

    /// <summary>The job file's text exactly as it ran; a re-run parses it again.</summary>
    public string Job { get; set; } = "";

    /// <summary>The job's type ("tone-match"), for the list.</summary>
    public string JobType { get; set; } = "";

    public DateTimeOffset Started { get; set; }

    public DateTimeOffset Finished { get; set; }

    /// <summary><see cref="StudioRunResults"/>: done, cancelled or failed.</summary>
    public string Result { get; set; } = "";

    /// <summary>Why it failed, or null.</summary>
    public string? Message { get; set; }

    /// <summary>The job's output folder.</summary>
    public string OutputFolder { get; set; } = "";

    /// <summary>The files a finished run wrote or found identical, full paths; empty for a run that didn't finish.</summary>
    public List<string> Outputs { get; set; } = [];
}

/// <summary>The history file: every run, oldest first.</summary>
public sealed class StudioHistoryFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<StudioRun> Runs { get; set; } = [];
}

/// <summary>
/// The Texture Studio's job history (T9-4): <c>VarManagerData\studiohistory.json</c>. Plain file with a
/// schema version, saved by temp file and atomic replace with a .bak (<see cref="DataFile"/>). A
/// corrupt file never stops the app: the .bak is used, or the history starts empty, and the bad file is
/// kept aside. Not precious: the outputs can be generated again from the job files, so
/// <see cref="UpgradeBackup"/> leaves it out. Keeps the newest <see cref="MaxRuns"/> runs.
/// </summary>
public sealed class StudioHistory
{
    public const string FileName = "studiohistory.json";

    /// <summary>The most runs kept; older ones are dropped when a new run is recorded.</summary>
    public const int MaxRuns = 500;

    private StudioHistoryFile _file = new();

    public StudioHistory(string path) => FilePath = Path.GetFullPath(path);

    public string FilePath { get; }

    /// <summary>The last load's outcome, or null before the first load.</summary>
    public DataFileLoadResult<StudioHistoryFile>? LoadResult { get; private set; }

    /// <summary>Every run, oldest first.</summary>
    public IReadOnlyList<StudioRun> Runs => _file.Runs;

    public DataFileLoadResult<StudioHistoryFile> Load()
    {
        var result = DataFile.Load(FilePath, () => new StudioHistoryFile(), StudioHistoryFile.CurrentSchemaVersion);
        _file = result.Value;
        _file.Runs ??= [];
        _file.Runs.RemoveAll(r => r is null);
        foreach (var run in _file.Runs)
            run.Outputs ??= [];
        LoadResult = result;
        return result;
    }

    /// <summary>The runs of one subject, newest first.</summary>
    public IReadOnlyList<StudioRun> For(string subject) =>
        _file.Runs.Where(r => string.Equals(r.Subject, subject, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(r => r.Started)
            .ToList();

    /// <summary>Adds a run and saves. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file can't be written; the run stays in memory.</summary>
    public void Record(StudioRun run)
    {
        _file.Runs.Add(run);
        if (_file.Runs.Count > MaxRuns)
            _file.Runs.RemoveRange(0, _file.Runs.Count - MaxRuns);
        DataFile.Save(FilePath, _file);
    }
}
