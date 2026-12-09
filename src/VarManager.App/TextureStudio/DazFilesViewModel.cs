using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Textures.Daz;

namespace VarManager.App.TextureStudio;

/// <summary>
/// One DAZ file a tab needs (T9-1a), found or missing, in plain words: its name, the product it comes
/// with, where it sits in a DAZ library and the folder under the app's DAZ files folder to put it in.
/// </summary>
/// <param name="Name">The file name; a <c>*</c> pattern shows as "gg_….dsf".</param>
/// <param name="Hint">What a pattern name means ("any file whose name starts with gg_"), or null.</param>
/// <param name="Product">The DAZ product that installs it.</param>
/// <param name="LibraryFolder">Where it is in a DAZ library: <c>data\DAZ 3D\...</c> or <c>data\Cayman\...</c>.</param>
/// <param name="DropFolder">The full folder under <c>VarManagerData\DAZ files\</c> to put it in; null when the app's data folder isn't known.</param>
/// <param name="FoundAt">The full path it was found at, or null when it is missing.</param>
/// <param name="FoundIn">"the DAZ files folder" or "your DAZ library", or null.</param>
/// <param name="FoundShort">The found path below the folder it was found in, or null.</param>
public sealed record DazFileRow(
    string Name,
    string? Hint,
    string Product,
    string LibraryFolder,
    string? DropFolder,
    string? FoundAt,
    string? FoundIn,
    string? FoundShort)
{
    public bool Found => FoundAt is not null;

    public bool IsMissing => FoundAt is null;

    /// <summary>"Genesis2Female.dsf" or "gg_….dsf (any file whose name starts with gg_)".</summary>
    public string Title => Hint is null ? Name : $"{Name}  ({Hint})";

    /// <summary>One line under a found file: where it was found, shortened.</summary>
    public string FoundText => FoundIn is null ? "" : $"Found in {FoundIn}: {FoundShort}";
}

/// <summary>
/// The DAZ files card of a Texture Studio tab (T9-1a): every DAZ file the tab needs, found or missing,
/// where to get a missing one and where to put it, a button that opens the DAZ files folder and one
/// that checks again. Compact ("All DAZ files found", expandable) when nothing is missing.
/// </summary>
public sealed class DazFilesViewModel : ObservableObject
{
    public const string Why =
        "The figure and its UV layouts tell Var Manager where each body part sits on the skin. They are your own licensed DAZ content, so Var Manager can't include them: copy each missing file from your DAZ library into the folder shown. If you don't have a file, install the product named under Comes with first (in DAZ Studio or Daz Install Manager). Then press Check again. Or set your DAZ library in Settings.";

    private readonly TextureStudioSectionViewModel _studio;
    private IReadOnlyList<DazFileRow> _rows = [];
    private bool _isChecking = true;
    private bool _isExpanded;
    private bool _hasResult;
    private string? _error;
    private string? _notice;

    public DazFilesViewModel(TextureStudioSectionViewModel studio)
    {
        _studio = studio;
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
        OpenFolderCommand = new RelayCommand(p => _ = OpenFolderAsync(p as DazFileRow), _ => _studio.CanOpenFolder && DropRoot is not null);
        CheckAgainCommand = new RelayCommand(_studio.CheckDazAgain, () => _studio.CanCheckDazAgain && !_isChecking);
    }

    /// <summary>One row per file the tab needs, the routes it builds on first.</summary>
    public IReadOnlyList<DazFileRow> Rows
    {
        get => _rows;
        private set => SetProperty(ref _rows, value);
    }

    /// <summary>True while a DAZ scan runs and there is no result to show (Settings is looking, or Check again is running).</summary>
    public bool IsChecking
    {
        get => _isChecking;
        private set
        {
            if (SetProperty(ref _isChecking, value))
                RelayCommand.RaiseCanExecuteChanged();
        }
    }

    public int MissingCount => _rows.Count(r => r.IsMissing);

