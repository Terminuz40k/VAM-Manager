using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>Where the keyboard focus goes when the control that had it is taken away (U3-1).</summary>
internal static class StudioFocus
{
    /// <summary>
    /// Nobody has the focus in a useful way: nothing, a control that is no longer on the page (it keeps the focus until
    /// WPF looks again, some time after it was removed), one that is off or hidden, or something around the button itself:
    /// WPF hands the focus of a control that went away to the nearest one around it, here the window or the tabs.
    /// </summary>
    private static bool IsLost(Button button) => Keyboard.FocusedElement switch
    {
        null => true,
        UIElement element => PresentationSource.FromDependencyObject(element) is null || !element.IsEnabled || !element.IsVisible
            || (element != button && element.IsAncestorOf(button)),
        _ => false,
    };

    /// <summary>Gives a button the focus when nothing else has it; one that is off gets it as soon as it is on, if the focus is still lost then.</summary>
    public static void GiveWhenLost(Button button)
    {
        if (!IsLost(button))
            return;
        if (button.IsEnabled)
        {
            button.Focus();
            return;
        }
        button.IsEnabledChanged += OnEnabled;

        void OnEnabled(object sender, DependencyPropertyChangedEventArgs e)
        {
            button.IsEnabledChanged -= OnEnabled;
            if (button.IsLoaded && IsLost(button))
                button.Focus();
        }
    }
}
