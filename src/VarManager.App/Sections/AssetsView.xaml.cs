using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace VarManager.App.Sections;

/// <summary>The Assets tiles (D15-3): a click selects one item; the tile area's width sets the columns.</summary>
public partial class AssetsView : UserControl
{
    public AssetsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => UpdateWidth();
        Loaded += (_, _) => UpdateWidth();
    }

    private AssetsSectionViewModel? ViewModel => DataContext as AssetsSectionViewModel;

    private void UpdateWidth()
    {
        if (ViewModel is { } vm && TileGrid.ActualWidth > 0)
            vm.GridWidth = Math.Max(0, TileGrid.ActualWidth - SystemParameters.VerticalScrollBarWidth);
    }

    private void OnTilePreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<ScrollBar>(source) is not null || ViewModel is not { } vm)
            return;
        TileGrid.Focus();
        if (TileItem(source) is not { } item)
            return;
        vm.Selected = item;
        e.Handled = true;
    }

    /// <summary>A row of tiles scrolled out: thumbnails that haven't arrived yet stop loading.</summary>
    private void OnTileRowCleanUp(object sender, CleanUpVirtualizedItemEventArgs e)
    {
        if (e.Value is AssetTileRow row)
        {
            foreach (var tile in row.Items)
                tile.Thumbnail?.Cancel();
        }
    }

    private void OnTileGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel is { } vm && e.WidthChanged)
            vm.GridWidth = Math.Max(0, e.NewSize.Width - SystemParameters.VerticalScrollBarWidth);
    }

    private static AssetTileViewModel? TileItem(DependencyObject? source)
    {
        for (var element = source; element is not null; element = ParentOf(element))
        {
            if (element is FrameworkElement { Tag: "tile", DataContext: AssetTileViewModel item })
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
