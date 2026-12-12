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
/// One source (U3-1): a look of the library, or a folder of map files used in its place. Use
/// <see cref="ForStudio"/> in a tab: the card then follows the studio's own picker and loose files, so the cards
/// of several tabs over the same look always say the same. <see cref="ForFolder"/> is a card without a library (Convert).
/// </summary>
/// <remarks>
/// Picking a folder clears <see cref="TextureSetPickerViewModel.Selected"/> (the studio does, and so does
/// <see cref="UseFolder"/>), so the card remembers the last look itself, by its key, for Back to library look. A look
/// that is picked while a folder is in use, on this card or on another, takes the folder's place.
/// </remarks>
public sealed class StudioSourceCardViewModel : ObservableObject
{
    private readonly TextureSetPickerViewModel? _sets;
    private readonly Action? _leftFolder;
    private readonly RelayCommand _changeCommand;
    private LooseMapsViewModel? _maps;
    private string? _folder;
    private string? _folderName;
    private string? _lastKey;
    private string? _problem;
    private string? _notice;
    private int? _fileCount;
    private bool _isPicking;
    private bool _isLocked;
    private bool _itemsQueued;
    private bool _folderFailed;

    /// <param name="caption">What the skin is for: "Working on", "Keep the face of".</param>
    /// <param name="what">What is picked, in one word: "look" or "body".</param>
    /// <param name="sets">The library's sets, with the pick in <c>Selected</c>.</param>
    /// <param name="pickFolder">Pick folder…: asks for a folder; the tab then calls <see cref="UseFolder"/>.</param>
    /// <param name="leftFolder">The folder isn't used any more; the tab drops its loose files.</param>
    public StudioSourceCardViewModel(string caption, string what, TextureSetPickerViewModel sets, Action? pickFolder = null, Action? leftFolder = null)
        : this(caption, what, [])
    {
        _sets = sets;
        _leftFolder = leftFolder;
        _lastKey = sets.Selected?.Key;
        Picker = new StudioLookPickerViewModel(this, sets, pickFolder);
        sets.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TextureSetPickerViewModel.Selected))
                OnPicked();
        };
        sets.Items.CollectionChanged += (_, _) => QueueItemsChanged();
    }

    private StudioSourceCardViewModel(string caption, string what, IReadOnlyList<StudioAction> actions)
    {
        Caption = caption;
        What = what;
        Actions = actions;
        _changeCommand = new RelayCommand(() => IsPicking = !IsPicking, () => HasLibrary && !_isLocked);
        BackToLibraryCommand = new RelayCommand(BackToLibrary, () => CanGoBack);
    }

    /// <summary>
    /// The card of a look the studio keeps: <paramref name="sets"/> is its picker (Looks or BodySets) and
    /// <paramref name="maps"/> its loose files (LookMaps or BodyMaps). Nothing else needs wiring: Pick folder…, the folder's
    /// name, Back to library look and a folder that can't be used all follow from the two.
    /// </summary>
    public static StudioSourceCardViewModel ForStudio(string caption, string what, TextureSetPickerViewModel sets, LooseMapsViewModel maps)
    {
        var card = new StudioSourceCardViewModel(caption, what, sets, () => maps.PickFolderCommand.Execute(null), maps.ClearAll) { _maps = maps };
        maps.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                // A folder that was used raises HasLoose last; one that couldn't be used changes the notice only.
                case nameof(LooseMapsViewModel.HasLoose):
                    card._folderFailed = false;
                    if (maps.HasFolder)
                        card.IsPicking = false;
                    card.FollowMaps();
                    break;
                case nameof(LooseMapsViewModel.Notice):
                    card._folderFailed = maps.Notice is not null && (card.IsPicking || !maps.HasLoose);
                    card.FollowMaps();
                    break;
                case nameof(LooseMapsViewModel.Folder):
                    card.FollowMaps();
                    break;
            }
        };
        card.FollowMaps();
        return card;
    }

    /// <summary>
    /// A card without a library (Convert): its buttons stand in place of Change…. The tab calls <see cref="UseFolder"/>,
    /// <see cref="FileCount"/> and <see cref="Problem"/> when its folder changes.
    /// </summary>
    /// <param name="actions">"Browse…" and "Package…".</param>
    /// <param name="emptyText">What to do when nothing is picked.</param>
    public static StudioSourceCardViewModel ForFolder(string caption, string what, IReadOnlyList<StudioAction> actions, string emptyText) =>
        new(caption, what, actions) { EmptyText = emptyText };

    public string Caption { get; }

    public string What { get; }

    /// <summary>The library's picker; null on a card without one.</summary>
    public StudioLookPickerViewModel? Picker { get; }

    /// <summary>There is a library to pick from: the card has Change….</summary>
    public bool HasLibrary => _sets is not null;

    /// <summary>The buttons of a card without a library.</summary>
    public IReadOnlyList<StudioAction> Actions { get; }

    /// <summary>The card's buttons work: no job runs.</summary>
    public bool CanChange => !_isLocked;

    /// <summary>Opens the picker, or closes it when it is open.</summary>
    public ICommand ChangeCommand => _changeCommand;

    public ICommand BackToLibraryCommand { get; }

    /// <summary>The folder used in place of the library's look, or null.</summary>
    public string? Folder => _folder;

    public bool HasSource => _folder is not null || _sets?.Selected is not null;

    /// <summary>The skin in use; "No look chosen yet" before the first pick.</summary>
    public string Name => _folder is not null ? _folderName! : _sets?.Selected?.Label ?? $"No {What} chosen yet";

    /// <summary>What to do while nothing is picked.</summary>
    public string EmptyText { get; private init; } = "";

    /// <summary>"From your library", "From the folder Textures\Example, 24 pictures", or what to do when nothing is picked.</summary>
    public string Detail
    {
        get
        {
            if (_folder is not null)
                return $"From the folder {StudioNames.ShortFolder(_folder)}" + (_fileCount is { } files ? ", " + StudioNames.Count(files, "picture") : "");
            if (_sets?.Selected is null)
                return EmptyText.Length > 0 ? EmptyText : $"Choose a {What} from your library, or a folder with its map files.";
            return _maps?.Files.Count is > 0 and var own ? $"From your library, with {StudioNames.Count(own, "file")} of your own" : "From your library";
        }
    }

    /// <summary>How many pictures the folder has; null leaves it out.</summary>
    public int? FileCount
    {
        get => _fileCount;
        set
        {
            if (!SetProperty(ref _fileCount, value))
                return;
            OnPropertyChanged(nameof(Detail));
        }
    }

    /// <summary>Why the source can't be used ("The folder is gone"), shown on the card and in its open picker; null for none.</summary>
    public string? Problem
    {
        get => _problem;
        set
        {
            if (!SetProperty(ref _problem, string.IsNullOrWhiteSpace(value) ? null : value))
                return;
            OnPropertyChanged(nameof(HasProblem));
            Picker?.ProblemChanged();
        }
    }

    public bool HasProblem => _problem is not null;

    /// <summary>What was read from the folder ("8 maps assigned by file name…"): one line on the card, all of it in the tooltip.</summary>
    public string? Notice
    {
        get => _notice;
        set
        {
            if (SetProperty(ref _notice, string.IsNullOrWhiteSpace(value) ? null : value))
                OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => _notice is not null;

    /// <summary>All of it: the package, or the folder's whole path.</summary>
    public string FullSource => _folder ?? (_sets?.Selected is { } set ? $"{set.Label}\n{set.Origin}" : Detail);

    public string ChangeText => HasSource ? "Change…" : "Choose…";

    /// <summary>The button's name for screen readers: "Change the look: Example look".</summary>
    public string ChangeName => HasSource ? $"Change the {What}: {Name}" : $"Choose a {What}";

    /// <summary>The picked look's picture; null for a folder (the card shows initials).</summary>
    public ThumbnailViewModel? Thumbnail => _folder is null ? _sets?.Selected?.Thumbnail : null;

    public string Initials => !HasSource ? "" : _folder is not null ? Formatting.Initials(_folderName) : _sets!.Selected!.Thumbnail.Initials;

    /// <summary>A folder is used, and the look picked before it is still in the list.</summary>
    public bool CanGoBack => _folder is not null && !_isLocked && LastPick is not null;

    private TextureSetItemViewModel? LastPick =>
        _lastKey is null ? null : _sets?.Items.FirstOrDefault(i => string.Equals(i.Key, _lastKey, StringComparison.OrdinalIgnoreCase));

    /// <summary>True while the card's picker is open.</summary>
    public bool IsPicking
    {
        get => _isPicking;
        set
        {
            if (_isPicking == value || (value && (_isLocked || Picker is null)))
                return;
            if (value)
                Picker!.Opening();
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
            OnPropertyChanged(nameof(CanChange));
            OnPropertyChanged(nameof(CanGoBack));
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>
    /// A folder is used in place of the library's look, or (null) no longer is. The tab calls this, except on a
    /// <see cref="ForStudio"/> card, which follows the loose files by itself. It closes the picker.
    /// </summary>
    /// <param name="name">What to call the skin; the folder's name when null.</param>
    public void UseFolder(string? folder, string? name = null)
    {
        SetFolder(folder, name);
        if (_folder is not null && _sets is not null)
            _sets.Selected = null;
        IsPicking = false;
        Changed();
    }

    private void SetFolder(string? folder, string? name)
    {
        _folder = string.IsNullOrWhiteSpace(folder) ? null : folder;
        _folderName = _folder is null ? null
            : !string.IsNullOrWhiteSpace(name) ? name
            : System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(_folder)) is { Length: > 0 } last ? last : _folder;
        _fileCount = null;
        Problem = null;
        OnPropertyChanged(nameof(FileCount));
    }

    /// <summary>The library's pick changed, here or on another tab's card: a look that is picked takes a folder's place.</summary>
    private void OnPicked()
    {
        if (_sets!.Selected is { } item)
        {
            _lastKey = item.Key;
            _folderFailed = false;
            Problem = null;
            if (_maps is null && _folder is not null)
            {
                LeaveFolder();
                return;
            }
        }
        if (_maps is not null)
            FollowMaps();
        else
            Changed();
    }

    /// <summary>The studio's loose files say whether a folder is in use: one picked as a whole, or files picked one by one with no look.</summary>
    private void FollowMaps()
    {
        var maps = _maps!;
        var folder = maps.Folder ?? (_sets!.Selected is null && maps.Files is [var first, ..] ? System.IO.Path.GetDirectoryName(first.Path) : null);
        if (!string.Equals(folder, _folder, StringComparison.OrdinalIgnoreCase))
        {
            SetFolder(folder, null);
            if (folder is not null)
                IsPicking = false;
        }
        if (_folder is not null)
            _fileCount = maps.Files.Count;
        Problem = _folderFailed ? maps.Notice : null;
        Notice = _folderFailed || _folder is null ? null : maps.Notice;
        Changed();
    }

    /// <summary>The user picked a look in the list: it is the source now, also when a folder was.</summary>
    internal void Choose(TextureSetItemViewModel item)
    {
        _sets!.Selected = item;
        // The same look again doesn't raise a change: files of one's own in some slots stay.
        LeaveFolder();
        IsPicking = false;
    }

    private void BackToLibrary()
    {
        if (CanGoBack && LastPick is { } item)
            Choose(item);
    }

    private void LeaveFolder()
    {
        if (_folder is null)
            return;
        SetFolder(null, null);
        Changed();
        _leftFolder?.Invoke();
    }

    /// <summary>The list is refilled one entry at a time; whether there is a way back is looked up once, after it.</summary>
    private void QueueItemsChanged()
    {
        if (_folder is null || _itemsQueued)
            return;
        if (SynchronizationContext.Current is not { } context)
        {
            ItemsChanged();
            return;
        }
        _itemsQueued = true;
        context.Post(_ =>
        {
            _itemsQueued = false;
            ItemsChanged();
        }, null);

        void ItemsChanged()
        {
            OnPropertyChanged(nameof(CanGoBack));
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    private void Changed()
    {
        OnPropertyChanged(nameof(Folder));
        OnPropertyChanged(nameof(FileCount));
        OnPropertyChanged(nameof(HasSource));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Detail));
        OnPropertyChanged(nameof(FullSource));
        OnPropertyChanged(nameof(ChangeText));
        OnPropertyChanged(nameof(ChangeName));
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(Initials));
        OnPropertyChanged(nameof(CanGoBack));
        Picker?.SourceChanged();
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
    private readonly TextureSetPickerViewModel _sets;
    private string _search = "";
    private IReadOnlyList<StudioLookRow> _rows = [];
    private bool _isLoading;
    private bool _queued;

    internal StudioLookPickerViewModel(StudioSourceCardViewModel card, TextureSetPickerViewModel sets, Action? pickFolder)
    {
        _card = card;
        _sets = sets;
        CloseCommand = new RelayCommand(() => _card.IsPicking = false);
        ChooseCommand = new RelayCommand(row => { if (row is StudioLookRow r) _card.Choose(r.Item); });
        PickFolderCommand = new RelayCommand(() => pickFolder?.Invoke(), () => pickFolder is not null);
        sets.Items.CollectionChanged += OnSetsChanged;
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
            var total = _sets.Items.Count;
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
            var hidden = _sets.HiddenCount;
            return hidden == 0 || _sets.Scope is not { } scope ? null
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

    /// <summary>Why the folder just picked can't be used; said here, where Pick folder… was pressed.</summary>
    public string? Problem => _card.Problem;

    public bool HasProblem => _card.HasProblem;

    internal void ProblemChanged()
    {
        OnPropertyChanged(nameof(Problem));
        OnPropertyChanged(nameof(HasProblem));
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
        var current = _card.Folder is null ? _sets.Selected?.Key : null;
        var scope = _sets.Scope;
        var parts = scope?.Zones ?? Parts;
        Rows = [.. _sets.Items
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
