using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.TextureSets;
using VarManager.App.Thumbnails;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>
/// The source bar on top of a Texture Studio tab (U3-1): one card ("Working on") or two ("Keep the face of",
/// "Use the body of"), each saying which skin is in use and where it is from. Change… on a card opens its
/// picker over the settings column; only one is open at a time.
/// </summary>
public sealed class StudioSourceBarViewModel : ObservableObject
{
    public StudioSourceBarViewModel(params StudioSourceCardViewModel[] cards)
    {
        Cards = cards;
        foreach (var card in cards)
            card.PropertyChanged += OnCardChanged;
    }

    public IReadOnlyList<StudioSourceCardViewModel> Cards { get; }

    /// <summary>The open picker, for <see cref="StudioFrame.Picker"/>; null when none is.</summary>
    public StudioLookPickerViewModel? OpenPicker => Cards.FirstOrDefault(c => c.IsPicking)?.Picker;

    private void OnCardChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(StudioSourceCardViewModel.IsPicking))
            return;
        if (sender is StudioSourceCardViewModel { IsPicking: true } opened)
        {
            foreach (var other in Cards.Where(c => c != opened))
                other.IsPicking = false;
        }
        OnPropertyChanged(nameof(OpenPicker));
    }
}

/// <summary>
/// One source (U3-1): the look picked in the library, or a folder of map files used in its place. It reads and
/// sets <see cref="TextureSetPickerViewModel.Selected"/>; the tab says when a folder takes over
/// (<see cref="UseFolder"/>) and hears when the user leaves it.
/// </summary>
public sealed class StudioSourceCardViewModel : ObservableObject
{
    private readonly Action? _leftFolder;
    private readonly RelayCommand _changeCommand;
    private string? _folder;
    private string? _folderName;
    private bool _isPicking;
    private bool _isLocked;

    /// <param name="caption">What the skin is for: "Working on", "Keep the face of".</param>
    /// <param name="what">What is picked, in one word: "look" or "body".</param>
    /// <param name="sets">The library's sets, with the pick in <c>Selected</c>.</param>
    /// <param name="pickFolder">Pick folder…: asks for a folder; the tab then calls <see cref="UseFolder"/>.</param>
    /// <param name="leftFolder">The user went back to the library's look; the tab drops its loose files.</param>
    public StudioSourceCardViewModel(string caption, string what, TextureSetPickerViewModel sets, Action? pickFolder = null, Action? leftFolder = null)
    {
        Caption = caption;
        What = what;
        Sets = sets;
        _leftFolder = leftFolder;
        _changeCommand = new RelayCommand(() => IsPicking = !IsPicking, () => !_isLocked);
        BackToLibraryCommand = new RelayCommand(BackToLibrary, () => CanGoBack);
        Picker = new StudioLookPickerViewModel(this, pickFolder);
        sets.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TextureSetPickerViewModel.Selected))
                Changed();
        };
    }

    public string Caption { get; }

    public string What { get; }

    public StudioLookPickerViewModel Picker { get; }

    /// <summary>Opens the picker, or closes it when it is open.</summary>
    public ICommand ChangeCommand => _changeCommand;

    public ICommand BackToLibraryCommand { get; }

    internal TextureSetPickerViewModel Sets { get; }

    /// <summary>The folder used in place of the library's look, or null.</summary>
    public string? Folder => _folder;

    public bool HasSource => _folder is not null || Sets.Selected is not null;

    /// <summary>The skin in use; "No look chosen yet" before the first pick.</summary>
    public string Name => _folder is not null ? _folderName! : Sets.Selected?.Label ?? $"No {What} chosen yet";

    /// <summary>"From your library", "From the folder Textures\Example", or what to do when nothing is picked.</summary>
    public string Detail =>
        _folder is not null ? $"From the folder {StudioNames.ShortFolder(_folder)}"
        : Sets.Selected is not null ? "From your library"
        : $"Choose a {What} from your library, or a folder with its map files.";

    /// <summary>All of it: the package, or the folder's whole path.</summary>
    public string FullSource => _folder ?? (Sets.Selected is { } set ? $"{set.Label}\n{set.Origin}" : Detail);

    public string ChangeText => HasSource ? "Change…" : "Choose…";

    /// <summary>The button's name for screen readers: "Change the look: Example look".</summary>
    public string ChangeName => HasSource ? $"Change the {What}: {Name}" : $"Choose a {What}";

    /// <summary>The picked look's picture; null for a folder (the card shows initials).</summary>
    public ThumbnailViewModel? Thumbnail => _folder is null ? Sets.Selected?.Thumbnail : null;

    public string Initials => !HasSource ? "" : _folder is not null ? Formatting.Initials(_folderName) : Sets.Selected!.Thumbnail.Initials;

    /// <summary>A folder is used in place of a look that is still picked.</summary>
    public bool CanGoBack => _folder is not null && Sets.Selected is not null && !_isLocked;

    /// <summary>True while the card's picker is open.</summary>
    public bool IsPicking
    {
        get => _isPicking;
        set
        {
            if (_isPicking == value || (value && _isLocked))
                return;
            if (value)
                Picker.Opening();
            SetProperty(ref _isPicking, value);
        }
    }

    /// <summary>While a job runs the source can't change.</summary>
    public bool IsLocked
    {
        get => _isLocked;
        set
        {
            if (!SetProperty(ref _isLocked, value))
                return;
            if (value)
                IsPicking = false;
            OnPropertyChanged(nameof(CanGoBack));
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>A folder is used in place of the library's look, or (null) no longer is. The tab calls this; it closes the picker.</summary>
    /// <param name="name">What to call the skin; the folder's name when null.</param>
    public void UseFolder(string? folder, string? name = null)
    {
        _folder = string.IsNullOrWhiteSpace(folder) ? null : folder;
        _folderName = _folder is null ? null
            : !string.IsNullOrWhiteSpace(name) ? name
            : System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(_folder)) is { Length: > 0 } last ? last : _folder;
        IsPicking = false;
        Changed();
    }

    /// <summary>The user picked a look in the list: it is the source now, also when a folder was.</summary>
    internal void Choose(TextureSetItemViewModel item)
    {
        Sets.Selected = item;
        LeaveFolder();
        IsPicking = false;
    }

    private void BackToLibrary()
    {
        if (CanGoBack)
            LeaveFolder();
    }

    private void LeaveFolder()
    {
        if (_folder is null)
            return;
        _folder = _folderName = null;
        Changed();
        _leftFolder?.Invoke();
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Folder));
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(FullSource));
        OnPropertyChanged(nameof(ChangeText));
        OnPropertyChanged(nameof(ChangeName));
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(CanGoBack));
        Picker.SourceChanged();
        RelayCommand.RaiseCanExecuteChanged();
    }
}

