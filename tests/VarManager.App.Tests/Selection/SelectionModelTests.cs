using VarManager.App.Selection;

namespace VarManager.App.Tests.Selection;

[Collection(TimingCollection.Name)]
public class SelectionModelTests
{
    private readonly List<Item> _items = Enumerable.Range(0, 10).Select(i => new Item(i)).ToList();
    private readonly SelectionModel<Item> _selection = new();

    public SelectionModelTests() => _selection.SetItems(_items);

    private int[] Selected => _selection.SelectedItems.Select(i => i.Id).ToArray();

    [Fact]
    public void Clicking_a_row_selects_only_that_row()
    {
        _selection.Toggle(_items[1]);
        _selection.Toggle(_items[2]);

        _selection.Click(_items[5], ctrl: false, shift: false);

        Assert.Equal([5], Selected);
        Assert.False(_items[1].IsSelected);
        Assert.True(_items[5].IsSelected);
    }

    [Fact]
    public void Clicking_a_checkbox_keeps_the_rest_of_the_selection()
    {
        _selection.Click(_items[1], false, false);
        _selection.Toggle(_items[4]);
        _selection.Toggle(_items[7]);
        Assert.Equal([1, 4, 7], Selected);

        _selection.Toggle(_items[4]);
        Assert.Equal([1, 7], Selected);
    }

    [Fact]
    public void Ctrl_click_toggles_and_shift_click_selects_the_range_from_the_anchor()
    {
        _selection.Click(_items[2], false, false);
        _selection.Click(_items[5], ctrl: false, shift: true);
        Assert.Equal([2, 3, 4, 5], Selected);

        // The anchor stays at 2: Shift+click upwards replaces the range.
        _selection.Click(_items[0], ctrl: false, shift: true);
        Assert.Equal([0, 1, 2], Selected);

        _selection.Click(_items[8], ctrl: true, shift: false);
        Assert.Equal([0, 1, 2, 8], Selected);

        // Ctrl+Shift adds the range from the new anchor (8) to 9.
        _selection.Click(_items[9], ctrl: true, shift: true);
        Assert.Equal([0, 1, 2, 8, 9], Selected);

        _selection.Click(_items[8], ctrl: true, shift: false);
        Assert.Equal([0, 1, 2, 9], Selected);
    }

    [Fact]
    public void Shift_click_without_an_anchor_selects_just_the_item()
    {
        _selection.Click(_items[3], ctrl: false, shift: true);
        Assert.Equal([3], Selected);
    }

    [Fact]
    public void Select_all_and_clear()
    {
        _selection.SelectAll();
        Assert.Equal(10, _selection.Count);
        Assert.True(_selection.HeaderState);
        Assert.Equal("10 selected", _selection.CountText);

        _selection.Clear();
        Assert.Equal(0, _selection.Count);
        Assert.False(_selection.HeaderState);
        Assert.False(_selection.HasSelection);
        Assert.All(_items, i => Assert.False(i.IsSelected));
    }

    [Fact]
    public void Header_checkbox_is_partly_checked_with_some_selected_and_toggles_all()
    {
        _selection.Toggle(_items[3]);
        Assert.Null(_selection.HeaderState);

        _selection.ToggleAll();
        Assert.True(_selection.HeaderState);
        Assert.Equal(10, _selection.Count);

        _selection.ToggleAll();
        Assert.Equal(0, _selection.Count);
    }

    [Fact]
    public void Header_checkbox_selects_only_the_visible_items()
    {
        var even = _items.Where(i => i.Id % 2 == 0).ToList();
        _selection.SetItems(even);

        _selection.ToggleAll();

        Assert.Equal([0, 2, 4, 6, 8], Selected);
        Assert.All(_items.Where(i => i.Id % 2 == 1), i => Assert.False(i.IsSelected));
        Assert.True(_selection.HeaderState);
    }

    [Fact]
    public void Items_that_are_filtered_out_leave_the_selection()
    {
        _selection.SelectAll();

        _selection.SetItems(_items.Take(3).ToList());

        Assert.Equal([0, 1, 2], Selected);
        Assert.False(_items[5].IsSelected);
        Assert.True(_selection.HeaderState);
    }

    [Fact]
    public void Right_click_keeps_a_selection_that_contains_the_item()
    {
        _selection.Toggle(_items[1]);
        _selection.Toggle(_items[2]);

        _selection.EnsureSelected(_items[2]);
        Assert.Equal([1, 2], Selected);

        _selection.EnsureSelected(_items[6]);
        Assert.Equal([6], Selected);
    }

    [Fact]
    public void Changed_and_header_state_are_raised_even_when_the_count_is_unchanged()
    {
        var changed = 0;
        var header = 0;
        _selection.Changed += (_, _) => changed++;
        _selection.PropertyChanged += (_, e) => header += e.PropertyName == nameof(_selection.HeaderState) ? 1 : 0;

        _selection.Clear();

        Assert.Equal(1, changed);
        Assert.Equal(1, header);
    }

    [Fact]
    public void Commands_drive_the_model()
    {
        _selection.ToggleCommand.Execute(_items[4]);
        Assert.Equal([4], Selected);
        _selection.SelectAllCommand.Execute(null);
        Assert.Equal(10, _selection.Count);
        _selection.ClearCommand.Execute(null);
        Assert.Equal(0, _selection.Count);
    }

    [Fact]
    public void Selecting_all_of_ten_thousand_items_is_fast()
    {
        var many = Enumerable.Range(0, 10_000).Select(i => new Item(i)).ToList();
        var selection = new SelectionModel<Item>();
        selection.SetItems(many);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        selection.SelectAll();
        selection.Click(many[9_999], false, false);
        selection.Click(many[0], false, true);

        Assert.Equal(10_000, selection.Count);
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(watch.ElapsedMilliseconds < 500, $"{watch.ElapsedMilliseconds} ms");
    }

    private sealed class Item(int id) : ISelectable
    {
        public int Id { get; } = id;

        public bool IsSelected { get; set; }
    }
}
