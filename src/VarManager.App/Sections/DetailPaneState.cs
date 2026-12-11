using System.Windows.Input;
using System.Windows.Media;
using VarManager.App.Mvvm;
using VarManager.Core.Settings;

namespace VarManager.App.Sections;

/// <summary>
/// U2-4: what the detail pane keeps between selections and screens: the tab last chosen (Overview,
/// Dependencies or Contents, remembered in settings.json under the UI state) and the preview shown
/// enlarged over the window. One per window; the shell hands it to every section.
/// </summary>
public sealed class DetailPaneState : ObservableObject
{
    public const string Overview = "overview";
    public const string Dependencies = "dependencies";
    public const string Contents = "contents";

    /// <summary>The tabs in the order the pane shows them.</summary>
    public static readonly IReadOnlyList<string> Tabs = [Overview, Dependencies, Contents];

    private readonly UiState _ui;
    private ImageSource? _enlarged;
    private string _enlargedTitle = "";

    /// <param name="ui">Where the chosen tab is kept; a fresh state (Overview) when null.</param>
    public DetailPaneState(UiState? ui = null)
    {
        _ui = ui ?? new UiState();
        CloseEnlargedCommand = new RelayCommand(Close, () => IsEnlarged);
    }

    /// <summary>The chosen tab's key; Overview when nothing (or something this version doesn't know) was saved.</summary>
    public string Tab => Tabs[TabIndex];

    /// <summary>The chosen tab's position, bound to the pane's tab control. Negative or unknown values are ignored.</summary>
    public int TabIndex
    {
        get
        {
            for (var i = 0; i < Tabs.Count; i++)
                if (string.Equals(Tabs[i], _ui.DetailTab, StringComparison.OrdinalIgnoreCase))
                    return i;
            return 0;
        }
        set
        {
            // A tab control being taken down reports -1; that isn't a choice.
            if (value < 0 || value >= Tabs.Count || value == TabIndex)
                return;
            _ui.DetailTab = Tabs[value];
            OnPropertyChanged();
            OnPropertyChanged(nameof(Tab));
        }
    }

    /// <summary>Chooses a tab by its key (<see cref="Overview"/>, <see cref="Dependencies"/> or <see cref="Contents"/>).</summary>
    public void Choose(string tab)
    {
        for (var i = 0; i < Tabs.Count; i++)
            if (string.Equals(Tabs[i], tab, StringComparison.OrdinalIgnoreCase))
                TabIndex = i;
    }

    /// <summary>T9-8: whether the Texture Studio tab's guide is open in the pane (kept in settings.json under the UI state).</summary>
    public bool IsStudioGuideExpanded
    {
        get => !_ui.StudioGuideCollapsed;
        set
        {
            if (value == IsStudioGuideExpanded)
                return;
            _ui.StudioGuideCollapsed = !value;
            OnPropertyChanged();
        }
    }

    /// <summary>The preview shown large over the window; null when none is.</summary>
    public ImageSource? Enlarged
    {
        get => _enlarged;
        private set
        {
            var was = IsEnlarged;
            if (!SetProperty(ref _enlarged, value) || was == IsEnlarged)
                return;
            OnPropertyChanged(nameof(IsEnlarged));
            RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsEnlarged => _enlarged is not null;

    /// <summary>The name shown with the enlarged preview.</summary>
    public string EnlargedTitle
    {
        get => _enlargedTitle;
        private set => SetProperty(ref _enlargedTitle, value);
    }

    /// <summary>
    /// Shows a preview large over the window (the enlarge button); nothing happens without an image. With
    /// <paramref name="loadLarge"/>, the same image is loaded again at a larger size (off the UI thread) and
    /// replaces the thumbnail once it arrives, unless the preview was closed or another opened meanwhile;
    /// when it fails or finds nothing, the thumbnail stays.
    /// </summary>
    public void Enlarge(ImageSource? image, string title, Func<CancellationToken, Task<ImageSource?>>? loadLarge = null)
    {
        if (image is null)
            return;
        _loadingLarge?.Cancel();
        _loadingLarge = null;
        EnlargedTitle = title;
        Enlarged = image;
        if (loadLarge is not null)
            LoadLarge = LoadLargeAsync(image, loadLarge);
    }

    /// <summary>The larger load the last <see cref="Enlarge"/> started (completed when there was none), to wait for it.</summary>
    public Task LoadLarge { get; private set; } = Task.CompletedTask;

    private CancellationTokenSource? _loadingLarge;

    private async Task LoadLargeAsync(ImageSource shown, Func<CancellationToken, Task<ImageSource?>> load)
    {
        var loading = new CancellationTokenSource();
        _loadingLarge = loading;
        ImageSource? large;
        try
        {
            large = await load(loading.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or System.IO.IOException or NotSupportedException or InvalidOperationException or UnauthorizedAccessException)
        {
            return;
        }
        if (loading.IsCancellationRequested || large is null || !ReferenceEquals(_enlarged, shown))
            return;
        Enlarged = large;
    }

    private void Close()
    {
        _loadingLarge?.Cancel();
        _loadingLarge = null;
        Enlarged = null;
    }

    /// <summary>Closes the enlarged preview (its close button, a click on it, or Esc).</summary>
    public ICommand CloseEnlargedCommand { get; }

    /// <summary>
    /// The window's key handler: Esc closes the enlarged preview and is handled (true). With none open, or for
    /// another key, nothing happens and the key goes on to whatever else uses it (false).
    /// </summary>
    public bool HandleKey(Key key)
    {
        if (key != Key.Escape || !IsEnlarged)
            return false;
        Close();
        return true;
    }
}
