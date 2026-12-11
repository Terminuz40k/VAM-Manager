using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Selection;
using VarManager.App.Shell;
using VarManager.App.Thumbnails;
using VarManager.Core.Index;
using VarManager.Core.Inbox;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.Sorting;

namespace VarManager.App.Sections;

/// <summary>One choice in an action dropdown; its label is also what screen readers read.</summary>
public sealed record InboxActionOption(InboxAction Action)
{
    public string Name => InboxActions.Name(Action);

    public override string ToString() => Name;

    public static InboxActionOption For(InboxAction action) => All[(int)action];

    private static readonly InboxActionOption[] All = Enum.GetValues<InboxAction>().Select(a => new InboxActionOption(a)).ToArray();
}

/// <summary>
/// The Inbox section (docs/UI.md, "Sidebar sections"): every file in the inbox folder with its class
/// and an action, preset to the suggested one. Selected files, or all of them, are added to the
/// pending queue; Skip leaves a file in the inbox. Nothing touches the disk before Apply.
/// Shown as a list or as tiles with thumbnails (D14-4); both share one selection.
/// </summary>
public sealed class InboxSectionViewModel : SectionViewModel
{
    public const string SectionKey = "inbox";

    /// <summary>Tile width in the grid; the Library's default.</summary>
    public const double TileSize = LibrarySectionViewModel.DefaultTileSize;

    private readonly PendingQueue _queue;
    private readonly Func<PackageIndex, IReadOnlyList<InboxItem>> _classify;
    private readonly Func<string?> _archiveRoot;
    private readonly Func<string?> _addonPackages;
    private readonly Func<string, string>? _hash;
    private readonly Func<IndexRecord, ThumbnailViewModel>? _thumbnails;
    private readonly ListViewState _state;
    private PackageIndex _index = new();
    private readonly Dictionary<string, InboxAction> _chosen = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<InboxRowViewModel> _rows = [];
    private IReadOnlyList<InboxTileRow> _tileRows = [];
    private double _gridWidth;
    private int _gridColumns = 1;
    private bool _isLoading;
    private int _loadVersion;

    /// <summary>
    /// U2-3: a file's D16-1 type (with the Looks verdict and the user's Set type choice), for its type badge;
    /// unset, the rule runs without a Looks verdict.
    /// </summary>
    public Func<IndexRecord, PackageTypeInfo>? TypeOf { get; init; }

    /// <param name="classify">Classifies the inbox files of an index; it may hash, so it runs off the UI thread.</param>
    /// <param name="state">Remembers grid or list mode; list when not set.</param>
    public InboxSectionViewModel(
        PendingQueue queue,
        Func<PackageIndex, IReadOnlyList<InboxItem>> classify,
        Func<string?> archiveRoot,
        Func<string?> addonPackages,
        Func<string, string>? hash = null,
        Func<IndexRecord, ThumbnailViewModel>? thumbnails = null,
        ListViewState? state = null)
        : base(SectionKey, "Inbox", "")
    {
        Description = "New downloads in your Inbox folder: check each one, then add it to the queue to install or archive it.";
        _queue = queue;
        _classify = classify;
        _archiveRoot = archiveRoot;
        _addonPackages = addonPackages;
        _hash = hash;
        _thumbnails = thumbnails;
        _state = state ?? new ListViewState();
        Selection.Changed += (_, _) => UpdateDetail();
        AddSelectedCommand = new RelayCommand(() => Notice = AddToQueue(Selection.SelectedItems), () => Selection.HasSelection && !_isLoading);
        AddAllCommand = new RelayCommand(() => Notice = AddToQueue(_rows), () => _rows.Count > 0 && !_isLoading);
        OpenFolderCommand = new RelayCommand(() =>
        {
            if (InboxFolder?.Invoke() is { Length: > 0 } folder)
                OpenFolder?.Invoke(folder);
        }, () => HasInboxFolder);
        _queue.Changed += (_, _) => RefreshQueued();
    }

    public IReadOnlyList<InboxRowViewModel> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                Selection.SetItems(value);
                TileRows = InboxTileRow.Chunk(value, _gridColumns);
                Badge = value.Count;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    public bool IsEmpty => _rows.Count == 0 && !_isLoading;

    /// <summary>Shared by the list and the tiles, with the same rules as the Library.</summary>
    public SelectionModel<InboxRowViewModel> Selection { get; } = new();

