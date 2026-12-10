using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace VarManager.App.Shell;

/// <summary>
/// U2-5: Ctrl+K (and Ctrl+F, as before) focuses the open screen's search box. A screen marks its search box with
/// <c>shell:SearchShortcut.IsSearchBox="True"</c>; the main window finds the visible one and focuses it.
/// </summary>
public static class SearchShortcut
{
    /// <summary>What the search boxes show as their shortcut.</summary>
    public const string Hint = "Ctrl+K";

    public static readonly DependencyProperty IsSearchBoxProperty = DependencyProperty.RegisterAttached(
        "IsSearchBox", typeof(bool), typeof(SearchShortcut), new PropertyMetadata(false));

    public static bool GetIsSearchBox(DependencyObject element) => (bool)element.GetValue(IsSearchBoxProperty);

    public static void SetIsSearchBox(DependencyObject element, bool value) => element.SetValue(IsSearchBoxProperty, value);

    /// <summary>Ctrl+K or Ctrl+F, with no other modifier.</summary>
    public static bool IsShortcut(Key key, ModifierKeys modifiers) =>
        modifiers == ModifierKeys.Control && key is Key.K or Key.F;

    /// <summary>The first visible, enabled search box under <paramref name="root"/>, in visual tree order; null when the screen has none.</summary>
    public static TextBox? Find(DependencyObject root)
    {
        if (root is TextBox box && GetIsSearchBox(box) && box.IsVisible && box.IsEnabled)
            return box;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            if (Find(VisualTreeHelper.GetChild(root, i)) is { } found)
                return found;
        }
        return null;
    }

    /// <summary>Focuses the screen's search box and selects its text; false when there is none, so the key goes on.</summary>
    public static bool Focus(DependencyObject root)
    {
        if (Find(root) is not { } box)
            return false;
        box.Focus();
        Keyboard.Focus(box);
        box.SelectAll();
        return true;
    }
}
