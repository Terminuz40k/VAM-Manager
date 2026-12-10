using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using System.Windows.Media;
using VarManager.App.Mvvm;
using VarManager.App.Thumbnails;
using VarManager.Core.TextureSets;
using VarManager.Core.User;

namespace VarManager.App.TextureSets;

/// <summary>
/// What a Texture Studio tab reads of a look (T9-7): the zones it shows and the one map a look must
/// have to be listed. The Brows tab uses the face only, and lists looks with a face diffuse.
/// </summary>
/// <param name="Zones">The zones a row shows, with their maps and resolution ("face: diffuse, normal").</param>
/// <param name="RequiredZone">The zone of the map a set must have to be listed.</param>
/// <param name="RequiredMap">The map type it must have there (a readable file).</param>
public sealed record TextureSetScope(IReadOnlyList<string> Zones, string RequiredZone, string RequiredMap)
{
    /// <summary>Whether a set has a readable file for the required map.</summary>
    public bool Fits(TextureSetEntry entry) =>
        entry.Maps.Any(m => m.Input is not null && m.Zone == RequiredZone && m.Map == RequiredMap);
}

/// <summary>
/// One texture set in a picker (T8-1, for T9-1's body set picker): name, package, zones, resolution,
/// a lazily loaded thumbnail and a favorite star that is saved in user.json at once.
/// </summary>
public sealed class TextureSetItemViewModel : ObservableObject
{
    private readonly UserStore _user;
    private bool _isFavorite;
    private TextureSetScope? _scope;

    public TextureSetItemViewModel(TextureSetEntry entry, UserStore user, Func<TextureSetEntry, CancellationToken, Task<ImageSource?>> loadThumbnail)
    {
        Entry = entry;
        _user = user;
        _isFavorite = entry.IsFavorite;
        Thumbnail = new ThumbnailViewModel(Formatting.Initials(entry.Package?.Creator ?? entry.Label), ct => loadThumbnail(entry, ct));
        ToggleFavoriteCommand = new RelayCommand(() => IsFavorite = !IsFavorite);
    }

    public TextureSetEntry Entry { get; }

    public string Key => Entry.Key;

    public string Label => Entry.Label;

    /// <summary>"Creator.Package" for a set in a package; "Your files" for your own loose content.</summary>
    public string Origin => Entry.Package?.PackageId ?? "Your files";

    /// <summary>
    /// "face, torso, limbs, genitals": the zones it has maps for. With a scope (T9-7), the scope's zones
    /// with their maps instead: "face: diffuse, normal", and what is missing ("no face diffuse").
    /// </summary>
    public string ZonesText
    {
        get
        {
            if (_scope is null)
                return string.Join(", ", Entry.Zones);
            var parts = new List<string>();
            foreach (var zone in _scope.Zones)
            {
                var maps = TextureSlots.Maps.Where(m => Entry.Maps.Any(e => e.Zone == zone && e.Map == m)).ToList();
                parts.Add(maps.Count > 0 ? $"{zone}: {string.Join(", ", maps)}" : $"no {zone} maps");
            }
            if (!_scope.Fits(Entry) && Entry.Maps.Any(m => _scope.Zones.Contains(m.Zone)))
                parts.Add($"no {_scope.RequiredZone} {_scope.RequiredMap}");
            return string.Join(" · ", parts);
        }
    }

    /// <summary>"4096 px", or empty when no map's size is known; with a scope, the largest of the scope's zones only.</summary>
    public string ResolutionText
    {
        get
        {
            var resolution = _scope is null ? Entry.Resolution : Entry.Maps.Where(m => _scope.Zones.Contains(m.Zone)).Max(m => m.Width);
            return resolution is { } r ? r.ToString(CultureInfo.InvariantCulture) + " px" : "";
        }
    }

    /// <summary>Whether the set has what the picker's scope asks for (always, without a scope).</summary>
    public bool FitsScope => _scope?.Fits(Entry) ?? true;

    internal void SetScope(TextureSetScope? scope)
    {
        if (_scope == scope)
            return;
        _scope = scope;
        OnPropertyChanged(nameof(ZonesText));
        OnPropertyChanged(nameof(ResolutionText));
        OnPropertyChanged(nameof(FitsScope));
    }

    public ThumbnailViewModel Thumbnail { get; }

    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value)
                return;
            _user.SetTextureSetFavorite([Key], value);
            // The store's event updates the flag (and the picker's order); set it here too in case nobody listens.
            Refresh(value);
        }
    }

    public ICommand ToggleFavoriteCommand { get; }

    internal void Refresh(bool favorite) => SetProperty(ref _isFavorite, favorite, nameof(IsFavorite));
}

