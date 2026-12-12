using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.Core.Data;
using VarManager.Core.SkinBuilder;
using VarManager.Core.SkinPresets;

namespace VarManager.App.TextureStudio;

/// <summary>A profile the list offers.</summary>
public sealed record SkinProfileChoice(string Id, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A choice in the Face or Nails list: what the preset gets ("" is the character's own default) and its label.</summary>
public sealed record SkinFaceChoice(string Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The Skin Builder's sliders and slider profiles (T13-4), over <see cref="SkinSliders"/> (kept in
/// <c>skinbuilder.json</c> with the slots) and <see cref="SkinProfileStore"/> (<c>skinprofiles.json</c>). The
/// rules are in those; this shows them and saves: a moment after the last change of a slider (a held key changes it
/// many times a second), once at the end of a drag, and at once when a profile is loaded or the tab is left.
/// </summary>
public sealed class SkinSlidersViewModel : ObservableObject
{
    /// <summary>How long after the last change of a slider the file is written.</summary>
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(500);

    private readonly SkinGridViewModel _grid;
    private readonly Func<Func<string, bool>?> _confirm;
    private readonly SkinProfileStore _store;
    private readonly string _dataFolder;
    private IReadOnlyList<SkinProfileChoice> _profiles = [];
    private bool _changingProfiles;
    private SkinColorViewModel? _openColor;
    private SkinSliderSettings? _before;
    private string? _notice;
    private bool _noticeIsWarning;
    private bool _dragging;
    private bool _unsaved;
    private IDisposable? _saveTimer;
    private bool _isNaming;
    private string? _renamingId;
    private string _nameText = "";

    /// <param name="confirm">Gives the yes/no question to ask before deleting a profile; a null question answers yes (tests).</param>
    internal SkinSlidersViewModel(SkinGridViewModel grid, string profilesFile, Func<Func<string, bool>?> confirm)
    {
        _grid = grid;
        _confirm = confirm;
        _store = new SkinProfileStore(profilesFile);
        _dataFolder = Path.GetDirectoryName(_store.FilePath)!;
        Colors = [.. SkinPreset.ColorFields.Select(f => new SkinColorViewModel(this, f))];
        Numbers = [.. SkinPreset.NumberFields.Select(f => new SkinNumberViewModel(this, f))];
        Choices = [.. SkinChoices.Kinds.Select(k => new SkinChoiceViewModel(this, k))];
        ResetAllCommand = new RelayCommand(ResetAll, () => Profile is not null && IsChanged);
        UndoCommand = new RelayCommand(Undo, () => CanUndo);
        OverwriteCommand = new RelayCommand(Overwrite, () => IsOwnProfile && IsChanged);
        SaveAsCommand = new RelayCommand(() => StartNaming(rename: false));
        RenameCommand = new RelayCommand(() => StartNaming(rename: true), () => IsOwnProfile);
        DeleteCommand = new RelayCommand(Delete, () => IsOwnProfile);
        SaveNameCommand = new RelayCommand(SaveName, () => IsNaming);
        CancelNameCommand = new RelayCommand(() => IsNaming = false);
        AttachCommand = new RelayCommand(Attach, () => CanAttach);
        DetachCommand = new RelayCommand(Detach, () => AttachedProfile is not null);
        LoadAttachedCommand = new RelayCommand(() => LoadProfile(AttachedProfile), () => CanLoadAttached);
    }

    internal SkinSliders Model => _grid.Model.Sliders;

    internal string Character => _grid.Model.File.Character;

    /// <summary>Skin Color, Specular Color and Subsurface Color.</summary>
    public IReadOnlyList<SkinColorViewModel> Colors { get; }

    /// <summary>The nine numeric sliders.</summary>
    public IReadOnlyList<SkinNumberViewModel> Numbers { get; }

    /// <summary>Face and Nails.</summary>
    public IReadOnlyList<SkinChoiceViewModel> Choices { get; }

    /// <summary>The color whose picker is open, or null.</summary>
    public SkinColorViewModel? OpenColor
    {
        get => _openColor;
        internal set
        {
            var was = _openColor;
            if (!SetProperty(ref _openColor, value))
                return;
            was?.OpenChanged();
            value?.OpenChanged();
            OnPropertyChanged(nameof(HasOpenColor));
        }
    }

    public bool HasOpenColor => _openColor is not null;

    // ---- Loading and saving -------------------------------------------------------------------

    /// <summary>Reads the profiles and the slider spans; the slider values came with the grid's file.</summary>
    internal void Load()
    {
        var result = _store.Load();
        if (result.Status == DataFileLoadStatus.LoadedFromBackup)
            SetNotice("Your slider profiles couldn't be read; their previous copy was used. The unreadable file was kept beside it.", warning: true);
        else if (result.Status == DataFileLoadStatus.Unreadable)
            SetNotice("Your slider profiles couldn't be read, so only the built-in ones are listed. The unreadable file was kept beside it.", warning: true);
        else if (result.Status == DataFileLoadStatus.LoadedNewerVersion)
            SetNotice("Your slider profiles were written by a newer version of Var Manager. "
                + (result.PreservedFile is null ? "Something in them may be missing here." : "A copy was kept beside the file."), warning: true);
        else if (_store.Repaired)
            SetNotice("Some values in your slider profiles couldn't be read, so VaM's defaults are used for them. A copy of the file as it was is kept beside it.", warning: true);
        var ranges = new SkinSliderRangeStore(_dataFolder).LoadOrBuiltIn().File;
        foreach (var number in Numbers)
            number.Range = SkinSliderRangeStore.Find(ranges, SkinPreset.SkinStorable, number.Field)
                ?? SkinSliderRangeStore.Find(SkinSliderRanges.BuiltIn, SkinPreset.SkinStorable, number.Field)
                ?? new SkinSliderRange { Field = number.Field, Max = 1 };
        UpdateProfiles();
        UpdateValues();
    }

    /// <summary>Starts a one-shot timer and returns a handle that stops it; a dispatcher timer by default. Tests give their own.</summary>
    public Func<TimeSpan, Action, IDisposable> StartTimer { get; set; } = Shell.ToastViewModel.StartDispatcherTimer;

    /// <summary>Saves a change still waiting for its delay or for a drag to end: when the tab or the app closes.</summary>
    public void Flush() => EndDrag();

    /// <summary>A slider is being dragged: the file is written once, when it is let go.</summary>
    public void BeginDrag() => _dragging = true;

    public void EndDrag()
    {
        _dragging = false;
        if (_unsaved)
            SaveNow();
    }

    /// <summary>The user changed a slider.</summary>
    internal void Changed()
    {
        _before = null;
        UpdateState();
        _unsaved = true;
        if (_dragging)
            return;
        _saveTimer?.Dispose();
        _saveTimer = StartTimer(SaveDelay, Save);
    }

    /// <summary>Saves now, or at the end of the drag.</summary>
    private void Save()
    {
        _unsaved = true;
        if (!_dragging)
            SaveNow();
    }

    private void SaveNow()
    {
        _saveTimer?.Dispose();
        _saveTimer = null;
        // One that couldn't be written is tried again at the next change or when the tab is left.
        _unsaved = !_grid.Save();
    }

    /// <summary>Runs a change of the profiles file; false when it couldn't be written (the change stays until the app closes).</summary>
    private bool Try(Action change)
    {
        try
        {
            change();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            SetNotice($"The slider profiles couldn't be saved: {e.Message}", warning: true);
            return false;
        }
    }

    // ---- What happened ------------------------------------------------------------------------

    /// <summary>What was loaded, saved or attached last, or null.</summary>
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

    // ---- Profiles -----------------------------------------------------------------------------

    /// <summary>The built-in profiles, then the user's.</summary>
    public IReadOnlyList<SkinProfileChoice> Profiles
    {
        get => _profiles;
        private set => SetProperty(ref _profiles, value);
    }

    /// <summary>The profile the sliders came from, or null when it is gone.</summary>
    internal SkinProfile? Profile => _store.Find(Model.Settings.ProfileId);

    /// <summary>Picking a profile loads it; changes it replaces can be put back with Undo.</summary>
    public SkinProfileChoice? SelectedProfile
    {
        get => _changingProfiles ? null : _profiles.FirstOrDefault(p => p.Id == Profile?.Id);
        set
        {
            // The list sets null while its items change; only a pick counts.
            if (value is not null && value != SelectedProfile)
                LoadProfile(_store.Find(value.Id));
        }
    }

    /// <summary>The sliders differ from their profile: the changes are kept with this skin, but no profile has them.</summary>
    public bool IsChanged => Model.IsChanged(Profile);

    /// <summary>The profile is one of the user's, so it can be changed; the built-in ones can't.</summary>
    public bool IsOwnProfile => Profile is { } profile && !_store.IsBuiltIn(profile);

    /// <summary>How the sliders and their profile go together.</summary>
    public string ProfileText => Profile is null ? "These settings aren't saved in a profile."
        : !IsChanged ? IsOwnProfile ? "" : "Built in: it can't be changed."
        : IsOwnProfile ? "Changed. Press Save changes to keep them in this profile."
        : "Changed. Press Save as new to keep them in a profile of your own.";

    public ICommand ResetAllCommand { get; }

    /// <summary>Puts back the sliders the last profile or reset replaced.</summary>
    public ICommand UndoCommand { get; }

    public bool CanUndo => _before is not null;

    public ICommand OverwriteCommand { get; }

    public ICommand SaveAsCommand { get; }

    public ICommand RenameCommand { get; }

    public ICommand DeleteCommand { get; }

    /// <summary>Loads a profile over the sliders because the user asked for it.</summary>
    private void LoadProfile(SkinProfile? profile)
    {
        if (profile is null)
            return;
        // Only changes no profile has are worth an Undo; loading a second profile keeps the first one's.
        var lost = IsChanged;
        if (lost)
            _before = Model.Snapshot();
        Model.Load(profile);
        SetNotice($"Loaded the profile {profile.Name}." + (lost ? " Your own changes were replaced; Undo puts them back." : ""));
        UpdateValues();
        Save();
    }

    private void ResetAll()
    {
        if (Profile is not { } profile)
            return;
        _before = Model.Snapshot();
        Model.Load(profile);
        SetNotice($"Every slider is back to the profile {profile.Name}. Undo puts your changes back.");
        UpdateValues();
        Save();
    }

    private void Undo()
    {
        if (_before is null)
            return;
        Model.Restore(_before);
        _before = null;
        SetNotice("Your changes are back.");
        UpdateValues();
        Save();
    }

    private void Overwrite()
    {
        if (Profile is not { } profile || !IsOwnProfile)
            return;
        var others = _store.AttachedElsewhere(profile, Set);
        if (Try(() => _store.Overwrite(profile, Model)))
            SetNotice($"Saved the sliders in the profile {profile.Name}." + (others.Count == 0 ? ""
                : others.Count == 1 ? $" It is also attached to another set ({others[0]}), which gets the new settings the next time it fills the slots."
                : $" It is also attached to {others.Count} other sets, which get the new settings the next time they fill the slots."));
        AfterProfileChange();
    }

    private void Delete()
    {
        if (Profile is not { } profile || !IsOwnProfile)
            return;
        var sets = _store.AttachedCount(profile);
        if (_confirm() is { } ask && !ask($"Delete the profile {profile.Name}?"
                + (sets == 0 ? "" : $" It is attached to {(sets == 1 ? "1 set" : $"{sets} sets")}, which then {(sets == 1 ? "has" : "have")} no recommended settings.")
                + " The sliders stay as they are now."))
            return;
        if (profile.Id == _renamingId)
            IsNaming = false;
        if (Try(() => _store.Delete(profile)))
            SetNotice($"Deleted the profile {profile.Name}. The sliders stay as they are; Save as new keeps them in a profile again.");
        AfterProfileChange();
    }

    /// <summary>The name field is open, for a new profile or a new name.</summary>
    public bool IsNaming
    {
        get => _isNaming;
        private set
        {
            if (SetProperty(ref _isNaming, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>The profile being renamed, or null for a new one. The list may have moved on to another meanwhile.</summary>
    private SkinProfile? Renaming => _store.Find(_renamingId);

    public string NameLabel => Renaming is { } profile ? $"New name for {profile.Name}" : "Profile name";

    public string NameText
    {
        get => _nameText;
        set
        {
            if (SetProperty(ref _nameText, value ?? ""))
                OnPropertyChanged(nameof(NameProblem));
        }
    }

    /// <summary>Why the name can't be used; empty when it can, or while nothing is typed.</summary>
    public string NameProblem => _nameText.Length == 0 ? "" : _store.NameProblem(_nameText, Renaming) ?? "";

    public ICommand SaveNameCommand { get; }

    public ICommand CancelNameCommand { get; }

    private void StartNaming(bool rename)
    {
        _renamingId = rename ? Profile?.Id : null;
        // A new profile is usually for the set in the slots, so its name is the first suggestion.
        var suggestion = rename ? Profile?.Name : Set?.Source is { Length: > 0 } source ? source[(source.IndexOf('·') + 1)..].Trim() : "";
        NameText = !rename && _store.NameProblem(suggestion) is not null ? "" : suggestion ?? "";
        OnPropertyChanged(nameof(NameLabel));
        OnPropertyChanged(nameof(NameProblem));
        IsNaming = true;
    }

    private void SaveName()
    {
        var renaming = Renaming;
        if (_store.NameProblem(NameText, renaming) is { } problem)
        {
            SetNotice(problem, warning: true);
            return;
        }
        if (renaming is not null)
        {
            var old = renaming.Name;
            if (Try(() => _store.Rename(renaming, NameText)))
                SetNotice($"The profile {old} is called {renaming.Name} now.");
        }
        else if (Try(() => _store.Add(NameText, Model)))
            SetNotice($"Saved the sliders as the profile {Profile?.Name}.");
        IsNaming = false;
        AfterProfileChange();
    }

    private void AfterProfileChange()
    {
        UpdateProfiles();
        // Resetting a slider goes back to its profile, whose values may be new.
        UpdateValues();
        Save();
    }

    private void UpdateProfiles()
    {
        var choices = _store.All.Select(p => new SkinProfileChoice(p.Id, p.Name)).ToList();
        if (choices.SequenceEqual(Profiles))
            return;
        // Nothing selected while the list changes: otherwise WPF keeps the selection but shows an empty box.
        _changingProfiles = true;
        OnPropertyChanged(nameof(SelectedProfile));
        Profiles = choices;
        _changingProfiles = false;
        OnPropertyChanged(nameof(SelectedProfile));
    }

    // ---- Attached to a set --------------------------------------------------------------------

    /// <summary>The set whose maps are in the slots, or null when they are empty.</summary>
    private SkinSetIdentity? Set => SkinSetIdentity.Of(_grid.Model);

    private SkinProfile? AttachedProfile => _store.AttachedTo(Set);

    /// <summary>Which profile loads with the set in the slots, and what to do to attach one.</summary>
    public string SetText
    {
        get
        {
            if (Set is not { } set)
                return "Fill the slots first. A profile can then be attached to that set, and loads by itself each time the set is used.";
            var attached = AttachedProfile is { } profile ? $"{profile.Name} is attached to this set ({set.Label}) and loads with it."
                : $"No profile is attached to this set ({set.Label}).";
            return Profile is null || IsChanged ? attached + " To attach these settings, save them in a profile first." : attached;
        }
    }

    public bool CanAttach => Set is not null && !IsChanged && Profile is { } profile && AttachedProfile?.Id != profile.Id;

    public bool HasAttached => AttachedProfile is not null;

    /// <summary>The set has a profile, but the sliders show something else.</summary>
    public bool CanLoadAttached => AttachedProfile is { } attached && (IsChanged || attached.Id != Profile?.Id);

    public ICommand AttachCommand { get; }

    public ICommand DetachCommand { get; }

    /// <summary>Loads the set's own profile after the sliders were kept.</summary>
    public ICommand LoadAttachedCommand { get; }

    private void Attach()
    {
        if (!CanAttach || Set is not { } set || Profile is not { } profile)
            return;
        if (Try(() => _store.Attach(profile, set)))
            SetNotice($"{profile.Name} is attached to {set.Label}: it loads by itself when that set fills the slots.");
        UpdateState();
    }

    private void Detach()
    {
        if (Set is not { } set)
            return;
        if (Try(() => _store.Detach(set)))
            SetNotice($"{set.Label} has no attached profile now. The sliders stay as they are.");
        UpdateState();
    }

    /// <summary>
    /// A send's maps went into the slots: the profile attached to the set they hold now loads, unless the sliders hold
    /// changes. That is the same set <see cref="SetText"/> and the buttons are about. Changes an earlier profile or
    /// reset replaced can still be undone. Returns what happened, for the tray's line. The grid saves.
    /// </summary>
    internal string OnFilled(SkinTrayGroup group)
    {
        if (Model.LoadAttached(_store, SkinSetIdentity.Of(_grid.Model, group)) is not { } load)
            return "";
        var name = load.Profile.Name;
        SetNotice(load.Loaded ? $"Loaded the profile {name}, which is attached to this set." + (CanUndo ? " Undo still puts your earlier changes back." : "")
            : $"This set has the profile {name} attached. Your own changes to the sliders were kept; press Load the set's profile to use it.", warning: !load.Loaded);
        if (load.Loaded)
        {
            UpdateValues();
            return $" The sliders were set from its profile {name}.";
        }
        return $" The sliders keep your changes; the set's own profile is {name}.";
    }

    // ---- After a change -----------------------------------------------------------------------

    /// <summary>The slots or the character changed.</summary>
    internal void OnGridChanged()
    {
        foreach (var choice in Choices)
            choice.Update();
        UpdateState();
    }

    /// <summary>Every slider may have a new value.</summary>
    private void UpdateValues()
    {
        foreach (var color in Colors)
            color.Update();
        foreach (var number in Numbers)
            number.Update();
        foreach (var choice in Choices)
            choice.Update();
        UpdateState();
    }

    private void UpdateState()
    {
        foreach (var name in new[] { nameof(SelectedProfile), nameof(IsChanged), nameof(IsOwnProfile), nameof(ProfileText), nameof(CanUndo), nameof(SetText),
                     nameof(CanAttach), nameof(HasAttached), nameof(CanLoadAttached) })
            OnPropertyChanged(name);
        RelayCommand.RaiseCanExecuteChanged();
        _grid.OnPresetChanged();
    }

    /// <summary>What resetting one slider goes back to: the profile's value, or VaM's default when the profile is gone or doesn't list it.</summary>
    internal (float Value, string From) ResetNumber(string field) =>
        Profile is { } profile && profile.Sliders.TryGetValue(field, out var value) ? (value, profile.Name) : (SkinProfiles.VamDefault.Sliders[field], SkinProfiles.VamDefault.Name);

    internal (HsvColor Value, string From) ResetColor(string field) =>
        Profile is { Colors: { } colors } profile && colors.TryGetValue(field, out var value) ? (value, profile.Name) : (SkinProfiles.VamDefault.Colors[field], SkinProfiles.VamDefault.Name);
}

/// <summary>One numeric slider: VaM's name, its span, the value as a slider position and as a typed number.</summary>
public sealed class SkinNumberViewModel : ObservableObject
{
    private readonly SkinSlidersViewModel _sliders;
    private SkinSliderRange _range = new() { Max = 1 };
    private bool _updating;

    internal SkinNumberViewModel(SkinSlidersViewModel sliders, string field)
    {
        _sliders = sliders;
        Field = field;
        ResetCommand = new RelayCommand(() => Set(_sliders.ResetNumber(Field).Value, rescale: true), () => Value != _sliders.ResetNumber(Field).Value);
    }

    /// <summary>VaM's name for the slider, also the preset field it writes.</summary>
    public string Field { get; }

    /// <summary>VaM's usual span (T13-1); a value outside it is fine.</summary>
    internal SkinSliderRange Range
    {
        get => _range;
        set
        {
            _range = value;
            Minimum = value.Min;
            Maximum = value.Max;
        }
    }

    private float Value => _sliders.Model.Number(Field);

    /// <summary>The slider's ends: VaM's span, made longer to show a value outside it.</summary>
    public double Minimum { get; private set; }

    public double Maximum { get; private set; } = 1;

    /// <summary>An arrow key's step, and a Page Up or Page Down's.</summary>
    public double SmallStep => _range.Max - _range.Min > 2 ? 0.1 : 0.01;

    public double LargeStep => SmallStep * 10;

    /// <summary>The slider's position. Moving it gives three decimals, like VaM; a value it only shows is never rounded.</summary>
    public double Position
    {
        get => Value;
        set
        {
            if (_updating || (float)value == Value)
                return;
            Set((float)Math.Round(value, 3), rescale: false);
        }
    }

    /// <summary>The exact value. A typed number may lie outside the span; a comma is a decimal point too; anything else puts the old one back.</summary>
    public string Text
    {
        get => SkinPreset.FormatFloat(Value);
        set
        {
            if (SkinPreset.ParseFloat(value?.Trim().Replace(',', '.')) is { } number && float.IsFinite(number) && number != Value)
                Set(number, rescale: true);
            else
                OnPropertyChanged();
        }
    }

    public bool IsOutside => !_range.Contains(Value);

    private string SpanText => $"{SkinPreset.FormatFloat(_range.Min)} to {SkinPreset.FormatFloat(_range.Max)}";

    public string OutsideText => IsOutside ? $"Outside VaM's usual {SpanText}. VaM accepts it." : "";

    public string ToolTip => $"VaM's slider goes from {SpanText}. You can type a number outside that too.";

    public string ResetToolTip
    {
        get
        {
            var (value, from) = _sliders.ResetNumber(Field);
            return $"Back to {SkinPreset.FormatFloat(value)}, from {from}. Double-clicking the slider does the same.";
        }
    }

    public ICommand ResetCommand { get; }

    private void Set(float value, bool rescale)
    {
        _sliders.Model.SetNumber(Field, value);
        Show(rescale);
        _sliders.Changed();
    }

    internal void Update() => Show(rescale: true);

    /// <param name="rescale">Fits the slider's ends to the value; not while it is dragged, or an end would follow the pointer inwards.</param>
    private void Show(bool rescale)
    {
        // The slider pulls its position inside its ends as they change; that is never a move by the user.
        _updating = true;
        if (rescale)
        {
            var (min, max) = _range.SpanFor(Value);
            SetEnds(Math.Min(min, Minimum), Math.Max(max, Maximum));
            OnPropertyChanged(nameof(Position));
            SetEnds(min, max);
        }
        OnPropertyChanged(nameof(Position));
        _updating = false;
        foreach (var name in new[] { nameof(Text), nameof(IsOutside), nameof(OutsideText), nameof(ToolTip), nameof(ResetToolTip), nameof(SmallStep), nameof(LargeStep) })
            OnPropertyChanged(name);
    }

    private void SetEnds(double min, double max)
    {
        Minimum = min;
        Maximum = max;
        OnPropertyChanged(nameof(Minimum));
        OnPropertyChanged(nameof(Maximum));
    }
}

/// <summary>
/// One color with its picker: hue, saturation and value as VaM stores them, and a hex code. Changing one of the
/// three leaves the other two exactly as they were; the hex code is only read when the user types another one.
/// </summary>
public sealed class SkinColorViewModel : ObservableObject
{
    private const int SquareSize = 64;

    private readonly SkinSlidersViewModel _sliders;

    internal SkinColorViewModel(SkinSlidersViewModel sliders, string field)
    {
        _sliders = sliders;
        Field = field;
        ResetCommand = new RelayCommand(() => Set(_sliders.ResetColor(Field).Value), () => Color != _sliders.ResetColor(Field).Value);
    }

    /// <summary>VaM's name for the color, also the preset field it writes.</summary>
    public string Field { get; }

    private HsvColor Color => _sliders.Model.Color(Field);

    /// <summary>The picker is open below the colors; one at a time.</summary>
    public bool IsOpen
    {
        get => _sliders.OpenColor == this;
        set
        {
            if (value != IsOpen)
                _sliders.OpenColor = value ? this : null;
        }
    }

    internal void OpenChanged() => OnPropertyChanged(nameof(IsOpen));

    public double Hue
    {
        get => Color.H;
        set => Move(Color.H, value, v => Color with { H = v });
    }

    public double Saturation
    {
        get => Color.S;
        set => Move(Color.S, value, v => Color with { S = v });
    }

    public double Value
    {
        get => Color.V;
        set => Move(Color.V, value, v => Color with { V = v });
    }

    private void Move(float now, double value, Func<float, HsvColor> with)
    {
        // A stored value outside 0..1 shows at the slider's end; showing it isn't a change.
        var moved = (float)Math.Round(Math.Clamp(value, 0, 1), 4);
        if ((float)value != now && moved != Math.Clamp(now, 0f, 1f))
            Set(with(moved));
    }

    public string HueText => FormattableString.Invariant($"{Color.H * 360:0}°");

    public string SaturationText => FormattableString.Invariant($"{Color.S * 100:0} %");

    public string ValueText => FormattableString.Invariant($"{Color.V * 100:0} %");

    /// <summary>The color as a hex code; another code sets it, anything that isn't one puts the old back.</summary>
    public string Hex
    {
        get => SkinColors.ToHex(Color);
        set
        {
            if (SkinColors.FromHex(value, Color) is { } color && color != Color)
                Set(color);
            else
                OnPropertyChanged();
        }
    }

    /// <summary>What a screen reader says on the color's button.</summary>
    public string AutomationText => $"{Field}, hex {Hex}";

    public string ResetToolTip => $"Back to the color in {_sliders.ResetColor(Field).From}.";

    public ICommand ResetCommand { get; }

    /// <summary>One pixel of the color, stretched over the button's swatch: the data itself, so not a theme color.</summary>
    public ImageSource Swatch => Image(1, 1, (_, _) => Color);

    /// <summary>The picker's square: saturation to the right, value upwards, in this hue.</summary>
    public ImageSource Square => Image(SquareSize, SquareSize, (x, y) => new HsvColor(Color.H, x / (SquareSize - 1f), 1 - y / (SquareSize - 1f)));

    /// <summary>The strip over the hue slider.</summary>
    public static ImageSource HueStrip { get; } = Image(181, 1, (x, _) => new HsvColor(x / 180f, 1, 1));

    private static ImageSource Image(int width, int height, Func<int, int, HsvColor> color)
    {
        var pixels = new byte[width * height * 3];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
                (pixels[(y * width + x) * 3], pixels[(y * width + x) * 3 + 1], pixels[(y * width + x) * 3 + 2]) = SkinColors.ToRgb(color(x, y));
        }
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Rgb24, null, pixels, width * 3);
        image.Freeze();
        return image;
    }

    private void Set(HsvColor color)
    {
        _sliders.Model.SetColor(Field, color);
        Update();
        _sliders.Changed();
    }

    internal void Update()
    {
        foreach (var name in new[] { nameof(Hue), nameof(Saturation), nameof(Value), nameof(HueText), nameof(SaturationText), nameof(ValueText), nameof(Hex),
                     nameof(AutomationText), nameof(ResetToolTip), nameof(Swatch), nameof(Square) })
            OnPropertyChanged(name);
    }
}

/// <summary>The Face or Nails list: the choices the character's skin has in VaM (<see cref="SkinChoices"/>).</summary>
public sealed class SkinChoiceViewModel : ObservableObject
{
    private readonly SkinSlidersViewModel _sliders;
    private IReadOnlyList<SkinFaceChoice> _items = [];
    private bool _changing;

    internal SkinChoiceViewModel(SkinSlidersViewModel sliders, string kind)
    {
        _sliders = sliders;
        Kind = kind;
    }

    /// <summary>"Face" or "Nails", as in VaM's skin menu.</summary>
    public string Kind { get; }

    public IReadOnlyList<SkinFaceChoice> Items
    {
        get => _items;
        private set => SetProperty(ref _items, value);
    }

    public SkinFaceChoice? Selected
    {
        get
        {
            if (_changing)
                return null;
            var choice = SkinChoices.Effective(_sliders.Character, Kind, _sliders.Model.Choice(Kind));
            // A preset may name the default outright.
            return _items.FirstOrDefault(i => i.Value == (choice == SkinChoices.For(_sliders.Character, Kind)?.Default ? "" : choice));
        }
        set
        {
            // The list sets null while its items change; only a pick counts.
            if (value is null || value == Selected)
                return;
            _sliders.Model.SetChoice(Kind, value.Value);
            Update();
            _sliders.Changed();
        }
    }

    /// <summary>There is something to choose.</summary>
    public bool CanChoose => _items.Count > 1;

    /// <summary>Why there is nothing to choose, or that the chosen one isn't this character's; empty when all is plain.</summary>
    public string Hint
    {
        get
        {
            var character = _sliders.Character;
            var choice = _sliders.Model.Choice(Kind);
            if (character.Length == 0)
                return "Pick a character first.";
            if (SkinChoices.For(character) is null)
                return $"The choices of {character} aren't known, so it keeps its own.";
            if (SkinChoices.For(character, Kind) is null)
                return $"{character} has no {Kind} choices in VaM.";
            return choice.Length > 0 && SkinChoices.Effective(character, Kind, choice).Length == 0 ? $"{character} has no {choice}, so its default is used." : "";
        }
    }

    internal void Update()
    {
        var character = _sliders.Character;
        var items = new List<SkinFaceChoice>();
        if (SkinChoices.For(character, Kind) is { } list)
        {
            // The default is kept as "nothing chosen", so it follows the character when that changes.
            items.AddRange(list.Choices.Select(c => c == list.Default ? new SkinFaceChoice("", $"{c} (default)") : new SkinFaceChoice(c, c)));
        }
        else
        {
            items.Add(new SkinFaceChoice("", "Default"));
            // A character that isn't known keeps the choice it came with.
            if (SkinChoices.For(character) is null && _sliders.Model.Choice(Kind) is { Length: > 0 } own)
                items.Add(new SkinFaceChoice(own, own));
        }
        if (!items.SequenceEqual(_items))
        {
            // Nothing selected while the list changes: otherwise WPF keeps the selection but shows an empty box.
            _changing = true;
            OnPropertyChanged(nameof(Selected));
            Items = items;
            _changing = false;
        }
        foreach (var name in new[] { nameof(Selected), nameof(CanChoose), nameof(Hint) })
            OnPropertyChanged(name);
    }
}
