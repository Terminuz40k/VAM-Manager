using VarManager.Core.Data;

namespace VarManager.Core.TextureSets;

/// <summary>
/// The user's cleanup choices for one look and tile (T9-2): which detected spots stay as they are.
/// Detection is only a suggestion (user decision 2026-12-09); what the user unticked is kept here so
/// the next session, or a run after a package update, starts from the same choices.
/// </summary>
public sealed class CleanupChoice
{
    /// <summary>The look's texture set key (version-independent, <see cref="TextureSetKey"/>).</summary>
    public string Look { get; set; } = "";

    /// <summary>The tile: "face", "torso" or "limbs".</summary>
    public string Tile { get; set; } = "";

    /// <summary>Candidate ids the user switched off (<c>torso-d0003</c>, <c>torso-p0001</c>), the clean job's <c>disable</c>.</summary>
    public List<string> Disabled { get; set; } = [];

    public DateTimeOffset Changed { get; set; }
}

/// <summary>The choices file: one entry per look and tile.</summary>
public sealed class CleanupChoicesFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<CleanupChoice> Choices { get; set; } = [];
}

/// <summary>
/// <c>VarManagerData\cleanupchoices.json</c> (T9-2): the Cleanup tab's choices per look and tile. Plain
/// file with a schema version, saved by temp file and atomic replace with a .bak (<see cref="DataFile"/>);
/// a corrupt file never stops the app (the .bak is used, or the choices start empty and the bad file is
/// kept aside). The jobs that ran carry their choices too (the job's <c>disable</c>), so a history re-run
/// never depends on this file.
/// </summary>
public sealed class CleanupChoicesStore
{
    public const string FileName = "cleanupchoices.json";

    private CleanupChoicesFile _file = new();
    private bool _loaded;

    public CleanupChoicesStore(string path) => FilePath = Path.GetFullPath(path);

    public string FilePath { get; }

    /// <summary>The last load's outcome, or null before the first load.</summary>
    public DataFileLoadResult<CleanupChoicesFile>? LoadResult { get; private set; }

    public DataFileLoadResult<CleanupChoicesFile> Load()
    {
        var result = DataFile.Load(FilePath, () => new CleanupChoicesFile(), CleanupChoicesFile.CurrentSchemaVersion);
        _file = result.Value;
        _file.Choices ??= [];
        _file.Choices.RemoveAll(c => c is null);
        foreach (var choice in _file.Choices)
            choice.Disabled ??= [];
        LoadResult = result;
        _loaded = true;
        return result;
    }

    /// <summary>The ids switched off for a look and tile; empty when there are none.</summary>
    public IReadOnlyList<string> Disabled(string look, string tile)
    {
        EnsureLoaded();
        return Find(look, tile)?.Disabled.ToList() ?? [];
    }

    /// <summary>
    /// Stores the ids switched off for a look and tile and saves. Throws <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> when the file can't be written; the choice stays in memory.
    /// </summary>
    public void SetDisabled(string look, string tile, IEnumerable<string> ids)
    {
        EnsureLoaded();
        var list = ids.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var choice = Find(look, tile);
        if (choice is null)
        {
            if (list.Count == 0)
                return;
            choice = new CleanupChoice { Look = look, Tile = tile };
            _file.Choices.Add(choice);
        }
        else if (choice.Disabled.SequenceEqual(list, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }
        choice.Disabled = list;
        choice.Changed = DateTimeOffset.Now;
        DataFile.Save(FilePath, _file);
    }

    private void EnsureLoaded()
    {
        if (!_loaded)
            Load();
    }

    private CleanupChoice? Find(string look, string tile) =>
        _file.Choices.FirstOrDefault(c => string.Equals(c.Look, look, StringComparison.OrdinalIgnoreCase)
            && string.Equals(c.Tile, tile, StringComparison.OrdinalIgnoreCase));
}
