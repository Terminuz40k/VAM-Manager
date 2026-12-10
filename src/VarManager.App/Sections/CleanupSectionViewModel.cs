using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Shell;
using VarManager.Core.Cleanup;
using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Shared;

namespace VarManager.App.Sections;

public enum CleanupList
{
    Unused,
    OldVersions,
    Duplicates,
}

/// <summary>
/// The Cleanup section (D9-5): unused packages, old versions and duplicates, each a list to tick.
/// Unused and old versions are staged as Disable (D8: archived first, deleted against the verified
/// copy); duplicates as removal of the extra copies. Everything goes through the pending queue.
/// The lists are worked out off the UI thread, again whenever the library, your own content or
/// your look choices change while the section is shown, or the next time it is opened.
/// </summary>
public sealed class CleanupSectionViewModel : SectionViewModel
{
    public const string SectionKey = "cleanup";

    public const string UnusedGroup = "Archive · unused";
    public const string OldVersionsGroup = "Archive · old versions";

    private readonly Func<(PackageIndex Index, OwnContentIndex Own, Func<IndexRecord, LookVerdict> Look)> _source;
    private readonly Func<IReadOnlyList<IndexRecord>, string, Task<string>>? _disable;
    private readonly Func<IReadOnlyList<DuplicateGroup>, Task<string>>? _removeExtras;
    private IReadOnlyList<CleanupRowViewModel> _unused = [];
    private IReadOnlyList<CleanupRowViewModel> _oldVersions = [];
    private IReadOnlyList<DuplicateRowViewModel> _duplicates = [];
    private readonly Dictionary<string, string> _chosenKeep = new(StringComparer.OrdinalIgnoreCase);
    private CleanupList _list;
    private bool _stale = true;
    private bool _isLoading;
    private bool _isStaging;
    private string? _notice;
    private int _loadVersion;

    /// <param name="source">The current index, your own content and the look verdict with overrides.</param>
    /// <param name="disable">Stages Disable for the records under the given Pending group; returns what happened.</param>
    /// <param name="removeExtras">Stages removal of the extra copies of the groups; returns what happened.</param>
    public CleanupSectionViewModel(
        Func<(PackageIndex Index, OwnContentIndex Own, Func<IndexRecord, LookVerdict> Look)> source,
        Func<IReadOnlyList<IndexRecord>, string, Task<string>>? disable = null,
        Func<IReadOnlyList<DuplicateGroup>, Task<string>>? removeExtras = null)
        : base(SectionKey, "Cleanup", "")
    {
        Description = "Unused packages, old versions and duplicates to archive or remove. Nothing changes until you apply it on the Pending screen.";
        _source = source;
        _disable = disable;
        _removeExtras = removeExtras;
        StageSelectedCommand = new RelayCommand(() => _ = StageAsync(selectedOnly: true), () => CanStage && CheckedCount > 0);
        StageAllCommand = new RelayCommand(() => _ = StageAsync(selectedOnly: false), () => CanStage && CurrentCount > 0);
        ToggleAllCommand = new RelayCommand(ToggleAll, () => CurrentCount > 0);
        DismissNoticeCommand = new RelayCommand(() => Notice = null);
        OpenPendingCommand = new RelayCommand(() => Navigate(PendingSectionViewModel.SectionKey));
    }

    public IReadOnlyList<CleanupRowViewModel> Unused
    {
        get => _unused;
        private set => SetProperty(ref _unused, value);
    }

    public IReadOnlyList<CleanupRowViewModel> OldVersions
    {
        get => _oldVersions;
        private set => SetProperty(ref _oldVersions, value);
    }

    public IReadOnlyList<DuplicateRowViewModel> Duplicates
    {
        get => _duplicates;
        private set => SetProperty(ref _duplicates, value);
    }

    /// <summary>The list shown; remembered while the app runs.</summary>
    public CleanupList List
    {
        get => _list;
        set
        {
            if (!SetProperty(ref _list, value))
                return;
            OnPropertyChanged(nameof(IsUnused));
            OnPropertyChanged(nameof(IsOldVersions));
            OnPropertyChanged(nameof(IsDuplicates));
            OnPropertyChanged(nameof(IsPackageList));
            OnPropertyChanged(nameof(CurrentRows));
            RaiseCounts();
        }
    }

