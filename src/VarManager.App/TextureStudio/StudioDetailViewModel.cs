using VarManager.App.Mvvm;
using VarManager.App.Sections;

namespace VarManager.App.TextureStudio;

/// <summary>
/// T9-8: what the detail pane shows on a Texture Studio tab: the tab's guide (<see cref="StudioGuide"/>)
/// in a section that folds away, and below it the tab's own detail, if it has one (Cleanup's
/// "Changes on this tile", <see cref="CleanupDetailsViewModel"/>). One per tab, made once.
/// </summary>
public sealed class StudioDetailViewModel : ObservableObject
{
    private readonly Func<DetailPaneState> _pane;

    /// <param name="pane">The window's detail pane state, which keeps whether the guide is open (the shell sets it after the screen is made).</param>
    /// <param name="tab">The job tab, or the Skin Builder (T13-2).</param>
    public StudioDetailViewModel(object tab, StudioGuide guide, object? extra, Func<DetailPaneState> pane)
    {
        Tab = tab;
        Guide = guide;
        Extra = extra;
        _pane = pane;
    }

    public object Tab { get; }

    public StudioGuide Guide { get; }

    /// <summary>The tab's own detail under the guide; null when it has none.</summary>
    public object? Extra { get; }

    public bool HasExtra => Extra is not null;

    /// <summary>The detail pane state, for the guide's open or folded state (remembered in settings).</summary>
    public DetailPaneState Pane => _pane();
}