    /// <summary>True when there is a scan to show.</summary>
    public bool HasResult => _hasResult;

    public bool AllFound => _hasResult && MissingCount == 0;

    public bool HasMissing => _hasResult && MissingCount > 0;

    /// <summary>The card's one line: looking, not checked (or the scan failed), all found, or how many are missing.</summary>
    public string Heading =>
        _isChecking ? "Looking for the DAZ files…"
        : !_hasResult ? (_error is null ? "The DAZ files haven't been checked yet. Press Check again." : $"The DAZ files couldn't be checked: {_error}")
        : MissingCount == 0 ? "All DAZ files found"
        : MissingCount == 1 ? $"1 of {_rows.Count} DAZ files is missing"
        : $"{MissingCount} of {_rows.Count} DAZ files are missing";

    /// <summary>When everything is found the list is folded away; this unfolds it.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
                RaiseState();
        }
    }

    /// <summary>The list shows while files are missing, or when the user unfolds it.</summary>
    public bool ShowsList => _hasResult && _rows.Count > 0 && (MissingCount > 0 || _isExpanded);

    public string ToggleText => _isExpanded ? "Hide files" : "Show files";

    /// <summary>The app's DAZ files folder (<c>VarManagerData\DAZ files</c>), or null when the data folder isn't known.</summary>
    public string? DropRoot => _studio.Paths.DazFilesFolder;

    /// <summary>A line after Open folder failed, or null.</summary>
    public string? Notice
    {
        get => _notice;
        private set
        {
            if (SetProperty(ref _notice, value))
                OnPropertyChanged(nameof(HasNotice));
        }
    }

    public bool HasNotice => _notice is not null;

    public ICommand ToggleCommand { get; }

    /// <summary>Opens the DAZ files folder in Explorer: a row's own folder when given one, else the top folder. Creates the folders first.</summary>
    public ICommand OpenFolderCommand { get; }

    /// <summary>Runs the DAZ scan again (the one Settings runs), without going to Settings.</summary>
    public ICommand CheckAgainCommand { get; }

    /// <summary>The open folder in progress, or the last one; tests await it.</summary>
    public Task Opening { get; private set; } = Task.CompletedTask;

    /// <summary>The rows for <paramref name="routeIds"/> (and every route they build on) from <paramref name="scan"/>.</summary>
    internal void Update(DazLibraryScan? scan, IReadOnlyList<string> routeIds)
    {
        // Checking means a scan actually runs: a failed or empty scan leaves Check again on.
        _hasResult = scan is not null;
        _error = _studio.DazScanError;
        IsChecking = scan is null && _studio.IsDazScanning;
        Rows = scan is null ? [] : StudioDaz.Rows(scan, routeIds, DropRoot);
        RaiseState();
    }

    private void RaiseState()
    {
        OnPropertyChanged(nameof(HasResult));
        OnPropertyChanged(nameof(MissingCount));
        OnPropertyChanged(nameof(AllFound));
        OnPropertyChanged(nameof(HasMissing));
        OnPropertyChanged(nameof(Heading));
        OnPropertyChanged(nameof(ShowsList));
        OnPropertyChanged(nameof(ToggleText));
    }

    private Task OpenFolderAsync(DazFileRow? row)
    {
        var folder = row?.DropFolder ?? DropRoot;
        var data = _studio.Paths.DataDirectory;
        if (folder is null || data is null)
            return Task.CompletedTask;
        return Opening = Open(folder, data);
    }

    private async Task Open(string folder, string data)
    {
        try
        {
            // The folders and README are made, and the folder checked, off the UI thread.
            var target = await _studio.Work.Run(() =>
            {
                var root = DazDropFolder.Ensure(data);
                return Directory.Exists(folder) ? folder : root;
            });
            Notice = null;
            _studio.OpenFolder(target);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Notice = $"The DAZ files folder couldn't be set up: {e.Message}";
        }
    }
}
