using VarManager.App.Mvvm;
using VarManager.App.Selection;
using VarManager.App.Thumbnails;
using VarManager.Core.Index;
using VarManager.Core.Security;
using VarManager.Core.Shared;

namespace VarManager.App.Sections;

/// <summary>
/// One package in the Library list: a file in AddonPackages, or the archive or inbox copy of a
/// package that isn't installed. <see cref="Locations"/> lists every place the same full name is.
/// </summary>
public sealed class PackageRowViewModel : ObservableObject, ISelectable
{
    private readonly Func<IndexRecord, ThumbnailViewModel>? _thumbnails;
    private ThumbnailViewModel? _thumbnail;
    private bool _isSelected;
    private bool _isDisabled;
    private bool _bundleAccepted;
    private bool _isFavorite;
    private int _rating;
    private IReadOnlyList<string> _tags = [];
    private IReadOnlyList<string> _collections = [];

    public PackageRowViewModel(
        IndexRecord record,
        string folder,
        int missingDependencies,
        Func<IndexRecord, ThumbnailViewModel>? thumbnails = null,
        IReadOnlyList<PackageLocation>? locations = null,
        ArchiveStatus? archive = null,
        LookVerdict? look = null)
    {
        Record = record;
        Look = look;
        Archive = archive ?? new ArchiveStatus(record.Location == PackageLocation.Archive ? ArchiveState.ArchiveOnly : ArchiveState.NotArchived);
        _thumbnails = thumbnails;
        Folder = folder;
        Locations = locations ?? [record.Location];
        LocationText = string.Join(" · ", Locations.Select(LocationName));
        MissingDependencies = missingDependencies;
        Creator = record.Creator ?? "";
        Package = record.Package ?? System.IO.Path.GetFileNameWithoutExtension(record.Path);
        DependencyText = record.Unreadable ? "Unreadable"
            : missingDependencies == 0 ? "OK"
            : $"{missingDependencies:N0} missing";
        DependencyRank = record.Unreadable ? int.MaxValue : missingDependencies;
        _nameText = $"{Creator}.{Package}";
    }

    private readonly string _nameText;
    private string? _note;
    private bool _hasOwnNote;

    /// <summary>What search matches against: "Creator.Package", and the note (D16-2) on a line of its own.</summary>
    public string SearchText => _note is null ? _nameText : _nameText + "\n" + _note;

    /// <summary>The user's note on this version (D16-2): its own note, else the note for every version; null for none.</summary>
    public string? Note
    {
        get => _note;
        private set
        {
            if (!SetProperty(ref _note, value))
                return;
            OnPropertyChanged(nameof(HasNote));
            OnPropertyChanged(nameof(NoteLine));
            OnPropertyChanged(nameof(SearchText));
            OnPropertyChanged(nameof(ToolTip));
        }
    }

    public bool HasNote => _note is not null;

    /// <summary>The note's first line, for the list column.</summary>
    public string NoteLine => _note is null ? "" : _note.Split('\n')[0];

    /// <summary>The note is for this version only, not for every version.</summary>
    public bool HasOwnNote
    {
        get => _hasOwnNote;
        private set => SetProperty(ref _hasOwnNote, value);
    }

    /// <summary>Sets the note shown on this row, from user.json.</summary>
    public void SetNote(string? note, bool versionOnly)
    {
        Note = string.IsNullOrWhiteSpace(note) ? null : note;
        HasOwnNote = Note is not null && versionOnly;
    }

    private VarManager.Core.Sorting.PackageTypeInfo? _type;
    private string? _sortText;

    /// <summary>The package's type for Sort into folders (D16-1): detected, or the user's choice; null when not known.</summary>
    public VarManager.Core.Sorting.PackageTypeInfo? Type
    {
        get => _type;
        set
        {
            if (!SetProperty(ref _type, value))
                return;
            _badge = null;
            OnPropertyChanged(nameof(TypeText));
            OnPropertyChanged(nameof(TypeDetail));
            OnPropertyChanged(nameof(HasType));
            OnPropertyChanged(nameof(Badge));
            OnPropertyChanged(nameof(TypeKind));
            OnPropertyChanged(nameof(TypeLabel));
        }
    }

    private TypeBadge? _badge;

