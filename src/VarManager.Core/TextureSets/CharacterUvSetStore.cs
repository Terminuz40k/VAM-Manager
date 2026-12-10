using System.Text.Json;
using System.Text.Json.Serialization;
using VarManager.Core.Data;
using VarManager.Core.Shared;

namespace VarManager.Core.TextureSets;

/// <summary>One VaM character and the UV set it uses, as the plugin last reported it (T8-3).</summary>
public sealed class CharacterUvSetEntry
{
    /// <summary>The character's name in VaM's Character list.</summary>
    public string Character { get; set; } = "";

    /// <summary>The UV set as VaM names it ("UV: Base Female"); compare with <see cref="CharacterUvSets.Same"/>.</summary>
    public string UvSet { get; set; } = "";

    /// <summary>"female", "male" or empty.</summary>
    public string Gender { get; set; } = "";

    /// <summary>When this entry was first reported or last changed.</summary>
    public DateTimeOffset Seen { get; set; }

    /// <summary>The <c>writtenAt</c> of the newest plugin file that listed this character; empty when not known.</summary>
    public string ReportedAt { get; set; } = "";

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>A pick of <see cref="CharacterUvSetStore.Choose"/>: the character (null for none) and why, for the user.</summary>
public sealed record CharacterChoice(string? Character, string Reason);

/// <summary>The file: one entry per character.</summary>
public sealed class CharacterUvSetFile : IVersionedData
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    /// <summary>The <c>writtenAt</c> of the last plugin file imported; its characters rank first in a pick.</summary>
    public string LastReportedAt { get; set; } = "";

    public List<CharacterUvSetEntry> Characters { get; set; } = [];

    /// <summary>Fields written by a newer version of the app, kept as they are so a save here doesn't drop them.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; set; }
}

/// <summary>
/// <c>VarManagerData\characteruvsets.json</c> (T8-3): which UV set each VaM character on this machine
/// uses, copied from the plugin's <c>characters.json</c> in the bridge folder (docs/bridge.md). A
/// generated look made for a UV set gets a character from here when its preset names none. Nothing
/// is hardcoded: the map is empty until the plugin has run with a Person in the scene.
/// </summary>
/// <remarks>
/// Plain file with a schema version, saved by temp file and atomic replace with a .bak
/// (<see cref="DataFile"/>); a corrupt file never stops the app. Rebuildable from the plugin, so
/// <c>UpgradeBackup</c> leaves it out. Entries the plugin no longer reports are kept (another VaM
/// install may have reported them); a reported entry replaces the stored one of the same name.
/// </remarks>
public sealed class CharacterUvSetStore
{
    public const string FileName = "characteruvsets.json";

    private CharacterUvSetFile _file = new();
    private bool _loaded;

    /// <param name="dataFolder">The VarManagerData folder.</param>
    public CharacterUvSetStore(string dataFolder) => FilePath = Path.Combine(Path.GetFullPath(dataFolder), FileName);

    public string FilePath { get; }

    /// <summary>The last load's outcome, or null before the first load.</summary>
    public DataFileLoadResult<CharacterUvSetFile>? LoadResult { get; private set; }

    /// <summary>Why the last <see cref="Import"/> read nothing, or null when it worked or found no file.</summary>
    public string? ImportProblem { get; private set; }

    public DataFileLoadResult<CharacterUvSetFile> Load()
    {
        var result = DataFile.Load(FilePath, () => new CharacterUvSetFile(), CharacterUvSetFile.CurrentSchemaVersion);
        _file = result.Value;
        _file.Characters ??= [];
        _file.Characters.RemoveAll(c => c is null || string.IsNullOrWhiteSpace(c.Character));
        _file.LastReportedAt ??= "";
        foreach (var entry in _file.Characters)
        {
            entry.UvSet ??= "";
            entry.Gender ??= "";
            entry.ReportedAt ??= "";
        }
        LoadResult = result;
        _loaded = true;
        return result;
    }

    /// <summary>Every known character, by name.</summary>
    public IReadOnlyList<CharacterUvSetEntry> Entries
    {
        get
        {
            EnsureLoaded();
            return _file.Characters.OrderBy(c => c.Character, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Character, StringComparer.Ordinal).ToList();
        }
    }

    /// <summary>The entries as the shared type the pick works on.</summary>
    public IReadOnlyList<CharacterUvSet> Known =>
        Entries.Select(e => new CharacterUvSet { Character = e.Character, UvSet = e.UvSet, Gender = e.Gender }).ToList();

    /// <summary>A character known to use <paramref name="uvSet"/> (see <see cref="Choose"/>), or null.</summary>
    public string? CharacterFor(string? uvSet) => Choose(uvSet, null).Character;

