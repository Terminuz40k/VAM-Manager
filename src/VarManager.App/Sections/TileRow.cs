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

/// <summary>One row of Inbox tiles (D14-4).</summary>
public sealed class InboxTileRow
{
    public InboxTileRow(IReadOnlyList<InboxRowViewModel> items)
    {
        Items = items;
    }

    public IReadOnlyList<InboxRowViewModel> Items { get; }

    public static IReadOnlyList<InboxTileRow> Chunk(IReadOnlyList<InboxRowViewModel> rows, int columns) =>
        rows.Chunk(Math.Max(1, columns)).Select(items => new InboxTileRow(items)).ToList();
}
