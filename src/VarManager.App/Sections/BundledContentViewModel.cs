using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Debloat;
using VarManager.Core.Index;

namespace VarManager.App.Sections;

/// <summary>One bundled item in the detail pane: what it is, and where its original is.</summary>
public sealed class BundledItemViewModel
{
    public BundledItemViewModel(BundledItem item, string lookCreator, Action<IndexRecord> open, Action<string>? openUrl = null)
    {
        Item = item;
        OpenOriginalCommand = (item.Original ?? item.Archived) is { } original ? new RelayCommand(() => open(original)) : null;
        HubSearchUrl = HubSearch.Url(item);
        SearchHubCommand = HubSearchUrl is { } url && openUrl is not null ? new RelayCommand(() => openUrl(url)) : null;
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

    /// <summary>The Hub search for an item with no original installed (D14-9); null for the rest.</summary>
    public string? HubSearchUrl { get; }

    /// <summary>Opens <see cref="HubSearchUrl"/> in the browser; null when there is none.</summary>
    public ICommand? SearchHubCommand { get; }

    public bool CanSearchHub => SearchHubCommand is not null;

    internal static string KindName(AssetKind kind) => kind switch
    {
        AssetKind.Hair => "Hair",
        AssetKind.Clothing => "Clothing",
        AssetKind.Morph => "Morph",
        _ => "Texture",
    };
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
        Action<bool>? setAccepted = null)
    {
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
        : _report.Items.Count == 0 ? "The package carries no hair, clothing, morphs or textures."
        : _report.CanDebloat.Count > 0 ? $"De-bloat removes the {(_report.CanDebloat.Count == 1 ? "item" : $"{_report.CanDebloat.Count:N0} items")} with an original installed ({Formatting.Bytes(_report.CanDebloatSize)}) and points the look at the originals."
        : null);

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
