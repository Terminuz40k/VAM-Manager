using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VarManager.Core.Settings;

namespace VarManager.App.Sections;

public partial class SettingsView : UserControl
{
    private SettingsSectionViewModel? _viewModel;

    public SettingsView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Attach(DataContext as SettingsSectionViewModel);
        Loaded += (_, _) => FocusRequested();
        Unloaded += (_, _) => Attach(null);
    }

    private void Attach(SettingsSectionViewModel? viewModel)
    {
        if (_viewModel is not null)
            _viewModel.FocusRequested -= OnFocusRequested;
        _viewModel = viewModel;
        if (_viewModel is not null)
            _viewModel.FocusRequested += OnFocusRequested;
    }

    private void OnFocusRequested(object? sender, EventArgs e) => FocusRequested();

    /// <summary>U2-5: focuses the requested folder's path box (Open Settings from the drop notice), once the rows exist.</summary>
    private void FocusRequested()
    {
        if (_viewModel is null && DataContext is SettingsSectionViewModel vm)
            Attach(vm);
        if (_viewModel?.FocusRequest is null || !IsLoaded)
            return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_viewModel?.TakeFocusRequest() is not { } field || FindPathBox(field) is not { } box)
                return;
            box.BringIntoView();
            box.Focus();
            box.SelectAll();
        }, DispatcherPriority.Loaded);
    }

    private TextBox? FindPathBox(FolderField field)
    {
        foreach (var item in FolderList.Items)
        {
            if (item is FolderSettingViewModel { } folder && folder.Field == field
                && FolderList.ItemContainerGenerator.ContainerFromItem(item) is DependencyObject container)
                return FindDescendant<TextBox>(container);
        }
        return null;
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
}
