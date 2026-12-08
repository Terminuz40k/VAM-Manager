using VarManager.Textures.Imaging;

namespace VarManager.Textures.Review;

/// <summary>
/// A review sheet: a title and a grid of labelled tiles on a dark background, rendered to one RGB
/// image (docs/phase2/SPEC.md section 11). Tiles are fitted to the cell by a whole factor
/// (<see cref="SheetImages.Fit"/>), so the layout is plain and deterministic.
/// </summary>
public sealed class ReviewSheet
{
    private const int Padding = 8;
    private const int LabelHeight = 22;
    private const int TitleHeight = 34;
    private const double LabelSize = 13;
    private const double TitleSize = 17;
    private const float Background = 0.12f;
    private const float CellBackground = 0.18f;
    private const float TextGrey = 0.92f;

    private readonly List<(string Label, PlanarImage? Tile)> _tiles = [];

    public ReviewSheet(string title, int columns, int cellSize = 512)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columns);
        ArgumentOutOfRangeException.ThrowIfLessThan(cellSize, 16);
        Title = title;
        Columns = columns;
        CellSize = cellSize;
    }

    public string Title { get; }

    public int Columns { get; }

    /// <summary>The largest width and height a tile is shown at.</summary>
    public int CellSize { get; }

    public int Count => _tiles.Count;

    /// <summary>The most pixels a sheet may have (about 1.2 GB as float planes); larger layouts are refused.</summary>
    public const long MaxPixels = 100_000_000;

    /// <summary>
    /// Adds a tile (any channel count; shown as RGB) with a label above it. The tile is fitted to the
    /// cell right away, so a sheet of 4096 px tiles doesn't hold every full-size render until Render.
    /// </summary>
    public ReviewSheet Add(string label, PlanarImage tile)
    {
        CheckSize(_tiles.Count + 1);
        _tiles.Add((label, SheetImages.ToRgb(SheetImages.Fit(tile, CellSize, CellSize))));
        return this;
    }

    /// <summary>Leaves a cell empty, to keep rows aligned.</summary>
    public ReviewSheet AddEmpty(string label = "")
    {
        CheckSize(_tiles.Count + 1);
        _tiles.Add((label, null));
        return this;
    }

    private (long Width, long Height) SizeFor(int count)
    {
        var rows = Math.Max(1, (count + Columns - 1) / Columns);
        return (Padding + (long)Columns * (CellSize + Padding), TitleHeight + (long)rows * (LabelHeight + CellSize + Padding) + Padding);
    }

    private void CheckSize(int count)
    {
        var (width, height) = SizeFor(count);
        if (width * height > MaxPixels)
            throw new ArgumentException($"The sheet would be {width} x {height} pixels, over the limit of {MaxPixels / 1_000_000} million; use a smaller cell or fewer regions.");
    }

    /// <summary>Renders the sheet: a 3-plane sRGB image.</summary>
    public PlanarImage Render()
    {
        CheckSize(_tiles.Count);
        var (longWidth, longHeight) = SizeFor(_tiles.Count);
        int width = (int)longWidth, height = (int)longHeight;
        var sheet = new PlanarImage(width, height, 3);
        for (var c = 0; c < 3; c++)
            Array.Fill(sheet[c], Background);
        DrawText(sheet, Title, Padding, 8, TitleSize, width - 2 * Padding);

        for (var n = 0; n < _tiles.Count; n++)
        {
            var (label, tile) = _tiles[n];
            var x = Padding + n % Columns * (CellSize + Padding);
            var y = TitleHeight + n / Columns * (LabelHeight + CellSize + Padding);
            DrawText(sheet, label, x, y + 3, LabelSize, CellSize);
            var cellTop = y + LabelHeight;
            Fill(sheet, x, cellTop, CellSize, CellSize, CellBackground);
            if (tile is null)
                continue;
            var fitted = tile; // fitted in Add
            Paste(sheet, fitted, x + (CellSize - fitted.Width) / 2, cellTop + (CellSize - fitted.Height) / 2);
        }
        return sheet;
    }

    private static void Fill(PlanarImage sheet, int x, int y, int w, int h, float value)
    {
        for (var c = 0; c < 3; c++)
        {
            for (var row = y; row < y + h; row++)
                Array.Fill(sheet[c], value, row * sheet.Width + x, w);
        }
    }

    private static void Paste(PlanarImage sheet, PlanarImage tile, int x, int y)
    {
        for (var c = 0; c < 3; c++)
        {
            for (var row = 0; row < tile.Height; row++)
                Array.Copy(tile[c], row * tile.Width, sheet[c], (y + row) * sheet.Width + x, tile.Width);
        }
    }

    /// <summary>Draws text with its top left at (x, y), cut off at <paramref name="maxWidth"/>.</summary>
    private static void DrawText(PlanarImage sheet, string text, int x, int y, double size, int maxWidth)
    {
        var glyphs = TextRaster.Render(text, size);
        var w = Math.Min(glyphs.Width, Math.Min(maxWidth, sheet.Width - x));
        var h = Math.Min(glyphs.Height, sheet.Height - y);
        for (var row = 0; row < h; row++)
        {
            for (var col = 0; col < w; col++)
            {
                var a = glyphs.Coverage[row * glyphs.Width + col];
                if (a <= 0f)
                    continue;
                var i = (y + row) * sheet.Width + x + col;
                for (var c = 0; c < 3; c++)
                    sheet[c][i] = sheet[c][i] * (1f - a) + TextGrey * a;
            }
        }
    }
}
