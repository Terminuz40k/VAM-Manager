using System.Windows.Media;
using VarManager.App.TextureStudio;
using VarManager.Textures.Daz;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-1a: each Texture Studio tab lists the DAZ files it needs, found or missing, with where a missing
/// one comes from and where to put it, and can open the DAZ files folder and check again.
/// </summary>
public sealed class DazFilesPanelTests : IDisposable
{
    private readonly StudioFixture _fixture = new();

    private TextureStudioSectionViewModel Studio => _fixture.Studio;

    public void Dispose() => _fixture.Dispose();

    private string DropRoot => DazDropFolder.PathIn(_fixture.Data);

    [Fact]
    public void A_tab_with_every_file_found_shows_one_line_that_unfolds_to_the_list()
    {
        Studio.SelectedTab = Studio.Cleanup;
        var panel = Studio.Cleanup.DazFiles;

        Assert.False(panel.IsChecking);
        Assert.True(panel.AllFound);
        Assert.False(panel.HasMissing);
        Assert.Equal("All DAZ files found", panel.Heading);
        Assert.False(panel.ShowsList);
        Assert.Equal(["Genesis2Female.dsf", "Base Female.dsf"], panel.Rows.Select(r => r.Name));

        panel.ToggleCommand.Execute(null);

        Assert.True(panel.ShowsList);
        Assert.Equal("Hide files", panel.ToggleText);
        var figure = panel.Rows[0];
        Assert.True(figure.Found);
        Assert.Equal("your DAZ library", figure.FoundIn);
        Assert.Equal(Path.Combine("data", "DAZ 3D", "Genesis 2", "Female", "Genesis2Female.dsf"), figure.FoundShort);
        Assert.Equal(Path.Combine(_fixture.DazRoot, "data", "DAZ 3D", "Genesis 2", "Female", "Genesis2Female.dsf"), figure.FoundAt);
        Assert.StartsWith("Found in your DAZ library: data", figure.FoundText, StringComparison.Ordinal);
    }