    /// <summary>
    /// U2-3: the type badge on the row and tile, from the D16-1 type (see <see cref="TypeBadge"/>); before the
    /// type is set, from the same rule with the Looks verdict and no choice of the user's.
    /// </summary>
    public TypeBadge Badge => _badge ??= TypeBadge.For(_type ?? VarManager.Core.Sorting.PackageTypeInfo.Of(Record, IsLook, null), Record);

    /// <summary>"look", "texture", "scene", "clothing", "morph", "preset" or "other": picks the badge colour.</summary>
    public string TypeKind => Badge.Kind;

    /// <summary>"Look", "Hair", "Plugin"…: the badge text.</summary>
    public string TypeLabel => Badge.Label;

    /// <summary>U2-3: "Kestrel · v3", under the package name in the list and on the tile.</summary>
    public string CreatorVersionText => TypeBadge.CreatorVersion(Creator, Version);

    /// <summary>The list's name cell (Themes/Shell.xaml, ListNameCellTemplate): the package name.</summary>
    public string RowTitle => Package;

    /// <summary>The list's name cell: "creator · v3".</summary>
    public string RowSubtitle => CreatorVersionText;

    public bool HasType => _type is not null;

    /// <summary>"Hair", for the list.</summary>
    public string TypeText => _type?.Type.Label ?? "";

    /// <summary>"Hair (detected)" or "Clothing (your choice; detected: Hair)", for the detail pane.</summary>
    public string TypeDetail => _type switch
    {
        null => "",
        { Chosen: { } chosen } t when !ReferenceEquals(chosen, t.Detected) => $"{chosen.Label} (your choice; detected: {t.Detected.Label})",
        { Chosen: { } chosen } => $"{chosen.Label} (your choice, same as detected)",
        { } t => $"{t.Detected.Label} (detected)",
    };

    /// <summary>Where Sort into folders would put the file: "Sort puts it in AddonPackages\Hair\Kestrel"; null when not worked out.</summary>
    public string? SortText
    {
        get => _sortText;
        set
        {
            if (SetProperty(ref _sortText, value))
                OnPropertyChanged(nameof(HasSortText));
        }
    }

    public bool HasSortText => _sortText is not null;

    public IndexRecord Record { get; }

    public string Path => Record.Path;

    public string Creator { get; }

    public string Package { get; }

    public int? Version => Record.Version;

    /// <summary>The other files of the same package (other versions, or the same version elsewhere), newest first (D14-1).</summary>
    public IReadOnlyList<PackageRowViewModel> OtherVersions { get; set; } = [];

    /// <summary>How many versions of the package there are, this one included.</summary>
    public int VersionCount => OtherVersions.Select(r => r.Version).Append(Version).Distinct().Count();

    /// <summary>"5 versions" for the tile and list; empty for a package with one version.</summary>
    public string VersionsText => VersionCount > 1 ? $"{VersionCount:N0} versions" : "";

    /// <summary>The list column: "3", or empty for one version.</summary>
    public string VersionCountText => VersionCount > 1 ? $"{VersionCount:N0}" : "";

    public long Size => Record.Size;

    public string SizeText => Formatting.Bytes(Record.Size);

    /// <summary>The subfolder of AddonPackages the file is in, "(root)" at the top; empty when not installed.</summary>
    public string Folder { get; }

    /// <summary>Every place this full name is, in AddonPackages, Archive, Inbox order.</summary>
    public IReadOnlyList<PackageLocation> Locations { get; }

    /// <summary>"AddonPackages · Archive".</summary>
    public string LocationText { get; }

    public bool IsInstalled => Locations.Contains(PackageLocation.AddonPackages);

    /// <summary>U2-3: "installed", "archive", "keep" or "inbox": picks the location's colour (<see cref="LocationKinds"/>).</summary>
    public string LocationKind => LocationKinds.For(Locations, Record.Location);

    /// <summary>U2-3: "Installed", "Archived", "Kept" or "Inbox", under the tile's picture.</summary>
    public string LocationLabel => LocationKinds.Label(LocationKind);

    /// <summary>Tile badge for a package that isn't installed: "Kept", "Archived" or "Inbox".</summary>
    public string NotInstalledText => IsInstalled ? "" : IsKept ? "Kept" : Record.Location == PackageLocation.Archive ? "Archived" : LocationName(Record.Location);

    /// <summary>Hidden from the Looks list by the user (R1-15).</summary>
    public bool IsHidden
    {
        get => _isHidden;
        set => SetProperty(ref _isHidden, value);
    }

