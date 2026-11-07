using System.Windows.Input;
using VarManager.App.Mvvm;

namespace VarManager.App.Selection;

/// <summary>An item a <see cref="SelectionModel{T}"/> can select; the view binds to IsSelected.</summary>
public interface ISelectable
{
    bool IsSelected { get; set; }
}

/// <summary>
/// Selection for every list and grid (docs/UI.md, "Selection"): a checkbox toggles one item and
/// keeps the rest; a plain click selects only that item; Ctrl+click toggles, Shift+click selects
/// the range from the anchor, Ctrl+Shift+click adds the range, Ctrl+A selects all, Esc clears.
/// It works on the visible items only: what the current search and filters show, in display
/// order. Items that stop being visible are dropped from the selection, so actions never apply
/// to something the user can't see.
/// </summary>
public sealed class SelectionModel<T> : ObservableObject where T : class, ISelectable
{
    private IReadOnlyList<T> _items = [];
    private Dictionary<T, int> _positions = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<T> _selected = new(ReferenceEqualityComparer.Instance);
    private T? _anchor;

    public SelectionModel()
    {
        ToggleCommand = new RelayCommand(p => { if (p is T item) Toggle(item); });
        ToggleAllCommand = new RelayCommand(ToggleAll);
        SelectAllCommand = new RelayCommand(SelectAll);
        ClearCommand = new RelayCommand(Clear);
    }

    /// <summary>Raised once per change, after IsSelected has been updated on the items.</summary>
    public event EventHandler? Changed;

    /// <summary>Checkbox: toggles the item given as the parameter.</summary>
    public ICommand ToggleCommand { get; }

    /// <summary>Header checkbox: selects every visible item, or clears when all are selected.</summary>
    public ICommand ToggleAllCommand { get; }

    public ICommand SelectAllCommand { get; }

    public ICommand ClearCommand { get; }

    /// <summary>The visible items in display order.</summary>
    public IReadOnlyList<T> Items => _items;

    public int Count => _selected.Count;

    public bool HasSelection => _selected.Count > 0;

    /// <summary>"3 selected".</summary>
    public string CountText => $"{Count:N0} selected";

    /// <summary>The header checkbox: false for none, true for all visible, null for some.</summary>
    public bool? HeaderState =>
        _selected.Count == 0 ? false
        : _selected.Count == _items.Count ? true
        : null;

    /// <summary>The selected items in display order.</summary>
    public IReadOnlyList<T> SelectedItems => _items.Where(_selected.Contains).ToList();

    public bool IsSelected(T item) => _selected.Contains(item);

    /// <summary>
    /// Replaces the visible items, for example after a search, a filter or a sort. The selection
    /// keeps the items that are still visible.
    /// </summary>
    public void SetItems(IReadOnlyList<T> items)
    {
        _items = items;
        _positions = new Dictionary<T, int>(items.Count, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < items.Count; i++)
            _positions[items[i]] = i;

        var dropped = _selected.Where(s => !_positions.ContainsKey(s)).ToList();
        foreach (var item in dropped)
            Set(item, false);
        if (_anchor is not null && !_positions.ContainsKey(_anchor))
            _anchor = null;
        RaiseChanged();
    }

    /// <summary>A click on the item, not on its checkbox.</summary>
    public void Click(T item, bool ctrl, bool shift)
    {
        if (!_positions.ContainsKey(item))
            return;

        if (shift && _anchor is not null)
        {
            if (!ctrl)
                ClearSilently();
            var (from, to) = (_positions[_anchor], _positions[item]);
            if (from > to)
                (from, to) = (to, from);
            for (var i = from; i <= to; i++)
                Set(_items[i], true);
        }
        else if (ctrl)
        {
            Set(item, !_selected.Contains(item));
            _anchor = item;
        }
        else
        {
            ClearSilently();
            Set(item, true);
            _anchor = item;
        }
        RaiseChanged();
    }

    /// <summary>The item's checkbox: toggles it and keeps the rest of the selection.</summary>
    public void Toggle(T item)
    {
        if (!_positions.ContainsKey(item))
            return;
        Set(item, !_selected.Contains(item));
        _anchor = item;
        RaiseChanged();
    }

    /// <summary>Right-click: an item outside the selection becomes the only selected item; inside, the selection stays.</summary>
    public void EnsureSelected(T item)
    {
        if (!_selected.Contains(item))
            Click(item, ctrl: false, shift: false);
    }

    /// <summary>Selects the given items (those that are visible), for example to restore a selection after a reload.</summary>
    public void Select(IEnumerable<T> items)
    {
        foreach (var item in items)
        {
            if (_positions.ContainsKey(item))
                Set(item, true);
        }
        RaiseChanged();
    }

    /// <summary>Makes the given items (those that are visible) the whole selection, for a list that keeps its own.</summary>
    public void SelectOnly(IEnumerable<T> items)
    {
        ClearSilently();
        _anchor = null;
        foreach (var item in items)
        {
            if (_positions.ContainsKey(item))
            {
                Set(item, true);
                _anchor ??= item;
            }
        }
        RaiseChanged();
    }

    public void SelectAll()
    {
        foreach (var item in _items)
            Set(item, true);
        RaiseChanged();
    }

    public void ToggleAll()
    {
        if (HeaderState == true)
            Clear();
        else
            SelectAll();
    }

    public void Clear()
    {
        ClearSilently();
        _anchor = null;
        RaiseChanged();
    }

    private void ClearSilently()
    {
        foreach (var item in _selected.ToList())
            Set(item, false);
    }

    private void Set(T item, bool selected)
    {
        if (selected ? _selected.Add(item) : _selected.Remove(item))
            item.IsSelected = selected;
    }

    private void RaiseChanged()
    {
        // Always raised: the header checkbox flips its own state when clicked and must be put back.
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(HeaderState));
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