    /// <summary>Tiles with thumbnails; remembered. The list is the default, as its rows have the action dropdowns.</summary>
    public bool IsGridMode
    {
        get => string.Equals(_state.ViewMode, LibrarySectionViewModel.GridMode, StringComparison.OrdinalIgnoreCase);
        set
        {
            if (value == IsGridMode)
                return;
            _state.ViewMode = value ? LibrarySectionViewModel.GridMode : LibrarySectionViewModel.ListMode;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsListMode));
        }
    }

    public bool IsListMode
    {
        get => !IsGridMode;
        set => IsGridMode = !value;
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
            TileRows = InboxTileRow.Chunk(_rows, columns);
        }
    }

    /// <summary>The rows in tile rows, for the virtualized grid.</summary>
    public IReadOnlyList<InboxTileRow> TileRows
    {
        get => _tileRows;
        private set => SetProperty(ref _tileRows, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(Summary));
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>"7 files · 2 duplicates, 1 re-upload, 4 new", or "Checking the inbox…".</summary>
    public string Summary
    {
        get
        {
            if (_isLoading)
                return "Checking the inbox…";
            if (_rows.Count == 0)
                return "The inbox is empty";
            var classes = _rows.GroupBy(r => r.Class).OrderBy(g => g.Key).Select(g => $"{g.Count():N0} {InboxRowViewModel.ClassName(g.Key, g.Count()).ToLowerInvariant()}");
            return $"{PendingSectionViewModel.Count(_rows.Count, "file", "files")} · {string.Join(", ", classes)}";
        }
    }

    public ICommand AddSelectedCommand { get; }

    public ICommand AddAllCommand { get; }

    /// <summary>U2-6: opens the Inbox folder in Explorer; off while no Inbox folder is set.</summary>
    public ICommand OpenFolderCommand { get; }

    /// <summary>U2-6: the Inbox folder from Settings, read when Open folder is pressed; null or empty when none is set.</summary>
    public Func<string?>? InboxFolder { get; init; }

    /// <summary>U2-6: opens a folder in Explorer (opening a window, not a file action).</summary>
    public Action<string>? OpenFolder { get; init; }

    public bool HasInboxFolder => InboxFolder?.Invoke() is { Length: > 0 };

    /// <summary>U2-6: the Open folder tooltip, which says why it is off.</summary>
    public string OpenFolderToolTip => HasInboxFolder
        ? "Open the Inbox folder in Explorer"
        : "No Inbox folder is set. Choose one in Settings.";

    /// <summary>U2-6: Settings changed; the Inbox folder may have been set or cleared.</summary>
    public void FolderChanged()
    {
        OnPropertyChanged(nameof(HasInboxFolder));
        OnPropertyChanged(nameof(OpenFolderToolTip));
    }

    /// <summary>U2-6: how to drop files into the inbox.</summary>
    public const string DropHint = "Drop .var files here to copy them into the inbox. Hold Shift to move them instead.";

    /// <summary>Classifies the inbox off the UI thread; actions chosen earlier are kept by file path.</summary>
    public async Task LoadAsync(PackageIndex index)
    {
        var version = ++_loadVersion;
        // U2-6: the Inbox folder may have changed in Settings since the last scan.
        OnPropertyChanged(nameof(HasInboxFolder));
        OnPropertyChanged(nameof(OpenFolderToolTip));
        IsLoading = true;
        try
        {
            // U2-4: the dependency graph for the pane is built here too, off the UI thread.
            var (items, graph) = await Task.Run(() => (_classify(index), new DependencyGraph(index)));
            if (version != _loadVersion)
                return;
            _index = index;
            _graph = graph;
            foreach (var row in _rows)
                _chosen[row.Path] = row.Action.Action;
            Rows = items.Select(i => new InboxRowViewModel(i, _chosen.GetValueOrDefault(i.Record.Path, InboxActions.Suggested(i.Class)), OnActionChosen, _thumbnails, TypeOf)).ToList();
            RefreshQueued();
            Selection.Clear();
        }
        finally
        {
            if (version == _loadVersion)
                IsLoading = false;
        }
    }

    /// <summary>U2-3: the user changed a type or a look verdict (user.json): every row's badge is worked out again.</summary>
    public void RefreshTypes()
    {
        foreach (var row in _rows)
            row.RefreshType();
    }

    /// <summary>Makes these rows the selection, as the list's own selection does; it drives the detail pane.</summary>
    public void SetSelection(IReadOnlyList<InboxRowViewModel> rows) => Selection.SelectOnly(rows);

    private void UpdateDetail()
    {
        var rows = Selection.SelectedItems;
        // The same single file stays: its hashes are already computed.
        if (rows.Count == 1 && Detail is InboxFileDetailViewModel shown && shown.Row == rows[0])
            return;
        Detail = rows.Count switch
        {
            0 => null,
            1 => new InboxFileDetailViewModel(rows[0], _hash, Graph(), OpenInLibrary is null ? null : OpenPackage) { Pane = DetailPane },
            _ => new InboxSelectionViewModel(rows),
        };
        RelayCommand.RaiseCanExecuteChanged();
    }

    /// <summary>
    /// U2-4: the dependency graph of the index the inbox was last checked against, for the pane's
    /// Dependencies tab and health line; built with each check (<see cref="LoadAsync"/>), and here only
    /// before the first check.
    /// </summary>
    private DependencyGraph Graph() => _graph ??= new DependencyGraph(_index);

    private DependencyGraph? _graph;

    /// <summary>U2-4: a dependency in the pane opens in the Library; unset, dependencies are listed without links.</summary>
    public Action<IndexRecord>? OpenInLibrary { get; init; }

    private void OpenPackage(IndexRecord record)
    {
        Navigate(LibrarySectionViewModel.SectionKey);
        OpenInLibrary!(record);
    }

    private void OnActionChosen(InboxRowViewModel row) => _chosen[row.Path] = row.Action.Action;

    /// <summary>Stages each file's action; Skip and files already queued are left out.</summary>
    private string AddToQueue(IReadOnlyList<InboxRowViewModel> rows)
    {
        var queued = QueuedSources();
        int staged = 0, skipped = 0, already = 0;
        var problems = new List<string>();
        foreach (var row in rows)
        {
            if (row.Action.Action == InboxAction.Skip)
            {
                skipped++;
                continue;
            }
            if (queued.Contains(row.Path))
            {
                already++;
                continue;
            }
            var entry = InboxActions.Stage(_queue, row.Item, row.Action.Action, _archiveRoot(), _addonPackages(), out var problem, _index);
            if (entry is not null)
                staged++;
            else if (problem is not null)
                problems.Add($"{row.FileName}: {problem}");
        }

        var parts = new List<string> { staged == 0 ? "Nothing added" : $"Added {staged:N0} to the queue" };
        if (already > 0)
            parts.Add($"{already:N0} already in the queue");
        if (skipped > 0)
            parts.Add($"{skipped:N0} skipped, left in the inbox");
        if (problems.Count == 1)
            parts.Add(problems[0]);
        else if (problems.Count > 1)
            parts.Add($"{problems.Count:N0} couldn't be added; the first: {problems[0]}");
        return string.Join(" · ", parts);
    }

    private HashSet<string> QueuedSources() =>
        _queue.Entries.SelectMany(e => e.Steps).Select(s => s.Source).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void RefreshQueued()
    {
        var queued = QueuedSources();
        foreach (var row in _rows)
            row.IsQueued = queued.Contains(Path.GetFullPath(row.Path));
    }
}

