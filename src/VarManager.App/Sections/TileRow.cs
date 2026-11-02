namespace VarManager.App.Sections;

/// <summary>One row of tiles in the grid: the virtualizing panel virtualizes whole rows.</summary>
public sealed class TileRow
{
    public TileRow(IReadOnlyList<PackageRowViewModel> items)
    {
        Items = items;
    }

    public IReadOnlyList<PackageRowViewModel> Items { get; }

    public static IReadOnlyList<TileRow> Chunk(IReadOnlyList<PackageRowViewModel> rows, int columns) =>
        rows.Chunk(Math.Max(1, columns)).Select(items => new TileRow(items)).ToList();
}
