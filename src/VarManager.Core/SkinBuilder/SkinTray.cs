using VarManager.Core.Data;

namespace VarManager.Core.SkinBuilder;

/// <summary>One map in the Skin Builder tray (T13-2): a reference to a file, never a copy.</summary>
public sealed class SkinTrayItem
{
    /// <summary>A unique id for the entry.</summary>
    public string Id { get; set; } = "";

    /// <summary>The file's full path: a Texture Studio output in the staging folder, or a <c>vmtex</c> output folder's file.</summary>
    public string Path { get; set; } = "";

    /// <summary>What the map is (<see cref="SkinTrayKinds"/>): "face-diffuse", "makeup-detail", …; the user can change it.</summary>
    public string Kind { get; set; } = SkinTrayKinds.Other;
}

/// <summary>
/// What one Send put in the tray (T13-2): the maps of one run, or of one job output folder. A bulk set
/// job arrives as one group (<see cref="IsSet"/>).
/// </summary>
public sealed class SkinTrayGroup
{
    public string Id { get; set; } = "";

    /// <summary>The tool that sent it (<see cref="SkinTrayTools"/>): "convert", "set-job", "merge-layers", …</summary>
    public string Tool { get; set; } = "";

    /// <summary>A short label for where the maps come from: the look's or set's name, or the job's output name. Never a long path.</summary>
    public string Source { get; set; } = "";

    /// <summary>The run's output folder, for Open folder; empty when the maps came from several folders.</summary>
    public string Folder { get; set; } = "";

    /// <summary>The Texture Studio run it came from (<c>studiohistory.json</c>), or empty.</summary>
    public string RunId { get; set; } = "";

    /// <summary>True for a bulk set job: every map of the set in one group.</summary>
    public bool IsSet { get; set; }

    /// <summary>The VaM character the maps' look named (T13-3: it tells their UV set), or empty; a converted skin has none.</summary>
    public string Character { get; set; } = "";

    public DateTimeOffset Added { get; set; }

    public List<SkinTrayItem> Items { get; set; } = [];
}

/// <summary>The tray file: every group, newest first.</summary>
public sealed class SkinTrayFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public List<SkinTrayGroup> Groups { get; set; } = [];
}

/// <summary>
/// The Skin Builder tray (T13-2): <c>VarManagerData\skinbuildertray.json</c>. Plain file with a schema
/// version, saved by temp file and atomic replace with a .bak (<see cref="DataFile"/>). A corrupt file
/// never stops the app: the .bak is used, or the tray starts empty and the bad file is kept aside.
/// Precious (in <see cref="UpgradeBackup"/> and the D18-4 backup): which maps the user gathered for a
/// look, and the kinds they corrected, can't be rebuilt from the disk. The entries only reference files;
/// a file that is gone stays listed (shown as missing) until the user removes it.
/// </summary>
public sealed class SkinTrayStore
{
    public const string FileName = "skinbuildertray.json";

    private SkinTrayFile _file = new();

    public SkinTrayStore(string path) => FilePath = System.IO.Path.GetFullPath(path);

    public string FilePath { get; }

    /// <summary>The last load's outcome, or null before the first load.</summary>
    public DataFileLoadResult<SkinTrayFile>? LoadResult { get; private set; }

    /// <summary>Every group, newest first.</summary>
    public IReadOnlyList<SkinTrayGroup> Groups => _file.Groups;

    public DataFileLoadResult<SkinTrayFile> Load()
    {
        var result = DataFile.Load(FilePath, () => new SkinTrayFile(), SkinTrayFile.CurrentSchemaVersion);
        _file = result.Value;
        // Lenient: nulls a hand-edited or damaged file may hold are dropped, never a crash.
        _file.Groups ??= [];
        _file.Groups.RemoveAll(g => g is null);
        foreach (var group in _file.Groups)
        {
            group.Items ??= [];
            group.Items.RemoveAll(i => i is null || string.IsNullOrWhiteSpace(i.Path));
            group.Tool ??= "";
            group.Source ??= "";
            group.Folder ??= "";
            group.RunId ??= "";
            group.Character ??= "";
            if (string.IsNullOrEmpty(group.Id))
                group.Id = NewId();
            foreach (var item in group.Items)
            {
                item.Kind = string.IsNullOrWhiteSpace(item.Kind) ? SkinTrayKinds.Other : item.Kind;
                if (string.IsNullOrEmpty(item.Id))
                    item.Id = NewId();
            }
        }
        _file.Groups.RemoveAll(g => g.Items.Count == 0);
        LoadResult = result;
        return result;
    }

    /// <summary>
    /// The group already in the tray with exactly these files (same paths, any order), or null: sending
    /// the same run twice doesn't add it twice.
    /// </summary>
    public SkinTrayGroup? FindSame(IEnumerable<string> paths)
    {
        var set = new HashSet<string>(paths.Select(Normalize), StringComparer.OrdinalIgnoreCase);
        return _file.Groups.FirstOrDefault(g => g.Items.Count == set.Count && g.Items.All(i => set.Contains(Normalize(i.Path))));
    }

    /// <summary>Adds a group at the top and saves. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file can't be written; the group stays in memory.</summary>
    public void Add(SkinTrayGroup group)
    {
        if (string.IsNullOrEmpty(group.Id))
            group.Id = NewId();
        foreach (var item in group.Items.Where(i => string.IsNullOrEmpty(i.Id)))
            item.Id = NewId();
        _file.Groups.Insert(0, group);
        Save();
    }

    /// <summary>Removes a group; true when it was there (saved).</summary>
    public bool RemoveGroup(string groupId)
    {
        if (_file.Groups.RemoveAll(g => g.Id == groupId) == 0)
            return false;
        Save();
        return true;
    }

    /// <summary>Removes one map; a group left empty goes too. True when it was there (saved).</summary>
    public bool RemoveItem(string itemId)
    {
        var removed = false;
        foreach (var group in _file.Groups)
            removed |= group.Items.RemoveAll(i => i.Id == itemId) > 0;
        if (!removed)
            return false;
        _file.Groups.RemoveAll(g => g.Items.Count == 0);
        Save();
        return true;
    }

    /// <summary>Changes a map's kind; true when it changed (saved).</summary>
    public bool SetKind(string itemId, string kind)
    {
        var item = _file.Groups.SelectMany(g => g.Items).FirstOrDefault(i => i.Id == itemId);
        if (item is null || string.Equals(item.Kind, kind, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(kind))
            return false;
        item.Kind = kind;
        Save();
        return true;
    }

    /// <summary>Removes every map whose file <paramref name="isMissing"/> says is gone; returns how many (saved when any).</summary>
    public int RemoveMissing(Func<string, bool> isMissing)
    {
        var removed = 0;
        foreach (var group in _file.Groups)
            removed += group.Items.RemoveAll(i => isMissing(i.Path));
        if (removed == 0)
            return 0;
        _file.Groups.RemoveAll(g => g.Items.Count == 0);
        Save();
        return removed;
    }

    private void Save() => DataFile.Save(FilePath, _file);

    private static string NewId() => Guid.NewGuid().ToString("N");

    private static string Normalize(string path)
    {
        try
        {
            return System.IO.Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return path;
        }
    }
}
