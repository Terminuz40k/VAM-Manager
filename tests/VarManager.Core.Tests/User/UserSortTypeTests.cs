using VarManager.Core.Data;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.User;

/// <summary>D16-1: a reclassification is kept in user.json as "sortType" by Creator.Package; additive and optional.</summary>
public class UserSortTypeTests : IDisposable
{
    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string DataFolder => _temp.Combine("VarManagerData");

    private string FilePath => Path.Combine(DataFolder, UserStore.FileName);

    private UserStore Store()
    {
        var store = new UserStore(DataFolder);
        store.Load();
        return store;
    }

    [Fact]
    public void A_type_is_saved_at_once_for_every_version_and_cleared_with_null()
    {
        var store = Store();
        var reported = new List<IReadOnlyCollection<string>>();
        store.Changed += (_, ids) => reported.Add(ids);

        store.SetSortType(["Kestrel.Bob", "Velvet.Noor"], " Clothing ");

        Assert.Equal(["Kestrel.Bob", "Velvet.Noor"], Assert.Single(reported));
        Assert.Equal("Clothing", Store().SortType("kestrel.bob"));
        Assert.Contains("\"sortType\": \"Clothing\"", File.ReadAllText(FilePath));

        store.SetSortType(["Kestrel.Bob", "Velvet.Noor"], null);

        Assert.Null(Store().SortType("Kestrel.Bob"));
        // Nothing else was set, so the packages leave the file.
        Assert.DoesNotContain("Kestrel.Bob", File.ReadAllText(FilePath));
    }

    [Fact]
    public void A_package_without_a_type_writes_no_sort_type_field()
    {
        Store().SetFavorite(["Kestrel.Bob"], true);

        Assert.DoesNotContain("sortType", File.ReadAllText(FilePath));
    }

    [Fact]
    public void A_user_json_from_0_9_7_loads_unchanged_and_keeps_everything_when_a_type_is_set()
    {
        Directory.CreateDirectory(DataFolder);
        File.Copy(Path.Combine(FindRepoRoot(), "tests", "Fixtures", "Data", "0.9.7", UserStore.FileName), FilePath);

        var store = new UserStore(DataFolder);
        Assert.Equal(DataFileLoadStatus.Loaded, store.Load().Status);
        Assert.Null(store.SortType("Kestrel.Hana"));
        var tags = store.Tags("Kestrel.Hana");
        var note = store.Note("Kestrel.Hana", 1);

        store.SetSortType(["Kestrel.Hana"], "Looks");

        var reloaded = Store();
        Assert.Equal("Looks", reloaded.SortType("Kestrel.Hana"));
        Assert.Equal(tags, reloaded.Tags("Kestrel.Hana"));
        Assert.Equal(note, reloaded.Note("Kestrel.Hana", 1));
    }

    [Fact]
    public void A_blank_hand_edited_type_is_dropped_and_an_unknown_one_is_kept()
    {
        Directory.CreateDirectory(DataFolder);
        File.WriteAllText(FilePath, """
            { "schemaVersion": 1, "packages": { "Kestrel.Bob": { "sortType": "  " }, "Velvet.Noor": { "sortType": "Vehicles", "rating": 2 } } }
            """);

        var store = Store();
        Assert.Null(store.SortType("Kestrel.Bob"));
        Assert.Equal("Vehicles", store.SortType("Velvet.Noor"));

        store.SetRating(["Velvet.Noor"], 3);

        Assert.Contains("\"sortType\": \"Vehicles\"", File.ReadAllText(FilePath));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root (VarManager.slnx) not found.");
    }
}
