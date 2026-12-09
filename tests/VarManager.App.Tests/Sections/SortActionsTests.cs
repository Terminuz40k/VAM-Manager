using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.OwnContent;
using VarManager.Core.Settings;
using VarManager.Core.Shared;
using VarManager.Core.Sorting;
using VarManager.Core.User;

namespace VarManager.App.Tests.Sections;

/// <summary>
/// D16-1: Sort into folders from the Library (selection, folder), the detail pane (type, choice,
/// destination) and Cleanup (whole library); reclassify shows at once and moves nothing.
/// </summary>
public sealed class SortActionsTests : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\Archive";

    private readonly string _data = Path.Combine(Path.GetTempPath(), "vm-sort-" + Guid.NewGuid().ToString("N"));
    private readonly UserStore _user;
    private readonly List<(string Group, string[] Names)> _sorted = [];
    private readonly LibrarySectionViewModel _library;

    public SortActionsTests()
    {
        _user = new UserStore(_data);
        _user.Load();
        _library = new LibrarySectionViewModel(new ListViewState(), () => Addon, user: _user)
        {
            SortStager = (records, group) =>
            {
                _sorted.Add((group, records.Select(r => r.FullName!).Order().ToArray()));
                return Task.FromResult($"Staged {records.Count} moves");
            },
            // Where a sort would put it: AddonPackages\<type>\<creator>, worked out like the app does.
            SortPreviewer = record => new SortPreview(
                record.Location == PackageLocation.AddonPackages
                    ? $@"AddonPackages\{PackageTypeInfo.Of(record, false, _user.SortType(record.PackageId)).Type.Folder}\{record.Creator}"
                    : $@"Archive\{record.Creator}",
                false,
                null),
        };
        _library.Load(new PackageIndex(
        [
            Rec("Kestrel.Bob.1", PackageLocation.AddonPackages, hair: 1),
            Rec("Velvet.Dress.2", PackageLocation.AddonPackages, clothing: 1, folder: "Old"),
            Rec("Velvet.Skirt.1", PackageLocation.AddonPackages, clothing: 1, folder: @"Old\Deep"),
            Rec("Moss.Grove.3", PackageLocation.Archive, morphs: 2),
        ]));
    }

    public void Dispose()
    {
        if (Directory.Exists(_data))
            Directory.Delete(_data, recursive: true);
    }

    private static IndexRecord Rec(string fullName, PackageLocation location, int hair = 0, int clothing = 0, int morphs = 0, string? folder = null)
    {
        var name = fullName.Split('.');
        var root = location == PackageLocation.Archive ? Path.Combine(Archive, "misc") : folder is null ? Addon : Path.Combine(Addon, folder);
        return new IndexRecord
        {
            Path = Path.Combine(root, fullName + ".var"),
            Location = location,
            FullName = fullName,
            Creator = name[0],
            Package = name[1],
            Version = int.Parse(name[2]),
            Size = 1000,
            Content = new IndexContent { Hair = hair, Clothing = clothing, Morphs = morphs },
        };
    }

    private PackageRowViewModel Row(string package) => _library.Rows.Single(r => r.Package == package);

    [Fact]
    public void Rows_show_the_detected_type()
    {
        Assert.Equal("Hair", Row("Bob").TypeText);
        Assert.Equal("Clothing", Row("Dress").TypeText);
        Assert.Equal("Morphs", Row("Grove").TypeText);
        Assert.Equal("Hair (detected)", Row("Bob").TypeDetail);
    }

    [Fact]
    public void Reclassify_changes_the_type_shown_at_once_and_saves_it_and_detect_automatically_clears_it()
    {
        _library.Selection.Select([Row("Bob")]);
        Assert.Equal(@"Sort puts it in AddonPackages\Hair\Kestrel", Row("Bob").SortText);

        _library.SetTypeCommand.Execute("Clothing");

        Assert.Equal("Clothing", Row("Bob").TypeText);
        Assert.Equal("Clothing (your choice; detected: Hair)", Row("Bob").TypeDetail);
        Assert.Equal(@"Sort puts it in AddonPackages\Clothing\Kestrel", Row("Bob").SortText);
        Assert.Equal("Clothing", new Func<string?>(() => { var s = new UserStore(_data); s.Load(); return s.SortType("Kestrel.Bob"); })());
        Assert.Empty(_sorted);

        var detect = _library.TypeChoices.Single(c => c.Header == "Detect automatically");
        detect.Command.Execute(detect.Parameter);

        Assert.Equal("Hair (detected)", Row("Bob").TypeDetail);
        Assert.Null(_user.SortType("Kestrel.Bob"));
    }

    [Fact]
    public void The_type_menu_lists_every_type_then_detect_automatically()
    {
        Assert.Equal(
            PackageTypes.Current.Types.Select(t => t.Label).Append("Detect automatically"),
            _library.TypeChoices.Select(c => c.Header));
    }

    [Fact]
    public void The_detail_pane_shows_type_and_destination()
    {
        _library.Selection.Select([Row("Grove")]);

        var detail = Assert.IsType<PackageDetailViewModel>(_library.Detail);
        Assert.Equal("Morphs (detected)", detail.Row.TypeDetail);
        Assert.Equal(@"Sort puts it in Archive\Moss", detail.Row.SortText);
        Assert.True(_library.CanSortIntoFolders);
    }

    [Fact]
    public async Task Sort_takes_the_selected_installed_and_archived_packages()
    {
        _library.Selection.Select(_library.Rows);

        Assert.Equal("Sort 4 into folders", _library.SortButtonText);
        await _library.SortSelectedAsync();

        var (group, names) = Assert.Single(_sorted);
        Assert.Equal("Sort into folders \u00b7 4 selected packages", group);
        Assert.Equal(["Kestrel.Bob.1", "Moss.Grove.3", "Velvet.Dress.2", "Velvet.Skirt.1"], names);
        Assert.Equal("Staged 4 moves", _library.Notice);
    }

    [Fact]
    public async Task Sort_folder_takes_the_packages_in_the_chosen_folder()
    {
        Assert.False(_library.CanSortFolder);
        _library.IsFolderView = true;
        _library.SelectFolder("Old");

        Assert.True(_library.CanSortFolder);
        Assert.Equal("Sort folder Old into folders", _library.SortFolderText);
        await _library.SortFolderAsync();

        var (group, names) = Assert.Single(_sorted);
        Assert.Equal("Sort into folders \u00b7 folder Old", group);
        Assert.Contains("Velvet.Dress.2", names);
        Assert.DoesNotContain("Kestrel.Bob.1", names);
        Assert.DoesNotContain("Moss.Grove.3", names);
    }

    [Fact]
    public void Without_a_stager_sorting_is_not_offered()
    {
        var library = new LibrarySectionViewModel(new ListViewState(), () => Addon);
        library.Load(new PackageIndex([Rec("Kestrel.Bob.1", PackageLocation.AddonPackages, hair: 1)]));
        library.Selection.Select(library.Rows);

        Assert.False(library.CanSortIntoFolders);
        Assert.False(library.SortCommand.CanExecute(null));
    }

    [Fact]
    public async Task Cleanup_sorts_the_whole_library()
    {
        var calls = 0;
        var cleanup = new CleanupSectionViewModel(() => (new PackageIndex(), new OwnContentIndex(), _ => new LookVerdict(false, "", false)))
        {
            SortLibraryStager = () =>
            {
                calls++;
                return Task.FromResult("Staged 12 moves");
            },
        };

        Assert.True(cleanup.CanSortLibrary);
        Assert.True(cleanup.SortLibraryCommand.CanExecute(null));
        await cleanup.SortLibraryAsync();

        Assert.Equal(1, calls);
        Assert.Equal("Staged 12 moves", cleanup.Notice);
    }
}
