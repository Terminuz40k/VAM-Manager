using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Security;
using VarManager.Core.Settings;
using VarManager.Core.User;

namespace VarManager.App.Tests.Sections;

/// <summary>U1-5: Strip flagged code from the Security screen and the Library, and the strip record in the detail pane.</summary>
public sealed class CodeStripActionTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VaM Archive";

    private static SecurityReport Report(SecurityVerdict verdict) => new()
    {
        RulesVersion = SecurityRules.Current.Version,
        Verdict = verdict,
        CodeFiles = verdict == SecurityVerdict.NoPlugins ? [] : ["Custom/Scripts/Synth/P.cs"],
        Flags = verdict is SecurityVerdict.Suspicious or SecurityVerdict.PossibleMalware
            ? [new SecurityFlag("Custom/Scripts/Synth/P.cs", 3, "open-url", "Opens a link.", verdict)]
            : [],
    };

    private static IndexRecord Rec(string fullName, SecurityVerdict verdict, PackageLocation location = PackageLocation.AddonPackages)
    {
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(location == PackageLocation.Archive ? Archive : Addon, fullName + ".var"),
            Location = location,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = 1000,
            Security = Report(verdict),
        };
    }

    private static PackageIndex Index() => new(
    [
        Rec("Synth.Link.1", SecurityVerdict.Suspicious),
        Rec("Synth.Bad.1", SecurityVerdict.PossibleMalware),
        Rec("Synth.Tool.1", SecurityVerdict.Clean),
        Rec("Synth.Old.1", SecurityVerdict.Suspicious, PackageLocation.Archive),
    ]);

    private readonly List<IndexRecord> _staged = [];

    private Task<string> Stage(IReadOnlyList<IndexRecord> records)
    {
        _staged.AddRange(records);
        return Task.FromResult($"Staged {records.Count}");
    }

    [Fact]
    public async Task The_Security_screen_strips_every_listed_installed_package_with_a_warning()
    {
        var vm = new SecuritySectionViewModel(_ => { }, Stage);
        vm.Load(Index());

        Assert.True(vm.HasStrip);
        Assert.Equal("Strip flagged code from 2 installed packages", vm.StripAllText);
        vm.StripAllCommand.Execute(null);
        await Task.Yield();

        Assert.Equal(["Synth.Bad.1", "Synth.Link.1"], _staged.Select(r => r.FullName).Order());
        Assert.Equal("Staged 2", vm.Notice);
        Assert.True(vm.HasNotice);
        vm.DismissNoticeCommand.Execute(null);
        Assert.False(vm.HasNotice);
    }

    [Fact]
    public void The_bulk_button_follows_the_list()
    {
        var vm = new SecuritySectionViewModel(_ => { }, Stage);
        vm.Load(Index());

        vm.Show = SecuritySectionViewModel.ShowOptions.Single(o => o.Name == "Possible malware");

        Assert.Equal("Strip flagged code from 1 installed package", vm.StripAllText);
        vm.Show = SecuritySectionViewModel.ShowOptions.Single(o => o.Name == "Clean plugins");
        Assert.False(vm.CanStripAll);
    }

    [Fact]
    public async Task The_detail_pane_strips_one_installed_package_and_explains_why_not_for_an_archived_one()
    {
        var vm = new SecuritySectionViewModel(_ => { }, Stage);
        vm.Load(Index());

        vm.SelectedRow = vm.Rows.Single(r => r.Name == "Synth.Link.1");
        var detail = Assert.IsType<SecurityDetailViewModel>(vm.Detail);
        Assert.True(detail.HasStrip);
        Assert.True(detail.StripCommand.CanExecute(null));
        Assert.Contains("archived first", detail.StripText);
        detail.StripCommand.Execute(null);
        await Task.Yield();
        Assert.Equal("Synth.Link.1", Assert.Single(_staged).FullName);

        vm.SelectedRow = vm.Rows.Single(r => r.Name == "Synth.Old.1");
        var archived = Assert.IsType<SecurityDetailViewModel>(vm.Detail);
        Assert.True(archived.HasStrip);
        Assert.False(archived.StripCommand.CanExecute(null));
        Assert.StartsWith("Only installed packages", archived.StripText);
    }

    [Fact]
    public void Without_a_stager_the_screen_offers_no_strip()
    {
        var vm = new SecuritySectionViewModel(_ => { });
        vm.Load(Index());
        vm.SelectedRow = vm.Rows[0];

        Assert.False(vm.HasStrip);
        Assert.False(vm.CanStripAll);
        Assert.False(Assert.IsType<SecurityDetailViewModel>(vm.Detail).HasStrip);
    }

    [Fact]
    public async Task The_Library_strips_the_installed_flagged_packages_in_the_selection()
    {
        var data = Path.Combine(Path.GetTempPath(), "vm-codestrip-" + Guid.NewGuid().ToString("N"));
        try
        {
            var user = new UserStore(data);
            user.Load();
            var library = new LibrarySectionViewModel(new ListViewState(), () => Addon, user: user);
            library.Load(Index());
            library.Selection.Select(library.Rows.ToList());
            Assert.False(library.CanStripCode);

            library.CodeStripStager = Stage;

            Assert.True(library.CanStripCode);
            Assert.Equal("Strip flagged code from 2", library.StripCodeButtonText);
            await library.StripCodeSelectedAsync();
            Assert.Equal(["Synth.Bad.1", "Synth.Link.1"], _staged.Select(r => r.FullName).Order());
            Assert.Equal("Staged 2", library.Notice);

            library.Selection.SelectOnly([library.Rows.Single(r => r.Package == "Tool")]);
            Assert.False(library.CanStripCode);
            Assert.Equal("Strip flagged code", library.StripCodeButtonText);
        }
        finally
        {
            if (Directory.Exists(data))
                Directory.Delete(data, recursive: true);
        }
    }

    [Fact]
    public void The_detail_pane_lists_the_removed_plugin_files()
    {
        var record = new StripRecord
        {
            FullName = "Synth.Link.1",
            StrippedAt = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero),
            CodeFiles = ["Custom/Scripts/Synth/P.cs", "Custom/Scripts/Synth/P.cslist"],
            OriginalSha256 = "aa",
            StrippedSha256 = "bb",
            ArchiveCopy = @"D:\VaM Archive\Synth\Synth.Link.1.var",
        };

        var history = new StripHistoryViewModel(record, null, null);

        Assert.True(history.HasRemovedCode);
        Assert.Equal(record.CodeFiles, history.RemovedCode);
        Assert.EndsWith(" · 2 plugin files removed (flagged code)", history.StrippedText);
        Assert.DoesNotContain("dependencies", history.StrippedText);
    }

    [Fact]
    public void A_code_strip_undone_by_Disable_is_offered_again_in_the_detail_pane()
    {
        var record = new StripRecord
        {
            FullName = "Synth.Link.1",
            StrippedAt = new DateTimeOffset(2026, 12, 8, 10, 0, 0, TimeSpan.Zero),
            CodeFiles = ["Custom/Scripts/Synth/P.cs"],
            OriginalSha256 = "aa",
            ArchiveCopy = @"D:\VaM Archive\Synth\Synth.Link.1.var",
            RestoredAt = new DateTimeOffset(2026, 12, 8, 11, 0, 0, TimeSpan.Zero),
            EndedByDisable = true,
        };
        var offer = new VarManager.Core.Strip.RedoOffer(Rec("Synth.Link.1", SecurityVerdict.Suspicious), record, [], Code: true);

        var history = new StripHistoryViewModel(null, offer, offers => Task.FromResult("staged"));

        Assert.True(history.HasRedo);
        Assert.StartsWith("This version was stripped of its flagged plugin code on ", history.RedoText);
        Assert.True(history.RedoCommand.CanExecute(null));
    }
}
