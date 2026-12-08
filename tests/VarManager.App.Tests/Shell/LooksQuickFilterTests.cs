using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Index;
using VarManager.Core.Settings;

namespace VarManager.App.Tests.Shell;

/// <summary>U1-2: the quick location filters as sub-entries under Looks in the sidebar.</summary>
public sealed class LooksQuickFilterTests
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";
    private const string Inbox = @"D:\Downloads";
    private const string Keep = @"D:\VaM Keep";

    private sealed class StubSection(string key, bool pinned = false) : SectionViewModel(key, key, "", pinned);

    private static IndexRecord Rec(string root, PackageLocation location, string fullName)
    {
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(root, fullName + ".var"),
            Location = location,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = 1000,
            Content = new IndexContent { AppearancePresets = 1 },
        };
    }

    private static LibrarySectionViewModel Looks(params IndexRecord[] records)
    {
        var looks = new LibrarySectionViewModel(new ListViewState(), () => Addon, looks: r => LookDetection.For(r), looksOnly: true);
        looks.Load(new PackageIndex(records));
        return looks;
    }

    private static readonly IndexRecord[] Mixed =
    [
        Rec(Addon, PackageLocation.AddonPackages, "Kestrel.Hana.1"),
        Rec(Addon, PackageLocation.AddonPackages, "Kestrel.Hana.2"), // two versions, one look
        Rec(Addon, PackageLocation.AddonPackages, "Pike.Ivy.1"),
        Rec(Archive, PackageLocation.Archive, "Pike.Ivy.1"), // installed and archived
        Rec(Archive, PackageLocation.Archive, "Moss.Grove.1"),
        Rec(Inbox, PackageLocation.Inbox, "Wren.Lark.1"),
        // Kept, with its archive copy.
        Rec(Keep, PackageLocation.Keep, "Velvet.Noor.1"),
        Rec(Archive, PackageLocation.Archive, "Velvet.Noor.1"),
    ];

    private static SidebarSubEntryViewModel Entry(LibrarySectionViewModel looks, string title) =>
        looks.SubEntries.Single(e => e.Title == title);

    private static ShellViewModel Shell(LibrarySectionViewModel looks, out SectionViewModel library)
    {
        library = new StubSection(LibrarySectionViewModel.SectionKey);
        return new ShellViewModel([library, looks, new StubSection(SettingsSectionViewModel.SectionKey, pinned: true)], new UiState(), "status");
    }

    [Fact]
    public void Looks_lists_Installed_Kept_Archived_All_and_other_sections_none()
    {
        var looks = Looks(Mixed);
        Assert.Equal(["Installed", "Kept", "Archived", "All"], looks.SubEntries.Select(e => e.Title));
        Assert.True(looks.HasSubEntries);

        var library = new LibrarySectionViewModel(new ListViewState(), () => Addon);
        Assert.Empty(library.SubEntries);
        Assert.False(library.HasSubEntries);
    }

    [Fact]
    public void Each_sub_entry_counts_the_looks_its_filter_lists()
    {
        var looks = Looks(Mixed);

        Assert.Equal(2, Entry(looks, "Installed").Count); // Hana (two versions) and Ivy
        Assert.Equal(1, Entry(looks, "Kept").Count);
        Assert.Equal(2, Entry(looks, "Archived").Count); // Grove and Ivy; Noor is kept
        Assert.Equal(4, Entry(looks, "All").Count); // Hana, Ivy, Grove, Lark

        foreach (var entry in looks.SubEntries)
        {
            entry.Choose();
            Assert.Equal(entry.Count, looks.Rows.Count);
        }
    }

    [Fact]
    public void Counts_follow_a_reload()
    {
        var looks = Looks(Mixed);
        looks.Load(new PackageIndex([Rec(Addon, PackageLocation.AddonPackages, "Kestrel.Hana.1")]));

        Assert.Equal(1, Entry(looks, "Installed").Count);
        Assert.Equal(0, Entry(looks, "Archived").Count);
        Assert.Equal(1, Entry(looks, "All").Count);
    }

    [Fact]
    public void Kept_shows_only_while_something_is_kept()
    {
        var looks = Looks(Mixed);
        Assert.True(Entry(looks, "Kept").IsVisible);

        var raised = false;
        Entry(looks, "Kept").PropertyChanged += (_, e) => raised |= e.PropertyName == nameof(SidebarSubEntryViewModel.IsVisible);
        looks.Load(new PackageIndex([Rec(Addon, PackageLocation.AddonPackages, "Kestrel.Hana.1")]));

        Assert.False(Entry(looks, "Kept").IsVisible);
        Assert.True(raised);
    }

    [Fact]
    public void A_sub_entry_opens_Looks_with_its_filter_pressed_in_the_toolbar()
    {
        var looks = Looks(Mixed);
        var shell = Shell(looks, out var library);
        shell.SelectedSection = library;

        Entry(looks, "Archived").Choose();

        Assert.Same(looks, shell.SelectedSection);
        Assert.True(looks.ShowArchivedOnly);
        Assert.False(looks.ShowAllLocations);
        Assert.Equal(["Grove", "Ivy"], looks.Rows.Select(r => r.Package).Order());
        Assert.True(Entry(looks, "Archived").IsActive);
        Assert.False(Entry(looks, "All").IsActive);

        Entry(looks, "Kept").Choose();
        Assert.True(looks.ShowKeptOnly);
        Assert.Equal("Noor", Assert.Single(looks.Rows).Package);

        Entry(looks, "Installed").Choose();
        Assert.True(looks.ShowInstalledOnly);

        Entry(looks, "All").Choose();
        Assert.True(looks.ShowAllLocations);
        Assert.Equal(4, looks.Rows.Count);
    }

    [Fact]
    public void Choosing_a_filter_in_the_toolbar_highlights_the_matching_sub_entry()
    {
        var looks = Looks(Mixed);
        var shell = Shell(looks, out _);
        shell.SelectedSection = looks;
        Assert.Equal(["All"], looks.SubEntries.Where(e => e.IsActive).Select(e => e.Title));

        var raised = new List<string>();
        foreach (var entry in looks.SubEntries)
            entry.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(SidebarSubEntryViewModel.IsActive)) raised.Add(((SidebarSubEntryViewModel)_!).Title); };

        looks.ShowInstalledOnly = true; // the toolbar button
        Assert.Equal(["Installed"], looks.SubEntries.Where(e => e.IsActive).Select(e => e.Title));
        Assert.Contains("Installed", raised);
        Assert.Contains("All", raised);

        looks.ShowKeptOnly = true;
        Assert.Equal(["Kept"], looks.SubEntries.Where(e => e.IsActive).Select(e => e.Title));

        // A mix from the Filters panel matches no preset, so nothing is highlighted.
        looks.ShowArchive = true;
        Assert.DoesNotContain(looks.SubEntries, e => e.IsActive);
    }

    [Fact]
    public void Nothing_is_highlighted_while_another_section_is_open()
    {
        var looks = Looks(Mixed);
        var shell = Shell(looks, out var library);
        shell.SelectedSection = looks;
        Assert.True(Entry(looks, "All").IsActive);

        var raised = false;
        Entry(looks, "All").PropertyChanged += (_, e) => raised |= e.PropertyName == nameof(SidebarSubEntryViewModel.IsActive);
        shell.SelectedSection = library;

        Assert.True(raised);
        Assert.DoesNotContain(looks.SubEntries, e => e.IsActive);
    }

    [Fact]
    public void Hidden_looks_are_counted_only_while_they_are_shown()
    {
        var data = Path.Combine(Path.GetTempPath(), "vm-u12-" + Guid.NewGuid().ToString("N"));
        try
        {
            var user = new VarManager.Core.User.UserStore(data);
            user.Load();
            var looks = new LibrarySectionViewModel(new ListViewState(), () => Addon, looks: r => LookDetection.For(r, user), looksOnly: true, user: user);
            looks.Load(new PackageIndex(Mixed));
            Assert.Equal(2, Entry(looks, "Installed").Count);

            user.SetHidden(["Kestrel.Hana"], true);
            Assert.Equal(1, Entry(looks, "Installed").Count);
            Assert.Equal(3, Entry(looks, "All").Count);

            looks.ShowHidden = true;
            Assert.Equal(2, Entry(looks, "Installed").Count);
        }
        finally
        {
            if (Directory.Exists(data))
                Directory.Delete(data, recursive: true);
        }
    }
}
