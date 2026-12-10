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
        CloseEnlargedCommand = new RelayCommand(() => Enlarged = null, () => IsEnlarged);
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

    /// <summary>The preview shown large over the window; null when none is.</summary>
    public ImageSource? Enlarged
    {
        get => _enlarged;
        private set
        {
            if (!SetProperty(ref _enlarged, value))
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

    /// <summary>Shows a preview large over the window (the enlarge button); nothing happens without an image.</summary>
    public void Enlarge(ImageSource? image, string title)
    {
        if (image is null)
            return;
        EnlargedTitle = title;
        Enlarged = image;
    }

    /// <summary>Closes the enlarged preview (its close button, a click on it, or Esc).</summary>
    public ICommand CloseEnlargedCommand { get; }
}
