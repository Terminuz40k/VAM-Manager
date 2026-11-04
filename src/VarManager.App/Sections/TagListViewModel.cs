using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.User;

namespace VarManager.App.Sections;

/// <summary>
/// The tags in Settings: every tag with its package count, renamed or deleted across all packages
/// at once. Like all user data this applies right away; deleting asks first.
/// </summary>
public sealed class TagListViewModel : ObservableObject
{
    private readonly UserStore _user;
    private readonly Func<string, bool> _confirm;
    private IReadOnlyList<TagItemViewModel> _items = [];
    private string? _status;

    /// <param name="confirm">Asks the user a yes/no question; true to go ahead.</param>
    public TagListViewModel(UserStore user, Func<string, bool> confirm)
    {
        _user = user;
        _confirm = confirm;
        user.Changed += (_, _) => Reload();
        Reload();
    }

    public IReadOnlyList<TagItemViewModel> Items
    {
        get => _items;
        private set
        {
            if (SetProperty(ref _items, value))
                OnPropertyChanged(nameof(IsEmpty));
        }
    }

    public bool IsEmpty => _items.Count == 0;

    /// <summary>What the last rename or delete did.</summary>
    public string? Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    public void Rename(TagItemViewModel item)
    {
        var to = UserStore.Normalize(item.NewName);
        if (to.Length == 0 || to == item.Tag)
            return;
        var merges = _items.Any(i => i != item && string.Equals(i.Tag, to, StringComparison.OrdinalIgnoreCase));
        Run(() =>
        {
            var n = _user.RenameTag(item.Tag, to);
            return merges ? $"Merged \"{item.Tag}\" into \"{to}\" on {Packages(n)}." : $"Renamed \"{item.Tag}\" to \"{to}\" on {Packages(n)}.";
        });
    }

    public void Delete(TagItemViewModel item)
    {
        if (!_confirm($"Remove the tag \"{item.Tag}\" from {Packages(item.Count)}?"))
            return;
        Run(() => $"Removed \"{item.Tag}\" from {Packages(_user.DeleteTag(item.Tag))}.");
    }

    private void Run(Func<string> change)
    {
        try
        {
            Status = change();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"user.json couldn't be saved: {ex.Message}";
        }
    }

    private static string Packages(int n) => n == 1 ? "1 package" : $"{n:N0} packages";

    private void Reload() =>
        Items = _user.AllTags().Select(t => new TagItemViewModel(t.Tag, t.Count, this)).ToList();
}

/// <summary>One tag in Settings, with a box for its new name.</summary>
public sealed class TagItemViewModel : ObservableObject
{
    private string _newName;

    public TagItemViewModel(string tag, int count, TagListViewModel owner)
    {
        Tag = tag;
        Count = count;
        _newName = tag;
        RenameCommand = new RelayCommand(() => owner.Rename(this), () => UserStore.Normalize(_newName) is { Length: > 0 } n && n != Tag);
        DeleteCommand = new RelayCommand(() => owner.Delete(this));
    }

    public string Tag { get; }

    public int Count { get; }

    /// <summary>"12 packages".</summary>
    public string CountText => Count == 1 ? "1 package" : $"{Count:N0} packages";

    public string NewName
    {
        get => _newName;
        set => SetProperty(ref _newName, value ?? "");
    }

    public ICommand RenameCommand { get; }

    public ICommand DeleteCommand { get; }
}
