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

    private SettingsSectionViewModel Create() =>
        new(_settings, s => _saved.Add(s), _ => _nextPick, _temp.Path);

    private static FolderSettingViewModel Row(SettingsSectionViewModel vm, FolderField field) =>
        vm.Folders.Single(f => f.Field == field);
}
