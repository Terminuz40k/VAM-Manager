using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Security;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Sections;

/// <summary>U1-4: the Security screen, the tile and list badge, and the Library filter.</summary>
public class SecuritySectionTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VaM Archive";

    private static SecurityFlag Flag(string rule, SecurityVerdict level, int line = 12, string file = "Custom/Scripts/Synth/P.cs") =>
        new(file, line, rule, $"Reason for {rule}.", level, "Excerpt();");

    private static SecurityReport Report(SecurityVerdict verdict, params SecurityFlag[] flags) => new()
    {
        RulesVersion = SecurityRules.Current.Version,
        Verdict = verdict,
        CodeFiles = verdict == SecurityVerdict.NoPlugins ? [] : ["Custom/Scripts/Synth/P.cs"],
        Flags = flags,
    };

    private static IndexRecord Rec(string fullName, SecurityReport? security, PackageLocation location = PackageLocation.AddonPackages)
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
            Security = security,
        };
    }

    private static PackageIndex Index() => new(
    [
        Rec("Synth.Plain.1", Report(SecurityVerdict.NoPlugins)),
        Rec("Synth.Tool.1", Report(SecurityVerdict.Clean)),
        Rec("Synth.Link.1", Report(SecurityVerdict.Suspicious, Flag("open-url", SecurityVerdict.Suspicious))),
        Rec("Synth.Bad.1", Report(SecurityVerdict.PossibleMalware,
            Flag("open-url", SecurityVerdict.Suspicious, 3),
            Flag("process-start", SecurityVerdict.PossibleMalware, 40),
            Flag("dll-file", SecurityVerdict.Suspicious, 0, "Custom/Scripts/Synth/H.dll"))),
        Rec("Synth.Old.1", Report(SecurityVerdict.Suspicious, Flag("net-www", SecurityVerdict.Suspicious)), PackageLocation.Archive),
        Rec("Synth.Before.1", null),
    ]);

    [Fact]
    public void Lists_flagged_packages_most_serious_first_with_counts()
    {
        var vm = new SecuritySectionViewModel(_ => { });

        vm.Load(Index());

        Assert.Equal(["Synth.Bad.1", "Synth.Link.1", "Synth.Old.1"], vm.Rows.Select(r => r.Name));
        Assert.Equal(["Possible malware", "Suspicious", "Suspicious"], vm.Rows.Select(r => r.VerdictText));
        Assert.Equal("Reason for process-start.", vm.Rows[0].TopReason);
        Assert.Equal("1 possible malware · 2 suspicious · 1 clean plugins · 1 no plugins · 1 not checked yet (Refresh checks them)", vm.Summary);
        // The sidebar count is installed packages with a warning: the archived one isn't loaded by VaM.
        Assert.Equal(2, vm.Badge);
    }

    [Fact]
    public void The_screen_and_the_detail_pane_say_a_clean_result_is_no_proof()
    {
        var vm = new SecuritySectionViewModel(_ => { });
        vm.Load(Index());
        vm.SelectedRow = vm.Rows[0];

        Assert.Contains("doesn't prove a package is safe", vm.NotProof);
        Assert.Contains("doesn't prove a package is safe", Assert.IsType<SecurityDetailViewModel>(vm.Detail).NotProof);
    }

    [Fact]
    public void The_detail_pane_names_file_line_and_reason_for_every_flag()
    {
        var vm = new SecuritySectionViewModel(_ => { });
        vm.Load(Index());

        vm.SelectedRow = vm.Rows.Single(r => r.Name == "Synth.Bad.1");

        var detail = Assert.IsType<SecurityDetailViewModel>(vm.Detail);
        Assert.Equal("Possible malware · AddonPackages", detail.Subtitle);
        Assert.Equal("3 flags", detail.FlagsHeader);
        Assert.Equal(
            [
                ("Custom/Scripts/Synth/P.cs", "line 40", "Reason for process-start.", "Possible malware"),
                ("Custom/Scripts/Synth/H.dll", "the whole file", "Reason for dll-file.", "Suspicious"),
                ("Custom/Scripts/Synth/P.cs", "line 3", "Reason for open-url.", "Suspicious"),
            ],
            detail.Flags.Select(f => (f.File, f.Where, f.Reason, f.Level)));
        Assert.True(detail.Flags[0].IsPossibleMalware);
    }

    [Fact]
    public void Show_in_Library_opens_the_package_there()
    {
        IndexRecord? opened = null;
        string? navigated = null;
        var vm = new SecuritySectionViewModel(r => opened = r);
        vm.NavigateRequested += (_, key) => navigated = key;
        vm.Load(Index());
        vm.SelectedRow = vm.Rows[0];

        Assert.IsType<SecurityDetailViewModel>(vm.Detail).OpenCommand.Execute(null);

        Assert.Equal("Synth.Bad.1", opened!.FullName);
        Assert.Equal(LibrarySectionViewModel.SectionKey, navigated);
    }

    [Fact]
    public void Show_and_search_narrow_the_list()
    {
        var vm = new SecuritySectionViewModel(_ => { });
        vm.Load(Index());

        vm.Show = SecuritySectionViewModel.ShowOptions.Single(o => o.Name == "Every package with plugin code");
        Assert.Equal(["Synth.Bad.1", "Synth.Link.1", "Synth.Old.1", "Synth.Tool.1"], vm.Rows.Select(r => r.Name));

        vm.Show = SecuritySectionViewModel.ShowOptions.Single(o => o.Name == "Possible malware");
        Assert.Equal(["Synth.Bad.1"], vm.Rows.Select(r => r.Name));

        vm.Show = SecuritySectionViewModel.ShowOptions[0];
        vm.SearchText = "H.dll";
        Assert.Equal(["Synth.Bad.1"], vm.Rows.Select(r => r.Name));
        vm.SearchText = "nothing-like-this";
        Assert.True(vm.IsEmpty);
    }

    [Fact]
    public void An_empty_list_still_says_clean_is_no_proof()
    {
        var vm = new SecuritySectionViewModel(_ => { });

        vm.Load(new PackageIndex([Rec("Synth.Tool.1", Report(SecurityVerdict.Clean))]));

        Assert.True(vm.IsEmpty);
        Assert.Equal("No security warnings", vm.EmptyTitle);
        Assert.Contains("isn't proof", vm.EmptyText);
        Assert.Equal(0, vm.Badge);
    }

    [Fact]
    public void Library_rows_carry_the_badge_and_its_tooltip()
    {
        var library = new LibrarySectionViewModel(new ListViewState { AllVersions = true }, () => Addon, _ => { });
        library.Load(Index());

        var bad = library.Rows.Single(r => r.Package == "Bad");
        Assert.True(bad.IsSecurityFlagged);
        Assert.True(bad.IsPossibleMalware);
        Assert.Equal("Possible malware", bad.SecurityText);
        Assert.StartsWith("Possible malware: Reason for process-start.", bad.SecurityToolTip);
        Assert.Contains("and 2 more flags", bad.SecurityToolTip);
        var tool = library.Rows.Single(r => r.Package == "Tool");
        Assert.False(tool.IsSecurityFlagged);
        Assert.Equal("Clean plugins", tool.SecurityText);
        Assert.Equal("", library.Rows.Single(r => r.Package == "Before").SecurityText);
    }

    [Fact]
    public void The_Library_filter_shows_security_warnings_and_makes_a_chip()
    {
        var library = new LibrarySectionViewModel(new ListViewState { AllVersions = true }, () => Addon, _ => { });
        library.Load(Index());

        library.SecurityFilter = LibrarySectionViewModel.SecurityFilters.Single(o => o.Flagged);

        Assert.Equal(["Bad", "Link", "Old"], library.Rows.Select(r => r.Package).Order());
        Assert.Equal(1, library.ActiveFilterCount);
        var chip = Assert.Single(library.Chips);
        Assert.Equal("Security: security warning", chip.Label);

        library.SecurityFilter = LibrarySectionViewModel.SecurityFilters.Single(o => o.Verdict == SecurityVerdict.Clean);
        Assert.Equal(["Tool"], library.Rows.Select(r => r.Package));

        chip = Assert.Single(library.Chips);
        chip.Remove.Execute(null);
        Assert.Equal(6, library.Rows.Count);
        Assert.Equal(0, library.ActiveFilterCount);
    }

    [Fact]
    public void Sorting_by_security_puts_possible_malware_first()
    {
        var library = new LibrarySectionViewModel(new ListViewState { AllVersions = true }, () => Addon, _ => { });
        library.Load(Index());

        library.SortBy(LibrarySectionViewModel.SecurityColumn);

        Assert.Equal(["Bad", "Link", "Old", "Tool", "Plain", "Before"], library.Rows.Select(r => r.Package));
    }
}
