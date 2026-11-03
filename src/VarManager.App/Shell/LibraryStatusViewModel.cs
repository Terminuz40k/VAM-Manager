using VarManager.App.Mvvm;
using VarManager.Core.Index;

namespace VarManager.App.Shell;

/// <summary>
/// The status bar after the scan part (docs/UI.md, "Status bar"): library totals, the selection,
/// and the red VaM-running indicator.
/// </summary>
public sealed class LibraryStatusViewModel : ObservableObject
{
    public const string VamRunningText = "VaM is running — file actions blocked";

    private LibraryTotals _totals;
    private int _selectedCount;
    private long _selectedSize;
    private bool _isVamRunning;

    public LibraryStatusViewModel(LibraryTotals? totals = null)
    {
        _totals = totals ?? LibraryTotals.Empty;
    }

    public LibraryTotals Totals
    {
        get => _totals;
        set
        {
            if (SetProperty(ref _totals, value))
            {
                OnPropertyChanged(nameof(AddonPackagesText));
                OnPropertyChanged(nameof(ArchiveText));
            }
        }
    }

    /// <summary>"6,214 pkgs · 412 GB".</summary>
    public string AddonPackagesText => $"{Totals.AddonPackages.Count:N0} pkgs · {Formatting.Bytes(Totals.AddonPackages.Size)}";

    /// <summary>"archive 8,903 · 790 GB".</summary>
    public string ArchiveText => $"archive {Totals.Archive.Count:N0} · {Formatting.Bytes(Totals.Archive.Size)}";

    /// <summary>Set by the section whose selection is current; (0, 0) hides it.</summary>
    public void SetSelection(int count, long size)
    {
        var changed = SetProperty(ref _selectedCount, count, nameof(SelectedCount));
        changed |= SetProperty(ref _selectedSize, size, nameof(SelectedSize));
        if (changed)
        {
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectionText));
        }
    }

    public int SelectedCount => _selectedCount;

    public long SelectedSize => _selectedSize;

    public bool HasSelection => _selectedCount > 0;

    /// <summary>"3 selected · 1.2 GB", empty with nothing selected.</summary>
    public string SelectionText => HasSelection ? $"{_selectedCount:N0} selected · {Formatting.Bytes(_selectedSize)}" : "";

    public bool IsVamRunning
    {
        get => _isVamRunning;
        set => SetProperty(ref _isVamRunning, value);
    }
}
