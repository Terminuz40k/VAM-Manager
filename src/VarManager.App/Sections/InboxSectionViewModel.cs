using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Index;
using VarManager.Core.Inbox;
using VarManager.Core.Pending;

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
/// </summary>
public sealed class InboxSectionViewModel : SectionViewModel
{
    public const string SectionKey = "inbox";

    private readonly PendingQueue _queue;
    private readonly Func<PackageIndex, IReadOnlyList<InboxItem>> _classify;
    private readonly Func<string?> _archiveRoot;
    private readonly Func<string?> _addonPackages;
    private readonly Func<string, string>? _hash;
    private PackageIndex _index = new();
    private readonly Dictionary<string, InboxAction> _chosen = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<InboxRowViewModel> _rows = [];
    private IReadOnlyList<InboxRowViewModel> _selected = [];
    private string? _notice;
    private bool _isLoading;
    private int _loadVersion;

    /// <param name="classify">Classifies the inbox files of an index; it may hash, so it runs off the UI thread.</param>
    public InboxSectionViewModel(
        PendingQueue queue,
        Func<PackageIndex, IReadOnlyList<InboxItem>> classify,
        Func<string?> archiveRoot,
        Func<string?> addonPackages,
        Func<string, string>? hash = null)
        : base(SectionKey, "Inbox", "")
    {
        _queue = queue;
        _classify = classify;
        _archiveRoot = archiveRoot;
        _addonPackages = addonPackages;
        _hash = hash;
        AddSelectedCommand = new RelayCommand(() => Notice = AddToQueue(_selected), () => _selected.Count > 0 && !_isLoading);
        AddAllCommand = new RelayCommand(() => Notice = AddToQueue(_rows), () => _rows.Count > 0 && !_isLoading);
        DismissNoticeCommand = new RelayCommand(() => Notice = null);
        OpenPendingCommand = new RelayCommand(() => Navigate(PendingSectionViewModel.SectionKey));
        _queue.Changed += (_, _) => RefreshQueued();
    }

    public IReadOnlyList<InboxRowViewModel> Rows
    {
        get => _rows;
        private set
        {
            if (SetProperty(ref _rows, value))
            {
                Badge = value.Count;
                OnPropertyChanged(nameof(IsEmpty));
                OnPropertyChanged(nameof(Summary));
            }
        }
    }

    public bool IsEmpty => _rows.Count == 0 && !_isLoading;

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

    public ICommand DismissNoticeCommand { get; }

    public ICommand OpenPendingCommand { get; }

    /// <summary>What the last add staged, shown above the list until dismissed.</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
                OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => _notice is not null;

    /// <summary>Classifies the inbox off the UI thread; actions chosen earlier are kept by file path.</summary>
    public async Task LoadAsync(PackageIndex index)
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var items = await Task.Run(() => _classify(index));
            if (version != _loadVersion)
                return;
            _index = index;
            foreach (var row in _rows)
                _chosen[row.Path] = row.Action.Action;
            Rows = items.Select(i => new InboxRowViewModel(i, _chosen.GetValueOrDefault(i.Record.Path, InboxActions.Suggested(i.Class)), OnActionChosen)).ToList();
            RefreshQueued();
            SetSelection([]);
        }
        finally
        {
            if (version == _loadVersion)
                IsLoading = false;
        }
    }

    /// <summary>The view's selection; drives the detail pane.</summary>
    public void SetSelection(IReadOnlyList<InboxRowViewModel> rows)
    {
        _selected = rows;
        Detail = rows.Count switch
        {
            0 => null,
            1 => new InboxFileDetailViewModel(rows[0], _hash),
            _ => new InboxSelectionViewModel(rows),
        };
        RelayCommand.RaiseCanExecuteChanged();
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
public sealed class InboxRowViewModel : ObservableObject
{
    private readonly Action<InboxRowViewModel> _chosen;
    private InboxActionOption _action;
    private bool _isQueued;

    public InboxRowViewModel(InboxItem item, InboxAction action, Action<InboxRowViewModel>? chosen = null)
    {
        Item = item;
        _chosen = chosen ?? (_ => { });
        Actions = InboxActions.Allowed(item.Class).Select(InboxActionOption.For).ToList();
        _action = InboxActionOption.For(Actions.Any(a => a.Action == action) ? action : InboxActions.Suggested(item.Class));
    }

    public InboxItem Item { get; }

    public IndexRecord Record => Item.Record;

    public string Path => Item.Record.Path;

    public string FileName => System.IO.Path.GetFileName(Item.Record.Path);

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
                _chosen(this);
        }
    }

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

    public InboxFileDetailViewModel(InboxRowViewModel row, Func<string, string>? hash)
    {
        Row = row;
        var records = new[] { row.Record }.Concat(row.Item.SameName).ToList();
        _copies = records.Select((r, i) => new InboxCopyViewModel(r, i == 0, null)).ToList();
        if (hash is not null && row.Item.SameName.Count > 0)
            _ = HashAsync(records, hash);
    }

    public InboxRowViewModel Row { get; }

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
