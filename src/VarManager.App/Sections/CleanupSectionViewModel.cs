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

    public const string UnusedGroup = "Disable · unused";
    public const string OldVersionsGroup = "Disable · old versions";

    private readonly Func<(PackageIndex Index, OwnContentIndex Own, Func<IndexRecord, LookVerdict> Look)> _source;
    private readonly Func<IReadOnlyList<IndexRecord>, string, Task<string>>? _disable;
    private readonly Func<IReadOnlyList<DuplicateGroup>, Task<string>>? _removeExtras;
    private IReadOnlyList<CleanupRowViewModel> _unused = [];
    private IReadOnlyList<CleanupRowViewModel> _oldVersions = [];
    private IReadOnlyList<DuplicateRowViewModel> _duplicates = [];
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

    /// <summary>"Disable 3 selected" or "Remove extras of 3 selected".</summary>
    public string StageSelectedText => _list == CleanupList.Duplicates
        ? $"Remove extras of {CheckedCount:N0} selected"
        : $"Disable {CheckedCount:N0} selected";

    /// <summary>"Disable all 12" or "Remove all extras".</summary>
    public string StageAllText => _list == CleanupList.Duplicates ? "Remove all extras" : $"Disable all {CurrentCount:N0}";

    public ICommand StageSelectedCommand { get; }

    public ICommand StageAllCommand { get; }

    /// <summary>Ticks every row of the list shown, or none when all are ticked.</summary>
    public ICommand ToggleAllCommand { get; }

    public ICommand DismissNoticeCommand { get; }

    public ICommand OpenPendingCommand { get; }

    private bool CanStage => !_isStaging && (_list == CleanupList.Duplicates ? _removeExtras is not null : _disable is not null);

    /// <summary>What the last action staged, shown above the list until dismissed.</summary>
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
        Duplicates = duplicates.Select(d => new DuplicateRowViewModel(d, ticked.Contains(d.FullName), RaiseCounts)).ToList();
        IsLoading = false;
        OnPropertyChanged(nameof(CurrentRows));
        OnPropertyChanged(nameof(UnusedText));
        OnPropertyChanged(nameof(OldVersionsText));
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
                if (groups.Count > 0)
                    Notice = await _removeExtras!(groups);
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

/// <summary>A duplicate: every copy with the one kept marked, the space the extras take, and its tick.</summary>
public sealed class DuplicateRowViewModel : ObservableObject
{
    private readonly Action _changed;
    private bool _isChecked;

    public DuplicateRowViewModel(DuplicateGroup group, bool isChecked, Action changed)
    {
        Group = group;
        _isChecked = isChecked;
        _changed = changed;
        Copies = group.Copies
            .Select(c => new DuplicateCopyLine(c.Path, Formatting.Bytes(c.Size), c == group.Keep))
            .ToList();
    }

    public DuplicateGroup Group { get; }

    public string FullName => Group.FullName;

    public IReadOnlyList<DuplicateCopyLine> Copies { get; }

    /// <summary>"2 extra copies · 120 MB · identical" (or "not compared yet").</summary>
    public string Summary
    {
        get
        {
            var extras = Group.Extras.Count;
            var copies = extras == 1 ? "1 extra copy" : $"{extras:N0} extra copies";
            return $"{copies} · {Formatting.Bytes(Group.ExtraSize)} · {(Group.KnownIdentical ? "identical" : "not compared yet")}";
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
}

/// <summary>One copy of a duplicate: its path and size, and whether it is the one kept.</summary>
public sealed record DuplicateCopyLine(string Path, string SizeText, bool IsKeep)
{
    public string Text => IsKeep ? $"Keep · {Path}" : $"Remove · {Path}";
}
