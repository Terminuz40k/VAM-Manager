using System.Globalization;
using System.Windows.Input;
using VarManager.App.Mvvm;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>An on/off choice in the picture's toolbar (U3-1): "Skin colour" while lighting the relief.</summary>
public sealed class StudioToggle : ObservableObject
{
    private readonly Func<bool> _get;
    private readonly Action<bool> _set;

    public StudioToggle(string label, Func<bool> get, Action<bool> set, string? toolTip = null)
    {
        Label = label;
        ToolTip = toolTip;
        _get = get;
        _set = set;
    }

    public string Label { get; }

    public string? ToolTip { get; }

    public bool IsOn
    {
        get => _get();
        set
        {
            if (value == _get())
                return;
            _set(value);
            OnPropertyChanged();
        }
    }

    /// <summary>The value changed somewhere else.</summary>
    public void Refresh() => OnPropertyChanged(nameof(IsOn));
}

/// <summary>
/// A view of a tab's own in the picture area (U3-1), next to the preview's: Cleanup's "Spots", the outline and the hair
/// flow on Brows, Convert's list of a whole set. Give them to <see cref="StudioPreviewPicture"/>; change the
/// properties at any time.
/// </summary>
/// <param name="id">Its id for <see cref="StudioPreviewPicture.ShowView"/>.</param>
/// <param name="label">One or two words: "Spots".</param>
/// <param name="content">What is shown: a view model with a template in the tab's resources, or an element.</param>
public sealed class StudioPictureView(string id, string label, object? content = null, string? toolTip = null) : ObservableObject
{
    private object? _content = content;
    private bool _isAvailable = true;
    private bool _hasPicture = true;
    private string? _problem;
    private string? _note;
    private double? _zoom;
    private IReadOnlyList<StudioAction> _actions = [];
    private IReadOnlyList<StudioToggle> _toggles = [];

    public string Id { get; } = id;

    public string Label { get; } = label;

    public string? ToolTip { get; } = toolTip;

    /// <summary>Before the preview's own views, and the one shown first: "Spots". Otherwise after them.</summary>
    public bool IsFirst { get; init; }

    /// <summary>It shows the part chosen in the strip. False for a list of everything: picking a part then goes to the preview.</summary>
    public bool IsOfPart { get; init; } = true;

    public object? Content { get => _content; set => SetProperty(ref _content, value); }

    /// <summary>It can be chosen now; an outline that is still to be made can't.</summary>
    public bool IsAvailable { get => _isAvailable; set => SetProperty(ref _isAvailable, value); }

    /// <summary>False shows the tab's empty text in its place.</summary>
    public bool HasPicture { get => _hasPicture; set => SetProperty(ref _hasPicture, value); }

    /// <summary>Why there is nothing to show, in plain words, or null.</summary>
    public string? Problem { get => _problem; set => SetProperty(ref _problem, value); }

    /// <summary>A line on the picture, or null.</summary>
    public string? Note { get => _note; set => SetProperty(ref _note, value); }

    /// <summary>The zoom shown, 1 for the whole part; null for a view that doesn't zoom. Set it when the tab's own zoom changes (the wheel).</summary>
    public double? Zoom { get => _zoom; set => SetProperty(ref _zoom, value); }

    /// <summary>The buttons zoom by this factor, each press.</summary>
    public double ZoomStep { get; init; } = 1.25;

    /// <summary>Zooms about the middle by a factor; the tab keeps it within its limits and then sets <see cref="Zoom"/>.</summary>
    public Action<double>? ZoomBy { get; init; }

    /// <summary>Shows the whole part again.</summary>
    public Action? Fit { get; init; }

    /// <summary>Buttons in the toolbar for this view only: Undo.</summary>
    public IReadOnlyList<StudioAction> Actions { get => _actions; set => SetProperty(ref _actions, value); }

    /// <summary>On/off choices in the toolbar for this view only.</summary>
    public IReadOnlyList<StudioToggle> Toggles { get => _toggles; set => SetProperty(ref _toggles, value); }
}

/// <summary>
/// The picture area (U3-1): the toolbar (view, colour or relief, extra buttons, zoom) over whatever shows the
/// picture: <see cref="Content"/>, a view model drawn by its template (the preview, the results) or an element
/// (the Cleanup tile). Without a picture it says what is loaded and what to do next, and shows no zoom.
/// <see cref="StudioPreviewPicture"/> is one over the existing preview.
/// </summary>
public class StudioPictureViewModel : ObservableObject
{
    private IReadOnlyList<StudioChoice> _views = [];
    private IReadOnlyList<StudioChoice> _maps = [];
    private IReadOnlyList<StudioAction> _actions = [];
    private IReadOnlyList<StudioToggle> _toggles = [];
    private object? _content;
    private string? _ownNote;
    private bool _hasPicture;
    private bool _isLoading;
    private string _emptyTitle = "Nothing to show yet";
    private string _emptyText = "";
    private string? _note;
    private string? _problem;
    private double? _zoom;

    public StudioPictureViewModel()
    {
        ZoomInCommand = new RelayCommand(() => ZoomBy(ZoomStep), () => ShowsZoom);
        ZoomOutCommand = new RelayCommand(() => ZoomBy(1 / ZoomStep), () => ShowsZoom);
        FitCommand = new RelayCommand(Fit, () => ShowsZoom);
    }

    /// <summary>"Before / after", "Light it", "Neck border", "Spots"…; the control hides with fewer than two.</summary>
    public IReadOnlyList<StudioChoice> Views
    {
        get => _views;
        set
        {
            if (SetProperty(ref _views, value))
                OnPropertyChanged(nameof(ShowsViews));
        }
    }

