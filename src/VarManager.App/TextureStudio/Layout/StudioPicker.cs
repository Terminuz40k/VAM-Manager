using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>
/// The picker panel over the settings column (U3-1), over a <see cref="StudioLookPickerViewModel"/>. The search
/// box has the focus when it opens; Down or Enter goes to the list, Enter there (or a click) picks, Escape
/// leaves it from anywhere.
/// </summary>
[TemplatePart(Name = SearchPart, Type = typeof(TextBox))]
[TemplatePart(Name = ListPart, Type = typeof(StudioPickerList))]
public sealed class StudioPickerPanel : Control
{
    private const string SearchPart = "PART_Search";
    private const string ListPart = "PART_List";

    private TextBox? _search;
    private StudioPickerList? _list;

    static StudioPickerPanel()
    {
        FocusableProperty.OverrideMetadata(typeof(StudioPickerPanel), new FrameworkPropertyMetadata(false));
    }

    public StudioPickerPanel()
    {
        // Loaded comes after the panel is on screen, so the focus sticks; the same when another card's picker takes its place.
        Loaded += (_, _) => FocusSearch();
        DataContextChanged += (_, _) => { if (IsLoaded) FocusSearch(); };
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        _search = GetTemplateChild(SearchPart) as TextBox;
        _list = GetTemplateChild(ListPart) as StudioPickerList;
    }

    private void FocusSearch() => Dispatcher.BeginInvoke(DispatcherPriority.Input, () => _search?.Focus());

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && DataContext is StudioLookPickerViewModel picker)
        {
            picker.CloseCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key is Key.Down or Key.Enter && _search is { IsKeyboardFocusWithin: true } && _list is not null)
        {
            _list.FocusRow();
            e.Handled = true;
        }
    }
}

/// <summary>
/// The looks in the picker (U3-1), virtualized. Moving through it picks nothing: a click or Enter does
/// (<see cref="ChooseCommand"/>, with the row). Starring a row rebuilds the list; the row keeps the focus.
/// </summary>
public sealed class StudioPickerList : ListBox
{
    public static readonly DependencyProperty ChooseCommandProperty = DependencyProperty.Register(
        nameof(ChooseCommand), typeof(ICommand), typeof(StudioPickerList), new PropertyMetadata(null));

    public ICommand? ChooseCommand { get => (ICommand?)GetValue(ChooseCommandProperty); set => SetValue(ChooseCommandProperty, value); }

    /// <summary>Puts the focus on the selected row, or the one in use now, or the first.</summary>
    internal void FocusRow()
    {
        if (Items.Count == 0)
            return;
        var row = SelectedItem ?? Items.OfType<StudioLookRow>().FirstOrDefault(r => r.IsCurrent) ?? Items[0];
        SelectedItem = row;
        ScrollIntoView(row);
        UpdateLayout();
        (ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem)?.Focus();
    }

    protected override void OnItemsSourceChanged(System.Collections.IEnumerable oldValue, System.Collections.IEnumerable newValue)
    {
        var key = (SelectedItem as StudioLookRow)?.Item.Key;
        var focused = IsKeyboardFocusWithin;
        base.OnItemsSourceChanged(oldValue, newValue);
        if (key is null || newValue is null)
            return;
        SelectedItem = newValue.OfType<StudioLookRow>().FirstOrDefault(r => r.Item.Key == key);
        if (focused && SelectedItem is not null)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, FocusRow);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        // Enter on the star is the star's own.
        if (e.Key == Key.Enter && e.OriginalSource is ListBoxItem && SelectedItem is { } row)
        {
            Choose(row);
            e.Handled = true;
            return;
        }
        base.OnKeyDown(e);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        // The star is a button and handles its own click, so it never gets here.
        if (!e.Handled && e.OriginalSource is DependencyObject source && RowAt(source) is { } row)
        {
            Choose(row);
            e.Handled = true;
        }
    }

    private object? RowAt(DependencyObject source)
    {
        for (DependencyObject? at = source; at is not null && at != this; at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at))
        {
            if (at is ListBoxItem item)
                return ItemContainerGenerator.ItemFromContainer(item) is StudioLookRow row ? row : null;
        }
        return null;
    }

    private void Choose(object row)
    {
        if (ChooseCommand?.CanExecute(row) == true)
            ChooseCommand.Execute(row);
    }
}

/// <summary>
/// One card of the source bar (U3-1), over a <see cref="StudioSourceCardViewModel"/>. When it is too narrow for
/// both buttons, Back to library look becomes an icon. Closing the picker puts the focus back on Change….
/// </summary>
[TemplatePart(Name = ChangePart, Type = typeof(Button))]
public sealed class StudioSourceCard : Control
{
    /// <summary>Narrower than this, the second button shows its icon only.</summary>
    public const double TightBelow = 460;

    private const string ChangePart = "PART_Change";

    private static readonly DependencyPropertyKey IsTightPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(IsTight), typeof(bool), typeof(StudioSourceCard), new PropertyMetadata(false));

    public static readonly DependencyProperty IsTightProperty = IsTightPropertyKey.DependencyProperty;

    /// <summary>Bound to the card's <see cref="StudioSourceCardViewModel.IsPicking"/> in its style.</summary>
    public static readonly DependencyProperty IsPickingProperty = DependencyProperty.Register(
        nameof(IsPicking), typeof(bool), typeof(StudioSourceCard), new PropertyMetadata(false, (d, e) =>
        {
            if (e.NewValue is false)
                ((StudioSourceCard)d).FocusChange();
        }));

    static StudioSourceCard()
    {
        FocusableProperty.OverrideMetadata(typeof(StudioSourceCard), new FrameworkPropertyMetadata(false));
    }

    public bool IsTight => (bool)GetValue(IsTightProperty);

    public bool IsPicking { get => (bool)GetValue(IsPickingProperty); set => SetValue(IsPickingProperty, value); }

    protected override Size MeasureOverride(Size constraint)
    {
        SetValue(IsTightPropertyKey, constraint.Width < TightBelow);
        return base.MeasureOverride(constraint);
    }

    private void FocusChange()
    {
        // Only when the focus was in the picker that just went away: another card's picker may have opened instead.
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            if (IsLoaded && Keyboard.FocusedElement is null or Window && GetTemplateChild(ChangePart) is Button change)
                change.Focus();
        });
    }
}