/// <summary>One inbox file: its class, what is already there, and the chosen action.</summary>
public sealed class InboxRowViewModel : ObservableObject, ISelectable
{
    private readonly Action<InboxRowViewModel> _chosen;
    private readonly Func<IndexRecord, ThumbnailViewModel>? _thumbnails;
    private ThumbnailViewModel? _thumbnail;
    private InboxActionOption _action;
    private bool _isQueued;
    private bool _isSelected;
    private readonly Func<IndexRecord, PackageTypeInfo>? _typeOf;
    private TypeBadge? _badge;

    public InboxRowViewModel(
        InboxItem item,
        InboxAction action,
        Action<InboxRowViewModel>? chosen = null,
        Func<IndexRecord, ThumbnailViewModel>? thumbnails = null,
        Func<IndexRecord, PackageTypeInfo>? typeOf = null)
    {
        Item = item;
        _chosen = chosen ?? (_ => { });
        _thumbnails = thumbnails;
        _typeOf = typeOf;
        Actions = InboxActions.Allowed(item.Class).Select(InboxActionOption.For).ToList();
        _action = InboxActionOption.For(Actions.Any(a => a.Action == action) ? action : InboxActions.Suggested(item.Class));
    }

    public InboxItem Item { get; }

    public IndexRecord Record => Item.Record;