    private bool _isHidden;

    /// <summary>In the Keep folder (R1-13), whatever else holds the same package.</summary>
    public bool IsKept => Locations.Contains(PackageLocation.Keep);

    /// <summary>Disabled here (D8-1): archived and taken out of AddonPackages, so Enable puts it back.</summary>
    public bool IsDisabled
    {
        get => _isDisabled;
        set
        {
            if (SetProperty(ref _isDisabled, value))
                OnPropertyChanged(nameof(NotInstalledText));
        }
    }

    public static string LocationName(PackageLocation location) => location switch
    {
        PackageLocation.AddonPackages => "AddonPackages",
        PackageLocation.Archive => "Archive",
        PackageLocation.Keep => "Keep",
        _ => "Inbox",
    };

    public ArchiveStatus Archive { get; }

    public ArchiveState ArchiveState => Archive.State;

    /// <summary>"Not archived", "Archived", "Differs", "Not checked", "Stripped", "Changed" (preload morphs only, D18-3) or "Archive only".</summary>
    public string ArchiveText => Archive is { State: ArchiveState.Stripped, ChangedOnly: true } ? ChangedName : ArchiveName(Archive.State);

    /// <summary>The archive column for a package Var Manager only changed the preload morphs flag of (D18-3).</summary>
    public const string ChangedName = "Changed";

    /// <summary>Sort key: the ones that need attention first (differs, not archived), archive-only last.</summary>
    public int ArchiveRank => Archive.State switch
    {
        ArchiveState.Differs => 0,
        ArchiveState.NotArchived => 1,
        ArchiveState.Unverified => 2,
        ArchiveState.Archived or ArchiveState.Stripped => 3,
        _ => 4,
    };

    public bool ArchiveDiffers => Archive.State == ArchiveState.Differs;

    public static string ArchiveName(ArchiveState state) => state switch
    {
        ArchiveState.NotArchived => "Not archived",
        ArchiveState.Archived => "Archived",
        ArchiveState.Differs => "Differs",
        ArchiveState.Unverified => "Not checked",
        ArchiveState.Stripped => "Stripped",
        _ => "Archive only",
    };

    /// <summary>Whether the package is a look and why; null when looks aren't detected.</summary>
    public LookVerdict? Look { get; }

    public bool IsLook => Look?.IsLook == true;

    /// <summary>The package ships an appearance preset.</summary>
    public bool HasPreset => Record.Content?.AppearancePresets > 0;

    /// <summary>Presets the plugin made for the package (P4-4), as full paths; set when the rows are built.</summary>
    public IReadOnlyList<string> GeneratedPresets { get; set; } = [];

    public bool HasGeneratedPreset => GeneratedPresets.Count > 0;

    /// <summary>Tile badge on a look with no appearance preset, shipped or generated (docs/UI.md, "Grid tiles").</summary>
    public bool ShowsNoPresetBadge => IsLook && !HasPreset && !HasGeneratedPreset;

    /// <summary>Green tile badge on a look the plugin made a preset for (D14-5).</summary>
    public bool ShowsPresetCreatedBadge => IsLook && HasGeneratedPreset;

    /// <summary>How many bundled items have an identical original installed, from the check after Refresh (D14-8).</summary>
    public int BundledOriginals { get; set; }

    /// <summary>The user switched the "Can be de-bloated" badge off for this package (D14-8).</summary>
    public bool BundleAccepted
    {
        get => _bundleAccepted;
        set
        {
            if (SetProperty(ref _bundleAccepted, value))
                OnPropertyChanged(nameof(CanBeDebloated));
        }
    }

    /// <summary>The "Can be de-bloated" badge and filter: a look with originals installed, not switched off. Only installed files are counted.</summary>
    public bool CanBeDebloated => IsLook && BundledOriginals > 0 && !_bundleAccepted;

    /// <summary>"Can be de-bloated · 2".</summary>
    public string BloatBadgeText => $"Can be de-bloated · {BundledOriginals:N0}";

    /// <summary>The Preset column: "Shipped", "Generated" or "None" for a look, empty for anything else.</summary>
    public string PresetText => !IsLook ? "" : HasPreset ? "Shipped" : HasGeneratedPreset ? "Generated" : "None";