/// <summary>
/// A list of texture sets to pick from (T8-1, hosted by T9-1's Texture Studio): favorites first, then
/// by name, with a text filter. Starring a set saves it in user.json and moves it to the top. The
/// sets come from <see cref="TextureSetCatalog"/>, so the list survives rescans with its favorites.
/// </summary>
public sealed class TextureSetPickerViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<TextureSetEntry>> _load;
    private readonly UserStore _user;
    private readonly Func<TextureSetEntry, CancellationToken, Task<ImageSource?>> _loadThumbnail;
    private List<TextureSetItemViewModel> _all = [];
    private string _filter = "";
    private TextureSetItemViewModel? _selected;
    private TextureSetScope? _scope;

    /// <param name="load">Builds the current sets (<see cref="TextureSetCatalog.Build"/> over the index and your own content).</param>
    public TextureSetPickerViewModel(
        Func<IReadOnlyList<TextureSetEntry>> load,
        UserStore user,
        Func<TextureSetEntry, CancellationToken, Task<ImageSource?>> loadThumbnail)
    {
        _load = load;
        _user = user;
        _loadThumbnail = loadThumbnail;
        _user.TextureSetFavoritesChanged += (_, keys) => OnFavoritesChanged(keys);
        Reload();
    }

    /// <summary>The sets shown: favorites first, then by name, filtered by <see cref="Filter"/>.</summary>
    public ObservableCollection<TextureSetItemViewModel> Items { get; } = [];

    /// <summary>Every set, unfiltered.</summary>
    public int Total => _all.Count;

    /// <summary>
    /// What the tab on screen reads of a look (T9-7), or null for every zone. With a scope the rows show
    /// only its zones, and sets without its required map are hidden, except the selected one, which
    /// stays (marked) so moving between tabs never drops the pick.
    /// </summary>
    public TextureSetScope? Scope
    {
        get => _scope;
        set
        {
            if (_scope == value)
                return;
            _scope = value;
            foreach (var item in _all)
                item.SetScope(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(HiddenCount));
            Apply();
        }
    }

    /// <summary>How many sets the scope hides (0 without one); the selected set, still listed, isn't counted.</summary>
    public int HiddenCount => _scope is null ? 0 : _all.Count(i => !i.FitsScope && !IsSelected(i));

    private bool IsSelected(TextureSetItemViewModel item) =>
        _selected is not null && string.Equals(item.Key, _selected.Key, StringComparison.OrdinalIgnoreCase);

    /// <summary>Text to match in the name, package, character or zones; empty shows all.</summary>
    public string Filter
    {
        get => _filter;
        set
        {
            if (SetProperty(ref _filter, value ?? ""))
                Apply();
        }
    }

    public TextureSetItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
                OnPropertyChanged(nameof(HiddenCount));
        }
    }

    /// <summary>Builds the list again (after a refresh), keeping the selection when the set is still there.</summary>
    public void Reload()
    {
        var selectedKey = _selected?.Key;
        _all = _load()
            .Select(e => new TextureSetItemViewModel(e with { IsFavorite = _user.IsTextureSetFavorite(e.Key) }, _user, _loadThumbnail))
            .ToList();
        foreach (var item in _all)
            item.SetScope(_scope);
        OnPropertyChanged(nameof(Total));
        OnPropertyChanged(nameof(HiddenCount));
        Apply();
        Selected = selectedKey is null ? null : Items.FirstOrDefault(i => string.Equals(i.Key, selectedKey, StringComparison.OrdinalIgnoreCase));
    }

    private void OnFavoritesChanged(IReadOnlyCollection<string> keys)
    {
        var changed = new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase);
        foreach (var item in _all.Where(i => changed.Contains(i.Key)))
            item.Refresh(_user.IsTextureSetFavorite(item.Key));
        Apply();
    }

    private void Apply()
    {
        var selected = _selected;
        var shown = _all
            .Where(i => i.FitsScope || (selected is not null && string.Equals(i.Key, selected.Key, StringComparison.OrdinalIgnoreCase)))
            .Where(Matches)
            .OrderByDescending(i => i.IsFavorite)
            .ThenBy(i => i.Label, StringComparer.OrdinalIgnoreCase)
            .ThenBy(i => i.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        Items.Clear();
        foreach (var item in shown)
            Items.Add(item);
        // A list bound to Selected drops its selection while the items are replaced (T9-1: starring a
        // set deselected the pick); put it back when the set is still shown.
        Selected = selected is not null && Items.Contains(selected) ? selected : null;
    }

    private bool Matches(TextureSetItemViewModel item)
    {
        if (_filter.Trim().Length == 0)
            return true;
        var words = _filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var text = string.Join(' ', item.Label, item.Origin, item.Entry.Character ?? "", item.ZonesText);
        return words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }
}
