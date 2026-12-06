using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.App.Thumbnails;
using VarManager.Core.Assets;
using VarManager.Core.Index;

namespace VarManager.App.Sections;

/// <summary>A choice in one of the Assets section's dropdowns.</summary>
public sealed record AssetChoice(string Key, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// The Assets section (D15-3): a tile per installed hair or clothing item, with its thumbnail and
/// how many packages use it. Filters by kind, gender, search text and unused; items bundled inside
/// looks are left out unless asked for. One item at a time is selected; the detail pane shows its
/// package and the packages that use it. Read-only: nothing here changes a file.
/// </summary>
public sealed class AssetsSectionViewModel : SectionViewModel
{
    public const string SectionKey = "assets";

    public const double TileSize = LibrarySectionViewModel.DefaultTileSize;

    public static readonly IReadOnlyList<AssetChoice> Kinds =
        [new("all", "Hair and clothing"), new("hair", "Hair"), new("clothing", "Clothing")];

    public static readonly IReadOnlyList<AssetChoice> Genders =
        [new("all", "Female and male"), new("female", "Female"), new("male", "Male")];

    public static readonly IReadOnlyList<AssetChoice> Sorts =
        [new("name", "Name"), new("creator", "Creator"), new("uses", "Most used")];

    private readonly Func<PackageIndex, IReadOnlyList<AssetEntry>> _build;
    private readonly Func<IndexRecord, string, ThumbnailViewModel>? _thumbnails;
    private readonly Action<IndexRecord>? _openInLibrary;
    private readonly Action<string>? _showInExplorer;
    private IReadOnlyList<AssetTileViewModel> _all = [];
    private IReadOnlyList<AssetTileViewModel> _tiles = [];
    private IReadOnlyList<AssetTileRow> _tileRows = [];
    private AssetTileViewModel? _selected;
    private AssetChoice _kind = Kinds[0];
    private AssetChoice _gender = Genders[0];
    private AssetChoice _sort = Sorts[0];
    private string _searchText = "";
    private bool _unusedOnly;
    private bool _includeLooks;
    private bool _isLoading;
    private double _gridWidth;
    private int _gridColumns = 1;
    private int _loadVersion;

    /// <param name="build">The catalog for an index; runs off the UI thread.</param>
    /// <param name="thumbnails">A thumbnail for an item: its package and its .vam entry.</param>
    /// <param name="openInLibrary">Selects a package in the Library.</param>
    /// <param name="showInExplorer">Shows one of your own files in Explorer.</param>
    public AssetsSectionViewModel(
        Func<PackageIndex, IReadOnlyList<AssetEntry>> build,
        Func<IndexRecord, string, ThumbnailViewModel>? thumbnails = null,
        Action<IndexRecord>? openInLibrary = null,
        Action<string>? showInExplorer = null)
        : base(SectionKey, "Assets", "")
    {
        _build = build;
        _thumbnails = thumbnails;
        _openInLibrary = openInLibrary;
        _showInExplorer = showInExplorer;
        ClearSearchCommand = new RelayCommand(() => SearchText = "");
    }

    public IReadOnlyList<AssetTileViewModel> Tiles
    {
        get => _tiles;
        private set
        {
            if (!SetProperty(ref _tiles, value))
                return;
            TileRows = AssetTileRow.Chunk(value, _gridColumns);
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    public IReadOnlyList<AssetTileRow> TileRows
    {
        get => _tileRows;
        private set => SetProperty(ref _tileRows, value);
    }

    public bool IsEmpty => _tiles.Count == 0 && !_isLoading;

    /// <summary>Why the list is empty: nothing installed, or the filters hide everything.</summary>
    public string EmptyText => _all.Count == 0
        ? "No hair or clothing items yet. They show up here after a Refresh."
        : "No items match the search and filters.";

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    /// <summary>"1.234 items · 210 unused", for what the filters show.</summary>
    public string Summary
    {
        get
        {
            if (_isLoading)
                return "Reading items…";
            var unused = _tiles.Count(t => t.Entry.IsUnused);
            var text = PendingSectionViewModel.Count(_tiles.Count, "item", "items");
            if (_tiles.Count != _all.Count)
                text += $" of {_all.Count:N0}";
            return unused == 0 ? text : $"{text} · {unused:N0} unused";
        }
    }

    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? ""))
                Apply();
        }
    }

    public ICommand ClearSearchCommand { get; }

    public AssetChoice Kind
    {
        get => _kind;
        set
        {
            if (value is not null && SetProperty(ref _kind, value))
                Apply();
        }
    }

    public AssetChoice Gender
    {
        get => _gender;
        set
        {
            if (value is not null && SetProperty(ref _gender, value))
                Apply();
        }
    }

    public AssetChoice Sort
    {
        get => _sort;
        set
        {
            if (value is not null && SetProperty(ref _sort, value))
                Apply();
        }
    }

    public bool UnusedOnly
    {
        get => _unusedOnly;
        set
        {
            if (SetProperty(ref _unusedOnly, value))
                Apply();
        }
    }

    /// <summary>Also show items bundled inside looks; off by default, as they are copies of other items.</summary>
    public bool IncludeLooks
    {
        get => _includeLooks;
        set
        {
            if (SetProperty(ref _includeLooks, value))
                Apply();
        }
    }

    public double TileImageHeight => Math.Round(TileSize * 1.25);

    /// <summary>The tile area's width, set by the view; it decides how many tiles fit in a row.</summary>
    public double GridWidth
    {
        get => _gridWidth;
        set
        {
            if (!SetProperty(ref _gridWidth, value))
                return;
            var columns = Math.Max(1, (int)Math.Floor((value + LibrarySectionViewModel.TileGap) / (TileSize + LibrarySectionViewModel.TileGap)));
            if (columns == _gridColumns)
                return;
            _gridColumns = columns;
            TileRows = AssetTileRow.Chunk(_tiles, columns);
        }
    }

    public AssetTileViewModel? Selected
    {
        get => _selected;
        set
        {
            var previous = _selected;
            if (!SetProperty(ref _selected, value))
                return;
            if (previous is not null)
                previous.IsSelected = false;
            if (value is not null)
                value.IsSelected = true;
            Detail = value is null ? null : new AssetDetailViewModel(value, _openInLibrary is null ? null : OpenInLibrary, _showInExplorer);
        }
    }

    /// <summary>Builds the catalog off the UI thread; the selected item stays selected if it is still there.</summary>
    public async Task LoadAsync(PackageIndex index)
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var entries = await Task.Run(() => _build(index));
            if (version != _loadVersion)
                return;
            var selectedKey = _selected?.Entry.Key;
            _all = entries.Select(e => new AssetTileViewModel(e, _thumbnails)).ToList();
            Badge = 0;
            OnPropertyChanged(nameof(EmptyText));
            Apply();
            Selected = selectedKey is null ? null : _tiles.FirstOrDefault(t => t.Entry.Key == selectedKey);
        }
        finally
        {
            if (version == _loadVersion)
                IsLoading = false;
        }
    }

    private void Apply()
    {
        var words = _searchText.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IEnumerable<AssetTileViewModel> tiles = _all.Where(t =>
            (_includeLooks || !t.Entry.InLook)
            && (_kind.Key == "all" || (_kind.Key == "hair") == t.Entry.Item.IsHair)
            && (_gender.Key == "all" || string.Equals(t.Entry.Item.Gender, _gender.Key, StringComparison.OrdinalIgnoreCase))
            && (!_unusedOnly || t.Entry.IsUnused)
            && words.All(w => t.SearchText.Contains(w, StringComparison.OrdinalIgnoreCase)));
        tiles = _sort.Key switch
        {
            "creator" => tiles.OrderBy(t => t.Creator, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
            "uses" => tiles.OrderByDescending(t => t.Entry.UseCount).ThenBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => tiles.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(t => t.Creator, StringComparer.CurrentCultureIgnoreCase),
        };
        Tiles = tiles.ToList();
        if (_selected is not null && !_tiles.Contains(_selected))
            Selected = null;
    }

    private void OpenInLibrary(IndexRecord record)
    {
        Navigate(LibrarySectionViewModel.SectionKey);
        _openInLibrary!(record);
    }
}

