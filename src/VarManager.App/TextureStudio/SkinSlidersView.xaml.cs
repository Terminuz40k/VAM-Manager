using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace VarManager.App.TextureStudio;

/// <summary>
/// The Skin Builder's sliders, colors and slider profiles (T13-4). The code here only tells the view model when a
/// drag starts and ends, resets a slider on a double-click, and moves the keyboard focus into the name field.
/// </summary>
public partial class SkinSlidersView : UserControl
{
    public SkinSlidersView()
    {
        InitializeComponent();
        AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => Sliders?.BeginDrag()));
        AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => Sliders?.EndDrag()));
        // Leaving the tab in the middle of a drag: nothing is left unsaved.
        Unloaded += (_, _) => Sliders?.EndDrag();
    }

    private SkinSlidersViewModel? Sliders => DataContext as SkinSlidersViewModel;

    /// <summary>On the row, so it comes before the slider's own jump to the pointer.</summary>
    private void OnNumberMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2 || sender is not FrameworkElement { DataContext: SkinNumberViewModel number } row || !OnSliderOrName(e.OriginalSource as DependencyObject, row))
            return;
        number.ResetCommand.Execute(null);
        e.Handled = true;
    }

    /// <summary>A double-click in the number field selects text, and the button does its own thing.</summary>
    private static bool OnSliderOrName(DependencyObject? element, DependencyObject row)
    {
        for (; element is not null && element != row; element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is Slider)
                return true;
            if (element is TextBox or ButtonBase)
                return false;
        }
        return true;
    }

    /// <summary>Enter puts a typed value in without leaving the field.</summary>
    private void OnFieldKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not TextBox field)
            return;
        field.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
        field.SelectAll();
        e.Handled = true;
    }

    /// <summary>The name field opened: typing starts in it at once.</summary>
    private void OnNameFieldVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true)
            return;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            NameField.Focus();
            NameField.SelectAll();
        });
    }
}
