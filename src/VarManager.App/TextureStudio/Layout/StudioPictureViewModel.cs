using System.Globalization;
using System.Windows.Input;
using VarManager.App.Mvvm;

namespace VarManager.App.TextureStudio.Layout;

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
    private object? _content;
    private bool _hasPicture;
    private bool _isLoading;
    private string _emptyTitle = "Nothing to show yet";
    private string _emptyText = "";
    private string? _note;
    private string? _problem;
    private double? _zoom;

    public StudioPictureViewModel()
    {
        ZoomInCommand = new RelayCommand(() => ZoomBy(1.25), () => ShowsZoom);
        ZoomOutCommand = new RelayCommand(() => ZoomBy(0.8), () => ShowsZoom);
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
                OnPropertyChanged(nameof(ShowsNote));
        }
    }

    public bool ShowsNote => ShowsContent && !string.IsNullOrEmpty(_note);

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

    protected virtual void ZoomBy(double factor) => ZoomRequested?.Invoke(factor);

    protected virtual void Fit() => FitRequested?.Invoke();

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
