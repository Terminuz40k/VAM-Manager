using VarManager.App.Sections;
using VarManager.Core.Settings;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

public class SettingsSectionViewModelTests : IDisposable
{
    private readonly TempDirectory _temp = new();
    private readonly string _vam;
    private readonly string _archive;
    private readonly string _inbox;
    private readonly AppSettings _settings = new();
    private readonly List<AppSettings> _saved = [];
    private string? _nextPick;

    public SettingsSectionViewModelTests()
    {
        _vam = Directory.CreateDirectory(_temp.Combine("VaM")).FullName;
        Directory.CreateDirectory(Path.Combine(_vam, "AddonPackages"));
        _archive = Directory.CreateDirectory(_temp.Combine("Archive")).FullName;
        _inbox = Directory.CreateDirectory(_temp.Combine("Inbox")).FullName;
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void The_swatch_count_colour_defaults_to_yellow_and_saves_only_valid_colours()
    {
        var settings = new AppSettings();
        var saves = 0;
        var vm = new SettingsSectionViewModel(settings, _ => saves++, _ => null, "data");

        Assert.Equal("#FFD400", vm.SwatchTextColor);
        Assert.Equal("#FFD400", vm.SwatchTextColorPreview);
        Assert.Null(settings.SkinBuilder.SwatchTextColor);

        var previews = new List<string>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.SwatchTextColorPreview)) previews.Add(vm.SwatchTextColorPreview); };
        vm.SwatchTextColor = "#00ff80";
        Assert.Equal(["#00FF80"], previews); // the sample shows the new colour when it's told to update
        Assert.Equal("#00FF80", settings.SkinBuilder.SwatchTextColor);
        Assert.Equal("#00FF80", vm.SwatchTextColorPreview);
        Assert.Null(vm.SwatchTextColorError);
        Assert.Equal(1, saves);

        vm.SwatchTextColor = "green";
        Assert.NotNull(vm.SwatchTextColorError);
        Assert.Equal("#00FF80", settings.SkinBuilder.SwatchTextColor);
        Assert.Equal(1, saves);

        vm.ResetSwatchTextColorCommand.Execute(null);
        Assert.Null(vm.SwatchTextColorError);
        Assert.Null(settings.SkinBuilder.SwatchTextColor);
        Assert.Equal("#FFD400", settings.SkinBuilder.EffectiveSwatchTextColor());
        Assert.Equal(2, saves);
    }

    [Fact]
    public void Fresh_settings_cannot_scan_and_ask_only_for_the_VaM_folder()
    {
        var vm = Create();

        Assert.False(vm.CanScan);
        Assert.True(Row(vm, FolderField.VamRoot).HasProblem);
        Assert.False(Row(vm, FolderField.ArchiveRoot).HasProblem);
        Assert.False(Row(vm, FolderField.InboxFolder).HasProblem);
    }

    [Fact]
    public void The_VaM_folder_alone_allows_scanning()
    {
        var vm = Create();

        Row(vm, FolderField.VamRoot).Path = _vam;

        Assert.True(vm.CanScan);
        Assert.All(vm.Folders, row => Assert.False(row.HasProblem));
    }

    [Fact]
    public void Setting_all_three_folders_allows_scanning_and_saves_each_change()
    {
        var vm = Create();

        Row(vm, FolderField.VamRoot).Path = _vam;
        Row(vm, FolderField.ArchiveRoot).Path = _archive;
        Row(vm, FolderField.InboxFolder).Path = _inbox;

        Assert.True(vm.CanScan);
        Assert.All(vm.Folders, row => Assert.False(row.HasProblem));
        Assert.Equal(3, _saved.Count);
        Assert.Equal(_archive, _settings.Folders.ArchiveRoot);
        Assert.Contains("AddonPackages", Row(vm, FolderField.VamRoot).Note);
    }

    [Fact]
    public void Browse_uses_the_picked_folder()
    {
        var vm = Create();
        _nextPick = _inbox;

        Row(vm, FolderField.InboxFolder).BrowseCommand.Execute(null);

        Assert.Equal(_inbox, _settings.Folders.InboxFolder);
        Assert.False(Row(vm, FolderField.InboxFolder).HasProblem);
    }

    [Fact]
    public void Cancelled_browse_changes_nothing()
    {
        var vm = Create();
        _nextPick = null;

        Row(vm, FolderField.InboxFolder).BrowseCommand.Execute(null);

        Assert.Null(_settings.Folders.InboxFolder);
        Assert.Empty(_saved);
    }

    [Fact]
    public void Typed_paths_are_normalized_before_saving()
    {
        var vm = Create();

        Row(vm, FolderField.VamRoot).Path = $"  \"{_vam}\\\"  ";

        Assert.Equal(_vam, _settings.Folders.VamRoot);
    }

    [Fact]
    public void Breaking_a_folder_blocks_scanning_again()
    {
        var vm = Create();
        Row(vm, FolderField.VamRoot).Path = _vam;
        Row(vm, FolderField.ArchiveRoot).Path = _archive;
        Row(vm, FolderField.InboxFolder).Path = _inbox;

        Row(vm, FolderField.ArchiveRoot).Path = Path.Combine(_vam, "AddonPackages");

        Assert.False(vm.CanScan);
        Assert.Contains("AddonPackages", Row(vm, FolderField.ArchiveRoot).Problem);
    }

    [Fact]
    public void A_failed_save_is_shown_not_thrown()
    {
        var vm = new SettingsSectionViewModel(_settings, _ => throw new IOException("disk full"), _ => null, "data");

        Row(vm, FolderField.VamRoot).Path = _vam;

        Assert.Contains("disk full", vm.SaveError);
    }

    [Fact]
    public async Task Choosing_a_DAZ_library_scans_it_and_reports_what_is_missing()
    {
        var daz = Directory.CreateDirectory(_temp.Combine("DAZ")).FullName;
        var figure = Path.Combine(daz, "data", "DAZ 3D", "Genesis 2", "Female");
        Directory.CreateDirectory(Path.Combine(figure, "UV Sets", "DAZ 3D", "Base"));
        File.WriteAllBytes(Path.Combine(figure, "Genesis2Female.dsf"), []);
        File.WriteAllBytes(Path.Combine(figure, "UV Sets", "DAZ 3D", "Base", "Base Female.dsf"), []);
        var vm = Create();
        Row(vm, FolderField.VamRoot).Path = _vam;

        Row(vm, FolderField.DazLibrary).Path = daz;
        await vm.DazScanTask;

        Assert.True(vm.DazScan!.Route("g2f")!.Available);
        var note = Row(vm, FolderField.DazLibrary).Note;
        Assert.Contains("G2F character UVs: available", note);
        Assert.Contains("Victoria 4: missing Victoria 4 for Genesis 2 Female (DAZ 16559)", note);
        Assert.Contains("G2F UV sets: DAZ 3D/Base/Base Female", note);
        Assert.True(vm.CanScan);
        Assert.Equal(daz, _settings.Folders.DazLibrary);

        Row(vm, FolderField.DazLibrary).Path = "";
        await vm.DazScanTask;
        Assert.False(vm.DazScan!.Route("g2f")!.Available);
        Assert.Contains("G2F character UVs: missing", Row(vm, FolderField.DazLibrary).Note);
    }

    [Fact]
    public async Task Files_dropped_in_the_apps_DAZ_files_folder_are_found_without_a_library()
    {
        var vm = Create();
        await vm.DazScanTask;
        var drop = vm.DazDropFolderPath;
        Assert.True(File.Exists(Path.Combine(drop, "README.txt")));
        Assert.True(Directory.Exists(Path.Combine(drop, "Genesis 2", "Female", "UV Sets", "DAZ 3D", "Base")));
        File.WriteAllBytes(Path.Combine(drop, "Genesis 2", "Female", "Genesis2Female.dsf"), []);
        File.WriteAllBytes(Path.Combine(drop, "Genesis 2", "Female", "UV Sets", "DAZ 3D", "Base", "Base Female.dsf"), []);

        var fresh = Create();
        await fresh.DazScanTask;

        Assert.True(fresh.DazScan!.Route("g2f")!.Available);
        Assert.Contains(drop, Row(fresh, FolderField.DazLibrary).Note);
        Assert.Null(_settings.Folders.DazLibrary);
    }

    [Fact]
    public async Task Rescan_finds_files_dropped_in_after_the_first_scan()
    {
        var vm = Create();
        await vm.DazScanTask;
        Assert.False(vm.DazScan!.Route("g2f")!.Available);
        var drop = vm.DazDropFolderPath;
        File.WriteAllBytes(Path.Combine(drop, "Genesis 2", "Female", "Genesis2Female.dsf"), []);
        File.WriteAllBytes(Path.Combine(drop, "Genesis 2", "Female", "UV Sets", "DAZ 3D", "Base", "Base Female.dsf"), []);

        vm.RescanDazCommand.Execute(null);
        await vm.DazScanTask;

        Assert.True(vm.DazScan!.Route("g2f")!.Available);
    }

    [Fact]
    public async Task A_drop_folder_that_cant_be_set_up_still_scans_the_library()
    {
        File.WriteAllText(Path.Combine(_temp.Path, "DAZ files"), "a file where the folder should be");
        var daz = Directory.CreateDirectory(_temp.Combine("DAZ")).FullName;
        var figure = Path.Combine(daz, "data", "DAZ 3D", "Genesis 2", "Female");
        Directory.CreateDirectory(Path.Combine(figure, "UV Sets", "DAZ 3D", "Base"));
        File.WriteAllBytes(Path.Combine(figure, "Genesis2Female.dsf"), []);
        File.WriteAllBytes(Path.Combine(figure, "UV Sets", "DAZ 3D", "Base", "Base Female.dsf"), []);
        var vm = Create();

        Row(vm, FolderField.DazLibrary).Path = daz;
        await vm.DazScanTask;

        Assert.True(vm.DazScan!.Route("g2f")!.Available);
        Assert.Contains("couldn't be set up", Row(vm, FolderField.DazLibrary).Note);
    }

    [Fact]
    public async Task A_data_folder_copied_into_DAZ_files_is_found_but_a_librarys_top_folders_are_not_scanned()
    {
        var vm = Create();
        await vm.DazScanTask;
        // The DAZ files folder: the figure in the app's own folder, the UV set in a data folder copied in.
        var drop = vm.DazDropFolderPath;
        File.WriteAllBytes(Path.Combine(drop, "Genesis 2", "Female", "Genesis2Female.dsf"), []);
        var copied = Path.Combine(drop, "data", "DAZ 3D", "Genesis 2", "Female", "UV Sets", "DAZ 3D", "Base");
        Directory.CreateDirectory(copied);
        File.WriteAllBytes(Path.Combine(copied, "Base Female.dsf"), []);
        // A library with a data folder: a .dsf outside data (People, Props, ...) isn't looked at.
        var daz = Directory.CreateDirectory(_temp.Combine("DAZ", "data")).Parent!.FullName;
        var outside = Path.Combine(daz, "People", "Genesis 2", "Female", "UV Sets", "DAZ 3D", "Victoria 4");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "Victoria 4.dsf"), []);

        var scanning = new List<bool>();
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.IsDazScanning)) scanning.Add(vm.IsDazScanning); };
        Row(vm, FolderField.DazLibrary).Path = daz;
        await vm.DazScanTask;

        Assert.Equal([true, false], scanning);
        Assert.False(vm.IsDazScanning);
        Assert.Null(vm.DazScanError);
        Assert.True(vm.DazScan!.Route("g2f")!.Available);
        Assert.Null(vm.DazScan.Route("v4")!.Files[0].FoundAt);
    }

    private SettingsSectionViewModel Create() =>
        new(_settings, s => _saved.Add(s), _ => _nextPick, _temp.Path);

    private static FolderSettingViewModel Row(SettingsSectionViewModel vm, FolderField field) =>
        vm.Folders.Single(f => f.Field == field);
}
