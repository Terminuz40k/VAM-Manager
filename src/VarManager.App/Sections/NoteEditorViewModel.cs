using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.User;

namespace VarManager.App.Sections;

/// <summary>
/// Edits the note on packages (D16-2): in the detail pane for one package, and above the list for
/// the selection (Add note / Edit note in the context menu). Saving writes user.json at once; notes
/// never go through the pending queue.
/// </summary>
public sealed class NoteEditorViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<PackageRowViewModel>, string?, bool, bool> _save;
    private readonly Action? _close;
    private string _text;
    private string _savedText;
    private bool _versionOnly;
    private bool _savedVersionOnly;

    /// <param name="save">Saves the note (null clears it) for the rows, version only or not; false when it couldn't be saved.</param>
    /// <param name="close">Closes the editor after Save, Clear or Cancel; null for the detail pane, which stays.</param>
    public NoteEditorViewModel(IReadOnlyList<PackageRowViewModel> rows, Func<IReadOnlyList<PackageRowViewModel>, string?, bool, bool> save, Action? close = null)
    {
        Rows = rows;
        _save = save;
        _close = close;
        _text = _savedText = "";
        ReadRows();
        SaveCommand = new RelayCommand(Save, () => IsDirty);
        ClearCommand = new RelayCommand(Clear, () => Rows.Any(r => r.HasNote) || _text.Length > 0);
        CancelCommand = new RelayCommand(Cancel);
    }

    public IReadOnlyList<PackageRowViewModel> Rows { get; }

    /// <summary>"Note", or "Note for 3 packages".</summary>
    public string Header => Rows.Count == 1 ? "Note" : $"Note for {Rows.Count:N0} packages";

    /// <summary>"Note for Creator.Package", for the editor above the list.</summary>
    public string Title => Rows.Count == 1 ? $"Note for {Rows[0].Creator}.{Rows[0].Package}" : Header;

    /// <summary>The selected packages have different notes, so the box starts empty.</summary>
    public bool IsMixed
    {
        get => _isMixed;
        private set
        {
            if (SetProperty(ref _isMixed, value))
                OnPropertyChanged(nameof(MixedText));
        }
    }

    private bool _isMixed;

    /// <summary>
    /// Shows the rows' notes as they are now, after a change made elsewhere (the context menu, another
    /// version's pane). Unsaved typing is left alone.
    /// </summary>
    public void Refresh()
    {
        if (!IsDirty)
            ReadRows();
    }

    private void ReadRows()
    {
        var notes = Rows.Select(r => r.Note).Distinct().ToList();
        IsMixed = notes.Count > 1;
        Saved(IsMixed ? "" : notes.FirstOrDefault() ?? "", Rows.Count == 1 && Rows[0].HasOwnNote);
    }

    public string? MixedText => IsMixed ? "The selected packages have different notes. Saving gives them all this note." : null;

    /// <summary>What is typed in the box.</summary>
    public string Text
    {
        get => _text;
        set
        {
            if (SetProperty(ref _text, value ?? ""))
                OnPropertyChanged(nameof(IsDirty));
        }
    }

    /// <summary>One package with a version: the note can be kept to that version.</summary>
    public bool CanBeVersionOnly => Rows.Count == 1 && Rows[0].Version is not null;

    /// <summary>"Only for v3".</summary>
    public string VersionOnlyText => CanBeVersionOnly ? $"Only for v{Rows[0].Version}" : "";

    /// <summary>The note is for this version only; off, it shows on every version of the package.</summary>
    public bool VersionOnly
    {
        get => _versionOnly;
        set
        {
            if (SetProperty(ref _versionOnly, value && CanBeVersionOnly))
                OnPropertyChanged(nameof(IsDirty));
        }
    }

    /// <summary>Something changed since the note was opened or last saved.</summary>
    public bool IsDirty =>
        !string.Equals(UserStore.NormalizeNote(_text), UserStore.NormalizeNote(_savedText), StringComparison.Ordinal)
        || _versionOnly != _savedVersionOnly;

    public ICommand SaveCommand { get; }

    /// <summary>Removes the note that shows (a version's own note first; the note for every version then shows again).</summary>
    public ICommand ClearCommand { get; }

    /// <summary>Puts the box back to the saved note, and closes the editor above the list.</summary>
    public ICommand CancelCommand { get; }

    public void Save()
    {
        var note = UserStore.NormalizeNote(_text);
        if (!_save(Rows, note, _versionOnly && note is not null))
            return;
        Saved(note ?? "", _versionOnly && note is not null);
        _close?.Invoke();
    }

    public void Clear()
    {
        if (!_save(Rows, null, false))
            return;
        // A version's own note is gone; the note for every version may show now.
        var shown = Rows.Count == 1 ? Rows[0].Note ?? "" : "";
        Saved(shown, Rows.Count == 1 && Rows[0].HasOwnNote);
        _close?.Invoke();
    }

    private void Cancel()
    {
        Text = _savedText;
        VersionOnly = _savedVersionOnly;
        _close?.Invoke();
    }

    private void Saved(string text, bool versionOnly)
    {
        _savedText = text;
        _savedVersionOnly = versionOnly;
        _text = text;
        _versionOnly = versionOnly;
        OnPropertyChanged(nameof(Text));
        OnPropertyChanged(nameof(VersionOnly));
        OnPropertyChanged(nameof(IsDirty));
    }
}
