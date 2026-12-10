using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace VarManager.App.Sections;

/// <summary>
/// The list keeps the DataGrid's own selection and hands it to the view model; tiles go through the
/// view model's selection model (D14-4). Switching to the list shows the tiles' selection there.
/// </summary>
public partial class InboxView : UserControl
{
    private InboxSectionViewModel? _attached;
    private bool _syncing;

    public InboxView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach();
        Loaded += (_, _) =>
        {
            // U2-3: the shared list row, with the orange bar on the selected rows and the file name as tooltip.
            PackageRowStyle.Apply(Grid, nameof(InboxRowViewModel.FileName));
            Attach();
        };
        Unloaded += (_, _) => Detach();
    }

    private InboxSectionViewModel? ViewModel => DataContext as InboxSectionViewModel;

    private void Attach()
    {
        Detach();
        if (ViewModel is not { } vm)
            return;
        _attached = vm;
        vm.PropertyChanged += OnViewModelPropertyChanged;
        if (TileGrid.ActualWidth > 0)
            vm.GridWidth = Math.Max(0, TileGrid.ActualWidth - SystemParameters.VerticalScrollBarWidth);
    }

    private void Detach()
    {
        if (_attached is not null)
            _attached.PropertyChanged -= OnViewModelPropertyChanged;
        _attached = null;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InboxSectionViewModel.IsListMode) && sender is InboxSectionViewModel { IsListMode: true } vm)
            ShowSelectionInGrid(vm);
    }

    /// <summary>The grid's own selection drives the detail pane.</summary>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && ViewModel is { } vm)
            vm.SetSelection(Grid.SelectedItems.OfType<InboxRowViewModel>().ToList());
    }

    private void ShowSelectionInGrid(InboxSectionViewModel vm)
    {
        _syncing = true;
        try
        {
            Grid.SelectedItems.Clear();
            foreach (var row in vm.Selection.SelectedItems)
                Grid.SelectedItems.Add(row);
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>A click on a tile, not its checkbox: same rules as in the Library.</summary>
    private void OnTilePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<ToggleButton>(source) is not null || FindAncestor<ScrollBar>(source) is not null || ViewModel is not { } vm)
            return;
        TileGrid.Focus(); // for Ctrl+A and Esc
        if (TileItem(source) is not { } item)
            return;
        var modifiers = Keyboard.Modifiers;
        vm.Selection.Click(item, modifiers.HasFlag(ModifierKeys.Control), modifiers.HasFlag(ModifierKeys.Shift));
        e.Handled = true;
    }

    /// <summary>A row of tiles scrolled out: thumbnails that haven't arrived yet stop loading.</summary>
    private void OnTileRowCleanUp(object sender, CleanUpVirtualizedItemEventArgs e)
    {
        if (e.Value is InboxTileRow row)
        {
            foreach (var tile in row.Items)
                tile.Thumbnail?.Cancel();
        }
    }

    /// <summary>U2-3: a list row scrolled out: its thumbnail stops loading if it hasn't arrived yet.</summary>
    private void OnListRowCleanUp(object sender, CleanUpVirtualizedItemEventArgs e)
    {
        if (e.Value is InboxRowViewModel row)
            row.Thumbnail?.Cancel();
    }

    /// <summary>The tile area's width (minus the scrollbar) decides how many tiles fit in a row.</summary>
    private void OnTileGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel is { } vm && e.WidthChanged)
            vm.GridWidth = Math.Max(0, e.NewSize.Width - SystemParameters.VerticalScrollBarWidth);
    }

    private static InboxRowViewModel? TileItem(DependencyObject? source)
    {
        for (var element = source; element is not null; element = ParentOf(element))
        {
            if (element is FrameworkElement { Tag: "tile", DataContext: InboxRowViewModel item })
                return item;
        }
        return null;
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null and not T)
            element = ParentOf(element);
        return element as T;
    }
}
