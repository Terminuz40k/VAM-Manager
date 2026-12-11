using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace VarManager.App.TextureStudio;

/// <summary>The Skin Builder's slot grid, character and genital blend (T13-3). The code here only opens a slot's menu and takes drops.</summary>
public partial class SkinGridView : UserControl
{
    public SkinGridView()
    {
        InitializeComponent();
    }

    private static SkinSlotViewModel? SlotOf(object sender) => (sender as FrameworkElement)?.DataContext as SkinSlotViewModel;

    private void OnSlotClick(object sender, RoutedEventArgs e)
    {
        if (SlotOf(sender) is not { } slot)
            return;
        var menu = MenuFor(slot);
        menu.PlacementTarget = (UIElement)sender;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    /// <summary>A slot's menu: the tray's maps for it under their send's name, then Pick a file and Empty this slot.</summary>
    public static ContextMenu MenuFor(SkinSlotViewModel slot)
    {
        var menu = new ContextMenu();
        foreach (var choice in slot.Choices())
        {
            if (choice.Command == slot.PickFileCommand && menu.Items.Count > 0)
                menu.Items.Add(new Separator());
            // A TextBlock: a file name's underscores would otherwise be read as access keys.
            menu.Items.Add(new MenuItem
            {
                Header = new TextBlock { Text = choice.Label }, Command = choice.Command, IsEnabled = choice.Command is not null, ToolTip = choice.ToolTip,
            });
        }
        return menu;
    }

    private void OnSlotKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || SlotOf(sender) is not { IsEmpty: false } slot)
            return;
        slot.ClearCommand.Execute(null);
        e.Handled = true;
    }

    private void OnSlotDragOver(object sender, DragEventArgs e)
    {
        if (!SkinTrayDrag.IsTrayMap(e.Data))
            return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    private void OnSlotDrop(object sender, DragEventArgs e)
    {
        if (SkinTrayDrag.From(e.Data) is not { } item || SlotOf(sender) is not { } slot)
            return;
        slot.Drop(item);
        e.Handled = true;
    }
}
