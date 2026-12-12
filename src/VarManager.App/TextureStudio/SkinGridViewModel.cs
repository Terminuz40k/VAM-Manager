using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using VarManager.App.Mvvm;
using VarManager.Core.Data;
using VarManager.Core.Shared;
using VarManager.Core.SkinBuilder;
using VarManager.Core.SkinPresets;

namespace VarManager.App.TextureStudio;

/// <summary>A character the dropdown offers; one that doesn't fit the maps says so.</summary>
/// <summary>A column heading of the slot grid: the short word it shows and the map's full name.</summary>
public sealed record SkinMapHeading(string Text, string Full);

public sealed record SkinCharacterChoice(string Name, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A line in a slot's menu: a tray map, "Pick a file…" or "Empty this slot"; <see cref="Command"/> is null for a heading.</summary>
public sealed record SkinSlotChoice(string Label, ICommand? Command, string? ToolTip = null);

/// <summary>
/// The Skin Builder's slot grid, character and genital auto-blend (T13-3), over a <see cref="SkinGrid"/>
/// kept in <c>skinbuilder.json</c>. The logic is in the model; this shows it, loads thumbnails off the UI
/// thread and saves after each change. The sliders (<see cref="Sliders"/>, T13-4), the preview (T13-5) and the
/// package (T13-7) work from the same <see cref="Model"/>.
/// </summary>
public sealed class SkinGridViewModel : ObservableObject
{
    /// <summary>How many fitting characters a mismatch offers as buttons; the dropdown has them all.</summary>
    private const int OfferedCharacters = 6;

    private readonly TextureStudioSectionViewModel _studio;
    private readonly Func<string, string?, string?>? _pickFile;
    private readonly Func<IReadOnlyList<CharacterUvSet>>? _readCharacters;
    private readonly SkinGridStore _store;
    private IReadOnlyList<CharacterUvSet> _known = SkinCharacters.WithDefault([]);
    private bool _hasReport;
    private bool _loaded;
    private string? _notice;
    private bool _noticeIsWarning;
    private IReadOnlyList<SkinCharacterChoice> _characters = [];
    private bool _changingCharacters;

    internal SkinGridViewModel(TextureStudioSectionViewModel studio, Func<string, string?, string?>? pickFile, Func<IReadOnlyList<CharacterUvSet>>? readCharacters)
    {
        _studio = studio;
        _pickFile = pickFile;
        _readCharacters = readCharacters;
        _store = new SkinGridStore(studio.Paths.SkinGridFile);
        Rows = [.. SkinGrid.Regions.Select(r => new SkinGridRowViewModel(r.ToString(), [.. SkinGrid.Maps.Select(m => new SkinSlotViewModel(this, r, m))]))];
        ClearAllCommand = new RelayCommand(ClearAll, () => !Model.IsEmpty);
        UseCharacterCommand = new RelayCommand(name => ChooseCharacter(name as string));
        Check = SkinCharacters.Check([], "", _known);
        Sliders = new SkinSlidersViewModel(this, studio.Paths.SkinProfilesFile, () => studio.Confirm);
        foreach (var row in Rows)
            row.ShowMore(false);
    }

    /// <summary>The sliders and their profiles (T13-4).</summary>
    public SkinSlidersViewModel Sliders { get; }

    /// <summary>The preset being built.</summary>
    public SkinGrid Model => _store.Grid;

    /// <summary>Face, torso, limbs and genitals, each with its six slots.</summary>
    public IReadOnlyList<SkinGridRowViewModel> Rows { get; }

    public IReadOnlyList<string> MapTitles { get; } = [.. SkinGrid.Maps.Select(m => m.ToString())];

    /// <summary>The column headings on screen (U3-3): a short word and the full name for its tooltip, for the maps shown.</summary>
    public IReadOnlyList<SkinMapHeading> Headings =>
        [.. SkinGrid.Maps.Where(m => ShowsMoreMaps || !IsMoreMap(m)).Select(m => new SkinMapHeading(!ShowsMoreMaps ? m.ToString() : m switch
        {
            SkinMap.Diffuse => "Diff.",
            SkinMap.Specular => "Spec.",
            SkinMap.Normal => "Norm.",
            _ => m.ToString(),
        }, m.ToString()))];

    public IEnumerable<SkinSlotViewModel> Slots => Rows.SelectMany(r => r.Slots);

    /// <summary>"7 of 24 slots filled, 1 missing".</summary>
    public string SummaryText
    {
        get
        {
            var missing = Slots.Count(s => s.IsMissing);
            return $"{Model.Filled.Count} of {Slots.Count()} slots filled{(missing > 0 ? $", {missing} missing" : "")}";
        }
    }

    /// <summary>Detail and Decal: they sit behind "More maps" until one is filled (U3-3).</summary>
    internal static bool IsMoreMap(SkinMap map) => map is SkinMap.Detail or SkinMap.Decal;

    private bool _moreMaps;

    /// <summary>"More maps" is open: the user opened it, or a Detail or Decal slot is filled (then it can't be closed).</summary>
    public bool ShowsMoreMaps
    {
        get => _moreMaps || HasMoreFilled;
        set
        {
            if (_moreMaps == value)
                return;
            _moreMaps = value;
            UpdateMore();
        }
    }

    /// <summary>A Detail or Decal slot has a map.</summary>
    public bool HasMoreFilled => Slots.Any(s => IsMoreMap(s.Map) && !s.IsEmpty);

    /// <summary>"More maps" can be closed: no Detail or Decal slot has a map.</summary>
    public bool CanCloseMoreMaps => !HasMoreFilled;

    /// <summary>How many slots a row shows: 4, or 6 with "More maps".</summary>
    public int SlotColumns => ShowsMoreMaps ? 6 : 4;

    private void UpdateMore()
    {
        foreach (var row in Rows)
            row.ShowMore(ShowsMoreMaps);
        foreach (var name in new[] { nameof(ShowsMoreMaps), nameof(HasMoreFilled), nameof(SlotColumns), nameof(Headings), nameof(CanCloseMoreMaps) })
            OnPropertyChanged(name);
    }

    /// <summary>Raised when the slots, the character or a slider changed: what the preview shows may be different (U3-3).</summary>
    public event EventHandler? PresetChanged;

    internal void OnPresetChanged() => PresetChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>Empties every slot and lets the character follow the maps again.</summary>
    public ICommand ClearAllCommand { get; }

    /// <summary>What the last change did, or null.</summary>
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

    public bool NoticeIsWarning
    {
        get => _noticeIsWarning;
        private set => SetProperty(ref _noticeIsWarning, value);
    }

    private void SetNotice(string? text, bool warning = false)
    {
        NoticeIsWarning = warning;
        Notice = text;
    }

    // ---- Loading ------------------------------------------------------------------------------

    /// <summary>Reads the saved grid once, before the first use.</summary>
    internal void EnsureLoaded()
    {
        if (_loaded)
            return;
        _loaded = true;
        var result = _store.Load();
        if (result.Status == DataFileLoadStatus.LoadedFromBackup)
            SetNotice("The saved skin preset couldn't be read; its previous copy was used. The unreadable file was kept beside it.", warning: true);
        else if (result.Status == DataFileLoadStatus.Unreadable)
            SetNotice("The saved skin preset couldn't be read, so the grid starts empty. The unreadable file was kept beside it.", warning: true);
        else if (result.Status == DataFileLoadStatus.LoadedNewerVersion)
            SetNotice("The saved skin preset was written by a newer version of Var Manager. "
                + (result.PreservedFile is null ? "Something in it may be missing here." : "A copy was kept beside it."), warning: true);
        Sliders.Load();
        UpdateAll();
    }

    /// <summary>The tab is shown: looks for files that went missing, and reads the characters again.</summary>
    internal void Refresh()
    {
        EnsureLoaded();
        foreach (var slot in Slots)
            slot.CheckMissing();
        OnPropertyChanged(nameof(SummaryText));
        _ = ReloadCharactersAsync();
    }

    /// <summary>Reads which UV set each character uses (T8-3) off the UI thread; a list that can't be read leaves the last one.</summary>
    public async Task ReloadCharactersAsync()
    {
        if (_readCharacters is null || !_loaded)
            return;
        IReadOnlyList<CharacterUvSet> reported;
        try
        {
            reported = await _studio.Work.Run(_readCharacters);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return;
        }
        _hasReport = reported.Count > 0;
        _known = SkinCharacters.WithDefault(reported);
        UpdateCharacter();
    }

    // ---- Slots --------------------------------------------------------------------------------

    /// <summary>A send arrived in the tray: fills the grid when the model allows it. Returns what happened, for the tray's line.</summary>
    internal string OnSent(SkinTrayGroup group)
    {
        EnsureLoaded();
        if (Model.FillFromSend(group, SkinBuilderViewModel.IsMissing) is { } fill)
        {
            SetNotice(null);
            var sliders = Sliders.OnFilled(group);
            return Changed() ? $" {Count(fill.Filled.Count, "slot")} of the grid {(fill.Filled.Count == 1 ? "was" : "were")} filled from it.{sliders}" : "";
        }
        return SkinGrid.CanFill(group) && !Model.IsEmpty ? " The grid keeps the maps it has; press Fill grid on the new group to use these." : "";
    }

    /// <summary>The group's Fill grid button.</summary>
    internal void Fill(SkinTrayGroupViewModel group)
    {
        EnsureLoaded();
        var fill = Model.Fill(group.Model, SkinBuilderViewModel.IsMissing);
        var missing = fill.Missing.Count == 0 ? ""
            : $" Not filled, because the file is missing: {string.Join(", ", fill.Missing.Select(s => $"{s.Region} {s.Map}"))}.";
        SetNotice((fill.Filled.Count == 0 ? $"No slot was filled from {group.Header}." : $"Filled {Count(fill.Filled.Count, "slot")} from {group.Header}.") + missing, fill.Missing.Count > 0);
        if (fill.Filled.Count > 0)
            Sliders.OnFilled(group.Model);
        Changed();
    }

    /// <summary>Puts a tray map in a slot (dropped on it, or chosen in its menu).</summary>
    internal void Put(SkinSlotViewModel slot, SkinTrayItemViewModel item)
    {
        EnsureLoaded();
        if (item.Kind == SkinTrayKinds.Eye)
        {
            SetNotice("An eye map doesn't go in a skin preset: VaM keeps eyes in a preset of their own.", warning: true);
            return;
        }
        if (_studio.SkinBuilder.Groups.FirstOrDefault(g => g.Items.Contains(item)) is not { } group)
            return;
        Model.Put(slot.Region, slot.Map, group.Model, item.Model);
        var elsewhere = SkinGrid.SlotOf(item.Kind) is { } meant && meant != (slot.Region, slot.Map);
        SetNotice($"{slot.Title}: {item.FileName}." + (elsewhere ? $" The tray says this map is {item.KindLabel}, so check that it belongs here." : ""), elsewhere);
        Changed();
    }

    internal bool CanPickFile => _pickFile is not null;

    internal void PickFile(SkinSlotViewModel slot)
    {
        if (_pickFile?.Invoke($"Pick a map for {slot.Title}", slot.Entry?.Path) is not { } file)
            return;
        EnsureLoaded();
        Model.PutFile(slot.Region, slot.Map, file);
        SetNotice($"{slot.Title}: {Path.GetFileName(file)}.");
        Changed();
    }

    internal void Clear(SkinSlotViewModel slot)
    {
        EnsureLoaded();
        if (!Model.Clear(slot.Region, slot.Map))
            return;
        SetNotice($"{slot.Title} is empty now. The file is left where it is.");
        Changed();
    }

    private void ClearAll()
    {
        Model.ClearAll();
        SetNotice("The grid is empty. The files are left where they are.");
        Changed();
    }

    /// <summary>The tray maps that go in a slot, newest send first; in each send the one Fill grid would use comes first.</summary>
    internal IEnumerable<(SkinTrayGroupViewModel Group, SkinTrayItemViewModel Item)> Candidates(SkinSlotViewModel slot)
    {
        foreach (var group in _studio.SkinBuilder.Groups)
        {
            foreach (var candidate in SkinGrid.Candidates(group.Model, slot.Region, slot.Map))
            {
                if (group.Items.FirstOrDefault(i => i.Model == candidate) is { IsMissing: false } item)
                    yield return (group, item);
            }
        }
    }

    // ---- Character ----------------------------------------------------------------------------

    /// <summary>How the maps and the character's UV set go together now.</summary>
    public SkinUvCheck Check { get; private set; }

    /// <summary>The characters whose UV set matches the maps; every known one while the maps' UV set isn't known.</summary>
    public IReadOnlyList<SkinCharacterChoice> Characters
    {
        get => _characters;
        private set => SetProperty(ref _characters, value);
    }

    public SkinCharacterChoice? SelectedCharacter
    {
        get => _changingCharacters ? null : _characters.FirstOrDefault(c => string.Equals(c.Name, Model.File.Character, StringComparison.OrdinalIgnoreCase));
        set
        {
            // The list sets null while its items change; only a pick counts.
            if (value is not null && value != SelectedCharacter)
                ChooseCharacter(value.Name);
        }
    }

    /// <summary>Picks a character offered by a mismatch (parameter: its name).</summary>
    public ICommand UseCharacterCommand { get; }

    private void ChooseCharacter(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return;
        EnsureLoaded();
        Model.File.Character = name;
        Model.File.CharacterChosen = true;
        UpdateCharacter();
        Save();
    }

    /// <summary>The maps and the character don't go together: the warning shows, with <see cref="OfferedMatches"/>.</summary>
    public bool HasUvProblem => Check.IsProblem;

    /// <summary>The first matching characters, offered as buttons under the warning.</summary>
    public IReadOnlyList<string> OfferedMatches => CharacterFails ? [.. Check.Matching.Take(OfferedCharacters)] : [];

    /// <summary>The character itself uses another UV set than the maps (or most of them).</summary>
    private bool CharacterFails => Check.IsProblem && Check.CharacterUvSet.Length > 0 && !CharacterUvSets.Same(Check.CharacterUvSet, Check.UvSet);

    /// <summary>What goes wrong and what to do about it, or what is known when nothing is wrong.</summary>
    public string UvText
    {
        get
        {
            var character = Model.File.Character;
            switch (Check.State)
            {
                case SkinUvState.NoMaps:
                    return "Fill the grid first: the list then shows the characters that fit the maps.";
                case SkinUvState.Mismatch:
                    return $"The maps are made for the {Check.UvSet} UV set, but {character} uses {Check.CharacterUvSet}, so the skin won't line up with the body. {Offer}";
                case SkinUvState.Mixed:
                    var others = string.Join(", ", Check.Others.Take(4).Select(o => $"{SlotTitle(o.Slot)} ({o.UvSet})"));
                    var more = Check.Others.Count > 4 ? $" and {Check.Others.Count - 4} more" : "";
                    return $"The maps are made for different UV sets, so no character fits them all. Most are for {Check.UvSet}; these aren't: {others}{more}. Change or empty those slots."
                        + (CharacterFails ? $" {character} doesn't fit the rest either. {Offer}" : "");
                case SkinUvState.MapsUnknown:
                    return "Nothing says which UV set these maps are made for. Pick the character the skin was made on.";
                case SkinUvState.CharacterUnknown when character.Length > 0:
                    return Join($"The maps are made for the {Check.UvSet} UV set. Which one {character} uses isn't known.", NoReport);
                case SkinUvState.CharacterUnknown:
                    return Join($"The maps are made for the {Check.UvSet} UV set, and no character is known to use it.", NoReport);
                default:
                    return Join($"{character} uses the {Check.UvSet} UV set, like the maps.",
                        Check.UnknownMaps > 0 ? $"Nothing says which one {Count(Check.UnknownMaps, "other map")} {(Check.UnknownMaps == 1 ? "is" : "are")} made for." : "", NoReport);
            }
        }
    }

    private string Offer => Check.Matching.Count == 0 ? Join("No character is known to use it.", NoReport)
        : Check.Matching.Count > OfferedCharacters ? "Pick one that fits (the list has more):" : "Pick one that fits:";

    private string NoReport => _hasReport ? "" : "To list every character, load the Var Manager plugin on a Person in VaM once, then press Refresh.";

    private static string Join(params string[] sentences) => string.Join(" ", sentences.Where(s => s.Length > 0));

    private void UpdateCharacter()
    {
        var file = Model.File;
        if (!file.CharacterChosen)
            file.Character = SkinCharacters.Default(Model.Filled, _known);
        Check = SkinCharacters.Check(Model.Filled, file.Character, _known);
        var names = Check.UvSet.Length > 0 ? Check.Matching.ToList()
            : _known.Select(k => k.Character).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var choices = names.Select(n => new SkinCharacterChoice(n, n)).ToList();
        // The chosen one always shows, also when it doesn't fit: the list never hides what the preset has.
        if (file.Character.Length > 0 && !names.Contains(file.Character, StringComparer.OrdinalIgnoreCase))
            choices.Insert(0, new SkinCharacterChoice(file.Character, CharacterFails ? $"{file.Character} (doesn't fit)" : file.Character));
        if (!choices.SequenceEqual(Characters))
        {
            // Nothing selected while the list changes: otherwise WPF keeps the selection but shows an empty box.
            _changingCharacters = true;
            OnPropertyChanged(nameof(SelectedCharacter));
            Characters = choices;
            _changingCharacters = false;
        }
        foreach (var name in new[] { nameof(SelectedCharacter), nameof(Check), nameof(HasUvProblem), nameof(OfferedMatches), nameof(UvText) })
            OnPropertyChanged(name);
        Sliders.OnGridChanged();
    }

    // ---- Genital auto-blend -------------------------------------------------------------------

    /// <summary>The colour blend and its three values can be set: no genitals diffuse is in its slot.</summary>
    public bool CanBlendTextures => !Model.HasGenitalsDiffuse;

    /// <summary>The specular, gloss and normal blend can be set: none of those genitals maps is in its slot.</summary>
    public bool CanBlendSurface => !Model.HasGenitalsSurface;

    public bool AutoBlendTextures
    {
        get => Model.AutoBlendTextures;
        set
        {
            if (CanBlendTextures)
                SetBlend(() => Model.File.AutoBlendGenitalTextures = value);
        }
    }

    public bool AutoBlendSurface
    {
        get => Model.AutoBlendSurface;
        set
        {
            if (CanBlendSurface)
                SetBlend(() => Model.File.AutoBlendGenitalSpecGlossNormalTextures = value);
        }
    }

    public string LightenDarken
    {
        get => SkinPreset.FormatFloat(Model.File.AutoBlendGenitalLightenDarken);
        set => SetNumber(value, v => Model.File.AutoBlendGenitalLightenDarken = v);
    }

    public string HueOffset
    {
        get => SkinPreset.FormatFloat(Model.File.AutoBlendGenitalHueOffset);
        set => SetNumber(value, v => Model.File.AutoBlendGenitalHueOffset = v);
    }

    public string SaturationOffset
    {
        get => SkinPreset.FormatFloat(Model.File.AutoBlendGenitalSaturationOffset);
        set => SetNumber(value, v => Model.File.AutoBlendGenitalSaturationOffset = v);
    }

    /// <summary>Why the blend is off, or what it does.</summary>
    public string BlendText => (CanBlendTextures, CanBlendSurface) switch
    {
        (false, false) => "Off: the genitals maps are in their slots, so VaM shows them as they are.",
        (false, true) => "The color blend is off: the genitals Diffuse map is in its slot, so VaM shows it as it is.",
        (true, false) => "The specular, gloss and normal blend is off: a genitals map for it is in its slot.",
        _ => "The genitals slots are empty. With the color blend on, VaM colors the character's own genitals maps to match the torso. A genitals tile in its slots turns the blend off.",
    };

    private void SetBlend(Action set)
    {
        EnsureLoaded();
        set();
        UpdateBlend();
        Save();
    }

    private void SetNumber(string text, Action<float> set)
    {
        // A comma is a decimal point too; text that isn't a number puts the old value back, and VaM's limits are -1 and 1.
        if (SkinPreset.ParseFloat(text.Trim().Replace(',', '.')) is { } value && float.IsFinite(value))
            SetBlend(() => set(SkinGridStore.ClampBlend(value)));
        else
            UpdateBlend();
    }

    private void UpdateBlend()
    {
        foreach (var name in new[] { nameof(CanBlendTextures), nameof(CanBlendSurface), nameof(AutoBlendTextures), nameof(AutoBlendSurface),
                     nameof(LightenDarken), nameof(HueOffset), nameof(SaturationOffset), nameof(BlendText) })
            OnPropertyChanged(name);
    }

    // ---- After a change -----------------------------------------------------------------------

    private bool Changed()
    {
        UpdateAll();
        return Save();
    }

    private void UpdateAll()
    {
        foreach (var slot in Slots)
            slot.Update(Model[slot.Region, slot.Map]);
        OnPropertyChanged(nameof(SummaryText));
        UpdateCharacter();
        UpdateBlend();
        UpdateMore();
        RelayCommand.RaiseCanExecuteChanged();
        OnPresetChanged();
    }

    internal bool Save()
    {
        try
        {
            _store.Save();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetNotice($"The skin preset couldn't be saved: {e.Message}", warning: true);
            return false;
        }
    }

    internal StudioWork Work => _studio.Work;

    private string SlotTitle(SkinSlotEntry entry) => Slots.FirstOrDefault(s => s.Entry == entry)?.Title ?? entry.Slot;

    private static string Count(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
}

/// <summary>A region's row in the grid.</summary>
public sealed class SkinGridRowViewModel : ObservableObject
{
    private IReadOnlyList<SkinSlotViewModel> _shown;

    public SkinGridRowViewModel(string title, IReadOnlyList<SkinSlotViewModel> slots)
    {
        Title = title;
        Slots = slots;
        _shown = slots;
    }

    public string Title { get; }

    /// <summary>All six slots of the row.</summary>
    public IReadOnlyList<SkinSlotViewModel> Slots { get; }

    /// <summary>The slots on screen: the first four, or all six once "More maps" is open (U3-3).</summary>
    public IReadOnlyList<SkinSlotViewModel> Shown
    {
        get => _shown;
        private set => SetProperty(ref _shown, value);
    }

    internal void ShowMore(bool more) => Shown = more ? Slots : [.. Slots.Where(s => !SkinGridViewModel.IsMoreMap(s.Map))];
}

/// <summary>One slot of the grid: empty, or a map with its thumbnail, file name and where it came from.</summary>
public sealed class SkinSlotViewModel : ObservableObject
{
    private readonly SkinGridViewModel _grid;
    private ImageSource? _thumbnail;
    private bool _loading;
    private bool _isMissing;

    internal SkinSlotViewModel(SkinGridViewModel grid, SkinRegion region, SkinMap map)
    {
        _grid = grid;
        Region = region;
        Map = map;
        ClearCommand = new RelayCommand(() => _grid.Clear(this), () => !IsEmpty);
        PickFileCommand = new RelayCommand(() => _grid.PickFile(this), () => _grid.CanPickFile);
    }

    public SkinRegion Region { get; }

    public SkinMap Map { get; }

    /// <summary>"Face Diffuse".</summary>
    public string Title => $"{Region} {Map}";

    public SkinSlotEntry? Entry { get; private set; }

    public bool IsEmpty => Entry is null;

    public string FileName => Entry is null ? "" : Path.GetFileName(Entry.Path);

    /// <summary>True when the map's file isn't there any more: shown as missing, never a crash.</summary>
    public bool IsMissing
    {
        get => _isMissing;
        private set => SetProperty(ref _isMissing, value);
    }

    /// <summary>What a screen reader says: "Face Diffuse: demo_face_D.png", "Face Detail: empty".</summary>
    public string AutomationText => IsEmpty ? $"{Title}: empty" : $"{Title}: {FileName}{(IsMissing ? ", missing" : "")}";

    public string ToolTip
    {
        get
        {
            if (Entry is null)
                return $"{Title} is empty: drag a map here from the tray, or press to choose one.";
            var from = Entry.Source.Length == 0 ? "" : $"\nFrom {Entry.Source}" + (Entry.Kind.Length > 0 ? $" ({SkinTrayKinds.Label(Entry.Kind)})" : "");
            return $"{Title}{from}\n{Entry.Path}{(IsMissing ? "\nMissing: the file was moved, renamed or deleted." : "")}";
        }
    }

    public ICommand ClearCommand { get; }

    public ICommand PickFileCommand { get; }

    /// <summary>The slot's menu now: the tray's maps for it, then a file, then empty.</summary>
    public IReadOnlyList<SkinSlotChoice> Choices()
    {
        var choices = new List<SkinSlotChoice>();
        foreach (var group in _grid.Candidates(this).GroupBy(c => c.Group))
        {
            choices.Add(new SkinSlotChoice(group.Key.Header, null));
            choices.AddRange(group.Select(c => new SkinSlotChoice($"{c.Item.KindLabel}: {c.Item.FileName}", new RelayCommand(() => Drop(c.Item)), c.Item.Path)));
        }
        choices.Add(new SkinSlotChoice("Pick a file…", PickFileCommand));
        choices.Add(new SkinSlotChoice("Empty this slot", ClearCommand));
        return choices;
    }

    /// <summary>A tray map was dropped on the slot, or chosen in its menu.</summary>
    public void Drop(SkinTrayItemViewModel item) => _grid.Put(this, item);

    /// <summary>A small thumbnail, decoded off the UI thread on first use; null while loading, when empty, missing or unreadable.</summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (_thumbnail is null && !_loading && Entry is { } entry && !_isMissing)
            {
                _loading = true;
                _ = LoadAsync(entry);
            }
            return _thumbnail;
        }
    }

    private async Task LoadAsync(SkinSlotEntry entry)
    {
        ImageSource? image;
        try
        {
            image = await _grid.Work.Run(() => SkinTrayItemViewModel.Decode(entry.Path));
        }
        catch (Exception)
        {
            image = null;
        }
        // Another map may have taken the slot while this one loaded.
        if (image is null || Entry != entry)
            return;
        _thumbnail = image;
        OnPropertyChanged(nameof(Thumbnail));
    }

    internal void Update(SkinSlotEntry? entry)
    {
        if (Entry == entry)
            return;
        Entry = entry;
        Reset(entry is not null && SkinBuilderViewModel.IsMissing(entry.Path));
    }

    internal void CheckMissing()
    {
        var missing = Entry is not null && SkinBuilderViewModel.IsMissing(Entry.Path);
        if (missing != _isMissing)
            Reset(missing);
    }

    private void Reset(bool missing)
    {
        _thumbnail = null;
        _loading = false;
        IsMissing = missing;
        foreach (var name in new[] { nameof(Entry), nameof(IsEmpty), nameof(FileName), nameof(Thumbnail), nameof(ToolTip), nameof(AutomationText) })
            OnPropertyChanged(name);
    }
}