    /// <summary>Sort key: looks without a preset first, then generated, then shipped, then the rest.</summary>
    public int PresetRank => !IsLook ? 3 : HasPreset ? 2 : HasGeneratedPreset ? 1 : 0;

    /// <summary>"Look · Ships an appearance preset", or "Not a look · Marked by you"; just "Look" without a reason.</summary>
    public string LookText
    {
        get
        {
            if (Look is null)
                return "";
            var verdict = Look.IsLook ? "Look" : "Not a look";
            var reason = Look.Overridden ? "marked by you" : Look.Reason;
            return string.IsNullOrWhiteSpace(reason) ? verdict : verdict + " · " + reason;
        }
    }

    /// <summary>The security scan's verdict (U1-4); null until the package has been checked.</summary>
    public SecurityVerdict? SecurityVerdict => Record.Security?.Verdict;

    /// <summary>Suspicious or possible malware: the tile badge and the "Security warning" filter.</summary>
    public bool IsSecurityFlagged => Record.Security?.IsFlagged == true;

    public bool IsPossibleMalware => SecurityVerdict == Core.Security.SecurityVerdict.PossibleMalware;

    /// <summary>The badge and the Security column: "Suspicious", "Possible malware", "Clean plugins", "No plugins"; empty before a check.</summary>
    public string SecurityText => Record.Security is { } s ? SecurityReport.Label(s.Verdict) : "";

    /// <summary>The badge's tooltip: how many flags, and where to see them.</summary>
    public string SecurityToolTip
    {
        get
        {
            if (Record.Security is not { IsFlagged: true } s)
                return SecurityText;
            var first = s.Flags.OrderByDescending(f => f.Level).First();
            var more = s.Flags.Count - 1;
            var tail = more == 0 ? "" : more == 1 ? "\n…and 1 more flag." : $"\n…and {more:N0} more flags.";
            return $"{SecurityText}: {first.Reason}{tail}\nTools › Security scan lists every flag with its file and line.";
        }
    }

    /// <summary>Sort key: possible malware first, then suspicious, clean plugins, no plugins, not checked.</summary>
    public int SecurityRank => SecurityVerdict switch
    {
        Core.Security.SecurityVerdict.PossibleMalware => 0,
        Core.Security.SecurityVerdict.Suspicious => 1,
        Core.Security.SecurityVerdict.Clean => 2,
        Core.Security.SecurityVerdict.NoPlugins => 3,
        _ => 4,
    };

    public int MissingDependencies { get; }

    public bool HasMissingDependencies => MissingDependencies > 0 && !Record.Unreadable;

    public bool IsUnreadable => Record.Unreadable;

