using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Assets;
using VarManager.Core.Files;
using VarManager.Core.Health;
using VarManager.Core.Inbox;
using VarManager.Core.Index;
using VarManager.Core.Logging;
using VarManager.Core.Packages;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.Strip;
using VarManager.Core.User;

namespace VarManager.App.Tests.Sections;

/// <summary>
/// U2-4: the detail pane's header and tabs: the remembered tab, the Dependencies count, the health line,
/// navigation from dependency and used-by entries, the multi-selection summary, and an inventory of what
/// each screen's pane still offers (Library, Looks, Assets, Inbox).
/// </summary>
public sealed class DetailPaneTabsTests : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages";
    private const string Archive = @"D:\VAM backup";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "vm-detail-tabs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    private static IndexRecord Rec(string root, string fullName, string[]? deps = null, PackageLocation location = PackageLocation.AddonPackages,
        IndexContent? content = null, string? license = null, string? description = null)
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
            Dependencies = deps ?? [],
            AllDependencies = deps ?? [],
            Content = content,
            LicenseType = license,
            Description = description,
        };
    }

    private static PackageIndex Index() => new(
    [
        Rec(Addon, "Scene.Main.1", ["Velvet.Noor.latest", "Gone.Pkg.1", "Kept.Away.2"], content: new IndexContent { Scenes = [new IndexScene("Saves/scene/a.json", 2)], Hair = 3 }),
        Rec(Addon, "Velvet.Noor.2", content: new IndexContent { AppearancePresets = 1 }, license: "CC BY", description: "A look"),
        Rec(Addon, "Other.User.1", ["Velvet.Noor.2"]),
        Rec(Archive, "Kept.Away.2", location: PackageLocation.Archive),
    ]);

    private static LibrarySectionViewModel Library(UserStore? user = null, bool looksOnly = false)
    {
        var vm = new LibrarySectionViewModel(new ListViewState(), () => Addon, _ => { }, _ => { },
            looks: r => new Core.Shared.LookVerdict(r.Package == "Noor", "", false), looksOnly: looksOnly, user: user);
        vm.Load(Index());
        return vm;
    }

    private static PackageDetailViewModel Select(LibrarySectionViewModel vm, string package)
    {
        vm.Selection.Click(vm.Rows.Single(r => r.Package == package), ctrl: false, shift: false);
        return Assert.IsType<PackageDetailViewModel>(vm.Detail);
    }

    // ------------------------------ The remembered tab ------------------------------

    [Fact]
    public void The_chosen_tab_is_kept_in_the_UI_state_and_restored_from_it()
    {
        var ui = new UiState();
        var pane = new DetailPaneState(ui);
        Assert.Equal(DetailPaneState.Overview, pane.Tab);

        pane.TabIndex = 1;

        Assert.Equal("dependencies", ui.DetailTab);
        var restored = new DetailPaneState(ui);
        Assert.Equal(1, restored.TabIndex);
        Assert.Equal(DetailPaneState.Dependencies, restored.Tab);
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("contents", 2)]
    [InlineData("CONTENTS", 2)]
    [InlineData("something newer", 0)]
    public void A_saved_tab_opens_its_tab_and_anything_else_opens_Overview(string? saved, int expected)
    {
        Assert.Equal(expected, new DetailPaneState(new UiState { DetailTab = saved }).TabIndex);
    }

    [Fact]
    public void A_tab_control_being_taken_down_doesnt_change_the_choice()
    {
        var ui = new UiState { DetailTab = DetailPaneState.Contents };
        var pane = new DetailPaneState(ui);

        pane.TabIndex = -1;
        pane.TabIndex = 7;

        Assert.Equal(DetailPaneState.Contents, ui.DetailTab);
    }

    [Fact]
    public void Every_screen_shares_the_shells_tab_so_the_next_package_opens_on_the_same_tab()
    {
        var ui = new UiState();
        var library = Library();
        var looks = Library(looksOnly: true);
        var shell = new ShellViewModel([library, looks], ui, "");
        Assert.Same(shell.DetailPane, library.DetailPane);
        Assert.Same(shell.DetailPane, looks.DetailPane);

        var main = Select(library, "Main");
        Assert.Same(shell.DetailPane, main.Pane);
        main.Pane.TabIndex = 2;

        Assert.Equal("contents", ui.DetailTab);
        Assert.Equal(2, Select(library, "Noor").Pane.TabIndex);
        Assert.Equal(2, Select(looks, "Noor").Pane.TabIndex);
    }

    // ------------------------------ Dependency count and health line ------------------------------

    [Fact]
    public void The_Dependencies_tab_counts_the_direct_dependencies()
    {
        var library = Library();

        Assert.Equal("Dependencies (3)", Select(library, "Main").DependenciesTabHeader);
        Assert.Equal("Dependencies (0)", Select(library, "Noor").DependenciesTabHeader);
    }

    [Fact]
    public void The_health_line_is_green_when_every_dependency_is_installed()
    {
        var library = Library();

        var noor = Select(library, "Noor");
        Assert.Equal("All dependencies resolved", noor.HealthText);
        Assert.Equal(DetailHealth.Healthy, noor.HealthKind);
        Assert.Equal(DetailHealth.Healthy, Select(library, "User").HealthKind);
    }

    [Fact]
    public void The_health_line_is_amber_and_says_how_many_are_missing()
    {
        var main = Select(Library(), "Main");

        // Gone.Pkg.1 is nowhere, Kept.Away.2 only in the archive: VaM sees neither.
        Assert.Equal("2 dependencies missing", main.HealthText);
        Assert.Equal(DetailHealth.Review, main.HealthKind);
    }

    [Fact]
    public void The_health_line_words_unreadable_and_the_health_checks_other_problems()
    {
        Assert.Equal("Unreadable: bad zip", DetailHealth.Text("bad zip", 3, null));
        Assert.Equal("1 dependency missing · Installed more than once · Security: Suspicious",
            DetailHealth.Text(null, 1, [HealthProblemTypes.MissingDependency, HealthProblemTypes.Duplicate, HealthProblemTypes.Security], "Suspicious"));
        Assert.Equal(DetailHealth.Review, DetailHealth.Kind(null, 0, [HealthProblemTypes.Duplicate]));
        Assert.Equal(DetailHealth.AllResolved, DetailHealth.Text(null, 0, []));
    }

    // ------------------------------ Navigation ------------------------------

    [Fact]
    public void Clicking_a_dependency_or_a_used_by_entry_opens_that_package()
    {
        var library = Library();

        Select(library, "Main").Dependencies.Single(d => d.Name == "Velvet.Noor.latest").OpenCommand!.Execute(null);
        Assert.Equal("Noor", Assert.Single(library.Selection.SelectedItems).Package);

        var noor = Assert.IsType<PackageDetailViewModel>(library.Detail);
        noor.UsedByGroups.SelectMany(g => g.Items).Single(u => u.Name == "Other.User.1").OpenCommand!.Execute(null);
        Assert.Equal("User", Assert.Single(library.Selection.SelectedItems).Package);
    }

    [Fact]
    public async Task An_inbox_files_dependency_opens_in_the_Library()
    {
        var (inbox, _) = Inbox(out var opened);
        string? navigated = null;
        inbox.NavigateRequested += (_, key) => navigated = key;
        await inbox.LoadAsync(InboxIndex());
        inbox.Selection.Click(inbox.Rows[0], false, false);
        var detail = Assert.IsType<InboxFileDetailViewModel>(inbox.Detail);

        Assert.Equal(["Velvet.Noor.2", "Gone.Pkg.1"], detail.Dependencies.Select(d => d.Name));
        Assert.Equal(["Installed", "Missing"], detail.Dependencies.Select(d => d.Status));
        Assert.Equal("1 dependency missing", detail.HealthText);
        Assert.Equal("Dependencies (2)", detail.DependenciesTabHeader);
        detail.Dependencies[0].OpenCommand!.Execute(null);

        Assert.Equal(LibrarySectionViewModel.SectionKey, navigated);
        Assert.Equal("Velvet.Noor.2", Assert.Single(opened).FullName);
    }

    [Fact]
    public void An_assets_package_and_its_users_open_in_the_Library()
    {
        var opened = new List<IndexRecord>();
        var detail = new AssetDetailViewModel(AssetTile(), opened.Add);

        detail.Package.OpenCommand!.Execute(null);
        detail.UsedBy.Single().OpenCommand!.Execute(null);

        Assert.Equal(["Velvet.Noor.2", "Other.User.1"], opened.Select(r => r.FullName));
        // One package and one of your own files.
        Assert.Equal("Used by (2)", detail.DependenciesTabHeader);
    }

    // ------------------------------ Multi-selection ------------------------------

    [Fact]
    public void Several_packages_keep_the_summary_view_whatever_tab_was_chosen()
    {
        var library = Library();
        library.DetailPane.Choose(DetailPaneState.Dependencies);

        library.Selection.SelectAll();

        var summary = Assert.IsType<SelectionDetailViewModel>(library.Detail);
        Assert.Equal("4 packages selected", summary.Title);
    }

    [Fact]
    public async Task Several_inbox_files_keep_the_one_action_for_all()
    {
        var (inbox, _) = Inbox(out _);
        await inbox.LoadAsync(InboxIndex());

        inbox.Selection.SelectAll();

        Assert.IsType<InboxSelectionViewModel>(inbox.Detail);
    }

    // ------------------------------ Inventory: what each pane still offers ------------------------------

    [Fact]
    public void Library_pane_keeps_everything_it_showed_before()
    {
        var data = Path.Combine(_root, "data");
        var user = new UserStore(data);
        user.Load();
        user.SetNote([("Scene.Main", null)], "Check the hair");
        var library = Library(user);
        library.Stripper = new StripActions(_ => Task.FromResult<IReadOnlyList<StripCandidate>>([]), (_, _, _) => throw new NotSupportedException(), _ => "", () => new StripSettings())
        {
            Active = r => r.FullName == "Scene.Main.1" ? new StripRecord { FullName = "Scene.Main.1", Dependencies = [new StrippedDependency { Name = "Old.Plugin.1" }] } : null,
        };

        var main = Select(library, "Main");

        // Header.
        Assert.Equal("Scene.Main.1", main.Title);
        Assert.Equal("by Scene", main.ByCreator);
        Assert.Equal("v1 · " + Formatting.Bytes(1000), main.HeaderLine);
        Assert.Same(main.Row, main.BadgeSource);
        Assert.NotNull(main.EnlargeCommand);
        // Overview.
        Assert.Equal("Scene.Main", main.PackageId);
        Assert.Equal("v1", main.VersionText);
        Assert.Equal(Formatting.Bytes(1000), main.SizeText);
        Assert.Equal("AddonPackages", main.LocationText);
        Assert.Equal("Archive: not archived", main.ArchiveText);
        Assert.EndsWith("Scene.Main.1.var", main.FilePath);
        Assert.Equal("Check the hair", main.NoteEditor!.Text);
        Assert.True(main.Actions!.HasMarks); // rating, favorite, tags and collections
        // Dependencies.
        Assert.Equal(3, main.Dependencies.Count);
        Assert.True(main.HasStripHistory);
        Assert.True(main.StripHistory!.IsStripped);
        Assert.True(main.CanStrip);
        Assert.Equal("Used by · nothing installed", main.UsedByHeader);
        // Contents.
        Assert.Equal("1 scene (2 people) · 3 hair", main.Contents);
        // Other versions, license and description on another package.
        var noor = Select(library, "Noor");
        Assert.Equal("CC BY", noor.License);
        Assert.Equal("A look", noor.Description);
        Assert.Equal(["Other.User.1", "Scene.Main.1"], noor.UsedByGroups.SelectMany(g => g.Items).Select(u => u.Name).Order());
        Assert.True(noor.CanSelectUsers);
    }

    [Fact]
    public void Looks_pane_keeps_the_presets_and_bundled_content()
    {
        var looks = Library(looksOnly: true);
        looks.Bundles = _ => Task.FromResult(Core.Debloat.BundleReport.Empty);
        looks.Selection.Click(looks.Rows.Single(r => r.Package == "Noor"), false, false);
        var noor = Assert.IsType<PackageDetailViewModel>(looks.Detail);

        Assert.True(noor.IsLook);
        Assert.Equal("Presets · 1 shipped", noor.PresetsHeader);
        Assert.True(noor.HasBundled);
        Assert.Equal("All dependencies resolved", noor.HealthText);
        Assert.Equal("Dependencies (0)", noor.DependenciesTabHeader);
    }

    [Fact]
    public void Assets_pane_keeps_the_package_tags_users_and_Archive_package()
    {
        var detail = new AssetDetailViewModel(AssetTile(), _ => { }, _ => { })
        {
            DisableCommand = new Mvvm.RelayCommand(() => { }),
        };

        Assert.Equal("Bob", detail.Title);
        Assert.Equal("by Velvet", detail.ByCreator);
        Assert.Equal("Hair", ((AssetTileViewModel)detail.BadgeSource).TypeLabel);
        Assert.Equal("Velvet.Noor.2", detail.Package.Name);
        Assert.Equal(["long", "red"], detail.Tags);
        Assert.Equal("Custom/Hair/Female/Velvet/Bob/Bob.vam", detail.Path);
        Assert.Single(detail.UsedBy);
        Assert.Single(detail.OwnUses);
        Assert.True(detail.CanDisable);
        Assert.Equal("Installed", detail.LocationLabel);
        Assert.Equal("1 look", detail.PackageContents);
        Assert.Null(detail.HealthText);
    }

    [Fact]
    public async Task Inbox_pane_keeps_the_class_comparison_and_action()
    {
        var (inbox, _) = Inbox(out _);
        await inbox.LoadAsync(InboxIndex());
        inbox.Selection.Click(inbox.Rows[0], false, false);
        var detail = Assert.IsType<InboxFileDetailViewModel>(inbox.Detail);

        Assert.Equal("Heron.Dress.1", detail.Title);
        Assert.Equal("by Heron", detail.ByCreator);
        Assert.Same(detail.Row, detail.BadgeSource);
        Assert.Equal("New", detail.Row.ClassText);
        Assert.Equal("Not installed or archived", detail.Row.Note);
        Assert.NotEmpty(detail.Row.Actions);
        Assert.False(detail.HasComparison);
        Assert.Single(detail.Copies);
        Assert.Equal("PC", detail.License);
        Assert.Equal("1 look", detail.Contents);
        Assert.Equal("An evening dress", detail.Description);
    }

    [Theory]
    [InlineData("Sections/PackageDetailView.xaml",
        "DetailHeaderTemplate", "Pane.TabIndex", "CopyNameCommand", "ShowInExplorerCommand", "Actions.DisableCommand", "Actions.DeleteCommand",
        "Actions.EnableCommand", "Actions.KeepCommand", "Actions.MoveBackCommand", "Row.Stars", "Actions.ToggleFavoriteCommand", "PackageId",
        "VersionText", "SizeText", "License", "LocationText", "SecurityText", "Modified", "ArchiveText", "Row.LookText", "Row.TypeDetail",
        "Row.SortText", "Actions.SortCommand", "Actions.TypeChoices", "FilePath", "NoteEditor", "TagEditorTemplate", "CollectionEditorTemplate",
        "PresetsHeader", "GeneratedPresets", "Versions", "Description", "DependenciesTabHeader", "DependenciesHeader", "IndirectMissing",
        "StripHistory", "Actions.RestoreOriginalCommand", "RedoCommand", "Strip.OpenCommand", "StageCommand", "UsedByHeader", "SelectUsersCommand",
        "Actions.UsedByIncludesStored", "UsedByGroups", "Contents", "Bundled", "ExtractCommand", "ExtractAllCommand", "OpenOriginalCommand",
        "Actions.DebloatCommand", "ShowBadge")]
    [InlineData("MainWindow.xaml",
        "InboxFileDetailViewModel", "Row.Actions", "Row.ClassText", "Row.Note", "HasComparison", "Copies", "HashText", "DependenciesHeader",
        "AssetDetailViewModel", "DisableCommand", "DisableNote", "Tile.KindText", "Package", "Tags", "UsedByNote", "OwnUsesHeader", "OwnUses",
        "PackageContents", "InboxSelectionViewModel", "SelectionDetailViewModel", "DetailPane.Enlarged", "DetailPane.CloseEnlargedCommand")]
    public void Every_element_the_panes_showed_is_still_bound_in_their_XAML(string file, params string[] bindings)
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "src", "VarManager.App", file));
        var missing = bindings.Where(b => !text.Contains(b, StringComparison.Ordinal)).ToList();
        Assert.True(missing.Count == 0, $"{file} no longer binds: {string.Join(", ", missing)}");
    }

    // ------------------------------ Fixtures ------------------------------

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return dir.FullName;
        }
        throw new InvalidOperationException("repo root not found");
    }

    private static AssetTileViewModel AssetTile()
    {
        var index = Index();
        var noor = index.Records.Single(r => r.Package == "Noor");
        var user = index.Records.Single(r => r.Package == "User");
        var item = new WearableItem("Custom/Hair/Female/Velvet/Bob/Bob.vam", "Bob", "Velvet", "long, red");
        return new AssetTileViewModel(new AssetEntry(item, noor, false, [user], [@"C:\VaM\Saves\scene\Mine.json"]));
    }

    private PackageIndex InboxIndex()
    {
        var inbox = Path.Combine(_root, "Inbox");
        return new PackageIndex([.. Index().Records,
            Rec(inbox, "Heron.Dress.1", ["Velvet.Noor.2", "Gone.Pkg.1"], PackageLocation.Inbox, new IndexContent { AppearancePresets = 1 }, "PC", "An evening dress"),
            Rec(inbox, "Heron.Shoes.1", location: PackageLocation.Inbox)]);
    }

    private (InboxSectionViewModel Inbox, PendingQueue Queue) Inbox(out List<IndexRecord> opened)
    {
        var inbox = Directory.CreateDirectory(Path.Combine(_root, "Inbox")).FullName;
        var archive = Directory.CreateDirectory(Path.Combine(_root, "Archive")).FullName;
        var addon = Directory.CreateDirectory(Path.Combine(_root, "AddonPackages")).FullName;
        var data = Directory.CreateDirectory(Path.Combine(_root, "queue")).FullName;
        var fileOps = new LoggingFileOps(new FileOps(() => new FileOpsLocations(addon, archive), new NotRunning(), new NoRecycleBin()), new ActionLog(data));
        var queue = new PendingQueue(data, fileOps, new NotRunning(), () => new QueueLocations(addon, archive, inbox));
        var list = new List<IndexRecord>();
        opened = list;
        var vm = new InboxSectionViewModel(queue,
            index => index.Records.Where(r => r.Location == PackageLocation.Inbox).Select(r => new InboxItem(r, InboxClass.New, [], null, null)).ToList(),
            () => archive, () => addon)
        {
            OpenInLibrary = list.Add,
        };
        return (vm, queue);
    }

    private sealed class NotRunning : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private sealed class NoRecycleBin : IRecycleBin
    {
        public void Send(string path) => throw new InvalidOperationException();
    }
}
