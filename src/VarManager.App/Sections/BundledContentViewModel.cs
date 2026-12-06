using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Debloat;
using VarManager.Core.Index;

namespace VarManager.App.Sections;

/// <summary>One bundled item in the detail pane: what it is, and where its original is.</summary>
public sealed class BundledItemViewModel : ObservableObject
{
    private readonly Func<BundledItem, Task<string>>? _extract;
    private string? _extractNotice;

    /// <param name="extract">Stages extracting the item to the VaM folder (R1-6) and says what happened; null when it can't be offered.</param>
    public BundledItemViewModel(BundledItem item, string lookCreator, Action<IndexRecord> open, Action<string>? openUrl = null,
        Func<BundledItem, Task<string>>? extract = null)
    {
        Item = item;
        _extract = extract;
        if (extract is not null && ExtractPlanner.CanExtract(item.Item) && item.Status != MatchStatus.Matched)
            ExtractCommand = new RelayCommand(() => _ = ExtractAsync());
        OpenOriginalCommand = (item.Original ?? item.Archived) is { } original ? new RelayCommand(() => open(original)) : null;
        Status = item switch
        {
            { Status: MatchStatus.Matched } => $"Original installed: {item.Original!.FullName}",
            { Status: MatchStatus.Modified } => "Differs from the installed original, so it stays bundled",
            { IsOwn: true } => $"Made by {lookCreator} for this look",
            { Archived: { } archived } => $"Original in your archive: {archived.FullName}. Open it to restore it",
            { Creator: { } creator, CreatorKnown: true } => $"No original installed · by {creator}",
            { Creator: { } creator } => $"No original installed · probably by {creator}",
            _ => "No original installed",
        };
    }

    public BundledItem Item { get; }

    public string Name => Item.Name;

    /// <summary>"Hair · 412 KB".</summary>
    public string KindText => $"{KindName(Item.Item.Kind)} · {Formatting.Bytes(Item.Size)}";

    public string Status { get; }

    public bool CanDebloat => Item.Status == MatchStatus.Matched;

    /// <summary>The item's files as written in the package.</summary>
    public string ToolTip => string.Join(Environment.NewLine, Item.Item.Files);

    /// <summary>Opens the installed or archived original; null when there is none.</summary>
    public ICommand? OpenOriginalCommand { get; }

    public bool CanOpenOriginal => OpenOriginalCommand is not null;

    /// <summary>
    /// Stages copying a morph (.vmi with its .vmb) or texture to the same path in the VaM folder (R1-6),
    /// so other looks can use it once the package is archived. Null for hair and clothing, and for an
    /// item whose original is installed already.
    /// </summary>
    public ICommand? ExtractCommand { get; }

    public bool CanExtract => ExtractCommand is not null;

    /// <summary>"Extract to VaM" with where it goes, for the button's tooltip.</summary>
    public string ExtractToolTip =>
        $"Stage copying {(Item.Item.Files.Count == 1 ? "this file" : $"its {Item.Item.Files.Count} files")} to {Path.GetDirectoryName(Item.Item.Key.Replace('/', Path.DirectorySeparatorChar))} in your VaM folder, "
        + "so any look can use it. The package keeps its copy, and nothing is overwritten. Nothing changes until you apply it on the Pending screen.";

    /// <summary>What the last Extract did; null until it is pressed.</summary>
    public string? ExtractNotice
    {
        get => _extractNotice;
        private set
        {
            if (SetProperty(ref _extractNotice, value))
                OnPropertyChanged(nameof(HasExtractNotice));
        }
    }

    public bool HasExtractNotice => _extractNotice is not null;

    public async Task ExtractAsync()
    {
        if (_extract is null)
            return;
        ExtractNotice = await _extract(Item);
    }

    internal static string KindName(AssetKind kind) => kind switch
    {
        AssetKind.Hair => "Hair",
        AssetKind.Clothing => "Clothing",
        AssetKind.Morph => "Morph",
        _ => "Texture",
    };
}

/// <summary>A preset file the look carries, listed in the Presets folder (R1-5).</summary>
public sealed class BundlePresetViewModel(string path)
{
    public string Name => Path.GetFileNameWithoutExtension(path);

    public string ToolTip => path;
}

/// <summary>A folder in the bundled content view (R1-5): "Morphs · 12", collapsed until opened.</summary>
public sealed class BundleFolderViewModel : ObservableObject
{
    private bool _isExpanded;

