using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.App.TextureStudio;
using VarManager.Core.Settings;

namespace VarManager.App;

public partial class MainWindow : Window
{
    private readonly UiState _ui;
    private readonly DetailPaneState _pane;
    private IInputElement? _focusBeforeEnlarge;

    public MainWindow(ShellViewModel viewModel, UiState ui)
    {
        _ui = ui;
        InitializeComponent();
        Title = "Var Manager " + VarManager.Core.Data.AppVersion.Display;
        DataContext = viewModel;
        RestorePlacement(ui.Window);
        _pane = viewModel.DetailPane;
        _pane.PropertyChanged += OnDetailPaneChanged;
    }

    /// <summary>U2-5: Ctrl+K and Ctrl+F focus the open screen's search box, on every screen that has one.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && !_pane.IsEnlarged && SearchShortcut.IsShortcut(e.Key, Keyboard.Modifiers) && SearchShortcut.Focus(SectionContent))
            e.Handled = true;
        base.OnPreviewKeyDown(e);
    }

    /// <summary>U2-5: files dragged over the window can be dropped (copied into the inbox, through the pending queue).</summary>
    protected override void OnPreviewDragOver(DragEventArgs e)
    {
        SetDropEffect(e);
        base.OnPreviewDragOver(e);
    }

    protected override void OnPreviewDragEnter(DragEventArgs e)
    {
        SetDropEffect(e);
        base.OnPreviewDragEnter(e);
    }

    /// <summary>T13-3: a Skin Builder map dragged outside the grid's slots can't be dropped (the slots answer first).</summary>
    protected override void OnDragOver(DragEventArgs e)
    {
        if (!e.Handled && SkinTrayDrag.IsTrayMap(e.Data))
        {
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
        base.OnDragOver(e);
    }

    private static void SetDropEffect(DragEventArgs e)
    {
        // T13-3: a map dragged from the Skin Builder's tray to its grid isn't a file drop; the slots take it.
        if (SkinTrayDrag.IsTrayMap(e.Data))
            return;
        // U2-6: Shift moves the files into the inbox; a plain drop copies them.
        e.Effects = !e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.None
            : e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey) && e.AllowedEffects.HasFlag(DragDropEffects.Move)
                ? DragDropEffects.Move : DragDropEffects.Copy;
        e.Handled = true;
    }

    /// <summary>U2-5: dropped files go to the shell, which stages the .var files as copies into the inbox.</summary>
    protected override void OnPreviewDrop(DragEventArgs e)
    {
        if (SkinTrayDrag.IsTrayMap(e.Data))
        {
            base.OnPreviewDrop(e);
            return;
        }
        // U2-6: never report Move to the drag source, so Explorer never deletes the source itself: a move is
        // staged and done by Apply.
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && DataContext is ShellViewModel shell)
        {
            e.Handled = true;
            var move = e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey);
            // After the drag ends, so Explorer isn't held while the queue is saved.
            Dispatcher.BeginInvoke(() => shell.DropFiles(paths, move));
        }
        base.OnPreviewDrop(e);
    }

    /// <summary>U2-5: the mouse over the toast holds a notice that would hide itself.</summary>
    private void OnToastMouseEnter(object sender, MouseEventArgs e) => ((ShellViewModel)DataContext).Toast.IsHovered = true;

    private void OnToastMouseLeave(object sender, MouseEventArgs e) => ((ShellViewModel)DataContext).Toast.IsHovered = false;

    /// <summary>U2-4: Esc closes the enlarged preview; with none open it isn't handled here and goes on.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && _pane.HandleKey(e.Key))
            e.Handled = true;
        base.OnKeyDown(e);
    }

    /// <summary>
    /// U2-4: the enlarged preview takes the focus (its Close button) when it opens and gives it back to what had
    /// it, the Enlarge button, when it closes.
    /// </summary>
    private void OnDetailPaneChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(DetailPaneState.IsEnlarged))
            return;
        if (_pane.IsEnlarged)
        {
            _focusBeforeEnlarge = Keyboard.FocusedElement;
            // After the overlay's visibility binding has applied, so the button can take the focus.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, () => CloseEnlarged.Focus());
        }
        else
        {
            var back = _focusBeforeEnlarge;
            _focusBeforeEnlarge = null;
            if (back is UIElement element && element.IsVisible)
                element.Focus();
        }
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
