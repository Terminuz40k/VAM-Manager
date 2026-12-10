using System.Globalization;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Data;
using VarManager.Core.Settings;

namespace VarManager.App.Sections;

/// <summary>
/// The Backup card in Settings (D18-4): the folder backups go to, how many to keep, daily and
/// before-Apply switches, Back up now, the last backup's time, and Restore. Backups stay off until a
/// folder is chosen.
/// </summary>
public sealed class BackupCardViewModel : ObservableObject
{
    private readonly BackupSettings _settings;
    private readonly Action _save;
    private readonly BackupService _service;
    private readonly Func<IReadOnlyList<BackupInfo>, Task>? _openRestore;
    private readonly SynchronizationContext? _ui;
    private readonly RelayCommand _backUpNowCommand;
    private readonly RelayCommand _restoreCommand;
    private DateTimeOffset? _lastBackup;
    private string? _status;
    private bool _statusIsError;
    private bool _isBusy;

    /// <param name="save">Saves settings.json after a change.</param>
    /// <param name="openRestore">Shows the Restore dialog for the backups found.</param>
    public BackupCardViewModel(
        BackupSettings settings,
        Action save,
        Func<string?, string?> pickFolder,
        BackupService service,
        Func<IReadOnlyList<BackupInfo>, Task>? openRestore = null)
    {
        _settings = settings;
        _save = save;
        _service = service;
        _openRestore = openRestore;
        _ui = SynchronizationContext.Current;
        BrowseCommand = new RelayCommand(() =>
        {
            var picked = pickFolder(Folder);
            if (picked is not null)
                Folder = picked;
        });
        _backUpNowCommand = new RelayCommand(() => _ = BackUpNowAsync(), () => HasFolder && !IsBusy);
        _restoreCommand = new RelayCommand(() => _ = OpenRestoreAsync(), () => HasFolder && !IsBusy);
        service.BackedUp += (_, backup) => OnUi(() => LastBackup = Max(LastBackup, backup.Created));
    }

    public ICommand BrowseCommand { get; }

    public ICommand BackUpNowCommand => _backUpNowCommand;

    public ICommand RestoreCommand => _restoreCommand;

    /// <summary>The folder backups go to; empty turns backups off.</summary>
    public string? Folder
    {
        get => _settings.Folder;
        set
        {
            var normalized = FolderValidator.Normalize(value) ?? value?.Trim();
            if (string.IsNullOrEmpty(normalized))
                normalized = null;
            if (string.Equals(normalized, _settings.Folder, StringComparison.Ordinal))
                return;
            _settings.Folder = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasFolder));
            RelayCommand.RaiseCanExecuteChanged();
            _save();
            LastBackup = null;
            SetStatus(null, false);
            _ = RefreshAsync();
        }
    }

    public bool HasFolder => !string.IsNullOrWhiteSpace(_settings.Folder);

    /// <summary>How many backups to keep, 1 to 999; older ones Var Manager made are deleted.</summary>
    public int KeepCount
    {
        get => _settings.KeepCount;
        set
        {
            var clamped = Math.Clamp(value, 1, 999);
            if (_settings.KeepCount == clamped)
                return;
            _settings.KeepCount = clamped;
            OnPropertyChanged();
            _save();
        }
    }

    public bool Daily
    {
        get => _settings.Daily;
        set
        {
            if (_settings.Daily == value)
                return;
            _settings.Daily = value;
            OnPropertyChanged();
            _save();
        }
    }

    public bool BeforeApply
    {
        get => _settings.BeforeApply;
        set
        {
            if (_settings.BeforeApply == value)
                return;
            _settings.BeforeApply = value;
            OnPropertyChanged();
            _save();
        }
    }

    public DateTimeOffset? LastBackup
    {
        get => _lastBackup;
        private set
        {
            if (SetProperty(ref _lastBackup, value))
                OnPropertyChanged(nameof(LastBackupText));
        }
    }

    /// <summary>"Last backup: 10 Dec 2026 14:30", or why there is none.</summary>
    public string LastBackupText => !HasFolder
        ? "Backups are off until you choose a folder."
        : _lastBackup is { } last
            ? $"Last backup: {last.ToLocalTime().ToString("d MMM yyyy HH:mm", CultureInfo.CurrentCulture)}"
            : "No backups in this folder yet.";

    /// <summary>The outcome of the last action, or an error such as a missing folder.</summary>
    public string? Status => _status;

    public bool StatusIsError => _statusIsError;

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    /// <summary>Reads the newest backup's time from the folder, off the UI thread.</summary>
    public async Task RefreshAsync()
    {
        var folder = _settings.Folder;
        if (string.IsNullOrWhiteSpace(folder))
        {
            OnPropertyChanged(nameof(LastBackupText));
            return;
        }
        var last = await Task.Run(() => DataBackup.LastBackupTime(folder));
        if (!string.Equals(folder, _settings.Folder, StringComparison.Ordinal))
            return; // the folder changed meanwhile; that refresh reports
        LastBackup = Max(LastBackup, last);
        OnPropertyChanged(nameof(LastBackupText));
        if (!System.IO.Directory.Exists(folder))
            ShowError(() => DataBackup.CheckFolder(folder));
    }

    public async Task BackUpNowAsync()
    {
        if (IsBusy)
            return;
        IsBusy = true;
        try
        {
            var backup = await _service.BackUpAsync(BackupReasons.Manual);
            LastBackup = Max(LastBackup, backup.Created);
            SetStatus($"Backed up {Files(backup.Manifest.Files.Count)} to {System.IO.Path.GetFileName(backup.Path)}.", false);
        }
        catch (BackupException ex)
        {
            SetStatus(ex.Message, true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>The daily backup, if it's due; a failure shows on the card.</summary>
    public async Task BackUpIfDailyDueAsync()
    {
        try
        {
            if (await _service.BackUpIfDailyDueAsync() is { } backup)
                OnUi(() => SetStatus($"Daily backup made: {System.IO.Path.GetFileName(backup.Path)}.", false));
        }
        catch (BackupException ex)
        {
            OnUi(() => SetStatus($"The daily backup couldn't be made. {ex.Message}", true));
        }
    }

    /// <summary>Shows the Restore dialog with the backups in the folder, or says why it can't.</summary>
    public async Task OpenRestoreAsync()
    {
        if (IsBusy)
            return;
        var folder = _settings.Folder;
        IsBusy = true;
        IReadOnlyList<BackupInfo> backups;
        try
        {
            try
            {
                await Task.Run(() => DataBackup.CheckFolder(folder));
            }
            catch (BackupException ex)
            {
                SetStatus(ex.Message, true);
                return;
            }
            backups = await Task.Run(() => DataBackup.List(folder));
        }
        finally
        {
            IsBusy = false;
        }
        if (backups.Count == 0)
        {
            SetStatus("There are no Var Manager backups in this folder yet.", true);
            return;
        }
        SetStatus(null, false);
        if (_openRestore is not null)
            await _openRestore(backups);
    }

    private void ShowError(Action check)
    {
        try
        {
            check();
        }
        catch (BackupException ex)
        {
            SetStatus(ex.Message, true);
        }
    }

    private void SetStatus(string? text, bool isError)
    {
        _status = text;
        _statusIsError = isError;
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(StatusIsError));
    }

    private void OnUi(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui)
            action();
        else
            _ui.Post(_ => action(), null);
    }

    private static DateTimeOffset? Max(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null ? b : b is null ? a : a > b ? a : b;

    internal static string Files(int n) => n == 1 ? "1 file" : $"{n:N0} files";
}