    /// <summary>
    /// U2-2: the health check's per-package problems (missing dependencies, unreadable, duplicate, flagged
    /// plugin code) that name this file and aren't ignored, as <see cref="Core.Health.HealthProblemTypes"/>;
    /// empty when none. The Library's Needs review card counts the rows that have any.
    /// </summary>
    public IReadOnlyList<string> ReviewReasons
    {
        get => _reviewReasons;
        set
        {
            if (_reviewReasons.SequenceEqual(value))
                return;
            _reviewReasons = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(NeedsReview));
            OnPropertyChanged(nameof(IsDuplicate));
            OnPropertyChanged(nameof(ReviewText));
            OnPropertyChanged(nameof(ToolTip));
        }
    }

    private IReadOnlyList<string> _reviewReasons = [];

    public bool NeedsReview => _reviewReasons.Count > 0;

    /// <summary>U2-2: installed more than once (a health check duplicate); the tile's badge says so, as no other badge does.</summary>
    public bool IsDuplicate => _reviewReasons.Contains(Core.Health.HealthProblemTypes.Duplicate);

    /// <summary>"Needs review: Duplicates · Security warnings", for the tooltip; empty when nothing is flagged.</summary>
    public string ReviewText => NeedsReview
        ? "Needs review: " + string.Join(" · ", _reviewReasons.Select(Core.Health.HealthProblemTypes.Title))
        : "";

    /// <summary>"OK", "2 missing" or "Unreadable".</summary>
    public string DependencyText { get; }

    /// <summary>Sort key: OK first, then by missing count, unreadable last.</summary>
    public int DependencyRank { get; }

    private int _usedByCount;

    /// <summary>
    /// How many packages and own files use this one directly (D18-6), counted once per index load
    /// by the Library; with the detail pane's switch on, archived and kept packages count too.
    /// </summary>
    public int UsedByCount
    {
        get => _usedByCount;
        set
        {
            if (!SetProperty(ref _usedByCount, value))
                return;
            OnPropertyChanged(nameof(UsedByText));
            OnPropertyChanged(nameof(IsUsed));
            OnPropertyChanged(nameof(UsedByBadgeText));
        }
    }

    public bool IsUsed => _usedByCount > 0;

    /// <summary>"14" for the list column; empty when nothing uses it.</summary>
    public string UsedByText => _usedByCount == 0 ? "" : _usedByCount.ToString("N0");

    /// <summary>"Used by 14", for the tile badge.</summary>
    public string UsedByBadgeText => $"Used by {_usedByCount:N0}";

    /// <summary>The unreadable reason or the full name, then the note (D16-2), for the tooltip.</summary>
    public string ToolTip
    {
        get
        {
            var name = Record.Unreadable ? Record.Reason ?? "Unreadable" : Record.FullName ?? Record.Path;
            if (NeedsReview)
                name += "\n" + ReviewText;
            return _note is null ? name : $"{name}\n\nNote: {_note}";
        }
    }

    /// <summary>Created when a view first asks for it; null without a thumbnail source.</summary>
    public ThumbnailViewModel? Thumbnail => _thumbnail ??= _thumbnails?.Invoke(Record);

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    /// <summary>Favorite, kept in user.json per Creator.Package, so every version shares it.</summary>
    public bool IsFavorite
    {
        get => _isFavorite;
        private set
        {
            if (!SetProperty(ref _isFavorite, value))
                return;
            OnPropertyChanged(nameof(FavoriteText));
            OnPropertyChanged(nameof(FavoriteGlyph));
        }
    }

    /// <summary>The detail pane's heart: filled for a favorite, outlined otherwise.</summary>
    public string FavoriteGlyph => _isFavorite ? "♥" : "♡";

    /// <summary>1 to 5 stars, 0 when not rated.</summary>
    public int Rating
    {
        get => _rating;
        private set
        {
            if (!SetProperty(ref _rating, value))
                return;
            OnPropertyChanged(nameof(RatingText));
            OnPropertyChanged(nameof(Stars));
        }
    }

    /// <summary>"♥" for a favorite, else empty.</summary>
    public string FavoriteText => _isFavorite ? "♥" : "";

    /// <summary>"★★★☆☆", or empty when not rated.</summary>
    public string RatingText => _rating == 0 ? "" : new string('★', _rating) + new string('☆', 5 - _rating);

    /// <summary>The five stars of the detail pane, filled up to the rating.</summary>
    public IReadOnlyList<RatingStar> Stars => [.. Enumerable.Range(1, 5).Select(n => new RatingStar(n, n <= _rating))];

    /// <summary>The package's tags, from user.json.</summary>
    public IReadOnlyList<string> Tags
    {
        get => _tags;
        private set
        {
            _tags = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(TagsText));
        }
    }

    /// <summary>"blonde, short hair".</summary>
    public string TagsText => string.Join(", ", _tags);

    public bool HasTag(string tag) => _tags.Contains(tag, StringComparer.OrdinalIgnoreCase);

    /// <summary>The collections the package is in, from user.json.</summary>
    public IReadOnlyList<string> Collections
    {
        get => _collections;
        private set
        {
            _collections = value;
            OnPropertyChanged();
        }
    }

    public bool InCollection(string name) => _collections.Contains(name, StringComparer.OrdinalIgnoreCase);

    public void SetMarks(bool favorite, int rating, IReadOnlyList<string>? tags = null, IReadOnlyList<string>? collections = null)
    {
        IsFavorite = favorite;
        Rating = rating;
        if (!(tags ?? []).SequenceEqual(_tags))
            Tags = tags ?? [];
        if (!(collections ?? []).SequenceEqual(_collections))
            Collections = collections ?? [];
    }
}

/// <summary>One star in the detail pane: its value and whether it is filled.</summary>
public sealed record RatingStar(int Value, bool Filled)
{
    public string Glyph => Filled ? "★" : "☆";

    /// <summary>The name screen readers and UI Automation see.</summary>
    public string Name => Value == 1 ? "Rate 1 star" : $"Rate {Value} stars";
}
