using VarManager.Textures.Daz;

namespace VarManager.Textures.Tests.Daz;

/// <summary>T2-2: scans a synthetic DAZ library made of empty .dsf files (no DAZ content).</summary>
public class DazLibraryScannerTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void An_empty_library_names_every_missing_product()
    {
        var scan = DazLibraryScanner.Scan(_temp.Path);

        Assert.All(scan.Routes, r => Assert.False(r.Available));
        Assert.Contains("Genesis 2 Female Starter Essentials (free)", scan.Route("g2f")!.MissingProducts);
        Assert.Contains("Victoria 4 for Genesis 2 Female (DAZ 16559)", scan.Route("v4")!.MissingProducts);
        Assert.Contains("G2F character UVs", scan.Route("v4")!.MissingRoutes);
        Assert.Empty(scan.G2fUvSets);
        Assert.Contains("Genesis 9: missing Genesis 8 Female Starter Essentials (free); Genesis 9 UVs for Genesis 8 and 8.1 Female (Cayman, DAZ 91834); the Genesis 3 and Genesis 8 files", scan.Summary());
    }

    [Fact]
    public void A_DAZ_files_folder_with_a_data_folder_is_scanned_inside_and_outside_it_each_file_once()
    {
        // The app's DAZ files folder: its own folders at the top, plus a whole data folder copied in.
        Touch("Genesis 2/Female/Genesis2Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Victoria 4/Victoria 4.dsf");

        var scan = DazLibraryScanner.Scan([_temp.Path], wholeRoots: [_temp.Path]);

        Assert.Equal(3, scan.DsfCount);
        Assert.True(scan.Route("g2f")!.Available);
        Assert.True(scan.Route("v4")!.Available);
        Assert.Equal(_temp.File("Genesis 2/Female/Genesis2Female.dsf").Replace('/', '\\'), scan.Route("g2f")!.Files[0].FoundAt);
        Assert.Equal(2, scan.G2fUvSets.Count);
    }

    [Fact]
    public void A_library_with_a_data_folder_is_scanned_only_inside_it()
    {
        // A real library's People and Props trees are huge: with a data folder, only data is looked at.
        Touch("People/Genesis 2/Female/Genesis2Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");

        var scan = DazLibraryScanner.Scan(_temp.Path);

        Assert.Equal(1, scan.DsfCount);
        Assert.Null(scan.Route("g2f")!.Files[0].FoundAt);
        Assert.NotNull(scan.Route("g2f")!.Files[1].FoundAt);
    }

    [Fact]
    public void Only_a_folder_named_DAZ_files_with_its_README_is_a_DAZ_files_folder()
    {
        var root = DazDropFolder.Ensure(_temp.Path);
        Assert.True(DazDropFolder.IsDropFolder(root));
        Assert.True(DazDropFolder.IsDropFolder(root + Path.DirectorySeparatorChar));
        Assert.False(DazDropFolder.IsDropFolder(_temp.Path));
        File.Delete(Path.Combine(root, DazDropFolder.ReadmeName));
        Assert.False(DazDropFolder.IsDropFolder(root));
    }

    [Fact]
    public void Files_are_found_below_data_wherever_the_vendor_folder_is()
    {
        Touch("data/DAZ 3D/Genesis 2/Female/Genesis2Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Victoria 4/Victoria 4.dsf");

        var scan = DazLibraryScanner.Scan(_temp.Path);

        Assert.True(scan.Route("g2f")!.Available);
        Assert.True(scan.Route("v4")!.Available);
        Assert.False(scan.Route("g3")!.Available);
        Assert.Equal(_temp.File("data/DAZ 3D/Genesis 2/Female/Genesis2Female.dsf").Replace('/', '\\'),
            scan.Route("g2f")!.Files[0].FoundAt);
        Assert.Contains("Victoria 4: available", scan.Summary());
    }

    [Fact]
    public void Matching_ignores_case_and_wildcards_match_within_one_folder_name()
    {
        Assert.True(DazLibraryScanner.MatchesSuffix("/x/CAYMAN/Genesis 3 UVs/Geograft_Head/GG_HEAD_989.dsf", "Cayman/Genesis 3 UVs/Geograft_Head/gg_*.dsf"));
        Assert.False(DazLibraryScanner.MatchesSuffix("/Cayman/Genesis 3 UVs/Geograft_Head/sub/gg_head.dsf", "Cayman/Genesis 3 UVs/Geograft_Head/gg_*.dsf"));
        Assert.False(DazLibraryScanner.MatchesSuffix("/Female/Genesis2Female.dsf", "Genesis 2/Female/Genesis2Female.dsf"));
        Assert.False(DazLibraryScanner.MatchesSuffix("/My Genesis 2/Female/Genesis2Female.dsf", "Genesis 2/Female/Genesis2Female.dsf"));
        Assert.True(DazLibraryScanner.MatchesSuffix("/a/gg_x_y.dsf", "gg_*_*.dsf"));
        Assert.False(DazLibraryScanner.MatchesSuffix("/a/gg_.dsf", "gg_*_*.dsf"));
    }

    [Fact]
    public void A_route_is_only_available_when_the_route_it_builds_on_is()
    {
        Touch("data/DAZ 3D/Genesis 2/Female/Genesis2Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        Touch("data/DAZ 3D/Genesis 8/Female/Genesis8Female.dsf");
        Touch("data/DAZ 3D/Genesis 8/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        Touch("data/DAZ 3D/Genesis 8/Female 8_1/UV Sets/DAZ 3D/Base/Base 8.1 Female.dsf");

        var g81 = DazLibraryScanner.Scan(_temp.Path).Route("g81")!;

        Assert.All(g81.Files, f => Assert.True(f.Found));
        Assert.Empty(g81.MissingProducts);
        Assert.Equal(["Genesis 3 and Genesis 8"], g81.MissingRoutes);
        Assert.False(g81.Available);
    }

    [Fact]
    public void The_G3_and_G9_kits_make_their_routes_available()
    {
        Touch("data/DAZ 3D/Genesis 2/Female/Genesis2Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/Cayman/Genesis 3 UVs/Genesis 3 Female.dsf");
        foreach (var (folder, file) in new[] { ("Head", "gg_head_1"), ("Shldr_L", "gg_shldr_l_2"), ("Shldr_R", "gg_shldr_r_2"), ("Leg_L", "gg_leg_l_3"), ("Leg_R", "gg_leg_r_3") })
        {
            Touch($"data/Cayman/Genesis 3 UVs/Geograft_{folder}/{file}.dsf");
            Touch($"data/Cayman/Genesis 3 UVs/Geograft_{folder}/UV Sets/Cayman/Base/Genesis 3 Female.dsf");
        }
        Touch("data/DAZ 3D/Genesis 8/Female/Genesis8Female.dsf");
        Touch("data/DAZ 3D/Genesis 8/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        Touch("data/DAZ 3D/Genesis 8/Female/UV Sets/Cayman/Genesis 9 UVs for Genesis 8/Genesis 9.dsf");
        Touch("data/Cayman/Genesis 9 UVs for Genesis 8/Genesis 9 UVs - Geografts/Geograft_G8F_BASE_7.dsf");
        Touch("data/Cayman/Genesis 9 UVs for Genesis 8/Genesis 9 UVs - Geografts/UV Sets/Cayman/Base/default.dsf");
        Touch("data/Cayman/Genesis 9 UVs for Genesis 8/Genesis 9 UVs - Geografts/UV Sets/Cayman/Base/Genesis 9.dsf");

        var scan = DazLibraryScanner.Scan(_temp.Path);

        Assert.True(scan.Route("g3")!.Available);
        Assert.True(scan.Route("g9")!.Available);
        Assert.False(scan.Route("g81")!.Available);
        Assert.Equal(["Genesis 8.1 Female Starter Essentials (free)"], scan.Route("g81")!.MissingProducts);
    }

    [Fact]
    public void G2F_UV_sets_are_listed_by_name_and_morph_folders_are_skipped()
    {
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Victoria 5.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/UV Sets/Some Vendor/Character/Character.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female Genitalia/UV Sets/DAZ 3D/Base/Base Female.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/Morphs/DAZ 3D/Base/Morph.dsf");
        Touch("data/DAZ 3D/Genesis 2/Female/Morphs/Genesis 2/Female/Genesis2Female.dsf");

        var scan = DazLibraryScanner.Scan(_temp.Path);

        Assert.Equal(["DAZ 3D/Base/Base Female", "DAZ 3D/Base/Victoria 5", "Some Vendor/Character/Character"],
            scan.G2fUvSets.Select(u => u.Name));
        Assert.Equal(4, scan.DsfCount);
        Assert.False(scan.Route("g2f")!.Files[0].Found);
    }

    [Fact]
    public void A_folder_without_data_is_scanned_as_it_is()
    {
        Touch("Genesis 2/Female/Genesis2Female.dsf");
        Touch("Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");

        Assert.True(DazLibraryScanner.Scan(_temp.Path).Route("g2f")!.Available);
    }

    [Fact]
    public void The_requirements_file_covers_the_routes_of_SPEC_15_2()
    {
        var routes = DazLibraryScanner.Routes;

        Assert.Equal(["g2f", "v4", "g3", "g81", "g9"], routes.Select(r => r.Id));
        Assert.All(routes, r => Assert.NotEmpty(r.Files));
        Assert.All(routes.SelectMany(r => r.Files), f => Assert.False(string.IsNullOrWhiteSpace(f.Product)));
        // A route may only build on routes listed before it, so one pass resolves availability.
        for (var i = 0; i < routes.Count; i++)
            Assert.All(routes[i].Requires, id => Assert.Contains(id, routes.Take(i).Select(r => r.Id)));
    }

    [Fact]
    public void Unknown_schema_versions_are_refused()
    {
        Assert.Throws<InvalidDataException>(() => DazLibraryScanner.ParseRoutes("""{ "schemaVersion": 2, "routes": [] }"""));
    }

    [Fact]
    public void The_scan_writes_nothing()
    {
        Touch("data/DAZ 3D/Genesis 2/Female/Genesis2Female.dsf");
        var before = Directory.EnumerateFileSystemEntries(_temp.Path, "*", SearchOption.AllDirectories).Order().ToList();

        DazLibraryScanner.Scan(_temp.Path);

        Assert.Equal(before, Directory.EnumerateFileSystemEntries(_temp.Path, "*", SearchOption.AllDirectories).Order());
    }

    [Fact]
    public void The_drop_folder_gets_a_folder_per_required_file_and_a_README()
    {
        var root = DazDropFolder.Ensure(_temp.Path);

        Assert.Equal(_temp.File("DAZ files"), root);
        foreach (var file in DazLibraryScanner.Routes.SelectMany(r => r.Files))
        {
            var folder = Path.GetDirectoryName(file.Path.Replace('/', Path.DirectorySeparatorChar))!;
            Assert.True(Directory.Exists(Path.Combine(root, folder)), folder);
        }
        var readme = File.ReadAllText(Path.Combine(root, "README.txt"));
        Assert.Contains(@"Genesis 2\Female\Genesis2Female.dsf", readme);
        Assert.Contains("Victoria 4 for Genesis 2 Female (DAZ 16559)", readme);
        Assert.Contains(@"in your DAZ library: data\DAZ 3D\Genesis 8\Female 8_1\UV Sets\DAZ 3D\Base\", readme);
    }

    [Fact]
    public void A_library_folder_is_read_for_display_and_never_used_to_match()
    {
        var routes = DazLibraryScanner.ParseRoutes("""
            { "schemaVersion": 1, "routes": [ { "id": "r", "name": "R", "files": [
              { "path": "Female 8_1/x.dsf", "product": "P", "library": "data\\Vendor\\Genesis 8\\Female 8_1\\" },
              { "path": "Genesis 2/y.dsf", "product": "P" } ] } ] }
            """);
        Assert.Equal(@"data\Vendor\Genesis 8\Female 8_1\", routes[0].Files[0].Library);
        Assert.Null(routes[0].Files[1].Library);

        // Found by its path suffix in another layout than the library folder names.
        Touch("data/Elsewhere/Female 8_1/x.dsf");
        var scan = DazLibraryScanner.Scan(_temp.Path, routes);
        Assert.NotNull(scan.Route("r")!.Files[0].FoundAt);

        Assert.Equal(@"data\DAZ 3D\Genesis 8\Female 8_1\UV Sets\DAZ 3D\Base\",
            DazLibraryScanner.Routes.Single(r => r.Id == "g81").Files.Single(f => f.Path.EndsWith("Base 8.1 Female.dsf", StringComparison.Ordinal)).Library);
    }

    [Fact]
    public void Ensuring_the_drop_folder_again_leaves_the_users_files_alone()
    {
        var root = DazDropFolder.Ensure(_temp.Path);
        var mine = Path.Combine(root, "Genesis 2", "Female", "Genesis2Female.dsf");
        File.WriteAllText(mine, "mine");
        var readme = Path.Combine(root, "README.txt");
        var written = File.GetLastWriteTimeUtc(readme);

        DazDropFolder.Ensure(_temp.Path);

        Assert.Equal("mine", File.ReadAllText(mine));
        Assert.Equal(written, File.GetLastWriteTimeUtc(readme));
    }

    [Fact]
    public void Dropped_files_are_found_and_win_over_the_library()
    {
        var drop = DazDropFolder.Ensure(_temp.Path);
        Touch("DAZ files/Genesis 2/Female/Genesis2Female.dsf");
        Touch("Library/data/DAZ 3D/Genesis 2/Female/Genesis2Female.dsf");
        Touch("Library/data/DAZ 3D/Genesis 2/Female/UV Sets/DAZ 3D/Base/Base Female.dsf");

        var scan = DazLibraryScanner.Scan([drop, _temp.File("Library"), _temp.File("gone")]);

        var g2f = scan.Route("g2f")!;
        Assert.True(g2f.Available);
        Assert.StartsWith(drop, g2f.Files[0].FoundAt);
        Assert.StartsWith(_temp.File("Library"), g2f.Files[1].FoundAt);
    }

    /// <summary>The real samples/ folder (not a DAZ library layout, but the same file names). Skips without samples.</summary>
    [SamplesFact]
    public void Samples_have_the_G2F_figure_and_its_base_UV_set()
    {
        var root = Samples.Root!;

        var scan = DazLibraryScanner.Scan(root);

        Assert.True(scan.Route("g2f")!.Available, scan.Summary());
        Assert.Contains(scan.G2fUvSets, u => u.Name == "DAZ 3D/Base/Base Female");
    }

    private void Touch(string relative)
    {
        var path = _temp.File(relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, []);
    }
}
