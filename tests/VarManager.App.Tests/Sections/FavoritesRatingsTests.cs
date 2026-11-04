using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;
using VarManager.Core.User;

namespace VarManager.App.Tests.Sections;

/// <summary>D7-1: favorites and ratings, kept per Creator.Package and applied at once.</summary>
public sealed class FavoritesRatingsTests : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private readonly string _data = Path.Combine(Path.GetTempPath(), "vm-marks-" + Guid.NewGuid().ToString("N"));
    private readonly UserStore _user;
    private readonly LibrarySectionViewModel _library;

    public FavoritesRatingsTests()
    {
        _user = new UserStore(_data);
        _user.Load();
        _library = Section(_user);
        _library.Load(Index("Kestrel.Hana.1", "Velvet.Noor.1", "Gale.Bob.3"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_data))
            Directory.Delete(_data, recursive: true);
    }

    private static LibrarySectionViewModel Section(UserStore user) => new(new ListViewState(), () => Addon, user: user);

    private static PackageIndex Index(params string[] fullNames) => new(fullNames.Select(fullName =>
    {
        var name = fullName.Split('.');
        return new IndexRecord
        {
            Path = Path.Combine(Addon, fullName + ".var"),
            Location = PackageLocation.AddonPackages,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = 1000,
        };
    }));

    private static PackageRowViewModel Row(LibrarySectionViewModel vm, string package) => vm.Rows.Single(r => r.Package == package);

    private void Select(params string[] packages)
    {
        _library.Selection.Clear();
        _library.Selection.Select(packages.Select(p => Row(_library, p)));
    }

    [Fact]
    public void Favorite_and_rating_show_on_the_row_and_in_other_sections_at_once()
    {
        var looks = Section(_user);
        looks.Load(Index("Kestrel.Hana.1"));
        Select("Hana");

        _library.ToggleFavorite();
        _library.SetRating(4);

        Assert.True(Row(_library, "Hana").IsFavorite);
        Assert.Equal("♥", Row(_library, "Hana").FavoriteText);
        Assert.Equal("★★★★☆", Row(_library, "Hana").RatingText);
        Assert.True(Row(looks, "Hana").IsFavorite);
        Assert.Equal(4, Row(looks, "Hana").Rating);
        Assert.Equal("", Row(_library, "Noor").RatingText);
    }

    [Fact]
    public void Toggling_several_makes_them_all_favorites_unless_they_all_are()
    {
        Select("Hana");
        _library.ToggleFavorite();
        Select("Hana", "Noor");

        _library.ToggleFavorite();
        Assert.True(Row(_library, "Hana").IsFavorite && Row(_library, "Noor").IsFavorite);

        _library.ToggleFavorite();
        Assert.False(Row(_library, "Hana").IsFavorite || Row(_library, "Noor").IsFavorite);
    }

    [Fact]
    public void Zero_clears_the_rating_and_a_pane_star_clicked_again_clears_it_too()
    {
        Select("Hana");
        _library.SetRating(3);
        _library.SetRating(0);
        Assert.Equal(0, Row(_library, "Hana").Rating);

        _library.RateCommand.Execute(2);
        Assert.Equal(2, Row(_library, "Hana").Rating);
        Assert.True(Row(_library, "Hana").Stars[1].Filled);
        Assert.False(Row(_library, "Hana").Stars[2].Filled);

        _library.RateCommand.Execute("2");
        Assert.Equal(0, Row(_library, "Hana").Rating);
    }

    [Fact]
    public void Kept_when_a_new_version_of_the_package_is_indexed()
    {
        Select("Hana");
        _library.ToggleFavorite();
        _library.SetRating(5);

        // A restart with version 2 instead of 1.
        var user = new UserStore(_data);
        user.Load();
        var library = Section(user);
        library.Load(Index("Kestrel.Hana.2"));

        Assert.True(Row(library, "Hana").IsFavorite);
        Assert.Equal(5, Row(library, "Hana").Rating);
    }

    [Fact]
    public void Filterable_by_favorites_and_by_lowest_rating()
    {
        Select("Hana");
        _library.ToggleFavorite();
        _library.SetRating(2);
        Select("Noor");
        _library.SetRating(4);

        _library.FavoritesOnly = true;
        Assert.Equal(["Hana"], _library.Rows.Select(r => r.Package));
        Assert.Contains("Favorites", _library.Chips.Select(c => c.Label));

        _library.FavoritesOnly = false;
        _library.RatingFilter = LibrarySectionViewModel.RatingFilters.Single(o => o.Min == 3);
        Assert.Equal(["Noor"], _library.Rows.Select(r => r.Package));
        Assert.Equal("Rating: ★★★ or more", Assert.Single(_library.Chips).Label);

        _library.ClearFiltersCommand.Execute(null);
        Assert.Equal(3, _library.Rows.Count);
    }

    [Fact]
    public void A_package_that_stops_matching_the_filter_leaves_the_list_at_once()
    {
        Select("Hana");
        _library.ToggleFavorite();
        _library.FavoritesOnly = true;
        Select("Hana");

        _library.ToggleFavorite();

        Assert.Empty(_library.Rows);
    }

    [Fact]
    public void Sorting_by_rating_puts_the_highest_first()
    {
        Select("Bob");
        _library.SetRating(5);
        Select("Noor");
        _library.SetRating(2);

        _library.SortBy(LibrarySectionViewModel.RatingColumn);

        Assert.Equal(["Bob", "Noor", "Hana"], _library.Rows.Select(r => r.Package));
    }

    [Fact]
    public void Without_a_user_store_the_marks_are_off() =>
        Assert.False(new LibrarySectionViewModel(new ListViewState(), () => Addon).HasMarks);
}