/// <summary>One item's tile.</summary>
public sealed class AssetTileViewModel : ObservableObject
{
    private readonly Func<IndexRecord, string, ThumbnailViewModel>? _thumbnails;
    private ThumbnailViewModel? _thumbnail;
    private bool _isSelected;

    public AssetTileViewModel(AssetEntry entry, Func<IndexRecord, string, ThumbnailViewModel>? thumbnails = null)
    {
        Entry = entry;
        _thumbnails = thumbnails;
        SearchText = string.Join(" ", Name, entry.Creator, entry.Package.FullName, entry.Item.Tags, entry.Item.Path);
    }

    public AssetEntry Entry { get; }

    public string Name => Entry.Item.DisplayName;

    public string Creator => Entry.Creator;

    /// <summary>"Hair" or "Clothing", with "· Female" or "· Male" when the folder says.</summary>
    public string KindText => (Entry.Item.IsHair ? "Hair" : "Clothing") + (Entry.Item.Gender is { } g ? " · " + g : "");

    public string PackageText => Entry.Package.FullName ?? System.IO.Path.GetFileName(Entry.Package.Path);

    /// <summary>"Unused", "Used by 1" or "Used by 12".</summary>
    public string UsesText => Entry.IsUnused ? "Unused" : $"Used by {Entry.UseCount:N0}";

