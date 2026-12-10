using System.Windows;

namespace VarManager.App.Sections;

/// <summary>The Restore dialog (D18-4): lists the backups in the backup folder and restores the chosen one.</summary>
public partial class RestoreBackupWindow : Window
{
    public RestoreBackupWindow(RestoreBackupViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }
}
