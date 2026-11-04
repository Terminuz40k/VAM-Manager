using System.IO;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.Core.User;

namespace VarManager.App.Sections;

/// <summary>
/// A list in Settings of every tag (D7-2) or collection (D7-3) with its package count, to rename or
/// delete across all packages at once. Like all user data this applies right away; deleting asks
/// first. Collections can also be created here, empty.
/// </summary>
public sealed class NameListViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<(string Name, int Count)>> _list;
    private readonly Func<string, string, int> _rename;
    private readonly Func<string, int> _delete;
    private readonly Func<string, bool>? _create;
    private readonly Func<string, bool> _confirm;
    private readonly NameListTexts _texts;
    private Func<string, bool, Task<string>>? _bulk;
    private IReadOnlyList<NameItemViewModel> _items = [];
    private string? _status;
    private string _newName = "";

    private NameListViewModel(
        UserStore user,
        Func<IReadOnlyList<(string, int)>> list,
        Func<string, string, int> rename,
        Func<string, int> delete,
        Func<string, bool>? create,
        Func<string, bool> confirm,
        NameListTexts texts,
        Func<string, bool, Task<string>>? bulk)
    {
        _bulk = bulk;
        _list = list;
        _rename = rename;
        _delete = delete;
        _create = create;
        _confirm = confirm;
        _texts = texts;
        CreateCommand = new RelayCommand(Create, () => _create is not null && UserStore.Normalize(_newName).Length > 0);
        user.Changed += (_, _) => Reload();
        Reload();
    }

    /// <param name="confirm">Asks the user a yes/no question; true to go ahead.</param>
    /// <param name="bulk">Stages Disable (true) or Enable (false) for every package with the tag (D8-2).</param>
    public static NameListViewModel ForTags(UserStore user, Func<string, bool> confirm, Func<string, bool, Task<string>>? bulk = null) => new(
        user,
        () => [.. user.AllTags().Select(t => (t.Tag, t.Count))],
        user.RenameTag,
        user.DeleteTag,
        null,
        confirm,
        new NameListTexts(
            Empty: "No tags yet. Add them in a package's detail pane.",
            Renamed: (from, to, n) => $"Renamed \"{from}\" to \"{to}\" on {Packages(n)}.",
            Merged: (from, to, n) => $"Merged \"{from}\" into \"{to}\" on {Packages(n)}.",
            ConfirmDelete: (name, n) => $"Remove the tag \"{name}\" from {Packages(n)}?",
            Deleted: (name, n) => $"Removed \"{name}\" from {Packages(n)}."),
        bulk);

    public static NameListViewModel ForCollections(UserStore user, Func<string, bool> confirm, Func<string, bool, Task<string>>? bulk = null) => new(
        user,
        () => [.. user.AllCollections().Select(c => (c.Name, c.Count))],
        user.RenameCollection,
        user.DeleteCollection,
        user.CreateCollection,
        confirm,
        new NameListTexts(
            Empty: "No collections yet. Create one here, or add packages to one from their detail pane.",
            Renamed: (from, to, _) => $"Renamed the collection \"{from}\" to \"{to}\".",
            Merged: (from, to, n) => $"Merged \"{from}\" into \"{to}\" ({Packages(n)}).",
            ConfirmDelete: (name, n) => $"Delete the collection \"{name}\"? Its {Packages(n)} stay in your library.",
            Deleted: (name, _) => $"Deleted the collection \"{name}\"."),
        bulk);

    public IReadOnlyList<NameItemViewModel> Items
    {
        get => _items;
        private set
        {
            if (SetProperty(ref _items, value))
                OnPropertyChanged(nameof(IsEmpty));
        }
    }

    public bool IsEmpty => _items.Count == 0;

    public string EmptyText => _texts.Empty;

    /// <summary>What the last change did.</summary>
    public string? Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>Collections only: names can be created here, empty.</summary>
    public bool CanCreate => _create is not null;

    /// <summary>The name typed for a new collection.</summary>
    public string NewName
    {
        get => _newName;
        set => SetProperty(ref _newName, value ?? "");
    }

    public ICommand CreateCommand { get; }

    private void Create()
    {
        var name = UserStore.Normalize(_newName);
        if (_create is null || name.Length == 0)
            return;
        Run(() => _create(name) ? $"Created the collection \"{name}\"." : $"There is already a collection called \"{name}\".");
        NewName = "";
    }

    public void Rename(NameItemViewModel item)
    {
        var to = UserStore.Normalize(item.NewName);
        if (to.Length == 0 || to == item.Name)
            return;
        var merges = _items.Any(i => i != item && string.Equals(i.Name, to, StringComparison.OrdinalIgnoreCase));
        Run(() =>
        {
            var n = _rename(item.Name, to);
            return merges ? _texts.Merged(item.Name, to, n) : _texts.Renamed(item.Name, to, n);
        });
    }

    /// <summary>Disable and Enable for everything with a name are offered.</summary>
    public bool HasBulk => _bulk is not null;

    /// <summary>Turns on Disable all / Enable all; set by the app once the queue exists.</summary>
    public void SetBulk(Func<string, bool, Task<string>> bulk)
    {
        _bulk = bulk;
        Reload();
    }

    /// <summary>Stages Disable or Enable for every package with this tag or in this collection.</summary>
    public async Task BulkAsync(NameItemViewModel item, bool disable)
    {
        if (_bulk is null)
            return;
        try
        {
            Status = await _bulk(item.Name, disable);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = ex.Message;
        }
    }

    public void Delete(NameItemViewModel item)
    {
        if (!_confirm(_texts.ConfirmDelete(item.Name, item.Count)))
            return;
        Run(() => _texts.Deleted(item.Name, _delete(item.Name)));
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

    internal static string Packages(int n) => n == 1 ? "1 package" : $"{n:N0} packages";

    private void Reload() =>
        Items = _list().Select(t => new NameItemViewModel(t.Name, t.Count, this)).ToList();
}

