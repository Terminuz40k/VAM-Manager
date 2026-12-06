using VarManager.Core.Shared;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.User;

public class UserStoreTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private UserStore Store()
    {
        var store = new UserStore(_temp.Combine("VarManagerData"));
        store.Load();
        return store;
    }

    [Fact]
    public void A_change_to_several_packages_saves_once_and_reports_them_once()
    {
        var store = Store();
        var reported = new List<IReadOnlyCollection<string>>();
        store.Changed += (_, ids) => reported.Add(ids);

        store.SetFavorite(["Kestrel.Hana", "kestrel.hana", "Velvet.Noor"], true);

        Assert.Equal(["Kestrel.Hana", "Velvet.Noor"], Assert.Single(reported));
        Assert.True(Store().IsFavorite("KESTREL.HANA"));
    }

    [Fact]
    public void A_hidden_look_is_saved_and_unhiding_leaves_no_record()
    {
        var store = Store();

        store.SetHidden(["Kestrel.Hana"], true);
        Assert.True(Store().IsHidden("kestrel.hana"));
        Assert.False(Store().IsHidden("Velvet.Noor"));

        store.SetHidden(["Kestrel.Hana"], false);
        Assert.False(Store().IsHidden("Kestrel.Hana"));
        Assert.DoesNotContain("Kestrel.Hana", File.ReadAllText(_temp.Combine("VarManagerData", "user.json")));
    }

    [Fact]
    public void Ratings_are_kept_between_0_and_5()
    {
        var store = Store();

        store.SetRating(["A.B"], 9);
        Assert.Equal(5, store.Rating("A.B"));

        store.SetRating(["A.B"], -1);
        Assert.Equal(0, store.Rating("A.B"));
    }

    [Fact]
    public void A_package_with_nothing_set_is_left_out_of_the_file()
    {
        var store = Store();
        store.SetRating(["A.B"], 3);
        store.SetLookOverride("A.B", LookOverride.Look);

        store.SetRating(["A.B"], 0);
        Assert.Single(Store().LoadResult!.Value.Packages);
        store.SetLookOverride("A.B", LookOverride.None);

        Assert.Empty(Store().LoadResult!.Value.Packages);
        Assert.Equal(0, store.Rating(null));
    }

    [Fact]
    public void Switching_the_bloat_badge_off_is_kept_per_package()
    {
        var store = Store();

        store.SetBundleAccepted("A.B", true);

        var reloaded = Store();
        Assert.True(reloaded.BundleAccepted("A.B"));
        Assert.False(reloaded.BundleAccepted("A.C"));
        store.SetBundleAccepted("A.B", false);
        Assert.Empty(Store().LoadResult!.Value.Packages);
    }
}
