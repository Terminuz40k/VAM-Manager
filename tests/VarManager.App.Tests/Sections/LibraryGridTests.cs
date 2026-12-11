using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

[Collection(TimingCollection.Name)]
public class LibraryGridTests
{
    private readonly ListViewState _state = new();

    private LibrarySectionViewModel Create(int packages = 10)
    {
        var vm = new LibrarySectionViewModel(_state, () => @"C:\A");
        vm.Load(new PackageIndex(Enumerable.Range(1, packages).Select(i => new IndexRecord
        {
            Path = $@"C:\A\C.P{i:D3}.1.var",
            Location = PackageLocation.AddonPackages,
            FullName = $"C.P{i:D3}.1",
            Creator = "C",
            Package = $"P{i:D3}",
            Version = 1,
            Size = i,
        })));
        return vm;
    }

    [Fact]
    public void Grid_is_the_default_and_the_mode_is_remembered()
    {
        var vm = Create();
        Assert.True(vm.IsGridMode);
        Assert.False(vm.IsListMode);

        vm.IsListMode = true;

        Assert.False(vm.IsGridMode);
        Assert.Equal(LibrarySectionViewModel.ListMode, _state.ViewMode);
        Assert.True(Create().IsListMode);
    }

    [Fact]
    public void Tile_size_is_clamped_and_remembered()
    {
        var vm = Create();
        Assert.Equal(LibrarySectionViewModel.DefaultTileSize, vm.TileSize);

        vm.TileSize = 10;
        Assert.Equal(LibrarySectionViewModel.MinTileSize, vm.TileSize);
        vm.TileSize = 999;
        Assert.Equal(LibrarySectionViewModel.MaxTileSize, vm.TileSize);
        vm.TileSize = 200.4;

        Assert.Equal(200, _state.TileSize);
        Assert.Equal(250, vm.TileImageHeight);
        Assert.Equal(200, Create().TileSize);
    }

    [Theory]
    [InlineData(0, 120, 1)]
    [InlineData(500, 120, 3)]   // 3 × 132 = 396; a 4th needs 528 - 12 = 516
    [InlineData(516, 120, 4)]
    [InlineData(1000, 320, 3)]
    public void Columns_follow_the_width_and_the_tile_size(double width, double tileSize, int columns)
    {
        var vm = Create();
        vm.TileSize = tileSize;

        vm.GridWidth = width;

        Assert.Equal(columns, vm.GridColumns);
    }

    [Fact]
    public void Tile_rows_hold_the_visible_rows_in_order()
    {
        var vm = Create(10);
        vm.TileSize = 120;
        vm.GridWidth = 516; // 4 columns

        Assert.Equal([4, 4, 2], vm.TileRows.Select(r => r.Items.Count));
        Assert.Equal(vm.Rows, vm.TileRows.SelectMany(r => r.Items));

        vm.SetFilter(r => r.Size % 2 == 0);
        Assert.Equal([4, 1], vm.TileRows.Select(r => r.Items.Count));

        vm.SortBy(LibrarySectionViewModel.SizeColumn);
        vm.SortBy(LibrarySectionViewModel.SizeColumn);
        Assert.Equal(10, vm.TileRows[0].Items[0].Size);
    }

    [Fact]
    public void Larger_tiles_mean_fewer_columns()
    {
        var vm = Create(10);
        vm.GridWidth = 900;
        var before = vm.GridColumns;

        vm.TileSize = LibrarySectionViewModel.MaxTileSize;

        Assert.True(vm.GridColumns < before);
        Assert.Equal(vm.GridColumns, vm.TileRows[0].Items.Count);
    }

    [Fact]
    public void Selection_is_kept_when_switching_between_grid_and_list()
    {
        var vm = Create(10);
        vm.GridWidth = 600;
        vm.Selection.Click(vm.TileRows[0].Items[1], false, false);
        vm.Selection.Toggle(vm.TileRows[1].Items[0]);
        var selected = vm.Selection.SelectedItems.ToList();

        vm.IsListMode = true;
        Assert.Equal(selected, vm.Selection.SelectedItems);
        Assert.All(selected, r => Assert.True(r.IsSelected));

        vm.IsGridMode = true;
        Assert.Equal(selected, vm.Selection.SelectedItems);
    }

    [Fact]
    public void All_checkboxes_show_once_two_or_more_are_selected()
    {
        var vm = Create();
        var changed = 0;
        vm.PropertyChanged += (_, e) => changed += e.PropertyName == nameof(vm.ShowAllCheckboxes) ? 1 : 0;

        vm.Selection.Toggle(vm.Rows[0]);
        Assert.False(vm.ShowAllCheckboxes);
        vm.Selection.Toggle(vm.Rows[1]);
        Assert.True(vm.ShowAllCheckboxes);
        Assert.True(changed > 0);
    }

    [Fact]
    public void Ten_thousand_rows_chunk_quickly()
    {
        var vm = Create(10_000);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        foreach (var width in new[] { 600.0, 900, 1400, 2000 })
            vm.GridWidth = width;
        vm.TileSize = LibrarySectionViewModel.MinTileSize;

        Assert.Equal(10_000, vm.TileRows.Sum(r => r.Items.Count));
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(watch.ElapsedMilliseconds < 500, $"{watch.ElapsedMilliseconds} ms");
    }
}