/// <summary>One look in the picker: the library's entry, and what it is missing.</summary>
public sealed class StudioLookRow
{
    public StudioLookRow(TextureSetItemViewModel item, string missing, bool isCurrent)
    {
        Item = item;
        Missing = missing;
        IsCurrent = isCurrent;
    }

    public TextureSetItemViewModel Item { get; }

    /// <summary>"no genitals", "no limbs, no genitals"; empty for a look with every part (nearly all of them).</summary>
    public string Missing { get; }

    /// <summary>The look in use now.</summary>
    public bool IsCurrent { get; }

    /// <summary>What a screen reader says for the row.</summary>
    public string SpokenName => string.Join(", ", new[]
    {
        Item.Label, Item.Origin, Missing, Item.IsFavorite ? "favorite" : "", IsCurrent ? "in use now" : "",
    }.Where(t => t.Length > 0));

    /// <summary>The parts of <paramref name="parts"/> a set has no map for; with the tab's scope also the one map it must have.</summary>
    public static string MissingText(TextureSetEntry entry, IReadOnlyList<string> parts, TextureSetScope? scope)
    {
        var has = entry.Zones;
        var missing = parts.Where(p => !has.Contains(p)).Select(p => "no " + p).ToList();
        if (scope is not null && !scope.Fits(entry) && has.Contains(scope.RequiredZone))
            missing.Add($"no {scope.RequiredZone} {StudioNames.Map(scope.RequiredMap).ToLowerInvariant()} map");
        return string.Join(", ", missing);
    }
}

/// <summary>
/// The picker a card opens (U3-1): a search box, the library's looks with favorites first, and Pick folder….
/// It searches its own list and leaves <see cref="TextureSetPickerViewModel.Filter"/> alone, since that one
/// drops the pick when the text hides it. The list is built when the picker opens, and again after a change.
/// </summary>
public sealed class StudioLookPickerViewModel : ObservableObject
{
    private readonly StudioSourceCardViewModel _card;
    private string _search = "";
    private IReadOnlyList<StudioLookRow> _rows = [];
    private bool _isLoading;
    private bool _queued;

    internal StudioLookPickerViewModel(StudioSourceCardViewModel card, Action? pickFolder)
    {
        _card = card;
        CloseCommand = new RelayCommand(() => _card.IsPicking = false);
        ChooseCommand = new RelayCommand(row => { if (row is StudioLookRow r) _card.Choose(r.Item); });
        PickFolderCommand = new RelayCommand(() => pickFolder?.Invoke(), () => pickFolder is not null);
        card.Sets.Items.CollectionChanged += OnSetsChanged;
    }

