using System.Globalization;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Data;

namespace VarManager.App.Sections;

/// <summary>
/// The Restore dialog (D18-4): the backups in the folder, newest first, with their date, the app version
/// that made them and what they contain. Every file is ticked; untick the ones to leave as they are.
/// </summary>
public sealed class RestoreBackupViewModel : ObservableObject
{
    private readonly Func<BackupInfo, IReadOnlyCollection<string>, Task<string?>> _restore;
    private readonly RelayCommand _restoreCommand;
    private BackupItemViewModel? _selected;
    private string? _error;
    private bool _isRestoring;

    /// <param name="restore">
    /// Asks the user, backs up the current data and restores the chosen files; returns an error to show,
    /// or null when it was done or the user said no.
    /// </param>
    public RestoreBackupViewModel(IReadOnlyList<BackupInfo> backups, Func<BackupInfo, IReadOnlyCollection<string>, Task<string?>> restore)
    {
        _restore = restore;
        Backups = backups.Select(b => new BackupItemViewModel(b)).ToList();
        _restoreCommand = new RelayCommand(() => _ = RestoreAsync(), () => CanRestore);
        _selected = Backups.FirstOrDefault();
    }

    public IReadOnlyList<BackupItemViewModel> Backups { get; }

    public BackupItemViewModel? SelectedBackup
    {
        get => _selected;
        set
        {
            if (SetProperty(ref _selected, value))
            {
                Error = null;
                RelayCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public ICommand RestoreCommand => _restoreCommand;

    public bool CanRestore => !_isRestoring && _selected is not null && _selected.Files.Any(f => f.IsSelected);

    public string? Error
    {
        get => _error;
        private set => SetProperty(ref _error, value);
    }

    public bool IsRestoring
    {
        get => _isRestoring;
        private set
        {
            if (SetProperty(ref _isRestoring, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public async Task RestoreAsync()
    {
        if (!CanRestore)
            return;
        var backup = _selected!;
        IsRestoring = true;
        try
        {
            Error = await _restore(backup.Backup, backup.Files.Where(f => f.IsSelected).Select(f => f.Path).ToList());
        }
        finally
        {
            IsRestoring = false;
        }
    }
}

/// <summary>One backup in the Restore dialog.</summary>
public sealed class BackupItemViewModel : ObservableObject
{
    public BackupItemViewModel(BackupInfo backup)
    {
        Backup = backup;
        Files = backup.Manifest.Files.Select(f => new BackupFileItemViewModel(f.Path, f.Size)).ToList();
        foreach (var file in Files)
            file.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(BackupFileItemViewModel.IsSelected))
                {
                    OnPropertyChanged(nameof(ActionLogNote));
                    OnPropertyChanged(nameof(HasActionLogNote));
                }
            };
    }

    /// <summary>Said while the action log is ticked: restoring it drops the entries made since.</summary>
    public string? ActionLogNote => Files.Any(f => f.IsSelected && string.Equals(f.Path, "actions.jsonl", StringComparison.OrdinalIgnoreCase))
        ? "The action log goes back to how it was in this backup. Entries made since stay in the \"before a restore\" backup that is made first."
        : null;

    public bool HasActionLogNote => ActionLogNote is not null;

    public BackupInfo Backup { get; }

    /// <summary>"10 Dec 2026 14:30".</summary>
    public string DateText => Backup.Created.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture);

    /// <summary>"Var Manager 0.9.9 · daily · 6 files · 120 KB".</summary>
    public string Details =>
        $"Var Manager {Backup.Manifest.AppVersion} · {ReasonText(Backup.Manifest.Reason)} · {BackupCardViewModel.Files(Files.Count)} · {Formatting.Bytes(Backup.TotalSize)}";

    public IReadOnlyList<BackupFileItemViewModel> Files { get; }

    public static string ReasonText(string reason) => reason switch
    {
        BackupReasons.Manual => "backed up by you",
        BackupReasons.Daily => "daily",
        BackupReasons.BeforeApply => "before Apply",
        BackupReasons.BeforeRestore => "before a restore",
        _ => reason,
    };
}

/// <summary>One file in a backup, ticked to restore it.</summary>
public sealed class BackupFileItemViewModel : ObservableObject
{
    private bool _isSelected = true;

    public BackupFileItemViewModel(string path, long size)
    {
        Path = path;
        Size = size;
    }

    /// <summary>The path inside the data folder, as in the manifest.</summary>
    public string Path { get; }

    public long Size { get; }

    /// <summary>What the file is, in plain words.</summary>
    public string Label => Path.ToLowerInvariant() switch
    {
        "settings.json" => "Settings (settings.json)",
        "user.json" => "Your tags, favorites, ratings, collections and notes (user.json)",
        "pending.json" => "Pending changes (pending.json)",
        "actions.jsonl" => "Action log (actions.jsonl)",
        "studiohistory.json" => "Texture Studio history (studiohistory.json)",
        "cleanupchoices.json" => "Texture Studio Cleanup choices (cleanupchoices.json)",
        "skinbuildertray.json" => "Skin Builder tray (skinbuildertray.json)",
        _ => $"Texture Studio job ({System.IO.Path.GetFileName(Path)})",
    };

    public string SizeText => Formatting.Bytes(Size);

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }
}