    public string Path => Item.Record.Path;

    public string FileName => System.IO.Path.GetFileName(Item.Record.Path);

    /// <summary>The tile's first line: the creator, or empty for an unrecognised name.</summary>
    public string Creator => Item.Record.Creator ?? "";

    /// <summary>The tile's second line: "Package v3", or the file name for an unrecognised name.</summary>
    public string Title => Item.Record.Package is { } package
        ? Item.Record.Version is { } version ? $"{package} v{version}" : package
        : FileName;

    /// <summary>Created when a view first asks for it; null without a thumbnail source.</summary>
    public ThumbnailViewModel? Thumbnail => _thumbnail ??= _thumbnails?.Invoke(Item.Record);

    /// <summary>U2-3: the type badge, as in the Library (<see cref="TypeBadge"/>); worked out when a view first asks.</summary>
    public TypeBadge Badge => _badge ??= TypeBadge.For(_typeOf?.Invoke(Item.Record) ?? PackageTypeInfo.Of(Item.Record, false, null), Item.Record);

    public string TypeKind => Badge.Kind;

    public string TypeLabel => Badge.Label;

    /// <summary>The type may have changed (Set type, a look marked or unmarked): the badge is worked out again.</summary>
    public void RefreshType()
    {
        _badge = null;
        OnPropertyChanged(nameof(Badge));
        OnPropertyChanged(nameof(TypeKind));
        OnPropertyChanged(nameof(TypeLabel));
    }

    /// <summary>U2-3: an inbox file is always in the inbox; the tile and list say so in the inbox colour.</summary>
    public string LocationKind => LocationKinds.Inbox;

    public string LocationLabel => LocationKinds.Label(LocationKinds.Inbox);

    /// <summary>U2-3: the package name (the file name for an unrecognised name), for the list's name cell.</summary>
    public string RowTitle => Item.Record.Package ?? FileName;

    /// <summary>U2-3: "creator · v3" under the name; for an unrecognised name, the class's explanation.</summary>
    public string RowSubtitle => Item.Record.Package is null ? Note : TypeBadge.CreatorVersion(Item.Record.Creator, Item.Record.Version);

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }

    public InboxClass Class => Item.Class;

    public string ClassText => ClassName(Item.Class, 1);

    public string SizeText => Formatting.Bytes(Item.Record.Size);

    /// <summary>"Identical to the archived re-upload", "v5 is in AddonPackages" and so on.</summary>
    public string Note => Item.Class switch
    {
        InboxClass.Duplicate when Item.Identical is { } same => same.IsReupload
            ? "Identical to an archived re-upload"
            : $"Identical to the copy in {PackageRowViewModel.LocationName(same.Location)}",
        InboxClass.Reupload => $"Same name, different file than in {string.Join(" and ", Item.SameName.Select(r => PackageRowViewModel.LocationName(r.Location)).Distinct())}",
        InboxClass.OlderVersion or InboxClass.NewerVersion when Item.NewestPresent is { } newest =>
            $"v{newest.Version} is in {PackageRowViewModel.LocationName(newest.Location)}",
        InboxClass.New => "Not installed or archived",
        InboxClass.Unrecognised => "The name isn't Creator.Package.Version.var",
        _ => "",
    };

    public IReadOnlyList<InboxActionOption> Actions { get; }

    public InboxActionOption Action
    {
        get => _action;
        set
        {
            if (value is not null && Actions.Contains(value) && SetProperty(ref _action, value))
            {
                OnPropertyChanged(nameof(ActionText));
                _chosen(this);
            }
        }
    }

    /// <summary>The tile's action line: "Action: Install".</summary>
    public string ActionText => $"Action: {_action.Name}";

    /// <summary>True while an entry for this file is in the pending queue.</summary>
    public bool IsQueued
    {
        get => _isQueued;
        set => SetProperty(ref _isQueued, value);
    }

    public static string ClassName(InboxClass c, int count) => c switch
    {
        InboxClass.Duplicate => count == 1 ? "Duplicate" : "Duplicates",
        InboxClass.Reupload => count == 1 ? "Re-upload" : "Re-uploads",
        InboxClass.OlderVersion => count == 1 ? "Older version" : "Older versions",
        InboxClass.NewerVersion => count == 1 ? "Newer version" : "Newer versions",
        InboxClass.New => "New",
        _ => "Unrecognised",
    };
}

