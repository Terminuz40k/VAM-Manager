using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.TextureStudio.Tabs;

namespace VarManager.App.TextureStudio;

public sealed partial class CleanupTabViewModel
{
    private ICommand? _findAgain;

    protected override StudioTabPage CreatePage() => new CleanupPage(this, Studio);

    /// <summary>"Find again": the spots on screen are put away and the tile is searched anew, with the sensitivity as it is now.</summary>
    public ICommand FindAgainCommand => _findAgain ??= new RelayCommand(() => _ = FindAgainAsync(),
        () => CanRunNow && Studio.Look is not null && !IsRunActive && !IsRefreshing);

    private async Task FindAgainAsync()
    {
        if (_list is not null)
        {
            _dismissedList = _list.Path;
            ShowList(null);
        }
        Refresh();
        await Pending;
        await RunAsync();
    }
}
