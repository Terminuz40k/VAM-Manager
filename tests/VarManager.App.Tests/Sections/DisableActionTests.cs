using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;
using VarManager.Core.User;

namespace VarManager.App.Tests.Sections;

/// <summary>D8-1 in the Library: Disable and Enable buttons, the Disabled badge and filter.</summary>
public sealed class DisableActionTests : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";

    private readonly string _data = Path.Combine(Path.GetTempPath(), "vm-disable-" + Guid.NewGuid().ToString("N"));
    private readonly UserStore _user;
    private readonly List<IndexRecord> _disabled = [];
    private readonly LibrarySectionViewModel _library;

    public DisableActionTests()
    {
        _user = new UserStore(_data);
        _user.Load();
        _user.RecordDisabled([("Gone.Away.1", new DisabledPackage { Folder = "Looks", ArchiveCopy = Path.Combine(Archive, @"Gone\Gone.Away.1.var") })]);
        _library = new LibrarySectionViewModel(new ListViewState(), () => Addon, enable: _ => Task.FromResult("enabled"), user: _user,
            disable: records =>
            {
                _disabled.AddRange(records);
                return Task.FromResult($"Staged {records.Count} to disable");
            });
        _library.Load(new PackageIndex(
        [
            Rec(Addon, "Kestrel.Hana.1"),
            Rec(Addon, "Velvet.Noor.1"),
            Rec(Archive, @"Gone\Gone.Away.1"),
            Rec(Archive, @"Moss\Moss.Grove.1"),
        ]));
    }

    public void Dispose()
    {
        if (Directory.Exists(_data))
            Directory.Delete(_data, recursive: true);
    }

    private static IndexRecord Rec(string root, string relative)
    {
        var fullName = Path.GetFileName(relative);
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(root, relative + ".var"),
            Location = root == Archive ? PackageLocation.Archive : PackageLocation.AddonPackages,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = 1000,
        };
    }

    private PackageRowViewModel Row(string package) => _library.Rows.Single(r => r.Package == package);

    [Fact]
    public async Task Disable_stages_only_the_installed_packages_in_the_selection()
    {
        _library.Selection.Select([Row("Hana"), Row("Noor"), Row("Away")]);

        Assert.Equal("Disable 2", _library.DisableButtonText);
        Assert.Equal("Enable", _library.EnableButtonText);
        await _library.DisableSelectedAsync();

        Assert.Equal(["Hana", "Noor"], _disabled.Select(r => r.Package));
        Assert.Equal("Staged 2 to disable", _library.Notice);
    }

    [Fact]
    public void A_package_disabled_here_shows_as_disabled_and_can_be_filtered()
    {
        Assert.True(Row("Away").IsDisabled);
        Assert.Equal("Disabled", Row("Away").NotInstalledText);
        Assert.False(Row("Grove").IsDisabled);
        Assert.Equal("Archive", Row("Grove").NotInstalledText);

        _library.DisabledOnly = true;

        Assert.Equal(["Away"], _library.Rows.Select(r => r.Package));
        Assert.Equal("Disabled", Assert.Single(_library.Chips).Label);
    }

    [Fact]
    public void Enabling_again_clears_the_badge_in_place()
    {
        _user.ClearDisabled(["Gone.Away.1"]);

        Assert.False(Row("Away").IsDisabled);
    }
}