    private readonly Func<string, IReadOnlyList<BundledItem>, Task<string>>? _extractAll;
    private string? _extractNotice;

    /// <param name="extractAll">Stages extracting every extractable item below (R1-9), given the folder name; null when it can't be offered.</param>
    public BundleFolderViewModel(BundleFolder folder, Func<BundledItem, BundledItemViewModel> item, Func<string, IReadOnlyList<BundledItem>, Task<string>>? extractAll = null)
    {
        Name = folder.Name;
        Count = folder.Count;
        _extractAll = extractAll;
        Children =
        [
            .. folder.Folders.Select(f => (object)new BundleFolderViewModel(f, item, extractAll)),
            .. folder.Items.Select(i => (object)item(i)),
            .. folder.Presets.Select(p => (object)new BundlePresetViewModel(p)),
        ];
        Extractable = Children.SelectMany(c => c switch
        {
            BundleFolderViewModel f => f.Extractable,
            BundledItemViewModel { CanExtract: true } i => [i.Item],
            _ => (IReadOnlyList<BundledItem>)[],
        }).ToList();
        if (extractAll is not null && Extractable.Count > 0)
            ExtractAllCommand = new RelayCommand(() => _ = ExtractAllAsync());
    }

    /// <summary>The morphs and textures below that Extract to VaM is offered for.</summary>
    public IReadOnlyList<BundledItem> Extractable { get; }

    /// <summary>Right-click "Extract to VaM" (R1-9): every morph and texture below, at once.</summary>
    public ICommand? ExtractAllCommand { get; }

    public bool CanExtractAll => ExtractAllCommand is not null;

    /// <summary>"Stage extracting 13 items to the same paths in your VaM folder".</summary>
    public string ExtractAllToolTip => Extractable.Count == 1
        ? "Stage extracting the 1 item here to the same path in your VaM folder"
        : $"Stage extracting the {Extractable.Count:N0} items here to the same paths in your VaM folder";

    /// <summary>What the last Extract to VaM on this folder did, shown at the top of the open folder.</summary>
    public string? ExtractNotice
    {
        get => _extractNotice;
        private set
        {
            if (SetProperty(ref _extractNotice, value))
                OnPropertyChanged(nameof(HasExtractNotice));
        }
    }

    public bool HasExtractNotice => _extractNotice is not null;

    public async Task ExtractAllAsync()
    {
        if (_extractAll is null)
            return;
        ExtractNotice = await _extractAll(Name, Extractable);
        IsExpanded = true;
    }

    public string Name { get; }

    public int Count { get; }

    /// <summary>"Morphs · 12".</summary>
    public string Header => $"{Name} · {Count:N0}";

    /// <summary>Subfolders, then items, then preset files.</summary>
    public IReadOnlyList<object> Children { get; }

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }
}

/// <summary>
/// "Bundled content" in a look's detail pane (D14-7): the hair, clothing, morphs and textures the
/// package carries, which have an identical original installed (de-bloat removes those), which differ
/// from it, which other creators' items aren't installed, and what the look's creator made for it.
/// Worked out off the UI thread when the pane opens; the first check reads every installed package.
/// </summary>
public sealed class BundledContentViewModel : ObservableObject
{
    private readonly IndexRecord _look;
    private readonly Func<IndexRecord, Task<BundleReport>> _load;
    private readonly Action<IndexRecord> _open;
    private readonly Action<string>? _openUrl;
    private readonly Action<bool>? _setAccepted;
    private readonly Func<BundledItem, Task<string>>? _extract;
    private readonly Func<string, IReadOnlyList<BundledItem>, Task<string>>? _extractAll;
    private BundleReport? _report;
    private string? _problem;
    private bool _accepted;

    /// <param name="accepted">The user switched the "Can be de-bloated" badge off for this look (D14-8).</param>
    /// <param name="setAccepted">Saves that choice; null when it can't be kept.</param>
    public BundledContentViewModel(
        IndexRecord look,
        Func<IndexRecord, Task<BundleReport>> load,
        Action<IndexRecord> open,
        Action<string>? openUrl = null,
        bool accepted = false,
        Action<bool>? setAccepted = null,
        Func<IndexRecord, BundledItem, Task<string>>? extract = null,
        Func<IndexRecord, string, IReadOnlyList<BundledItem>, Task<string>>? extractAll = null)
    {
        _extract = extract is null ? null : item => extract(look, item);
        _extractAll = extractAll is null ? null : (folder, items) => extractAll(look, folder, items);
        _look = look;
        _load = load;
        _open = open;
        _openUrl = openUrl;
        _accepted = accepted;
        _setAccepted = setAccepted;
    }