/// <summary>The messages that differ between the tag and the collection lists.</summary>
public sealed record NameListTexts(
    string Empty,
    Func<string, string, int, string> Renamed,
    Func<string, string, int, string> Merged,
    Func<string, int, string> ConfirmDelete,
    Func<string, int, string> Deleted);

/// <summary>One tag or collection in Settings, with a box for its new name.</summary>
public sealed class NameItemViewModel : ObservableObject
{
    private string _newName;

    public NameItemViewModel(string name, int count, NameListViewModel owner)
    {
        Name = name;
        Count = count;
        _newName = name;
        RenameCommand = new RelayCommand(() => owner.Rename(this), () => UserStore.Normalize(_newName) is { Length: > 0 } n && n != Name);
        DeleteCommand = new RelayCommand(() => owner.Delete(this));
        DisableAllCommand = new RelayCommand(() => _ = owner.BulkAsync(this, disable: true), () => owner.HasBulk);
        EnableAllCommand = new RelayCommand(() => _ = owner.BulkAsync(this, disable: false), () => owner.HasBulk);
        HasBulk = owner.HasBulk;
    }

    public bool HasBulk { get; }

    /// <summary>Stages Disable for every installed package with this name (D8-2).</summary>
    public ICommand DisableAllCommand { get; }

    /// <summary>Stages Enable for every package with this name that is only in the archive.</summary>
    public ICommand EnableAllCommand { get; }

    public string Name { get; }

    public int Count { get; }

    /// <summary>"12 packages".</summary>
    public string CountText => NameListViewModel.Packages(Count);

    public string NewName
    {
        get => _newName;
        set => SetProperty(ref _newName, value ?? "");
    }

    public ICommand RenameCommand { get; }

    public ICommand DeleteCommand { get; }
}