/// <summary>The detail pane with several inbox files selected: one action for all of them.</summary>
public sealed class InboxSelectionViewModel : ObservableObject
{
    private InboxActionOption? _action;

    public InboxSelectionViewModel(IReadOnlyList<InboxRowViewModel> rows)
    {
        Rows = rows;
        // Only the actions every selected file allows: Keep both only when all are re-uploads.
        Actions = rows.Select(r => r.Actions.Select(a => a.Action))
            .Aggregate((a, b) => a.Intersect(b))
            .Select(InboxActionOption.For)
            .ToList();
        var current = rows.Select(r => r.Action).Distinct().ToList();
        _action = current.Count == 1 ? current[0] : null;
    }

    public IReadOnlyList<InboxRowViewModel> Rows { get; }

    public string Title => $"{Rows.Count:N0} files selected";

    public string SizeText => Formatting.Bytes(Rows.Sum(r => r.Record.Size));

    public IReadOnlyList<InboxActionOption> Actions { get; }

    /// <summary>The action for every selected file; null while they differ.</summary>
    public InboxActionOption? Action
    {
        get => _action;
        set
        {
            if (value is null || !Actions.Contains(value) || !SetProperty(ref _action, value))
                return;
            foreach (var row in Rows)
                row.Action = value;
        }
    }
}

/// <summary>
/// The detail pane for one inbox file. For a duplicate or re-upload it compares the file with each
/// installed or archived copy of the same name: where, size, modified date and SHA-256. Hashes are
/// computed off the UI thread when the pane opens.
/// </summary>
public sealed class InboxFileDetailViewModel : ObservableObject
{
    private IReadOnlyList<InboxCopyViewModel> _copies;

    /// <param name="graph">U2-4: the index's dependencies, to list this file's and say which are there; none listed when null.</param>
    /// <param name="open">Opens a dependency in the Library; entries aren't links when null.</param>
    public InboxFileDetailViewModel(InboxRowViewModel row, Func<string, string>? hash, DependencyGraph? graph = null, Action<IndexRecord>? open = null)
    {
        Row = row;
        var records = new[] { row.Record }.Concat(row.Item.SameName).ToList();
        _copies = records.Select((r, i) => new InboxCopyViewModel(r, i == 0, null)).ToList();
        if (hash is not null && row.Item.SameName.Count > 0)
            _ = HashAsync(records, hash);
        var record = row.Record;
        // The same wording as the Library's pane: a dependency kept in the archive or inbox is missing for VaM.
        Dependencies = graph is null || record.Unreadable ? []
            : graph.DirectDependencies(record).Select(d => PackageDetailViewModel.Link(d.Reference, d.Target, graph, open)).ToList();
        var direct = new HashSet<string>(record.Dependencies, StringComparer.OrdinalIgnoreCase);
        IndirectMissing = graph is null || record.Unreadable ? []
            : graph.MissingDependencies(record).Where(r => !direct.Contains(r)).Select(r => PackageDetailViewModel.Link(r, null, graph, open)).ToList();
        HasDependencyCheck = graph is not null;
        EnlargeCommand = new RelayCommand(() => Pane.Enlarge(Thumbnail?.Image, Title, Thumbnail?.LoadLarge));
    }

    public InboxRowViewModel Row { get; }

    /// <summary>U2-4: the remembered tab and the enlarged preview, shared with the other screens.</summary>
    public DetailPaneState Pane { get; init; } = new();

    public ICommand EnlargeCommand { get; }

    public ThumbnailViewModel? Thumbnail => Row.Thumbnail;

    /// <summary>The package's full name; the file name for one whose name isn't Creator.Package.Version.</summary>
    public string Title => Row.Record.FullName ?? Row.FileName;

    public string ByCreator => string.IsNullOrEmpty(Row.Record.Creator) ? "" : $"by {Row.Record.Creator}";

    public object BadgeSource => Row;

    /// <summary>"v3 · 80 MB".</summary>
    public string HeaderLine => Row.Record.Version is { } v ? $"v{v} · {Row.SizeText}" : Row.SizeText;

    public string? UnreadableReason => Row.Record.Unreadable ? Row.Record.Reason ?? "The package couldn't be read." : null;

    /// <summary>What it needs, checked against what is installed, archived and kept (as in the Library's pane).</summary>
    public IReadOnlyList<PackageLinkViewModel> Dependencies { get; }