    public bool ShowsViews => _views.Count > 1;

    /// <summary>"Colour", "Relief" and the part's other maps; hides with fewer than two.</summary>
    public IReadOnlyList<StudioChoice> Maps
    {
        get => _maps;
        set
        {
            if (SetProperty(ref _maps, value))
                OnPropertyChanged(nameof(ShowsMaps));
        }
    }

    public bool ShowsMaps => _maps.Count > 1;

    /// <summary>Buttons before the zoom, such as Undo.</summary>
    public IReadOnlyList<StudioAction> Actions { get => _actions; set => SetProperty(ref _actions, value); }

    /// <summary>On/off choices before the buttons.</summary>
    public IReadOnlyList<StudioToggle> Toggles { get => _toggles; set => SetProperty(ref _toggles, value); }

    /// <summary>What draws the picture; it stays loaded while there is none, behind the message.</summary>
    public object? Content { get => _content; set => SetProperty(ref _content, value); }

    public bool HasPicture
    {
        get => _hasPicture;
        set
        {
            if (SetProperty(ref _hasPicture, value))
                StateChanged();
        }
    }

    /// <summary>A first picture is being made. One already on screen stays, with no message.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        set
        {
            if (SetProperty(ref _isLoading, value))
                StateChanged();
        }
    }

    /// <summary>Why this view has nothing to show (no relief map, a file that can't be read), in plain words, or null.</summary>
    public string? Problem
    {
        get => _problem;
        set
        {
            if (SetProperty(ref _problem, value))
                StateChanged();
        }
    }

    /// <summary>What is loaded: "Example look is loaded".</summary>
    public string EmptyTitle
    {
        get => _emptyTitle;
        set
        {
            if (SetProperty(ref _emptyTitle, value))
                StateChanged();
        }
    }

    /// <summary>What to do next: "Now choose the body to use."</summary>
    public string EmptyText
    {
        get => _emptyText;
        set
        {
            if (SetProperty(ref _emptyText, value))
                StateChanged();
        }
    }

    /// <summary>A line on the picture, such as "Before. Press Swap the body to see the result."; null for none.</summary>
    public string? Note
    {
        get => _note;
        set
        {
            if (SetProperty(ref _note, value))
                NoteChanged();
        }
    }

    /// <summary>The note on the picture: <see cref="Note"/>, or what the view itself has to say.</summary>
    public string? NoteText => string.IsNullOrEmpty(_note) ? _ownNote : _note;

    public bool ShowsNote => ShowsContent && !string.IsNullOrEmpty(NoteText);

    /// <summary>What the view on screen says when the tab sets no <see cref="Note"/>.</summary>
    protected string? OwnNote
    {
        get => _ownNote;
        set
        {
            if (SetProperty(ref _ownNote, value))
                NoteChanged();
        }
    }

    public bool ShowsContent => _hasPicture && _problem is null;

    /// <summary>A message in place of the picture.</summary>
    public bool ShowsMessage => !ShowsContent;

    /// <summary>The toolbar hides while nothing is loaded; a view with nothing to show keeps it, to pick another.</summary>
    public bool ShowsToolbar => ShowsContent || _isLoading || _problem is not null;

    public bool ShowsBusy => !_hasPicture && _isLoading && _problem is null;

    public string MessageTitle => _problem is not null ? "This view has nothing to show" : ShowsBusy ? "Making the picture…" : _emptyTitle;

    public string MessageText => _problem ?? (ShowsBusy ? "" : _emptyText);

    /// <summary>The zoom, 1 for the whole part; null when what is shown can't zoom.</summary>
    public double? Zoom
    {
        get => _zoom;
        set
        {
            if (!SetProperty(ref _zoom, value))
                return;
            OnPropertyChanged(nameof(ZoomText));
            OnPropertyChanged(nameof(ShowsZoom));
        }
    }

    /// <summary>"100%"; empty when there is no picture to zoom.</summary>
    public string ZoomText => ShowsZoom ? string.Create(CultureInfo.InvariantCulture, $"{Math.Round(_zoom!.Value * 100)}%") : "";

    public bool ShowsZoom => ShowsContent && _zoom is not null;

    public ICommand ZoomInCommand { get; }

    public ICommand ZoomOutCommand { get; }

    /// <summary>Shows the whole part again.</summary>
    public ICommand FitCommand { get; }

    /// <summary>Zooms about the middle of the picture by a factor; set by a tab with its own canvas.</summary>
    public Action<double>? ZoomRequested { get; set; }

    public Action? FitRequested { get; set; }

    /// <summary>How much one press of the zoom buttons does.</summary>
    protected virtual double ZoomStep => 1.25;

    protected virtual void ZoomBy(double factor) => ZoomRequested?.Invoke(factor);

    protected virtual void Fit() => FitRequested?.Invoke();

    private void NoteChanged()
    {
        OnPropertyChanged(nameof(NoteText));
        OnPropertyChanged(nameof(ShowsNote));
    }

    private void StateChanged()
    {
        OnPropertyChanged(nameof(ShowsContent));
        OnPropertyChanged(nameof(ShowsMessage));
        OnPropertyChanged(nameof(ShowsBusy));
        OnPropertyChanged(nameof(ShowsToolbar));
        OnPropertyChanged(nameof(ShowsNote));
        OnPropertyChanged(nameof(MessageTitle));
        OnPropertyChanged(nameof(MessageText));
        OnPropertyChanged(nameof(ZoomText));
        OnPropertyChanged(nameof(ShowsZoom));
        RelayCommand.RaiseCanExecuteChanged();
    }
}