    public bool IsUnused
    {
        get => _list == CleanupList.Unused;
        set
        {
            if (value)
                List = CleanupList.Unused;
        }
    }

    public bool IsOldVersions
    {
        get => _list == CleanupList.OldVersions;
        set
        {
            if (value)
                List = CleanupList.OldVersions;
        }
    }

    public bool IsDuplicates
    {
        get => _list == CleanupList.Duplicates;
        set
        {
            if (value)
                List = CleanupList.Duplicates;
        }
    }

    /// <summary>Unused or old versions: a list of packages (duplicates are groups of copies).</summary>
    public bool IsPackageList => _list != CleanupList.Duplicates;

    /// <summary>The package rows of the list shown; empty for duplicates.</summary>
    public IReadOnlyList<CleanupRowViewModel> CurrentRows => _list switch
    {
        CleanupList.Unused => _unused,
        CleanupList.OldVersions => _oldVersions,
        _ => [],
    };

    /// <summary>"Unused · 12 · 3.4 GB".</summary>
    public string UnusedText => $"Unused · {_unused.Count:N0} · {Formatting.Bytes(_unused.Sum(r => r.Item.Size))}";

    public string OldVersionsText => $"Old versions · {_oldVersions.Count:N0} · {Formatting.Bytes(_oldVersions.Sum(r => r.Item.Size))}";

    /// <summary>"Duplicates · 3 · 120 MB to free".</summary>
    public string DuplicatesText => $"Duplicates · {_duplicates.Count:N0} · {Formatting.Bytes(_duplicates.Sum(d => d.Group.ExtraSize))} to free";

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Nothing in the list shown, once it is worked out.</summary>
    public bool IsEmpty => !_isLoading && CurrentCount == 0;

    public string EmptyText => _list switch
    {
        CleanupList.Unused => "Nothing unused: every installed package is a look or is used by something.",
        CleanupList.OldVersions => "No old versions: only the newest version of each package is installed, or older ones are referenced exactly.",
        _ => "No duplicates: every package is installed once.",
    };

    private int CurrentCount => _list == CleanupList.Duplicates ? _duplicates.Count : CurrentRows.Count;

    /// <summary>How many rows of the list shown are ticked.</summary>
    public int CheckedCount => _list == CleanupList.Duplicates ? _duplicates.Count(d => d.IsChecked) : CurrentRows.Count(r => r.IsChecked);

    /// <summary>"Archive 3 selected" or "Remove extras of 3 selected".</summary>
    public string StageSelectedText => _list == CleanupList.Duplicates
        ? $"Remove extras of {CheckedCount:N0} selected"
        : $"Archive {CheckedCount:N0} selected";

    /// <summary>"Archive all 12" or "Remove all extras".</summary>
    public string StageAllText => _list == CleanupList.Duplicates ? "Remove all extras" : $"Archive all {CurrentCount:N0}";

    public ICommand StageSelectedCommand { get; }

    public ICommand StageAllCommand { get; }

    /// <summary>Ticks every row of the list shown, or none when all are ticked.</summary>
    public ICommand ToggleAllCommand { get; }

    public ICommand DismissNoticeCommand { get; }

    public ICommand OpenPendingCommand { get; }

    private bool CanStage => !_isStaging && (_list == CleanupList.Duplicates ? _removeExtras is not null : _disable is not null);

    /// <summary>What the last action staged, shown above the list until dismissed.</summary>
    protected override void ShowNotice(string text) => Notice = text;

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

    private Func<Task<string>>? _sortLibrary;
    private ICommand? _sortLibraryCommand;

    /// <summary>
    /// D16-1: stages sorting the whole library into folders (installed packages into
    /// AddonPackages\Type\Creator, archived ones into Archive\Creator) and says what happened. Set by the app.
    /// </summary>
    public Func<Task<string>>? SortLibraryStager
    {
        get => _sortLibrary;
        set
        {
            _sortLibrary = value;
            OnPropertyChanged(nameof(CanSortLibrary));
        }
    }