    public IReadOnlyList<PackageLinkViewModel> IndirectMissing { get; }

    public bool HasIndirectMissing => IndirectMissing.Count > 0;

    /// <summary>False when no index was given to check against (the line and tab then say nothing).</summary>
    public bool HasDependencyCheck { get; }

    public int MissingCount => Dependencies.Count(d => d.State != PackageLinkState.Installed) + IndirectMissing.Count;

    /// <summary>
    /// "All dependencies resolved", or neutral notes: the file isn't installed, so a dependency that isn't is no
    /// health problem yet. One that is in the inbox too is said to arrive with the import. No line without a
    /// dependency check (unless the file is unreadable).
    /// </summary>
    public HealthLine? Health => HasDependencyCheck || UnreadableReason is not null
        ? _health ??= DetailHealth.For(UnreadableReason, installed: false, PackageDetailViewModel.MissingLinks(Dependencies, IndirectMissing))
        : null;

    private HealthLine? _health;

    public string? HealthText => Health?.Text;

    public string HealthKind => Health?.Kind ?? "";

    public string DependenciesTabHeader => $"Dependencies ({Dependencies.Count:N0})";

    public string DependenciesHeader => Dependencies.Count == 0 && IndirectMissing.Count == 0 ? "Dependencies · none"
        : MissingCount == 0 ? $"Dependencies · {Dependencies.Count:N0}" : $"Dependencies · {Dependencies.Count:N0}, {MissingCount:N0} missing";

    public string PackageId => Row.Record.PackageId ?? Row.FileName;

    public string VersionText => Row.Record.Version is { } v ? $"v{v}" : "";

    public string? License => string.IsNullOrWhiteSpace(Row.Record.LicenseType) ? null : Row.Record.LicenseType;

    public string Modified => Row.Record.ModifiedUtc == default ? "" : Row.Record.ModifiedUtc.ToLocalTime().ToString("g");

    public string FilePath => Row.Record.Path;

    public string? Description => string.IsNullOrWhiteSpace(Row.Record.Description) ? null : Row.Record.Description.Trim();

    public bool HasDescription => Description is not null;

    /// <summary>"1 look · 2 hair"; null when the file wasn't read.</summary>
    public string? Contents => PackageDetailViewModel.ContentsText(Row.Record.Content);

    public bool HasComparison => Row.Item.SameName.Count > 0;

    /// <summary>This file first, then the copies with the same name.</summary>
    public IReadOnlyList<InboxCopyViewModel> Copies
    {
        get => _copies;
        private set => SetProperty(ref _copies, value);
    }

    private async Task HashAsync(IReadOnlyList<IndexRecord> records, Func<string, string> hash)
    {
        var hashes = await Task.Run(() => records.Select(r => TryHash(r.Path, hash)).ToList());
        var inboxHash = hashes[0];
        Copies = records.Select((r, i) => new InboxCopyViewModel(r, i == 0, hashes[i], i > 0 && hashes[i] is not null && hashes[i] == inboxHash)).ToList();
    }

    private static string? TryHash(string path, Func<string, string> hash)
    {
        try
        {
            return hash(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}

/// <summary>One file in the comparison: this inbox file or a same-name copy.</summary>
public sealed class InboxCopyViewModel
{
    public InboxCopyViewModel(IndexRecord record, bool isInbox, string? sha256, bool identical = false)
    {
        Record = record;
        IsInbox = isInbox;
        Sha256 = sha256;
        IsIdentical = identical;
    }

    public IndexRecord Record { get; }

    public bool IsInbox { get; }

    public bool IsIdentical { get; }

    public string? Sha256 { get; }

    /// <summary>"This file", "AddonPackages", "Archive" or "Archive re-upload".</summary>
    public string Where => IsInbox ? "This file" : Record.IsReupload ? "Archive re-upload" : PackageRowViewModel.LocationName(Record.Location);

    public string SizeText => $"{Record.Size:N0} bytes";

    public string Modified => Record.ModifiedUtc == default ? "" : Record.ModifiedUtc.ToLocalTime().ToString("g");

    /// <summary>The first 12 characters of the SHA-256, "…" while it is being computed.</summary>
    public string HashText => Sha256 is null ? "…" : Sha256[..Math.Min(12, Sha256.Length)].ToLowerInvariant();

    public string? HashToolTip => Sha256;
}