    [Fact]
    public void A_missing_file_names_its_product_its_library_folder_and_the_folder_to_put_it_in()
    {
        Studio.SetDazScan(DazLibraryScanner.Scan(Directory.CreateDirectory(_fixture.Combine("EmptyDaz")).FullName));
        Studio.SelectedTab = Studio.BodySwap;
        var panel = Studio.BodySwap.DazFiles;

        Assert.True(panel.HasMissing);
        Assert.True(panel.ShowsList);
        Assert.Equal("2 of 2 DAZ files are missing", panel.Heading);
        var figure = panel.Rows[0];
        Assert.True(figure.IsMissing);
        Assert.Equal("Genesis2Female.dsf", figure.Title);
        Assert.Equal("Genesis 2 Female Starter Essentials (free)", figure.Product);
        Assert.Equal(@"data\DAZ 3D\Genesis 2\Female\", figure.LibraryFolder);
        Assert.Equal(Path.Combine(DropRoot, "Genesis 2", "Female"), figure.DropFolder);
        Assert.Equal(Path.Combine(DropRoot, "Genesis 2", "Female", "UV Sets", "DAZ 3D", "Base"), panel.Rows[1].DropFolder);
        Assert.Null(figure.FoundIn);
        // The job's problem points at the list rather than repeating where to drop the files.
        Assert.Contains(StudioDaz.SeeList, Studio.BodySwap.RouteText);
    }

    [Fact]
    public void Convert_lists_the_chosen_route_with_the_routes_it_builds_on()
    {
        Studio.SelectedTab = Studio.Convert;
        Studio.Convert.SelectRoute("v4");
        var panel = Studio.Convert.DazFiles;

        Assert.Equal(["Genesis2Female.dsf", "Base Female.dsf", "Victoria 4.dsf"], panel.Rows.Select(r => r.Name));
        Assert.True(panel.AllFound);

        // Genesis 9 builds on Genesis 3, which builds on the G2F files: all three, G2F first, each file once.
        Studio.Convert.SelectRoute("g9");
        var g9 = DazLibraryScanner.Routes.Single(r => r.Id == "g9").Files.Count;
        var g3 = DazLibraryScanner.Routes.Single(r => r.Id == "g3").Files.Count;
        Assert.Equal(2 + g3 + g9, panel.Rows.Count);
        Assert.Equal("Genesis2Female.dsf", panel.Rows[0].Name);
        Assert.True(panel.Rows[0].Found);
        Assert.True(panel.HasMissing);
        Assert.Equal($"{g3 + g9} of {panel.Rows.Count} DAZ files are missing", panel.Heading);
        Assert.Equal(panel.Rows.Count, panel.Rows.Select(r => r.DropFolder + "|" + r.Name).Distinct().Count());
    }

    [Fact]
    public void A_star_pattern_reads_as_one_row_with_a_readable_name()
    {
        Studio.SelectedTab = Studio.Convert;
        Studio.Convert.SelectRoute("g3");

        var head = Studio.Convert.DazFiles.Rows.Single(r => r.DropFolder!.EndsWith("Geograft_Head", StringComparison.OrdinalIgnoreCase) && r.Hint is not null);
        Assert.Equal("gg_….dsf", head.Name);
        Assert.Equal("any file whose name starts with gg_", head.Hint);
        Assert.Equal(@"data\Cayman\Genesis 3 UVs\Geograft_Head\", head.LibraryFolder);
        Assert.Equal(Path.Combine(DropRoot, "Cayman", "Genesis 3 UVs", "Geograft_Head"), head.DropFolder);
    }

    [Fact]
    public void A_library_folder_from_the_requirements_file_wins_over_the_derived_one()
    {
        Studio.SelectedTab = Studio.Convert;
        Studio.Convert.SelectRoute("g81");

        var uvSet = Studio.Convert.DazFiles.Rows.Single(r => r.Name == "Base 8.1 Female.dsf");
        Assert.Equal(@"data\DAZ 3D\Genesis 8\Female 8_1\UV Sets\DAZ 3D\Base\", uvSet.LibraryFolder);
        // The folder to put it in still follows the path pattern, which is what the scan matches.
        Assert.Equal(Path.Combine(DropRoot, "Female 8_1", "UV Sets", "DAZ 3D", "Base"), uvSet.DropFolder);
    }

    [Theory]
    [InlineData("Genesis 2/Female/Genesis2Female.dsf", @"data\DAZ 3D\Genesis 2\Female\")]
    [InlineData("Cayman/Genesis 9 UVs for Genesis 8/Genesis 9 UVs - Geografts/Geograft_G8F_BASE_*.dsf", @"data\Cayman\Genesis 9 UVs for Genesis 8\Genesis 9 UVs - Geografts\")]
    [InlineData("Female 8_1/UV Sets/DAZ 3D/Base/Base 8.1 Female.dsf", "data\\DAZ 3D\\…\\Female 8_1\\UV Sets\\DAZ 3D\\Base\\")]
    public void The_library_folder_comes_from_the_path_pattern(string pattern, string expected) =>
        Assert.Equal(expected, StudioDaz.LibraryFolder(pattern));

    [Fact]
    public void Routes_sharing_files_list_each_file_once()
    {
        // Genesis 8.1 and Genesis 9 both need the G8 figure and its base UV set, and both build on Genesis 3 and G2F.
        var rows = StudioDaz.Rows(_fixture.Daz, ["g81", "g9"], DropRoot);

        var expected = new[] { "g2f", "g3", "g81", "g9" }
            .SelectMany(id => DazLibraryScanner.Routes.Single(r => r.Id == id).Files)
            .Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count();
        Assert.Equal(expected, rows.Count);
        Assert.Single(rows, r => r.Name == "Genesis8Female.dsf");
        Assert.Single(rows, r => r.Name == "Genesis2Female.dsf");
        Assert.Equal("Genesis2Female.dsf", rows[0].Name);
        Assert.True(expected < 2 + 11 + 3 + 6);
    }

    [Fact]
    public void A_file_in_the_DAZ_files_folder_says_so_with_a_short_path()
    {
        var figure = Path.Combine(DropRoot, "Genesis 2", "Female", "Genesis2Female.dsf");
        Directory.CreateDirectory(Path.GetDirectoryName(figure)!);
        File.Copy(Path.Combine(_fixture.DazRoot, "data", "DAZ 3D", "Genesis 2", "Female", "Genesis2Female.dsf"), figure);
        Studio.SetDazScan(DazLibraryScanner.Scan([DropRoot, _fixture.DazRoot]));
        Studio.SelectedTab = Studio.Brows;

        var rows = Studio.Brows.DazFiles.Rows;
        Assert.Equal("the DAZ files folder", rows[0].FoundIn);
        Assert.Equal(Path.Combine("Genesis 2", "Female", "Genesis2Female.dsf"), rows[0].FoundShort);
        Assert.Equal(figure, rows[0].FoundAt);
        Assert.Equal("your DAZ library", rows[1].FoundIn);
    }

    [Fact]
    public void While_the_scan_runs_the_card_says_it_is_looking()
    {
        Studio.SetDazScanState(scanning: true, error: null);
        Studio.SetDazScan(null);
        Studio.SelectedTab = Studio.Cleanup;
        var panel = Studio.Cleanup.DazFiles;

        Assert.True(panel.IsChecking);
        Assert.False(panel.AllFound);
        Assert.False(panel.HasMissing);
        Assert.False(panel.ShowsList);
        Assert.StartsWith("Looking for the DAZ files", panel.Heading, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_again_runs_the_DAZ_scan_and_the_new_scan_updates_the_list()
    {
        var checks = 0;
        var studio = NewStudio(checkDazAgain: () => checks++);
        studio.SetDazScan(DazLibraryScanner.Scan(Directory.CreateDirectory(_fixture.Combine("EmptyDaz")).FullName));
        var panel = studio.Cleanup.DazFiles;
        studio.SelectedTab = studio.Cleanup;
        Assert.True(panel.HasMissing);

        Assert.True(panel.CheckAgainCommand.CanExecute(null));
        panel.CheckAgainCommand.Execute(null);
        Assert.Equal(1, checks);

        // What Settings' scan does next: scanning, no scan while it looks, then the new one and done.
        studio.SetDazScanState(scanning: true, error: null);
        studio.SetDazScan(null);
        Assert.True(panel.IsChecking);
        Assert.False(panel.CheckAgainCommand.CanExecute(null));
        studio.SetDazScan(_fixture.Daz);
        studio.SetDazScanState(scanning: false, error: null);
        Assert.True(panel.AllFound);
        Assert.True(panel.CheckAgainCommand.CanExecute(null));
    }

    [Fact]
    public void A_failed_scan_says_why_and_leaves_check_again_on()
    {
        var studio = NewStudio(checkDazAgain: () => { });
        studio.SelectedTab = studio.Cleanup;
        var panel = studio.Cleanup.DazFiles;

        studio.SetDazScanState(scanning: true, error: null);
        studio.SetDazScan(null);
        Assert.False(panel.CheckAgainCommand.CanExecute(null));

        // Settings' scan failed: no scan, an error, and not scanning any more.
        studio.SetDazScanState(scanning: false, error: "The DAZ library couldn't be scanned: access denied");

        Assert.False(panel.IsChecking);
        Assert.False(panel.HasResult);
        Assert.False(panel.AllFound);
        Assert.False(panel.HasMissing);
        Assert.Equal("The DAZ files couldn't be checked: The DAZ library couldn't be scanned: access denied", panel.Heading);
        Assert.True(panel.CheckAgainCommand.CanExecute(null));
    }

    [Fact]
    public void No_scan_and_none_running_leaves_check_again_on()
    {
        var studio = NewStudio(checkDazAgain: () => { });
        studio.SetDazScan(null);
        studio.SelectedTab = studio.Cleanup;
        var panel = studio.Cleanup.DazFiles;

        Assert.False(panel.IsChecking);
        Assert.StartsWith("The DAZ files haven't been checked yet", panel.Heading, StringComparison.Ordinal);
        Assert.True(panel.CheckAgainCommand.CanExecute(null));
    }

    [Fact]
    public void Without_a_scan_callback_check_again_is_off()
    {
        Assert.False(Studio.Cleanup.DazFiles.CheckAgainCommand.CanExecute(null));
        Assert.False(Studio.Cleanup.DazFiles.OpenFolderCommand.CanExecute(null));
    }

    [Fact]
    public async Task Open_folder_creates_the_DAZ_files_folders_and_opens_the_files_own_folder()
    {
        var opened = new List<string>();
        var studio = NewStudio(openFolder: opened.Add);
        studio.SetDazScan(DazLibraryScanner.Scan(Directory.CreateDirectory(_fixture.Combine("EmptyDaz")).FullName));
        studio.SelectedTab = studio.Cleanup;
        var panel = studio.Cleanup.DazFiles;
        var row = panel.Rows[1];
        Assert.False(Directory.Exists(row.DropFolder));

        panel.OpenFolderCommand.Execute(row);
        await panel.Opening;

        Assert.Equal([row.DropFolder!], opened);
        Assert.True(Directory.Exists(row.DropFolder));
        Assert.True(File.Exists(Path.Combine(DropRoot, DazDropFolder.ReadmeName)));

        panel.OpenFolderCommand.Execute(null);
        await panel.Opening;

        Assert.Equal(DropRoot, opened[^1]);
        Assert.False(panel.HasNotice);
    }

    private TextureStudioSectionViewModel NewStudio(Action? checkDazAgain = null, Action<string>? openFolder = null) =>
        new(() => _fixture.Sets, _fixture.User, (_, _) => Task.FromResult<ImageSource?>(null), _fixture.Paths,
            work: StudioWork.Inline, checkDazAgain: checkDazAgain, openFolder: openFolder);
}