    public bool IsUnused => Entry.IsUnused;

    public string ToolTip => $"{Name}\n{KindText}\n{PackageText}";

    /// <summary>Everything the search box matches: name, creator, package, tags and path.</summary>
    public string SearchText { get; }

    /// <summary>Created when a view first asks for it; null without a thumbnail source.</summary>
    public ThumbnailViewModel? Thumbnail => _thumbnail ??= _thumbnails?.Invoke(Entry.Package, Entry.Item.Path);

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>One row of asset tiles: the virtualizing panel virtualizes whole rows.</summary>
public sealed class AssetTileRow
{
    public AssetTileRow(IReadOnlyList<AssetTileViewModel> items)
    {
        Items = items;
    }

    public IReadOnlyList<AssetTileViewModel> Items { get; }

    public static IReadOnlyList<AssetTileRow> Chunk(IReadOnlyList<AssetTileViewModel> tiles, int columns) =>
        tiles.Chunk(Math.Max(1, columns)).Select(items => new AssetTileRow(items)).ToList();
}

/// <summary>The detail pane for one item: what it is, its package and who uses it.</summary>
public sealed class AssetDetailViewModel
{
    public AssetDetailViewModel(AssetTileViewModel tile, Action<IndexRecord>? open, Action<string>? showInExplorer = null)
    {
        Tile = tile;
        var entry = tile.Entry;
        Package = new PackageLinkViewModel(tile.PackageText, entry.InLook ? "Look" : "", PackageLinkState.Installed,
            open is null ? null : new RelayCommand(() => open(entry.Package)));
        UsedBy = entry.UsedBy
            .Select(r => new PackageLinkViewModel(r.FullName ?? System.IO.Path.GetFileName(r.Path), "", PackageLinkState.Installed,
                open is null ? null : new RelayCommand(() => open(r))))
            .ToList();
        Tags = (entry.Item.Tags ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        // Your own files (D15-5): the part after Saves\ or Custom\, which Show in Explorer opens.
        OwnUses = entry.OwnUses
            .Select(file => new PackageLinkViewModel(OwnName(file), "", PackageLinkState.Installed,
                showInExplorer is null ? null : new RelayCommand(() => showInExplorer(file))))
            .ToList();
    }

    /// <summary>"Saves\scene\Mine.json" from the full path: from the Saves or Custom folder on.</summary>
    internal static string OwnName(string file)
    {
        var parts = file.Split('\\', '/');
        var at = Array.FindLastIndex(parts, p => p.Equals("Saves", StringComparison.OrdinalIgnoreCase) || p.Equals("Custom", StringComparison.OrdinalIgnoreCase));
        return at < 0 ? System.IO.Path.GetFileName(file) : string.Join("\\", parts[at..]);
    }

    public AssetTileViewModel Tile { get; }

    public string Name => Tile.Name;

    public string Subtitle => $"{Tile.KindText} · by {Tile.Creator}";

    public string Path => Tile.Entry.Item.Path;

    public PackageLinkViewModel Package { get; }

    public IReadOnlyList<string> Tags { get; }

    public bool HasTags => Tags.Count > 0;

    public IReadOnlyList<PackageLinkViewModel> UsedBy { get; }

    public string UsedByHeader => UsedBy.Count == 0 ? "Used by packages" : $"Used by {UsedBy.Count:N0} {(UsedBy.Count == 1 ? "package" : "packages")}";

    public string UsedByNote => UsedBy.Count > 0
        ? ""
        : Tile.Entry.InLook
            ? "Nothing else installed uses it. It is bundled in this look, which may use it itself."
            : "No installed package's scenes or presets use it.";

    /// <summary>Your own scenes and presets that use it; each shows in Explorer.</summary>
    public IReadOnlyList<PackageLinkViewModel> OwnUses { get; }

    public bool HasOwnUses => OwnUses.Count > 0;

    public string OwnUsesHeader => $"Used by {OwnUses.Count:N0} of your own {(OwnUses.Count == 1 ? "file" : "files")}";
}