    /// <summary>The look's "Can be de-bloated" badge is on; off when its bundled content can't be helped (D14-8).</summary>
    public bool ShowBadge
    {
        get => !_accepted;
        set
        {
            if (_accepted != value)
                return;
            _accepted = !value;
            _setAccepted?.Invoke(_accepted);
            OnPropertyChanged();
        }
    }

    /// <summary>The badge switch is offered when there is something to de-bloat, or the badge is already off.</summary>
    public bool CanSwitchBadge => _setAccepted is not null && (CanDebloat || _accepted);

    public bool IsLoading => _report is null && _problem is null;

    /// <summary>"Bundled content · 2 can be de-bloated, 5 not installed elsewhere".</summary>
    public string Header
    {
        get
        {
            if (_report is null)
                return _problem is null ? "Bundled content · checking…" : "Bundled content";
            if (_report.Items.Count == 0)
                return "Bundled content · none";
            var parts = new List<string>();
            if (_report.CanDebloat.Count > 0)
                parts.Add($"{_report.CanDebloat.Count:N0} can be de-bloated");
            if (_report.Differs.Count > 0)
                parts.Add($"{_report.Differs.Count:N0} differ");
            var archived = _report.NotInstalled.Count(i => i.Archived is not null);
            if (archived > 0)
                parts.Add($"{archived:N0} in your archive");
            if (_report.NotInstalled.Count > archived)
                parts.Add($"{_report.NotInstalled.Count - archived:N0} not installed elsewhere");
            if (parts.Count == 0)
                parts.Add("all made for this look");
            return "Bundled content · " + string.Join(", ", parts);
        }
    }

    /// <summary>What the list means, or why it couldn't be worked out.</summary>
    public string? Summary => _problem
        ?? (_report is null ? "Comparing what the look carries with your installed packages, then your archive for anything not installed. The first check reads every package and can take a while."
        : _report.Items.Count == 0 && _report.Contents.Presets.Count == 0 ? "The package carries no hair, clothing, morphs, textures or presets."
        : _report.CanDebloat.Count > 0 ? $"De-bloat removes the {(_report.CanDebloat.Count == 1 ? "item" : $"{_report.CanDebloat.Count:N0} items")} with an original installed ({Formatting.Bytes(_report.CanDebloatSize)}) and points the look at the originals."
        : null);

    /// <summary>All bundled content in folders by what it is (R1-5); what the pane shows.</summary>
    public IReadOnlyList<BundleFolderViewModel> Folders { get; private set; } = [];

    public bool HasFolders => Folders.Count > 0;

    /// <summary>Every item but the look's own, the ones de-bloat removes first.</summary>
    public IReadOnlyList<BundledItemViewModel> Items { get; private set; } = [];

    /// <summary>What the look's creator made for it, listed under an expander.</summary>
    public IReadOnlyList<BundledItemViewModel> OwnItems { get; private set; } = [];

    public bool HasItems => Items.Count > 0;

    public bool HasOwnItems => OwnItems.Count > 0;

    /// <summary>"12 items made by AQ for this look".</summary>
    public string OwnHeader => OwnItems.Count == 1 ? $"1 item made by {_look.Creator} for this look" : $"{OwnItems.Count:N0} items made by {_look.Creator} for this look";

    public bool CanDebloat => _report?.CanDebloat.Count > 0;

    public async Task LoadAsync()
    {
        try
        {
            var report = await _load(_look);
            var creator = _look.Creator ?? "its creator";
            Items = report.Items.Where(i => !(i.Status == MatchStatus.Unmatched && i.IsOwn))
                .OrderBy(i => i.Status)
                .ThenBy(i => i.Item.Kind)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .Select(i => new BundledItemViewModel(i, creator, _open, _openUrl))
                .ToList();
            Folders = BundleTree.Build(report, report.Contents)
                .Select(f => new BundleFolderViewModel(f, i => new BundledItemViewModel(i, creator, _open, extract: _extract), _extractAll))
                .ToList();
            OwnItems = report.Own
                .OrderBy(i => i.Item.Kind)
                .ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)
                .Select(i => new BundledItemViewModel(i, creator, _open))
                .ToList();
            _report = report;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            _problem = $"The package couldn't be read: {ex.Message}";
        }
        OnPropertyChanged(string.Empty);
    }
}
