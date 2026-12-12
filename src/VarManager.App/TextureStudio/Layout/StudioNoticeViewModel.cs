using VarManager.App.Mvvm;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>
/// A message at the top of the settings (U3-1), with the buttons that fix it: "DAZ files are missing", Open folder,
/// Check again. Put it in a ContentControl as the first of the settings; it takes no room while <see cref="IsShown"/> is false.
/// </summary>
public sealed class StudioNoticeViewModel : ObservableObject
{
    private string _title = "";
    private string _text = "";
    private bool _isShown;
    private bool _isWarning = true;
    private IReadOnlyList<StudioAction> _actions = [];

    /// <summary>What is wrong, in a few words.</summary>
    public string Title { get => _title; set => SetProperty(ref _title, value); }

    /// <summary>More about it, with a line for each thing that is missing.</summary>
    public string Text { get => _text; set => SetProperty(ref _text, value); }

    public bool IsShown { get => _isShown; set => SetProperty(ref _isShown, value); }

    /// <summary>With the amber sign; false for something that is only good to know.</summary>
    public bool IsWarning { get => _isWarning; set => SetProperty(ref _isWarning, value); }

    public IReadOnlyList<StudioAction> Actions { get => _actions; set => SetProperty(ref _actions, value); }
}
