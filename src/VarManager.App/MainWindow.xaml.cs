using System.ComponentModel;
using System.Windows;
using VarManager.App.Shell;
using VarManager.Core.Settings;

namespace VarManager.App;

public partial class MainWindow : Window
{
    private readonly UiState _ui;

    public MainWindow(ShellViewModel viewModel, UiState ui)
    {
        _ui = ui;
        InitializeComponent();
        Title = "Var Manager " + VarManager.Core.Data.AppVersion.Display;
        DataContext = viewModel;
        RestorePlacement(ui.Window);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
            return;

        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (!bounds.IsEmpty)
        {
            _ui.Window = new WindowPlacement
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                Maximized = WindowState == WindowState.Maximized,
            };
        }
    }

    private void RestorePlacement(WindowPlacement? placement)
    {
        if (placement is null || !IsUsable(placement))
            return;

        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = placement.Left;
        Top = placement.Top;
        Width = Math.Max(placement.Width, MinWidth);
        Height = Math.Max(placement.Height, MinHeight);
        if (placement.Maximized)
            WindowState = WindowState.Maximized;
    }

    /// <summary>
    /// A saved position is only reused if its title bar is still reachable on the current
    /// desktop, so a disconnected monitor can't strand the window off-screen.
    /// </summary>
    private static bool IsUsable(WindowPlacement p)
    {
        if (!double.IsFinite(p.Left) || !double.IsFinite(p.Top) || p.Width <= 0 || p.Height <= 0)
            return false;

        var desktop = new Rect(
            SystemParameters.VirtualScreenLeft,
            SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth,
            SystemParameters.VirtualScreenHeight);
        var titleBar = new Rect(p.Left, p.Top, p.Width, 32);
        var visible = Rect.Intersect(desktop, titleBar);
        return !visible.IsEmpty && visible.Width >= 100;
    }
}
