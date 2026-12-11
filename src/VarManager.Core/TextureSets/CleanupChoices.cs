using System.Text.Json;
using System.Text.Json.Serialization;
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

    /// <summary>Candidate ids the user switched off (<c>torso-d0003</c>, <c>torso-p0001</c>), the clean job's <c>disable</c>, as last matched.</summary>
    public List<string> Disabled { get; set; } = [];

    /// <summary>
    /// Where the switched-off spots are on the tile. Ids are positions in a detection's list and can
    /// change when detection runs again (another package version), so a choice is matched back to the
    /// spot at its place, not by id. Empty in a file from before this field: then the ids are used.
    /// </summary>
    public List<CleanupSpot> Spots { get; set; } = [];

    /// <summary>
    /// The masks painted on the tile (T9-2b): fix, hair, protect and donor region, one entry per layer.
    /// Empty in a file from before this field.
    /// </summary>
    public List<CleanupMask> Masks { get; set; } = [];

    /// <summary>
    /// T7-7: the spot detection's sensitivity the user chose for this look and tile (0 clear blemishes
    /// only, 1 every spot found), the clean job's <c>sensitivity</c>. Null: the tab's default. Absent in
    /// a file from before T7-7.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Sensitivity { get; set; }

    public DateTimeOffset Changed { get; set; }

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>
/// One painted layer of a look's tile (T9-2b). The painting is a PNG in the masks folder
/// (<see cref="CleanupChoicesStore.MasksFolderName"/>) named by a hash of its content, so a file is
/// never rewritten: a job that ran keeps reading exactly the mask it ran with.
/// </summary>
public sealed class CleanupMask
{
    /// <summary>The clean job's role: <c>fix</c>, <c>hair</c>, <c>protect</c> or <c>region</c> (the donor region).</summary>
    public string Role { get; set; } = "";

    /// <summary>The painting's file name in the masks folder, or empty when nothing is painted (a generated region alone).</summary>
    public string File { get; set; } = "";

    /// <summary>The tile's size the painting was made at; a painting is resampled to another size.</summary>
    public int Resolution { get; set; }

    /// <summary>The generated region mask painted over (<c>areola</c>, <c>pubic_search</c>), or null.</summary>
    public string? Region { get; set; }

    /// <summary>How the painting changes the region: <c>add</c>, <c>subtract</c> or <c>replace</c>; null without a region.</summary>
    public string? Op { get; set; }

    /// <summary>
    /// T7-7: true when the user switched the layer off in the details pane: it stays painted and stored
    /// but doesn't go into the job. Null (absent, as in a file from before T7-7) is on.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Off { get; set; }

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>A spot the user switched off: its id when it was unticked, and where it is on the tile.</summary>
public sealed class CleanupSpot
{
    public string Id { get; set; } = "";

    /// <summary>The centre in texels of a tile <see cref="Resolution"/> wide (row 0 at the top).</summary>
    public double X { get; set; }

    public double Y { get; set; }

    /// <summary>The footprint's radius in texels.</summary>
    public double Radius { get; set; }

    /// <summary>The tile's size the position is in; positions are scaled to another size when matched.</summary>
    public int Resolution { get; set; }

    /// <summary>
    /// T7-7: removed in the Cleanup details pane (switched off and left out of its list), not only
    /// unticked. Null: unticked. Absent in a file from before T7-7.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Removed { get; set; }
}

/// <summary>The choices file: one entry per look and tile.</summary>
public sealed class CleanupChoicesFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<CleanupChoice> Choices { get; set; } = [];

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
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

    /// <summary>The painted masks' folder in VarManagerData (T9-2b): PNGs named by content hash, never overwritten.</summary>
    public const string MasksFolderName = "CleanupMasks";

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
        {
            choice.Disabled ??= [];
            choice.Spots ??= [];
            choice.Spots.RemoveAll(spot => spot is null);
            choice.Masks ??= [];
            choice.Masks.RemoveAll(mask => mask is null || string.IsNullOrEmpty(mask.Role));
            foreach (var mask in choice.Masks)
                mask.File ??= "";
        }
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
    /// The spots switched off for a look and tile. A choice saved with ids only (no positions) comes back
    /// as spots without a resolution, matched by id.
    /// </summary>
    public IReadOnlyList<CleanupSpot> Spots(string look, string tile)
    {
        EnsureLoaded();
        if (Find(look, tile) is not { } choice)
            return [];
        if (choice.Spots.Count > 0)
            return choice.Spots.Select(Copy).ToList();
        return choice.Disabled.Select(id => new CleanupSpot { Id = id }).ToList();
    }

