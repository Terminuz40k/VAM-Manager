using System.Windows.Controls;

namespace VarManager.App.Sections;

/// <summary>Tools › Duplicate morphs (D18-2).</summary>
public partial class DuplicateMorphsView : UserControl
{
    public DuplicateMorphsView()
    {
        InitializeComponent();
    }

    /// <summary>The packages list's own selection (several rows with Ctrl or Shift) drives the bulk preload buttons (D18-3).</summary>
    private void OnPackagesSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is DuplicateMorphsSectionViewModel vm)
            vm.SetSelectedPackages(PackagesGrid.SelectedItems.OfType<MorphPackageRowViewModel>().ToList());
    }
}
