using VarManager.Core.Data;
using VarManager.Core.SkinPresets;

namespace VarManager.Core.SkinBuilder;

/// <summary>
/// The user's slider profiles and the texture sets they are attached to (T13-4): <c>VarManagerData\skinprofiles.json</c>.
/// Plain file with a schema version, saved by temp file and atomic replace with a .bak (<see cref="DataFile"/>);
/// a corrupt file never stops the app: the .bak is used, or the list starts empty and the bad file is kept aside.
/// Precious (in <see cref="UpgradeBackup"/> and the D18-4 backup). The built-in profiles
/// (<see cref="SkinProfiles.BuiltIn"/>) are listed with them but never stored and never changed.
/// </summary>
/// <remarks>The changes throw <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when the file can't be written; the change stays in memory.</remarks>
public sealed class SkinProfileStore(string path)
{
    public const string FileName = "skinprofiles.json";

    /// <summary>The longest name a profile can have.</summary>
    public const int MaxNameLength = 80;

    private readonly IReadOnlyList<SkinProfile> _builtIn = SkinProfiles.BuiltIn;
    private SkinProfileFile _file = new();

    public string FilePath { get; } = Path.GetFullPath(path);

    /// <summary>The built-in profiles, then the user's by name.</summary>
    public IReadOnlyList<SkinProfile> All => [.. _builtIn, .. _file.Profiles.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];

    public DataFileLoadResult<SkinProfileFile> Load()
    {
        var result = DataFile.Load(FilePath, () => new SkinProfileFile(), SkinProfileFile.CurrentSchemaVersion);
        _file = result.Value;
        SkinProfiles.Clean(_file);
        var seen = new HashSet<string>(_builtIn.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
        foreach (var profile in _file.Profiles)
        {
            // A hand-edited file: a profile without an id of its own still loads, as one of the user's.
            if (profile.Id.Length == 0 || !seen.Add(profile.Id))
                seen.Add(profile.Id = NewId());
            if (string.IsNullOrWhiteSpace(profile.Name))
                profile.Name = "Unnamed profile";
        }
        return result;
    }

    /// <summary>A profile by id, or null when there is none (any more).</summary>
    public SkinProfile? Find(string? id) => id is null ? null : SkinProfiles.Find(_builtIn, id) ?? SkinProfiles.Find(_file.Profiles, id);

    public bool IsBuiltIn(SkinProfile profile) => SkinProfiles.Find(_builtIn, profile.Id) is not null;

    /// <summary>Why a name can't be used, in plain words, or null when it can.</summary>
    /// <param name="except">The profile being renamed: its own name is fine.</param>
    public string? NameProblem(string? name, SkinProfile? except = null)
    {
        name = name?.Trim() ?? "";
        if (name.Length == 0)
            return "Type a name for the profile first.";
        if (name.Length > MaxNameLength)
            return $"That name is too long: use at most {MaxNameLength} characters.";
        return All.FirstOrDefault(p => p.Id != except?.Id && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) is { } taken
            ? $"There is already a profile named \"{taken.Name}\". Type another name." : null;
    }

    /// <summary>Saves the sliders as a new profile, which becomes the one they belong to.</summary>
    public SkinProfile Add(string name, SkinSliders sliders)
    {
        CheckName(name, null);
        var profile = new SkinProfile { Id = NewId(), Name = name.Trim() };
        sliders.CopyTo(profile);
        _file.Profiles.Add(profile);
        sliders.Settings.ProfileId = profile.Id;
        Save();
        return profile;
    }

    /// <summary>Saves the sliders over one of the user's profiles; every set it is attached to gets the new values.</summary>
    public void Overwrite(SkinProfile profile, SkinSliders sliders)
    {
        CheckOwn(profile);
        sliders.CopyTo(profile);
        sliders.Settings.ProfileId = profile.Id;
        Save();
    }

    public void Rename(SkinProfile profile, string name)
    {
        CheckOwn(profile);
        CheckName(name, profile);
        profile.Name = name.Trim();
        Save();
    }

    /// <summary>Deletes one of the user's profiles and takes it off the sets it was attached to.</summary>
    public void Delete(SkinProfile profile)
    {
        CheckOwn(profile);
        _file.Profiles.Remove(profile);
        _file.Attachments.RemoveAll(a => Same(a.ProfileId, profile.Id));
        Save();
    }

    // ---- Attached to sets ---------------------------------------------------------------------

    /// <summary>How many sets a profile is attached to.</summary>
    public int AttachedCount(SkinProfile profile) => _file.Attachments.Count(a => Same(a.ProfileId, profile.Id));

    /// <summary>The profile attached to a set, or null: by the set's map, else the newest attached to a set with its label.</summary>
    public SkinProfile? AttachedTo(SkinSetIdentity? set)
    {
        if (set is null)
            return null;
        // Newest last. One whose profile is gone (a damaged file) doesn't count.
        var attachment = _file.Attachments.LastOrDefault(a => Same(a.Map, set.Map) && Find(a.ProfileId) is not null)
            ?? _file.Attachments.LastOrDefault(a => SameLabel(a, set) && Find(a.ProfileId) is not null);
        return Find(attachment?.ProfileId);
    }

    /// <summary>Attaches a profile to a set as its recommended settings, in place of the one it had. Another set with the same label keeps its own.</summary>
    public void Attach(SkinProfile profile, SkinSetIdentity set)
    {
        _file.Attachments.RemoveAll(a => Same(a.Map, set.Map));
        _file.Attachments.Add(new SkinProfileAttachment { ProfileId = profile.Id, Map = set.Map, Source = set.Source, Added = DateTimeOffset.Now });
        Save();
    }

    /// <summary>Takes the profile off a set, also where only its label was known; true when it had one.</summary>
    public bool Detach(SkinSetIdentity set)
    {
        if (_file.Attachments.RemoveAll(a => Same(a.Map, set.Map) || SameLabel(a, set)) == 0)
            return false;
        Save();
        return true;
    }

    private static bool SameLabel(SkinProfileAttachment attachment, SkinSetIdentity set) => set.Source.Length > 0 && Same(attachment.Source, set.Source);

    private void CheckOwn(SkinProfile profile)
    {
        if (!_file.Profiles.Contains(profile))
            throw new InvalidOperationException($"\"{profile.Name}\" isn't one of the user's profiles, so it can't be changed.");
    }

    private void CheckName(string name, SkinProfile? except)
    {
        if (NameProblem(name, except) is { } problem)
            throw new ArgumentException(problem, nameof(name));
    }

    private void Save() => DataFile.Save(FilePath, _file);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string NewId() => Guid.NewGuid().ToString("N");
}