    /// <summary>
    /// The character for a look made for <paramref name="uvSet"/>, and why. Only characters of
    /// <paramref name="gender"/> ("female", "male"; null for any) that use the UV set count. Characters
    /// the last plugin file listed rank before older entries; within a rank, the first by name. With no
    /// gender given and both genders using the UV set, none is chosen: the look's gender isn't known.
    /// </summary>
    public CharacterChoice Choose(string? uvSet, string? gender)
    {
        if (string.IsNullOrWhiteSpace(uvSet))
            return new CharacterChoice(null, "the job names no UV set");
        EnsureLoaded();
        var latest = _file.LastReportedAt;
        var known = Known;
        var names = CharacterUvSets.CharactersFor(known, uvSet, gender);
        if (names.Count == 0)
            return new CharacterChoice(null, $"no {(string.IsNullOrWhiteSpace(gender) ? "" : gender + " ")}character known to use \"{CharacterUvSets.Normalize(uvSet)}\" in {FileName}; run the Var Manager plugin in VaM with a Person in the scene, then Refresh");
        var genders = known.Where(k => names.Contains(k.Character, StringComparer.OrdinalIgnoreCase) && !string.IsNullOrEmpty(k.Gender))
            .Select(k => k.Gender.ToLowerInvariant()).Distinct().ToList();
        if (string.IsNullOrWhiteSpace(gender) && genders.Count > 1)
            return new CharacterChoice(null, $"both female and male characters use \"{CharacterUvSets.Normalize(uvSet)}\", so none is chosen");
        var entries = _file.Characters.Where(c => names.Contains(c.Character, StringComparer.OrdinalIgnoreCase)).ToList();
        var pick = entries
            .OrderBy(c => latest.Length > 0 && c.ReportedAt == latest ? 0 : 1)
            .ThenBy(c => c.Character, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.Character, StringComparer.Ordinal)
            .First();
        var recent = latest.Length > 0 && pick.ReportedAt == latest;
        return new CharacterChoice(pick.Character,
            $"{FileName}: uses \"{CharacterUvSets.Normalize(pick.UvSet)}\"{(recent ? $", reported by the plugin at {latest}" : ", from an older plugin report")}; first by name of {names.Count}");
    }

    /// <summary>
    /// Reads the plugin's <c>characters.json</c> from the bridge folder and stores what is new or
    /// changed; saves only when something changed. A missing file changes nothing; an unreadable one,
    /// or one from a newer plugin, sets <see cref="ImportProblem"/> and changes nothing. Never throws
    /// for a file it can't read or write. True when the stored map changed.
    /// </summary>
    /// <param name="pluginData">The bridge folder, <c>&lt;VaM&gt;/Saves/PluginData/VarManager</c>.</param>
    public bool Import(string? pluginData, DateTimeOffset now)
    {
        EnsureLoaded();
        ImportProblem = null;
        if (string.IsNullOrEmpty(pluginData))
            return false;
        var path = Path.Combine(pluginData, CharacterUvSets.FileName);
        string text;
        try
        {
            if (!File.Exists(path))
                return false;
            text = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ImportProblem = $"{CharacterUvSets.FileName}: {ex.Message}";
            return false;
        }

        var reported = CharacterUvSets.Parse(text, out var error, out var writtenAt);
        if (error is not null)
        {
            ImportProblem = error;
            return false;
        }
        if (writtenAt.Length == 0)
            writtenAt = File.GetLastWriteTimeUtc(path).ToString("o", System.Globalization.CultureInfo.InvariantCulture);
        var changed = false;
        if (reported.Count > 0 && !string.Equals(_file.LastReportedAt, writtenAt, StringComparison.Ordinal))
        {
            _file.LastReportedAt = writtenAt;
            changed = true;
        }
        foreach (var pair in reported)
        {
            var name = pair.Character.Trim();
            var uvSet = (pair.UvSet ?? "").Trim();
            var gender = (pair.Gender ?? "").Trim();
            var stored = _file.Characters.FirstOrDefault(c => c.Character.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (stored is null)
            {
                _file.Characters.Add(new CharacterUvSetEntry { Character = name, UvSet = uvSet, Gender = gender, Seen = now, ReportedAt = writtenAt });
                changed = true;
                continue;
            }
            if (!string.Equals(stored.ReportedAt, writtenAt, StringComparison.Ordinal))
            {
                stored.ReportedAt = writtenAt;
                changed = true;
            }
            if (!stored.Character.Equals(name, StringComparison.Ordinal) || !stored.UvSet.Equals(uvSet, StringComparison.Ordinal) || !stored.Gender.Equals(gender, StringComparison.Ordinal))
            {
                stored.Character = name;
                stored.UvSet = uvSet;
                stored.Gender = gender;
                stored.Seen = now;
                changed = true;
            }
        }
        if (!changed)
            return false;
        try
        {
            DataFile.Save(FilePath, _file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ImportProblem = $"{FileName}: {ex.Message}"; // kept in memory; the next import saves it
        }
        return true;
    }

    private void EnsureLoaded()
    {
        if (!_loaded)
            Load();
    }
}
