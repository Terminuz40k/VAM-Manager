using System.Windows.Controls;

namespace VarManager.App.Sections;

public partial class InboxView : UserControl
{
    public InboxView()
    {
        InitializeComponent();
    }

    /// <summary>The grid's own selection drives the detail pane.</summary>
    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is InboxSectionViewModel vm)
            vm.SetSelection(Grid.SelectedItems.OfType<InboxRowViewModel>().ToList());
    }
}
