using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace VarManager.App.Sections;

/// <summary>
/// Routes mouse and keyboard input to the selection model, sorts through the view model, and
/// remembers column widths. The DataGrid's own selection is only used as the keyboard cursor.
/// </summary>
public partial class LibraryView : UserControl
{
    private static readonly DependencyPropertyDescriptor ColumnWidth =
        DependencyPropertyDescriptor.FromProperty(DataGridColumn.WidthProperty, typeof(DataGridColumn));

    private bool _settingCursor;
    private Window? _window;

    public LibraryView()
    {
        InitializeComponent();
        foreach (var column in Grid.Columns)
            _defaultWidths[column] = column.Width;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        DataContextChanged += OnDataContextChanged;
    }

    private LibrarySectionViewModel? ViewModel => DataContext as LibrarySectionViewModel;

    /// <summary>The widths set in XAML, for a section that has none of its own remembered.</summary>
    private readonly Dictionary<DataGridColumn, DataGridLength> _defaultWidths = [];

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplySelectionStyles();
        _window = Window.GetWindow(this);
        if (_window is not null)
            _window.PreviewKeyDown += OnWindowPreviewKeyDown;
        Attach(ViewModel);
    }

    /// <summary>
    /// Library and Looks share this view: switching between them keeps the view and only swaps the
    /// view model, so everything tied to one section is detached and attached again.
    /// </summary>
    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsLoaded)
            return;
        Detach();
        Attach(ViewModel);
    }

    private void Attach(LibrarySectionViewModel? vm)
    {
        if (vm is null)
            return;
        _revealSource = vm;
        vm.RevealRequested += OnRevealRequested;
        // Opened from another section, or coming back to the Library: show the selected package.
        if (vm.Selection.HasSelection)
            OnRevealRequested(vm, vm.Selection.SelectedItems[0]);

        if (TileGrid.ActualWidth > 0)
            vm.GridWidth = Math.Max(0, TileGrid.ActualWidth - SystemParameters.VerticalScrollBarWidth);
        PresetColumn.Visibility = vm.LooksOnly ? Visibility.Visible : Visibility.Collapsed;
        foreach (var column in Grid.Columns)
        {
            if (string.IsNullOrEmpty(column.SortMemberPath))
                continue;
            column.Width = vm.ColumnWidths.TryGetValue(WidthKey(column), out var width) && double.IsFinite(width) && width > 0
                ? new DataGridLength(Math.Max(width, column.MinWidth))
                : _defaultWidths[column];
            ColumnWidth.AddValueChanged(column, OnColumnWidthChanged);
        }
        ShowSortGlyph(vm);
    }

    private void Detach()
    {
        foreach (var column in Grid.Columns)
            ColumnWidth.RemoveValueChanged(column, OnColumnWidthChanged);
        if (_revealSource is not null)
            _revealSource.RevealRequested -= OnRevealRequested;
        _revealSource = null;
    }

    /// <summary>The row highlight and the selected row's bar (U2-3) follow our IsSelected (<see cref="PackageRowStyle"/>).</summary>
    private void ApplySelectionStyles() => PackageRowStyle.Apply(Grid, nameof(PackageRowViewModel.ToolTip));

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_window is not null)
            _window.PreviewKeyDown -= OnWindowPreviewKeyDown;
        _window = null;
        Detach();
    }

    private LibrarySectionViewModel? _revealSource;

    /// <summary>Scrolls to a package opened from the detail pane, once the list has updated.</summary>
    private void OnRevealRequested(object? sender, PackageRowViewModel row)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (ViewModel is not { } vm)
                return;
            if (vm.IsListMode)
            {
                Grid.ScrollIntoView(row);
                return;
            }
            var index = -1;
            for (var i = 0; i < vm.TileRows.Count && index < 0; i++)
            {
                if (vm.TileRows[i].Items.Contains(row))
                    index = i;
            }
            if (index >= 0 && FindDescendant<VirtualizingStackPanel>(TileGrid) is { } panel)
                panel.BringIndexIntoViewPublic(index);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static T? FindDescendant<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T found)
                return found;
            if (FindDescendant<T>(child) is { } deeper)
                return deeper;
        }
        return null;
    }

    /// <summary>
    /// Ctrl+F focuses search from anywhere in the window while the Library is shown. Space toggles
    /// favorite and 1–5 set the rating (0 clears it) for the selection, unless the key is meant for
    /// a text box, list box or button that has focus.
    /// </summary>
    private void OnWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
            e.Handled = true;
            return;
        }
        if (Keyboard.Modifiers != ModifierKeys.None || ViewModel is not { HasMarks: true, Selection.HasSelection: true } vm
            || Keyboard.FocusedElement is TextBoxBase or PasswordBox or ComboBox or ButtonBase)
            return;
        if (e.Key == Key.Space)
        {
            vm.ToggleFavorite();
            e.Handled = true;
        }
        else if (RatingKey(e.Key) is { } stars)
        {
            vm.SetRating(stars);
            e.Handled = true;
        }
    }

    /// <summary>D16-2: the note editor above the list takes the keyboard when it opens.</summary>
    private void OnNoteBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && sender is TextBox box)
        {
            Dispatcher.BeginInvoke(() =>
            {
                box.Focus();
                box.CaretIndex = box.Text.Length;
            }, System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private static int? RatingKey(Key key) => key switch
    {
        >= Key.D0 and <= Key.D5 => key - Key.D0,
        >= Key.NumPad0 and <= Key.NumPad5 => key - Key.NumPad0,
        _ => null,
    };

    private void OnColumnWidthChanged(object? sender, EventArgs e)
    {
        // Only widths the user dragged are absolute; the star column keeps filling the rest.
        if (sender is DataGridColumn { Width.IsAbsolute: true } column && ViewModel is { } vm)
            vm.ColumnWidths[WidthKey(column)] = column.Width.Value;
    }

    /// <summary>
    /// The key a column's width is remembered under: its sort column, except the name column (U2-3), which holds
    /// the thumbnail and the creator too and so has its own key; a width saved for the old Package column is left
    /// where it is and not used.
    /// </summary>
    private string WidthKey(DataGridColumn column) => column == NameColumn ? NameWidthKey : column.SortMemberPath;

    /// <summary>U2-3: the remembered width of the name column (thumbnail, package name, creator and version).</summary>
    public const string NameWidthKey = "name";

    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (ViewModel is not { } vm)
            return;
        vm.SortBy(e.Column.SortMemberPath);
        ShowSortGlyph(vm);
    }

    /// <summary>
    /// U2-3: the name column shows the creator under the package name, so its header sorts by either: a click on
    /// the header sorts by package, a click on its "Creator" part by creator.
    /// </summary>
    private void OnSortByCreator(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (ViewModel is not { } vm)
            return;
        vm.SortBy(LibrarySectionViewModel.CreatorColumn);
        ShowSortGlyph(vm);
    }

    private void ShowSortGlyph(LibrarySectionViewModel vm)
    {
        foreach (var column in Grid.Columns)
        {
            var sorted = column.SortMemberPath == vm.SortColumn
                || (column == NameColumn && vm.SortColumn == LibrarySectionViewModel.CreatorColumn);
            column.SortDirection = sorted
                ? vm.SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending
                : null;
        }
    }

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<ToggleButton>(source) is not null || RowItem(source) is not { } item || ViewModel is not { } vm)
            return; // checkboxes, headers and scrollbars handle themselves

        var modifiers = Keyboard.Modifiers;
        MoveCursor(item);
        vm.Selection.Click(item, modifiers.HasFlag(ModifierKeys.Control), modifiers.HasFlag(ModifierKeys.Shift));
        e.Handled = true;
    }

    private void OnPreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (RowItem(e.OriginalSource as DependencyObject) is { } item && ViewModel is { } vm)
        {
            MoveCursor(item);
            vm.Selection.EnsureSelected(item);
        }
    }

    /// <summary>
    /// Arrow keys select a row in the DataGrid; that goes to the selection model (Shift and Ctrl
    /// work as for clicks) and the DataGrid's own selection is cleared again, so only the
    /// model's selection is painted. The current cell stays as the keyboard cursor.
    /// </summary>
    private void OnGridSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_settingCursor || Grid.SelectedItem is not PackageRowViewModel item || ViewModel is not { } vm)
            return;
        var modifiers = Keyboard.Modifiers;
        // Ctrl+arrow moves the cursor without changing the selection, as in Explorer.
        if (!modifiers.HasFlag(ModifierKeys.Control) || modifiers.HasFlag(ModifierKeys.Shift))
            vm.Selection.Click(item, ctrl: false, shift: modifiers.HasFlag(ModifierKeys.Shift));
        Dispatcher.BeginInvoke(ClearGridSelection, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void MoveCursor(PackageRowViewModel item)
    {
        Grid.CurrentCell = new DataGridCellInfo(item, Grid.Columns[1]);
        ClearGridSelection();
        Grid.Focus();
    }

    private void ClearGridSelection()
    {
        _settingCursor = true;
        try
        {
            Grid.UnselectAll();
        }
        finally
        {
            _settingCursor = false;
        }
    }

    /// <summary>A click on a tile, not its checkbox: same rules as a row click in the list.</summary>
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

    private void OnTilePreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (TileItem(e.OriginalSource as DependencyObject) is { } item && ViewModel is { } vm)
            vm.Selection.EnsureSelected(item);
    }

    /// <summary>A row of tiles scrolled out: thumbnails that haven't arrived yet stop loading.</summary>
    private void OnTileRowCleanUp(object sender, CleanUpVirtualizedItemEventArgs e)
    {
        if (e.Value is TileRow row)
        {
            foreach (var tile in row.Items)
                tile.Thumbnail?.Cancel();
        }
    }

    /// <summary>U2-3: a list row scrolled out: its thumbnail stops loading if it hasn't arrived yet.</summary>
    private void OnListRowCleanUp(object sender, CleanUpVirtualizedItemEventArgs e)
    {
        if (e.Value is PackageRowViewModel row)
            row.Thumbnail?.Cancel();
    }

    /// <summary>The grid's width (minus the scrollbar) decides how many tiles fit in a row.</summary>
    private void OnTileGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel is { } vm && e.WidthChanged)
            vm.GridWidth = Math.Max(0, e.NewSize.Width - SystemParameters.VerticalScrollBarWidth);
    }

    /// <summary>U2-2: the cards go two to a row when the list is narrow.</summary>
    private void OnCardsSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (ViewModel is { } vm && e.WidthChanged)
            vm.CardsWidth = e.NewSize.Width;
    }

    private static PackageRowViewModel? TileItem(DependencyObject? source)
    {
        for (var element = source; element is not null; element = ParentOf(element))
        {
            if (element is FrameworkElement { Tag: "tile", DataContext: PackageRowViewModel item })
                return item;
        }
        return null;
    }

    private static DependencyObject? ParentOf(DependencyObject element) =>
        element is Visual or System.Windows.Media.Media3D.Visual3D
            ? VisualTreeHelper.GetParent(element)
            : LogicalTreeHelper.GetParent(element);

    private static PackageRowViewModel? RowItem(DependencyObject? source) =>
        FindAncestor<DataGridRow>(source)?.Item as PackageRowViewModel;

    private static T? FindAncestor<T>(DependencyObject? element) where T : DependencyObject
    {
        while (element is not null and not T)
            element = ParentOf(element);
        return element as T;
    }
}