    /// <summary>
    /// Stores the spots switched off for a look and tile (with their ids, also as <see cref="CleanupChoice.Disabled"/>)
    /// and saves. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the
    /// file can't be written; the choice stays in memory.
    /// </summary>
    public void SetSpots(string look, string tile, IEnumerable<CleanupSpot> spots)
    {
        EnsureLoaded();
        var list = spots.Select(Copy).OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase).ThenBy(s => s.Y).ThenBy(s => s.X).ToList();
        var choice = Find(look, tile);
        if (choice is null)
        {
            if (list.Count == 0)
                return;
            choice = new CleanupChoice { Look = look, Tile = tile };
            _file.Choices.Add(choice);
        }
        choice.Spots = list;
        choice.Disabled = list.Select(s => s.Id).Where(id => id.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        choice.Changed = DateTimeOffset.Now;
        DataFile.Save(FilePath, _file);
    }

    /// <summary>The painted masks of a look and tile (T9-2b), one per role; empty when there are none.</summary>
    public IReadOnlyList<CleanupMask> Masks(string look, string tile)
    {
        EnsureLoaded();
        return Find(look, tile)?.Masks.Select(Copy).ToList() ?? [];
    }

    /// <summary>
    /// Stores the painted masks of a look and tile and saves; the spots switched off stay as they are.
    /// Nothing is written when the masks are the same as stored. Throws <see cref="IOException"/> or
    /// <see cref="UnauthorizedAccessException"/> when the file can't be written; the masks stay in memory.
    /// </summary>
    public void SetMasks(string look, string tile, IEnumerable<CleanupMask> masks)
    {
        EnsureLoaded();
        var list = masks.Select(Copy).OrderBy(m => m.Role, StringComparer.OrdinalIgnoreCase).ToList();
        var choice = Find(look, tile);
        // Fields a newer version stored on a layer stay with that layer.
        foreach (var mask in list.Where(m => m.Extra is null))
            mask.Extra = choice?.Masks.FirstOrDefault(m => string.Equals(m.Role, mask.Role, StringComparison.OrdinalIgnoreCase))?.Extra;
        if (choice is null)
        {
            if (list.Count == 0)
                return;
            choice = new CleanupChoice { Look = look, Tile = tile };
            _file.Choices.Add(choice);
        }
        else if (choice.Masks.Count == list.Count && choice.Masks.Zip(list).All(p => Same(p.First, p.Second)))
        {
            return;
        }
        choice.Masks = list;
        choice.Changed = DateTimeOffset.Now;
        DataFile.Save(FilePath, _file);
    }

    private static bool Same(CleanupMask a, CleanupMask b) =>
        string.Equals(a.Role, b.Role, StringComparison.OrdinalIgnoreCase) && string.Equals(a.File, b.File, StringComparison.OrdinalIgnoreCase)
        && a.Resolution == b.Resolution && string.Equals(a.Region, b.Region, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Op, b.Op, StringComparison.OrdinalIgnoreCase) && (a.Off == true) == (b.Off == true);

    private static CleanupMask Copy(CleanupMask m) => new() { Role = m.Role, File = m.File ?? "", Resolution = m.Resolution, Region = m.Region, Op = m.Op, Off = m.Off == true ? true : null, Extra = m.Extra };

    /// <summary>T7-7: the sensitivity stored for a look and tile, or null for the tab's default.</summary>
    public double? Sensitivity(string look, string tile)
    {
        EnsureLoaded();
        return Find(look, tile)?.Sensitivity is { } value && double.IsFinite(value) ? Math.Clamp(value, 0, 1) : null;
    }

    /// <summary>
    /// T7-7: stores the sensitivity for a look and tile (null for the default) and saves; nothing is
    /// written when it is the same. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>
    /// when the file can't be written; the value stays in memory.
    /// </summary>
    public void SetSensitivity(string look, string tile, double? sensitivity)
    {
        EnsureLoaded();
        var choice = Find(look, tile);
        if (choice is null)
        {
            if (sensitivity is null)
                return;
            choice = new CleanupChoice { Look = look, Tile = tile };
            _file.Choices.Add(choice);
        }
        else if (choice.Sensitivity == sensitivity)
        {
            return;
        }
        choice.Sensitivity = sensitivity;
        choice.Changed = DateTimeOffset.Now;
        DataFile.Save(FilePath, _file);
    }

    private static CleanupSpot Copy(CleanupSpot s) => new() { Id = s.Id, X = s.X, Y = s.Y, Radius = s.Radius, Resolution = s.Resolution, Removed = s.Removed };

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
        choice.Spots = [];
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
