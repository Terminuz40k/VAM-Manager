using VarManager.Textures.Imaging;
using VarManager.Textures.Review;
using VarManager.Textures.Uv;

namespace VarManager.Textures.Converter;

/// <summary>
/// The review sheet of one conversion (docs/phase2/SPEC.md 15.10): every tile with its gutter
/// darkened, then close-ups at full resolution of each graft border (neck and jaw, shoulders,
/// thighs; new seams the route creates), the face, the crown (the G3 and G8 routes read it from
/// the body map at about 7× magnification, so a bald look shows it most) and both hands with nails.
/// Tiles are added one at a time and shrunk right away, so the sheet holds no full-size tile.
/// </summary>
public sealed class ConversionSheet
{
    private readonly ReviewSheet _sheet;
    private readonly List<(string Label, PlanarImage Image)> _closeUps = [];

    public ConversionSheet(string title, int cellSize = 768, int columns = 4)
    {
        _sheet = new ReviewSheet(title, columns, cellSize);
        CellSize = cellSize;
    }

    public int CellSize { get; }

    /// <summary>
    /// Adds a tile and its close-ups. <paramref name="maps"/> (the tile's UV maps) places the face,
    /// crown and hand close-ups; without it only the graft borders are shown. <paramref name="display"/>
    /// shows another image of the tile in the same places (a relit normal map), the diffuse when null.
    /// </summary>
    public void Add(ConvertedTile tile, UvTileMaps? maps, PlanarImage? display = null)
    {
        if (display is not null && !display.SameSize(tile.Image))
            throw new ArgumentException("The display image must be the tile's size.", nameof(display));
        if (display is not null)
            tile = tile with { Image = display };
        var n = tile.Image.Width;
        _sheet.Add($"{tile.Tile.Name} tile (gutter darkened)", SkinConverter.ShadeGutter(tile.Image, tile.Map));
        var size = Math.Clamp(n * 3 / 16, 64, n);

        for (var g = 0; g < tile.Grafts.Count; g++)
        {
            if (BorderPoint(tile, g) is { } at)
                _closeUps.Add(($"{tile.Tile.Name}: border of graft {tile.Grafts[g]}", Crop(tile, at.X, at.Y, size)));
        }
        if (maps is null || maps.Resolution != n)
            return;
        var tileName = tile.Tile.Name.ToLowerInvariant();
        if (tileName == "face")
            AddSurface(tile, maps, "Face", "face", 1, size);
        else if (tileName == "torso")
            AddSurface(tile, maps, "Head", "crown (check for a bald look)", 1, size);
        else if (tileName == "limbs")
        {
            AddSurface(tile, maps, "Hands", "hand", 2, size);
            AddSurface(tile, maps, "Fingernails", "nails", 0, size);
        }
    }

    /// <summary>The sheet: tiles first, then the close-ups.</summary>
    public PlanarImage Render()
    {
        foreach (var (label, image) in _closeUps)
            _sheet.Add(label, image);
        _closeUps.Clear();
        return _sheet.Render();
    }

