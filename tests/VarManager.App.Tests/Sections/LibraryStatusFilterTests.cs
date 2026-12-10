using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Sections;

/// <summary>U2-5: the Healthy / Needs review dropdown next to the Library's search: the summary cards' filter by another way in.</summary>
public sealed class LibraryStatusFilterTests : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private static IndexRecord Rec(PackageLocation location, string fullName, bool unreadable = false, params string[] dependencies)
    {
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(location == PackageLocation.AddonPackages ? Addon : Archive, fullName + ".var"),
            Location = location,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = 1024,
            Unreadable = unreadable,
            Dependencies = dependencies,
            AllDependencies = dependencies,
        };
    }

    /// <summary>Healthy: Kestrel.Hana, Kestrel.Bob, Gale.Hat. Needs review: Kestrel.Look (missing dependency), Gale.Zip (unreadable).</summary>
    private LibrarySectionViewModel Library()
    {
        var user = new UserStore(_temp.Combine("VarManagerData"));
        user.Load();
        var library = new LibrarySectionViewModel(new ListViewState(), () => Addon, user: user);
        library.Load(new PackageIndex(
        [
            Rec(PackageLocation.AddonPackages, "Kestrel.Hana.1"),
            Rec(PackageLocation.AddonPackages, "Kestrel.Bob.1"),
            Rec(PackageLocation.AddonPackages, "Gale.Hat.1"),
            Rec(PackageLocation.AddonPackages, "Kestrel.Look.1", dependencies: "Moss.Gone.latest"),
            Rec(PackageLocation.AddonPackages, "Gale.Zip.1", unreadable: true),
        ]));
        return library;
    }

    private static IReadOnlyList<string> Names(LibrarySectionViewModel library) => library.Rows.Select(r => r.Record.FullName!).Order().ToList();

    private static SummaryCardViewModel Card(LibrarySectionViewModel library, string key) => library.Cards.Single(c => c.Key == key);

    private static StatusFilterOption Option(string? value) => LibrarySectionViewModel.StatusFilters.Single(o => o.Value == value);

    [Fact]
    public void The_dropdown_offers_all_healthy_and_needs_review_and_starts_on_all()
    {
        var library = Library();

        Assert.Equal(["All statuses", "Healthy", "Needs review"], LibrarySectionViewModel.StatusFilters.Select(o => o.Name));
        Assert.Same(Option(null), library.StatusFilterChoice);
        Assert.Equal(5, library.Rows.Count);
    }

    [Fact]
    public void Choosing_in_the_dropdown_filters_and_marks_the_card()
    {
        var library = Library();

        library.StatusFilterChoice = Option(LibrarySectionViewModel.NeedsReviewFilter);

        Assert.Equal(["Gale.Zip.1", "Kestrel.Look.1"], Names(library));
        Assert.Equal(LibrarySectionViewModel.NeedsReviewFilter, library.StatusFilter);
        Assert.True(Card(library, LibrarySectionViewModel.NeedsReviewCard).IsActive);
        Assert.False(Card(library, LibrarySectionViewModel.TotalCard).IsActive);
        Assert.Contains(library.Chips, c => c.Label == "Needs review");
        Assert.Equal(1, library.ActiveFilterCount);
    }

    [Fact]
    public void Clicking_a_card_changes_the_dropdown()
    {
        var library = Library();
        var changed = new List<string?>();
        library.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        Card(library, LibrarySectionViewModel.HealthyCard).Command!.Execute(null);

        Assert.Same(Option(LibrarySectionViewModel.HealthyFilter), library.StatusFilterChoice);
        Assert.Contains(nameof(LibrarySectionViewModel.StatusFilterChoice), changed);
        Assert.Equal(["Gale.Hat.1", "Kestrel.Bob.1", "Kestrel.Hana.1"], Names(library));

        Card(library, LibrarySectionViewModel.TotalCard).Command!.Execute(null);

        Assert.Same(Option(null), library.StatusFilterChoice);
        Assert.Equal(5, library.Rows.Count);
    }

    [Fact]
    public void The_status_filter_combines_with_search()
    {
        var library = Library();

        library.StatusFilterChoice = Option(LibrarySectionViewModel.HealthyFilter);
        library.SearchText = "Kestrel";

        Assert.Equal(["Kestrel.Bob.1", "Kestrel.Hana.1"], Names(library));

        library.StatusFilterChoice = Option(LibrarySectionViewModel.NeedsReviewFilter);

        Assert.Equal(["Kestrel.Look.1"], Names(library));
    }

    [Fact]
    public void The_status_filter_combines_with_the_other_filters()
    {
        var library = Library();

        library.StatusFilterChoice = Option(LibrarySectionViewModel.NeedsReviewFilter);
        library.UnreadableOnly = true;

        Assert.Equal(["Gale.Zip.1"], Names(library));
        Assert.Equal(2, library.ActiveFilterCount);

        library.StatusFilterChoice = Option(LibrarySectionViewModel.HealthyFilter);

        Assert.Empty(library.Rows);
    }

    [Fact]
    public void The_chip_and_clear_filters_reset_the_dropdown()
    {
        var library = Library();
        library.StatusFilterChoice = Option(LibrarySectionViewModel.NeedsReviewFilter);

        library.Chips.Single(c => c.Label == "Needs review").Remove.Execute(null);

        Assert.Same(Option(null), library.StatusFilterChoice);

        library.StatusFilterChoice = Option(LibrarySectionViewModel.HealthyFilter);
        library.UnreadableOnly = true;
        var changed = new List<string?>();
        library.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        library.ClearFiltersCommand.Execute(null);

        Assert.Same(Option(null), library.StatusFilterChoice);
        Assert.Contains(nameof(LibrarySectionViewModel.StatusFilterChoice), changed);
        Assert.True(Card(library, LibrarySectionViewModel.TotalCard).IsActive);
        Assert.Equal(5, library.Rows.Count);
    }

    [Fact]
    public void Choosing_null_counts_as_all_statuses()
    {
        var library = Library();
        library.StatusFilterChoice = Option(LibrarySectionViewModel.HealthyFilter);

        library.StatusFilterChoice = null!;

        Assert.Null(library.StatusFilter);
        Assert.Same(Option(null), library.StatusFilterChoice);
    }
}