    /// <summary>Sort into folders is offered here.</summary>
    public bool CanSortLibrary => _sortLibrary is not null;

    public ICommand SortLibraryCommand => _sortLibraryCommand ??= new RelayCommand(() => _ = SortLibraryAsync(), () => _sortLibrary is not null && !_isStaging);

    public async Task SortLibraryAsync()
    {
        if (_sortLibrary is null || _isStaging)
            return;
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            Notice = await _sortLibrary();
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Something the lists depend on changed: work them out again now if shown, else when next opened.</summary>
    public void Invalidate()
    {
        _stale = true;
        if (IsSelected)
            _ = LoadAsync();
    }

    public override void OnActivated()
    {
        base.OnActivated();
        if (_stale)
            _ = LoadAsync();
    }

    /// <summary>Works the three lists out off the UI thread; ticks are kept by path.</summary>
    public async Task LoadAsync()
    {
        _stale = false;
        var version = ++_loadVersion;
        IsLoading = true;
        OnPropertyChanged(nameof(IsEmpty));
        var (index, own, look) = _source();
        var (unused, old, duplicates) = await Task.Run(() =>
        {
            var analyzer = new CleanupAnalyzer(index, own);
            return (analyzer.Unused(look), analyzer.OldVersions(), analyzer.Duplicates());
        });
        if (version != _loadVersion)
            return;

        var ticked = Unused.Concat(OldVersions).Where(r => r.IsChecked).Select(r => r.Item.Record.Path)
            .Concat(Duplicates.Where(d => d.IsChecked).Select(d => d.Group.FullName))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        Unused = unused.Select(i => new CleanupRowViewModel(i, ticked.Contains(i.Record.Path), RaiseCounts)).ToList();
        OldVersions = old.Select(i => new CleanupRowViewModel(i, ticked.Contains(i.Record.Path), RaiseCounts)).ToList();
        Duplicates = duplicates.Select(d => new DuplicateRowViewModel(Chosen(d), ticked.Contains(d.FullName), RaiseCounts, KeepChosen)).ToList();
        IsLoading = false;
        OnPropertyChanged(nameof(CurrentRows));
        OnPropertyChanged(nameof(UnusedText));
        OnPropertyChanged(nameof(OldVersionsText));
        OnPropertyChanged(nameof(DuplicatesText));
        RaiseCounts();
    }

    /// <summary>The group with the copy you picked earlier kept, while that copy is still there.</summary>
    private DuplicateGroup Chosen(DuplicateGroup group) =>
        _chosenKeep.TryGetValue(group.FullName, out var path) && group.Copies.FirstOrDefault(c => string.Equals(c.Path, path, StringComparison.OrdinalIgnoreCase)) is { } copy
            ? group.WithKeep(copy)
            : group;

    private void KeepChosen(DuplicateGroup group)
    {
        _chosenKeep[group.FullName] = group.Keep!.Path;
        OnPropertyChanged(nameof(DuplicatesText));
        RaiseCounts();
    }

    private void ToggleAll()
    {
        if (_list == CleanupList.Duplicates)
        {
            var tick = _duplicates.Any(d => !d.IsChecked);
            foreach (var d in _duplicates)
                d.IsChecked = tick;
        }
        else
        {
            var tick = CurrentRows.Any(r => !r.IsChecked);
            foreach (var r in CurrentRows)
                r.IsChecked = tick;
        }
    }

    private async Task StageAsync(bool selectedOnly)
    {
        if (!CanStage)
            return;
        _isStaging = true;
        RelayCommand.RaiseCanExecuteChanged();
        try
        {
            if (_list == CleanupList.Duplicates)
            {
                var groups = _duplicates.Where(d => !selectedOnly || d.IsChecked).Select(d => d.Group).ToList();
                var undecided = groups.Count(g => g.NeedsChoice);
                groups.RemoveAll(g => g.NeedsChoice);
                var notices = new List<string>();
                if (groups.Count > 0)
                    notices.Add(await _removeExtras!(groups));
                if (undecided > 0)
                    notices.Add(undecided == 1 ? "1 skipped: pick the copy to keep first" : $"{undecided:N0} skipped: pick the copy to keep first");
                if (notices.Count > 0)
                    Notice = string.Join(" · ", notices);
            }
            else
            {
                var records = CurrentRows.Where(r => !selectedOnly || r.IsChecked).Select(r => r.Item.Record).ToList();
                if (records.Count > 0)
                    Notice = await _disable!(records, _list == CleanupList.Unused ? UnusedGroup : OldVersionsGroup);
            }
        }
        finally
        {
            _isStaging = false;
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(StageSelectedText));
        OnPropertyChanged(nameof(StageAllText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        RelayCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>An unused package or old version: name, size, why it is listed, and its tick.</summary>
public sealed class CleanupRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private bool _isChecked;

    public CleanupRowViewModel(CleanupItem item, bool isChecked, Action changed)
    {
        Item = item;
        _isChecked = isChecked;
        _changed = changed;
    }

    public CleanupItem Item { get; }

    public string Name => Item.Record.FullName ?? System.IO.Path.GetFileName(Item.Record.Path);

    public string SizeText => Formatting.Bytes(Item.Size);

    public string Reason => Item.Reason;

    public string Path => Item.Record.Path;

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
                _changed();
        }
    }
}

/// <summary>
/// A duplicate: every copy with the one kept marked, the space the extras take, and its tick. Each
/// copy can be picked as the one to keep; a tie at the deepest folder waits for that pick.
/// </summary>
public sealed class DuplicateRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private readonly Action<DuplicateGroup>? _chosen;
    private DuplicateGroup _group;
    private IReadOnlyList<DuplicateCopyLine> _copies = [];
    private bool _isChecked;

    /// <param name="chosen">Called after you pick a copy to keep, with the group keeping it.</param>
    public DuplicateRowViewModel(DuplicateGroup group, bool isChecked, Action changed, Action<DuplicateGroup>? chosen = null)
    {
        _group = group;
        _isChecked = isChecked;
        _changed = changed;
        _chosen = chosen;
        BuildCopies();
    }

    public DuplicateGroup Group => _group;

    public string FullName => _group.FullName;

    public IReadOnlyList<DuplicateCopyLine> Copies
    {
        get => _copies;
        private set => SetProperty(ref _copies, value);
    }

    public bool NeedsChoice => _group.NeedsChoice;

    /// <summary>"2 extra copies · 120 MB · identical" (or "not compared yet"), or what to pick.</summary>
    public string Summary
    {
        get
        {
            if (_group.NeedsChoice)
                return $"{_group.Copies.Count:N0} copies in equally deep folders · pick the one to keep";
            var extras = _group.Extras.Count;
            var copies = extras == 1 ? "1 extra copy" : $"{extras:N0} extra copies";
            return $"{copies} · {Formatting.Bytes(_group.ExtraSize)} · {(_group.KnownIdentical ? "identical" : "not compared yet")}";
        }
    }

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetProperty(ref _isChecked, value))
                _changed();
        }
    }

    /// <summary>Keeps <paramref name="copy"/> instead; the other copies become the extras.</summary>
    public void Keep(IndexRecord copy)
    {
        if (copy == _group.Keep)
            return;
        _group = _group.WithKeep(copy);
        BuildCopies();
        OnPropertyChanged(nameof(Group));
        OnPropertyChanged(nameof(NeedsChoice));
        OnPropertyChanged(nameof(Summary));
        _chosen?.Invoke(_group);
        _changed();
    }

    private void BuildCopies() =>
        Copies = _group.Copies
            .Select(c => new DuplicateCopyLine(c.Path, Formatting.Bytes(c.Size), c == _group.Keep, _group.NeedsChoice, new RelayCommand(() => Keep(c))))
            .ToList();
}

/// <summary>One copy of a duplicate: its path and size, whether it is the one kept, and the command to keep it instead.</summary>
public sealed record DuplicateCopyLine(string Path, string SizeText, bool IsKeep, bool Undecided, ICommand KeepCommand)
{
    public string Text => IsKeep ? $"Keep · {Path}" : Undecided ? Path : $"Remove · {Path}";

    public bool CanKeep => !IsKeep;

    public string KeepText => Undecided ? "Keep this" : "Keep this instead";
}