    private void AddSurface(ConvertedTile tile, UvTileMaps maps, string surface, string label, int islands, int size)
    {
        var s = Array.FindIndex(maps.SurfaceNames, name => string.Equals(name, surface, StringComparison.OrdinalIgnoreCase));
        if (s < 0)
            return;
        // Bounding box per island of the surface; the largest islands first (ties by island id).
        var boxes = new Dictionary<int, (int X0, int Y0, int X1, int Y1, int Count)>();
        var n = maps.Resolution;
        for (var i = 0; i < maps.TexelCount; i++)
        {
            if (maps.Surface[i] != s)
                continue;
            int x = i % n, y = i / n, island = maps.Island[i];
            boxes[island] = boxes.TryGetValue(island, out var b)
                ? (Math.Min(b.X0, x), Math.Min(b.Y0, y), Math.Max(b.X1, x), Math.Max(b.Y1, y), b.Count + 1)
                : (x, y, x, y, 1);
        }
        // islands 0: one close-up of all the surface's islands together (the nails).
        var groups = islands == 0
            ? [boxes.Keys.ToList()]
            : boxes.OrderByDescending(kv => kv.Value.Count).ThenBy(kv => kv.Key).Take(islands).Select(kv => new List<int> { kv.Key }).ToList();
        var k = 0;
        foreach (var group in groups)
        {
            if (group.Count == 0)
                continue;
            var set = group.ToHashSet();
            int x0 = group.Min(g => boxes[g].X0), y0 = group.Min(g => boxes[g].Y0), x1 = group.Max(g => boxes[g].X1), y1 = group.Max(g => boxes[g].Y1);
            // Centre on the surface texel nearest the middle of the box, so a ring-shaped island
            // (the crown around the face hole) never gives a close-up of empty gutter.
            double cx = (x0 + x1) / 2.0, cy = (y0 + y1) / 2.0;
            var best = -1;
            var bestD = double.MaxValue;
            for (var i = 0; i < maps.TexelCount; i++)
            {
                if (maps.Surface[i] != s || !set.Contains(maps.Island[i]))
                    continue;
                var d = Math.Pow(i % n - cx, 2) + Math.Pow(i / n - cy, 2);
                if (d < bestD)
                {
                    bestD = d;
                    best = i;
                }
            }
            var name = groups.Count > 1 ? $"{label} {++k}" : label;
            _closeUps.Add(($"{tile.Tile.Name}: {name}", Crop(tile, best % n, best / n, size)));
        }
    }

    /// <summary>
    /// A texel on graft <paramref name="g"/>'s border in this tile (next to a mapped texel of the
    /// figure or another graft): the border texel nearest the middle of the border's bounding box.
    /// </summary>
    private static (int X, int Y)? BorderPoint(ConvertedTile tile, int g)
    {
        var n = tile.Image.Width;
        var border = new List<int>();
        for (var i = 0; i < tile.Graft.Length; i++)
        {
            if (tile.Graft[i] != g || tile.Map[i] < 0)
                continue;
            int x = i % n, y = i / n;
            if (Differs(x - 1, y) || Differs(x + 1, y) || Differs(x, y - 1) || Differs(x, y + 1))
                border.Add(i);

            bool Differs(int nx, int ny)
            {
                if ((uint)nx >= (uint)n || (uint)ny >= (uint)n)
                    return false;
                var j = ny * n + nx;
                return tile.Map[j] >= 0 && tile.Graft[j] != g;
            }
        }
        if (border.Count == 0)
            return null;
        int x0 = int.MaxValue, y0 = int.MaxValue, x1 = int.MinValue, y1 = int.MinValue;
        foreach (var i in border)
        {
            x0 = Math.Min(x0, i % n);
            x1 = Math.Max(x1, i % n);
            y0 = Math.Min(y0, i / n);
            y1 = Math.Max(y1, i / n);
        }
        double cx = (x0 + x1) / 2.0, cy = (y0 + y1) / 2.0;
        var best = border.OrderBy(i => Math.Pow(i % n - cx, 2) + Math.Pow(i / n - cy, 2)).ThenBy(i => i).First();
        return (best % n, best / n);
    }

    private static PlanarImage Crop(ConvertedTile tile, int cx, int cy, int size)
    {
        var n = tile.Image.Width;
        var x = Math.Clamp(cx - size / 2, 0, n - size);
        var y = Math.Clamp(cy - size / 2, 0, n - size);
        var crop = SheetImages.Crop(tile.Image, x, y, size, size);
        var map = new sbyte[size * size];
        for (var row = 0; row < size; row++)
            Array.Copy(tile.Map, (y + row) * n + x, map, row * size, size);
        return SkinConverter.ShadeGutter(crop, map);
    }
}
