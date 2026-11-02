using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.Settings;

namespace VarManager.App.Sections;

/// <summary>One folder row on the Settings screen: path box, Browse button and its problem, if any.</summary>
public sealed class FolderSettingViewModel : ObservableObject
{
    private readonly Func<string?> _get;
    private readonly Action<string?> _set;
    private readonly Action _changed;
    private string? _problem;
    private string? _note;

    public FolderSettingViewModel(
        FolderField field,
        string label,
        string description,
        Func<string?> get,
        Action<string?> set,
        Func<string?, string?> pickFolder,
        Action changed)
    {
        Field = field;
        Label = label;
        Description = description;
        _get = get;
        _set = set;
        _changed = changed;
        BrowseCommand = new RelayCommand(() =>
        {
            var picked = pickFolder(Path);
            if (picked is not null)
                Path = picked;
        });
    }

    public FolderField Field { get; }

    public string Label { get; }

    public string Description { get; }

    public ICommand BrowseCommand { get; }

    public string? Path
    {
        get => _get();
        set
        {
            var normalized = FolderValidator.Normalize(value) ?? value?.Trim();
            if (string.Equals(normalized, _get(), StringComparison.Ordinal))
                return;

            _set(string.IsNullOrEmpty(normalized) ? null : normalized);
            OnPropertyChanged();
            _changed();
        }
    }

    /// <summary>What's wrong with this folder, or null when it's fine.</summary>
    public string? Problem
    {
        get => _problem;
        set
        {
            if (SetProperty(ref _problem, value))
                OnPropertyChanged(nameof(HasProblem));
        }
    }

    public bool HasProblem => Problem is not null;

    /// <summary>Extra information shown when the folder is fine, for example the derived VaM folders.</summary>
    public string? Note
    {
        get => _note;
        set => SetProperty(ref _note, value);
    }
}
