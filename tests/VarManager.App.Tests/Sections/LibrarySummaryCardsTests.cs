using System.Diagnostics;
using VarManager.App.Sections;
using VarManager.Core.Health;
using VarManager.Core.Index;
using VarManager.Core.Settings;
using VarManager.Core.User;
using VarManager.Fixtures;
using Xunit.Abstractions;

namespace VarManager.App.Tests.Sections;

/// <summary>U2-2: the Library's summary cards (Total packages, Library size, Healthy, Needs review) and their filters.</summary>
[Collection(TimingCollection.Name)]
public sealed class LibrarySummaryCardsTests(ITestOutputHelper output) : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";
    private const long MB = 1024 * 1024;

    private readonly TempDirectory _temp = new();
    private UserStore? _store;

    private UserStore _user
    {
        get
        {
            if (_store is null)
            {
                _store = new UserStore(_temp.Combine("VarManagerData"));
                _store.Load();
            }
            return _store;
        }
    }

    public void Dispose() => _temp.Dispose();

    private static IndexRecord Rec(PackageLocation location, string fullName, long size = MB, string folder = "", bool unreadable = false, params string[] dependencies)
    {
        var name = fullName.Split('.');
        var root = location == PackageLocation.AddonPackages ? Addon : Archive;
        return new IndexRecord
        {
            Path = Path.Combine(root, folder, fullName + ".var"),
            Location = location,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = size,
            Unreadable = unreadable,
            Dependencies = dependencies,
            AllDependencies = dependencies,
        };
    }

    /// <summary>
    /// Installed: two healthy packages, one that needs a missing package, an unreadable one and a package
    /// installed twice. Archived only: one healthy package. 7 files, 6 packages, 2 of them needing nothing.
    /// </summary>
    private static PackageIndex Index() => new(
    [
        Rec(PackageLocation.AddonPackages, "Kestrel.Hana.1"),
        Rec(PackageLocation.AddonPackages, "Gale.Bob.2", 2 * MB),
        Rec(PackageLocation.AddonPackages, "Wren.Look.1", dependencies: "Moss.Gone.latest"),
        Rec(PackageLocation.AddonPackages, "Broken.Zip.1", unreadable: true),
        Rec(PackageLocation.AddonPackages, "Lark.Dup.1"),
        Rec(PackageLocation.AddonPackages, "Lark.Dup.1", folder: "Sorted"),
        Rec(PackageLocation.Archive, "Moss.Grove.1", 4 * MB),
    ]);

    private LibrarySectionViewModel Library(PackageIndex? index = null)
    {
        var library = new LibrarySectionViewModel(new ListViewState(), () => Addon, user: _user);
        library.Load(index ?? Index());
        return library;
    }

    private static SummaryCardViewModel Card(LibrarySectionViewModel library, string key) => library.Cards.Single(c => c.Key == key);

    private static string Value(LibrarySectionViewModel library, string key) => Card(library, key).Value;

    private static IReadOnlyList<string> Names(LibrarySectionViewModel library) => library.Rows.Select(r => r.Record.FullName!).Order().ToList();

    [Fact]
    public void The_cards_count_packages_size_healthy_and_needs_review_from_the_index()
    {
        var library = Library();

        Assert.Equal([LibrarySectionViewModel.TotalCard, LibrarySectionViewModel.SizeCard, LibrarySectionViewModel.HealthyCard, LibrarySectionViewModel.NeedsReviewCard],
            library.Cards.Select(c => c.Key));
        Assert.Equal(["Total packages", "Library size", "Healthy", "Needs review"], library.Cards.Select(c => c.Caption));
        Assert.Equal("6", Value(library, LibrarySectionViewModel.TotalCard));
        Assert.Equal(library.TotalCount.ToString("N0"), Value(library, LibrarySectionViewModel.TotalCard));
        Assert.Equal(Formatting.Bytes(11 * MB), Value(library, LibrarySectionViewModel.SizeCard));
        // Hana, Bob and the archived Grove; Wren (missing), Broken (unreadable) and Dup (installed twice) need review.
        Assert.Equal("3", Value(library, LibrarySectionViewModel.HealthyCard));
        Assert.Equal("3", Value(library, LibrarySectionViewModel.NeedsReviewCard));
        Assert.Equal("Needs review: 3", Card(library, LibrarySectionViewModel.NeedsReviewCard).AutomationName);
        Assert.False(Card(library, LibrarySectionViewModel.SizeCard).IsClickable);
    }

    [Fact]
    public void The_cards_follow_the_location_filter_and_every_version()
    {
        var library = Library();

        library.ShowInstalledOnly = true;
        Assert.Equal("5", Value(library, LibrarySectionViewModel.TotalCard));
        Assert.Equal(Formatting.Bytes(7 * MB), Value(library, LibrarySectionViewModel.SizeCard));
        Assert.Equal("2", Value(library, LibrarySectionViewModel.HealthyCard));
        Assert.Equal("3", Value(library, LibrarySectionViewModel.NeedsReviewCard));

        library.ShowArchivedOnly = true;
        Assert.Equal("1", Value(library, LibrarySectionViewModel.TotalCard));
        Assert.Equal("1", Value(library, LibrarySectionViewModel.HealthyCard));
        Assert.Equal("0", Value(library, LibrarySectionViewModel.NeedsReviewCard));

        // Every version: files, not packages; both Dup copies count.
        library.ShowAllLocations = true;
        library.AllVersions = true;
        Assert.Equal("7", Value(library, LibrarySectionViewModel.TotalCard));
        Assert.Equal("4", Value(library, LibrarySectionViewModel.NeedsReviewCard));
        Assert.Equal("3", Value(library, LibrarySectionViewModel.HealthyCard));
    }

    [Fact]
    public void Search_and_other_filters_do_not_change_the_cards()
    {
        var library = Library();

        library.SearchText = "Hana";
        library.FavoritesOnly = true;

        Assert.Equal("6", Value(library, LibrarySectionViewModel.TotalCard));
        Assert.Equal("3", Value(library, LibrarySectionViewModel.NeedsReviewCard));
    }

    [Fact]
    public void The_cards_update_after_a_refresh()
    {
        var library = Library();
        // The next Refresh found the missing package and a new healthy one.
        library.Load(new PackageIndex(Index().Records.Concat(
        [
            Rec(PackageLocation.AddonPackages, "Moss.Gone.1"),
            Rec(PackageLocation.AddonPackages, "Finch.New.1", 3 * MB),
        ])));

        Assert.Equal("8", Value(library, LibrarySectionViewModel.TotalCard));
        Assert.Equal(Formatting.Bytes(15 * MB), Value(library, LibrarySectionViewModel.SizeCard));
        Assert.Equal("6", Value(library, LibrarySectionViewModel.HealthyCard));
        Assert.Equal("2", Value(library, LibrarySectionViewModel.NeedsReviewCard));
    }

    [Fact]
    public void Needs_review_filters_the_list_and_Total_clears_it()
    {
        var library = Library();
        Assert.True(Card(library, LibrarySectionViewModel.TotalCard).IsActive);

        Card(library, LibrarySectionViewModel.NeedsReviewCard).Command!.Execute(null);

        Assert.Equal(LibrarySectionViewModel.NeedsReviewFilter, library.StatusFilter);
        Assert.Equal(["Broken.Zip.1", "Lark.Dup.1", "Wren.Look.1"], Names(library));
        Assert.True(Card(library, LibrarySectionViewModel.NeedsReviewCard).IsActive);
        Assert.False(Card(library, LibrarySectionViewModel.TotalCard).IsActive);
        Assert.Contains(library.Chips, c => c.Label == "Needs review");
        Assert.Equal(1, library.ActiveFilterCount);

        Card(library, LibrarySectionViewModel.TotalCard).Command!.Execute(null);

        Assert.Null(library.StatusFilter);
        Assert.Equal(6, library.Rows.Count);
        Assert.True(Card(library, LibrarySectionViewModel.TotalCard).IsActive);
        Assert.False(Card(library, LibrarySectionViewModel.NeedsReviewCard).IsActive);
        Assert.Empty(library.Chips);
    }

    [Fact]
    public void Healthy_filters_the_list_and_clicking_it_again_turns_it_off()
    {
        var library = Library();
        var healthy = Card(library, LibrarySectionViewModel.HealthyCard);

        healthy.Command!.Execute(null);
        Assert.Equal(["Gale.Bob.2", "Kestrel.Hana.1", "Moss.Grove.1"], Names(library));
        Assert.True(healthy.IsActive);
        Assert.Equal(library.Rows.Count.ToString("N0"), healthy.Value);

        healthy.Command.Execute(null);
        Assert.Null(library.StatusFilter);
        Assert.False(healthy.IsActive);
        Assert.Equal(6, library.Rows.Count);
    }

    [Fact]
    public void Clear_filters_also_clears_the_card_filter()
    {
        var library = Library();
        library.StatusFilter = LibrarySectionViewModel.NeedsReviewFilter;

        library.ClearFiltersCommand.Execute(null);

        Assert.Null(library.StatusFilter);
        Assert.True(Card(library, LibrarySectionViewModel.TotalCard).IsActive);
        Assert.Equal(6, library.Rows.Count);
    }

    [Fact]
    public void Problems_ignored_in_the_health_check_do_not_count()
    {
        var library = Library();
        library.StatusFilter = LibrarySectionViewModel.NeedsReviewFilter;

        _user.SetHealthIgnored(
        [
            HealthCheck.KeyOf(HealthProblemTypes.MissingDependency, "Moss.Gone.latest"),
            HealthCheck.KeyOf(HealthProblemTypes.Duplicate, "Lark.Dup.1"),
        ], ignored: true);

        Assert.Equal("1", Value(library, LibrarySectionViewModel.NeedsReviewCard));
        Assert.Equal("5", Value(library, LibrarySectionViewModel.HealthyCard));
        Assert.Equal(["Broken.Zip.1"], Names(library));

        // A Library opened later reads the same ignore list.
        var reopened = Library();
        Assert.Equal("1", Value(reopened, LibrarySectionViewModel.NeedsReviewCard));
    }

    [Fact]
    public void The_cards_go_two_to_a_row_on_a_narrow_window()
    {
        var library = Library();
        Assert.Equal(4, library.CardColumns);

        library.CardsWidth = 600;
        Assert.Equal(2, library.CardColumns);

        library.CardsWidth = 1200;
        Assert.Equal(4, library.CardColumns);
    }

    [Fact]
    public void A_package_is_healthy_only_when_none_of_its_versions_needs_review()
    {
        // Hana 1 needs a missing package, Hana 2 doesn't; both installed, so one row per package shows Hana 2.
        var library = Library(new PackageIndex(
        [
            Rec(PackageLocation.AddonPackages, "Kestrel.Hana.1", dependencies: "Moss.Gone.latest"),
            Rec(PackageLocation.AddonPackages, "Kestrel.Hana.2"),
            Rec(PackageLocation.AddonPackages, "Gale.Bob.1"),
        ]));

        Assert.Equal("2", Value(library, LibrarySectionViewModel.TotalCard));
        Assert.Equal("1", Value(library, LibrarySectionViewModel.NeedsReviewCard));
        Assert.Equal("1", Value(library, LibrarySectionViewModel.HealthyCard));

        library.StatusFilter = LibrarySectionViewModel.HealthyFilter;
        Assert.Equal(["Gale.Bob.1"], Names(library));

        library.StatusFilter = LibrarySectionViewModel.NeedsReviewFilter;
        Assert.Equal(["Kestrel.Hana.1"], Names(library));
        Assert.Equal("Needs review: Missing dependencies", library.Rows[0].ReviewText);
        Assert.Contains("Needs review: Missing dependencies", library.Rows[0].ToolTip);

        // Every version: files, so the healthy Hana 2 counts as healthy.
        library.StatusFilter = LibrarySectionViewModel.HealthyFilter;
        library.AllVersions = true;
        Assert.Equal(["Gale.Bob.1", "Kestrel.Hana.2"], Names(library));
        Assert.Equal("2", Value(library, LibrarySectionViewModel.HealthyCard));
    }

    [Fact]
    public void Duplicates_say_why_they_need_review()
    {
        var library = Library();

        var dup = library.Rows.Single(r => r.Record.FullName == "Lark.Dup.1");
        Assert.True(dup.IsDuplicate);
        Assert.Equal("Needs review: Duplicates", dup.ReviewText);
        Assert.False(library.Rows.Single(r => r.Record.FullName == "Wren.Look.1").IsDuplicate);
        Assert.Equal("", library.Rows.Single(r => r.Record.FullName == "Kestrel.Hana.1").ReviewText);
    }

    [Fact]
    public void Kept_looks_count_only_while_the_Keep_folder_is_shown()
    {
        var kept = new IndexRecord
        {
            Path = @"D:\VaM Keep\Kestrel.Kept.1.var",
            Location = PackageLocation.Keep,
            FullName = "Kestrel.Kept.1",
            Creator = "Kestrel",
            Package = "Kept",
            Version = 1,
            Size = 8 * MB,
        };
        var library = Library(new PackageIndex([.. Index().Records, kept]));

        Assert.Equal("6", Value(library, LibrarySectionViewModel.TotalCard));
        Assert.Equal(Formatting.Bytes(11 * MB), Value(library, LibrarySectionViewModel.SizeCard));

        library.ShowKept = true;
        Assert.Equal("7", Value(library, LibrarySectionViewModel.TotalCard));
        Assert.Equal(Formatting.Bytes(19 * MB), Value(library, LibrarySectionViewModel.SizeCard));
        Assert.Equal("4", Value(library, LibrarySectionViewModel.HealthyCard));

        library.ShowKeptOnly = true;
        Assert.Equal("1", Value(library, LibrarySectionViewModel.TotalCard));
    }

    [Fact]
    public void The_cards_stay_four_wide_at_exactly_the_narrow_width_and_before_the_view_reports_one()
    {
        var library = Library();

        library.CardsWidth = LibrarySectionViewModel.NarrowCardsWidth;
        Assert.Equal(4, library.CardColumns);

        library.CardsWidth = LibrarySectionViewModel.NarrowCardsWidth - 1;
        Assert.Equal(2, library.CardColumns);

        library.CardsWidth = 0;
        Assert.Equal(4, library.CardColumns);
    }

    [Fact]
    public void Looks_has_no_cards()
    {
        var looks = new LibrarySectionViewModel(new ListViewState(), () => Addon, looks: _ => new Core.Shared.LookVerdict(true, "", false), looksOnly: true, user: _user);
        looks.Load(Index());

        Assert.False(looks.HasCards);
        Assert.Empty(looks.Cards);
    }

    [Fact]
    public void Open_Inbox_asks_the_shell_for_the_Inbox()
    {
        var library = Library();
        string? asked = null;
        library.NavigateRequested += (_, key) => asked = key;

        library.OpenInboxCommand.Execute(null);

        Assert.Equal(InboxSectionViewModel.SectionKey, asked);
    }

    [Fact]
    public void The_cards_add_little_to_a_refresh_of_ten_thousand_packages()
    {
        // Every tenth package needs one that isn't there; a hundred others are installed twice.
        var records = Enumerable.Range(0, 10_000).Select(i => Rec(PackageLocation.AddonPackages, $"Creator{i % 400}.Package{i:D5}.1",
            folder: $"F{i % 9}", dependencies: i % 10 == 0 ? [$"Nobody.Gone{i}.latest"] : [$"Creator{(i + 1) % 400}.Package{(i + 1) % 10_000:D5}.latest"])).ToList();
        records.AddRange(Enumerable.Range(0, 100).Select(i => Rec(PackageLocation.AddonPackages, $"Creator{(i * 100 + 1) % 400}.Package{i * 100 + 1:D5}.1", folder: "Copies")));
        var index = new PackageIndex(records);
        var library = Library(index);

        var graph = new DependencyGraph(index);
        var watch = Stopwatch.StartNew();
        var paths = HealthCheck.PackagesNeedingReview(new HealthInputs { Index = index, Graph = graph, Ignored = _user.HealthIgnored() });
        var check = watch.ElapsedMilliseconds;
        watch.Restart();
        library.Load(index);
        var load = watch.ElapsedMilliseconds;
        output.WriteLine($"Per-package health check: {check} ms; whole Library load with the cards: {load} ms.");

        Assert.Equal(10_000.ToString("N0"), Value(library, LibrarySectionViewModel.TotalCard));
        // 1,000 packages miss a dependency; 100 are installed twice (200 files).
        Assert.Equal(1_200, paths.Count);
        Assert.Equal(1_100.ToString("N0"), Value(library, LibrarySectionViewModel.NeedsReviewCard));
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
            Assert.True(check < 300, $"per-package health check {check} ms");
    }
}
