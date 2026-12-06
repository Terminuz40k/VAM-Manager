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

        Assert.Equal("Archive 2", _library.DisableButtonText);
        Assert.Equal("Restore", _library.EnableButtonText);
        await _library.DisableSelectedAsync();

        Assert.Equal(["Hana", "Noor"], _disabled.Select(r => r.Package));
        Assert.Equal("Staged 2 to disable", _library.Notice);
    }

    [Fact]
    public async Task Delete_stages_only_the_installed_packages_and_needs_the_app_to_offer_it()
    {
        _library.Selection.Select([Row("Hana"), Row("Away")]);
        Assert.False(_library.CanDelete);

        List<IndexRecord> deleted = [];
        _library.DeleteStager = records =>
        {
            deleted.AddRange(records);
            return Task.FromResult("Staged 1 to delete");
        };

        Assert.True(_library.CanDelete);
        Assert.Equal("Delete", _library.DeleteButtonText);
        await _library.DeleteSelectedAsync();

        Assert.Equal(["Hana"], deleted.Select(r => r.Package));
        Assert.Equal("Staged 1 to delete", _library.Notice);
    }

    [Fact]
    public void A_package_disabled_here_shows_as_disabled_and_can_be_filtered()
    {
        Assert.True(Row("Away").IsDisabled);
        Assert.Equal("Archived", Row("Away").NotInstalledText);
        Assert.False(Row("Grove").IsDisabled);
        Assert.Equal("Archived", Row("Grove").NotInstalledText);

        _library.DisabledOnly = true;

        Assert.Equal(["Away"], _library.Rows.Select(r => r.Package));
        Assert.Equal("Archived by Var Manager", Assert.Single(_library.Chips).Label);
    }

    [Fact]
    public async Task All_by_a_creator_is_offered_when_the_selection_shares_one()
    {
        var asked = new List<(BulkGroup Group, bool Disable)>();
        var library = new LibrarySectionViewModel(new ListViewState(), () => Addon, user: _user,
            bulk: (group, disable) =>
            {
                asked.Add((group, disable));
                return Task.FromResult($"Staged {group.Label(disable)}");
            });
        library.Load(new PackageIndex([Rec(Addon, "Kestrel.Hana.1"), Rec(Addon, "Kestrel.Mei.1"), Rec(Addon, "Velvet.Noor.1")]));

        library.Selection.Select(library.Rows.Where(r => r.Creator == "Kestrel"));
        Assert.Equal("Kestrel", library.SelectedCreator);
        Assert.True(library.HasSelectedCreator);
        library.DisableCreatorCommand.Execute(null);
        await Task.Yield();

        Assert.Equal((BulkGroup.Creator("Kestrel"), true), Assert.Single(asked));
        Assert.Equal("Staged Archive · creator Kestrel", library.Notice);

        library.Selection.SelectAll();
        Assert.Null(library.SelectedCreator);
        Assert.False(library.DisableCreatorCommand.CanExecute(null));
    }

    [Fact]
    public async Task Settings_offers_disable_and_enable_all_for_a_tag()
    {
        _user.AddTag(["Kestrel.Hana"], "wip");
        var tags = NameListViewModel.ForTags(_user, _ => true);
        Assert.False(Assert.Single(tags.Items).HasBulk);
        var asked = new List<(string, bool)>();

        tags.SetBulk((name, disable) =>
        {
            asked.Add((name, disable));
            return Task.FromResult("Staged 1 to enable");
        });
        await tags.BulkAsync(tags.Items.Single(), disable: false);

        Assert.True(tags.Items.Single().HasBulk);
        Assert.Equal(("wip", false), Assert.Single(asked));
        Assert.Equal("Staged 1 to enable", tags.Status);
    }

    [Fact]
    public void Enabling_again_clears_the_badge_in_place()
    {
        _user.ClearDisabled(["Gone.Away.1"]);

        Assert.False(Row("Away").IsDisabled);
    }
}