    /// <summary>"Choose a look" or "Choose a body".</summary>
    public string Title => $"Choose a {_card.What}";

    public string SearchPlaceholder => $"Search {Many}";

    private string Many => _card.What == "body" ? "bodies" : _card.What + "s";

    /// <summary>The parts a row says are missing; the tab's scope wins when it has one.</summary>
    public IReadOnlyList<string> Parts { get; init; } = TextureSlots.Zones;

    /// <summary>Words to find in the name, the package and the character; all of them must be there.</summary>
    public string Search
    {
        get => _search;
        set
        {
            if (!SetProperty(ref _search, value ?? ""))
                return;
            OnPropertyChanged(nameof(HasSearch));
            Build();
        }
    }

    public bool HasSearch => _search.Trim().Length > 0;

    /// <summary>The looks shown, favorites first.</summary>
    public IReadOnlyList<StudioLookRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    /// <summary>"312 looks", "8 of 312 looks".</summary>
    public string CountText
    {
        get
        {
            var total = _card.Sets.Items.Count;
            var all = total == 1 ? $"1 {_card.What}" : $"{total} {Many}";
            return HasSearch ? $"{_rows.Count} of {all}" : all;
        }
    }

    /// <summary>Why the list is empty, or null: being read, an empty library, or nothing matches.</summary>
    public string? EmptyText =>
        _isLoading ? "Reading your library…"
        : _rows.Count > 0 ? null
        : HasSearch ? $"Nothing matches “{_search.Trim()}”. Try fewer letters."
        : "No looks with their own skin maps were found in your library. You can use a folder with map files instead.";

    public bool IsEmpty => EmptyText is not null;

    /// <summary>"4 looks have no face map and aren't listed."; null when the tab hides none.</summary>
    public string? HiddenText
    {
        get
        {
            var sets = _card.Sets;
            var hidden = sets.HiddenCount;
            return hidden == 0 || sets.Scope is not { } scope ? null
                : $"{StudioNames.Count(hidden, "look")} without a {scope.RequiredZone} {StudioNames.Map(scope.RequiredMap).ToLowerInvariant()} map {(hidden == 1 ? "isn't" : "aren't")} listed.";
        }
    }

    public bool HasHidden => HiddenText is not null;

    /// <summary>The library is being read; set by the tab.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        set
        {
            if (!SetProperty(ref _isLoading, value))
                return;
            OnPropertyChanged(nameof(EmptyText));
            OnPropertyChanged(nameof(IsEmpty));
        }
    }

    public ICommand CloseCommand { get; }

    /// <summary>Uses the row given as the parameter and closes the picker.</summary>
    public ICommand ChooseCommand { get; }

    public ICommand PickFolderCommand { get; }

    internal void Opening()
    {
        _search = "";
        OnPropertyChanged(nameof(Search));
        OnPropertyChanged(nameof(HasSearch));
        Build();
    }

    internal void SourceChanged()
    {
        if (_card.IsPicking)
            Queue();
    }

    private void OnSetsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_card.IsPicking)
            Queue();
    }

    /// <summary>The library's list is refilled one entry at a time; the rows are built once, after it.</summary>
    private void Queue()
    {
        if (_queued)
            return;
        if (SynchronizationContext.Current is not { } context)
        {
            Build();
            return;
        }
        _queued = true;
        context.Post(_ =>
        {
            _queued = false;
            if (_card.IsPicking)
                Build();
        }, null);
    }

    private void Build()
    {
        var words = _search.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var current = _card.Folder is null ? _card.Sets.Selected?.Key : null;
        var scope = _card.Sets.Scope;
        var parts = scope?.Zones ?? Parts;
        Rows = [.. _card.Sets.Items
            .Where(i => Matches(i, words))
            .Select(i => new StudioLookRow(i, StudioLookRow.MissingText(i.Entry, parts, scope), string.Equals(i.Key, current, StringComparison.OrdinalIgnoreCase)))];
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(HiddenText));
        OnPropertyChanged(nameof(HasHidden));
    }

    private static bool Matches(TextureSetItemViewModel item, string[] words) =>
        words.Length == 0 || words.All(w =>
            item.Label.Contains(w, StringComparison.OrdinalIgnoreCase)
            || item.Origin.Contains(w, StringComparison.OrdinalIgnoreCase)
            || (item.Entry.Character?.Contains(w, StringComparison.OrdinalIgnoreCase) ?? false));
}
