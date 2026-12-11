using System.Text.RegularExpressions;
using VarManager.Textures.Converter;
using VarManager.Textures.Daz;

namespace VarManager.Textures.Tests.Converter;

/// <summary>T11-1: the route registry and the tile tables (SPEC 15.2 and 15.5).</summary>
public class RouteRegistryTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Every_route_has_a_tile_table_and_reports_available_or_the_missing_product()
    {
        Touch("data/DAZ 3D/Genesis 2/Female/Genesis2Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Victoria 4/Victoria 4.dsf");

        var routes = RouteRegistry.Routes(DazLibraryScanner.Scan(_temp.Path));

        Assert.Equal(["g2f", "v4", "g3", "g81", "g9"], routes.Select(r => r.Id));
        Assert.Equal("Victoria 4: available", routes.Single(r => r.Id == "v4").Describe());
        Assert.Equal("Genesis 3 and Genesis 8: missing Genesis 3 UVs for Genesis 2 Female(s) (Cayman, DAZ 34371)",
            routes.Single(r => r.Id == "g3").Describe());
        Assert.Contains("Genesis 8.1 Female Starter Essentials (free)", routes.Single(r => r.Id == "g81").Describe());
        Assert.All(routes, r => Assert.Equal(r.Id, r.Tiles.RouteId));
    }

    [Fact]
    public void Tile_tables_answer_which_map_a_surface_reads_from()
    {
        var g3 = RouteRegistry.TilesFor("g3")!;
        Assert.Equal("head", g3.MapForFigureGroup("ears"));
        Assert.Equal("arms", g3.MapForGraftGroup("Arms"));
        Assert.Equal("legs", g3.MapForUdim(1003));
        Assert.Null(g3.MapForFigureGroup("Eyelashes"));

        var g81 = RouteRegistry.TilesFor("g81")!;
        Assert.Equal("head", g81.MapForUdim(1002));
        Assert.Null(g81.MapForUdim(1006));
        Assert.Equal([1006, 1007], g81.IgnoredUdim);

        var g9 = RouteRegistry.TilesFor("g9")!;
        Assert.Null(g9.MapForGraftGroup("Mouth Cavity"));
        Assert.Equal(["Mouth Cavity"], g9.IgnoredGraftGroups);
    }

    [Fact]
    public void Tables_that_send_a_surface_to_two_maps_are_refused()
    {
        const string json = """
            { "schemaVersion": 1, "routes": [ { "id": "x", "maps": [
              { "map": "a", "figureGroups": [ "Face" ] }, { "map": "b", "figureGroups": [ "face" ] } ] } ] }
            """;
        Assert.Contains("Face", Assert.Throws<InvalidDataException>(() => RouteRegistry.ParseTileTables(json)).Message);
        Assert.Throws<InvalidDataException>(() => RouteRegistry.ParseTileTables("""{ "schemaVersion": 2, "routes": [] }"""));
    }

    [Theory]
    [InlineData("""{ "id": "x", "maps": [ { "map": "a" } ] }, { "id": "X", "maps": [ { "map": "a" } ] }""", "listed twice")]
    [InlineData("""{ "id": "x", "maps": [ { "map": "a" }, { "map": "A" } ] }""", "map a is listed twice")]
    [InlineData("""{ "id": "x", "maps": [ { "map": "body" } ], "udim": [ { "tile": 1001, "map": "bdy" } ] }""", "tile 1001 names map bdy")]
    [InlineData("""{ "id": "x", "udim": [ { "tile": 1001, "map": "a" } ], "ignoredUdim": [ 1001 ] }""", "tile 1001 is both")]
    [InlineData("""{ "id": "x", "maps": [ { "map": "a", "graftGroups": [ "Mouth" ] } ], "ignoredGraftGroups": [ "mouth" ] }""", "mouth is both")]
    [InlineData("""{ "id": "x", "maps": [ { "map": "a", "FigureGroups": [ "Face" ] } ] }""", "unknown property \"FigureGroups\"")]
    [InlineData("""{ "id": "x", "udim": [ { "tile": "1001", "map": "a" } ] }""", "route x")]
    [InlineData("""{ "id": "x", "maps": [ { "map": "a", "figureGroups": [ null ] } ] }""", "route x")]
    [InlineData("""{ "maps": [] }""", "\"id\" is missing")]
    public void A_bad_table_is_refused_with_a_clear_message(string routes, string expected)
    {
        var json = """{ "schemaVersion": 1, "routes": [ """ + routes + " ] }";
        var ex = Assert.Throws<InvalidDataException>(() => RouteRegistry.ParseTileTables(json));
        Assert.Contains(expected, ex.Message);
    }

    [Fact]
    public void Map_names_include_udim_only_maps()
    {
        Assert.Equal(["face", "torso", "limbs"], RouteRegistry.TilesFor("v4")!.MapNames);
        Assert.NotEmpty(RouteRegistry.TilesFor("g81")!.MapNames);
    }

    // SPEC 15.5 is the source of truth: these tests read its tables and compare them with the data file.

    [Fact]
    public void G3_table_matches_SPEC_15_5() => AssertMatchesSpecTable("**G3 kit on G2F**", "g3");

    [Fact]
    public void G9_table_matches_SPEC_15_5() => AssertMatchesSpecTable("**G9 kit on G8**", "g9");

    [Fact]
    public void V4_and_G2F_tables_match_the_VaM_tile_table_of_SPEC_4_1()
    {
        var rows = SpecTableAfter("VaM tile membership per G2F material group")
            .Where(r => r[0] != "genitals")
            .ToDictionary(r => r[0], r => Groups(r[1]));
        foreach (var id in new[] { "v4", "g2f" })
        {
            var table = RouteRegistry.TilesFor(id)!;
            Assert.Equal(rows.Keys.Order(), table.Maps.Select(m => m.Map).Order());
            foreach (var map in table.Maps)
            {
                Assert.Equal(rows[map.Map].Order(), map.FigureGroups.Order());
                Assert.Empty(map.GraftGroups);
            }
        }
    }

    [Fact]
    public void UDIM_tables_match_SPEC_15_5()
    {
        // "1002 torso" in the spec's G8 line is the G3 route's body map: G3 and G8 share one layout.
        var g8 = UdimLine("**G8 base UDIM:**").Select(u => u.Map == "torso" ? u with { Map = "body" } : u);
        Assert.Equal(g8, RouteRegistry.TilesFor("g3")!.Udim);

        var g81Line = UdimLine("**G8.1 base UDIM:**");
        var g81 = RouteRegistry.TilesFor("g81")!;
        Assert.Equal(g81Line.Where(u => u.Tile <= 1005), g81.Udim);
        Assert.Equal(g81Line.Where(u => u.Tile > 1005).Select(u => u.Tile), g81.IgnoredUdim);
        Assert.Contains("ignored", SpecLine("**G8.1 base UDIM:**"));
    }

    [Fact]
    public void Eye_sections_match_SPEC_15_5()
    {
        // T11-11: one row per route and map: its material groups, its graft groups and its UDIM tile.
        var rows = SpecTableAfter("**Eye surfaces**");
        foreach (var table in RouteRegistry.TileTables)
        {
            var eyes = table.Eyes!;
            var mine = rows.Where(r => r[0] == table.RouteId).ToList();
            Assert.True(mine.Count > 0, $"SPEC 15.5 has no eye row for route {table.RouteId}");
            Assert.Equal(mine.Select(r => r[1]).Order(), eyes.Table.MapNames.Order());
            foreach (var row in mine)
            {
                var map = eyes.Table.Maps.SingleOrDefault(m => m.Map == row[1]);
                Assert.Equal(Groups(row[2]), map?.FigureGroups ?? []);
                Assert.Equal(Groups(row[3]), map?.GraftGroups ?? []);
                if (row[4] is "—" or "-")
                    Assert.DoesNotContain(eyes.Table.Udim, u => u.Map == row[1]);
                else
                    Assert.Equal(row[1], eyes.Table.MapForUdim(int.Parse(row[4], System.Globalization.CultureInfo.InvariantCulture)));
                Assert.Equal(row[5] == "yes", eyes.ReadsEyeImage(row[1]));
            }
        }
    }

    private static void AssertMatchesSpecTable(string heading, string routeId)
    {
        var rows = SpecTableAfter(heading);
        var table = RouteRegistry.TilesFor(routeId)!;
        Assert.Equal(rows.Select(r => r[0]), table.Maps.Select(m => m.Map));
        foreach (var (row, map) in rows.Zip(table.Maps))
        {
            Assert.Equal(Groups(row[1]), map.FigureGroups);
            Assert.Equal(Groups(row[2]), map.GraftGroups);
        }
    }

    /// <summary>"Face, Lips, Nostrils" → groups; "—" or "the ..." prose → none.</summary>
    private static List<string> Groups(string cell) =>
        cell is "—" or "-" || cell.StartsWith("the ", StringComparison.Ordinal)
            ? []
            : cell.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).ToList();

    /// <summary>The body rows of the first markdown table after the line containing <paramref name="marker"/>.</summary>
    private static List<string[]> SpecTableAfter(string marker)
    {
        var lines = SpecLines();
        var start = lines.FindIndex(l => l.Contains(marker, StringComparison.Ordinal));
        Assert.True(start >= 0, $"SPEC has no line with {marker}");
        var table = lines.Skip(start + 1).SkipWhile(l => !l.StartsWith('|')).TakeWhile(l => l.StartsWith('|')).ToList();
        return table.Skip(2) // header and separator
            .Select(l => l.Trim().Trim('|').Split('|').Select(c => c.Trim()).ToArray())
            .ToList();
    }

    private static List<UdimTile> UdimLine(string marker) =>
        Regex.Matches(SpecLine(marker), @"\b(1\d{3}) (?:is the )?([a-z]+)")
            .Select(m => new UdimTile(int.Parse(m.Groups[1].Value), m.Groups[2].Value))
            .ToList();

    private static string SpecLine(string marker) => SpecLines().Single(l => l.StartsWith(marker, StringComparison.Ordinal));

    private static List<string> SpecLines()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var spec = Path.Combine(dir.FullName, "docs", "phase2", "SPEC.md");
            if (File.Exists(spec))
                return File.ReadAllLines(spec).ToList();
        }
        throw new FileNotFoundException("docs/phase2/SPEC.md not found above the test folder.");
    }

    private void Touch(string relative)
    {
        var path = _temp.File(relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
    }
}
