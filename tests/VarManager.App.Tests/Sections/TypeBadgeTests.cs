using VarManager.App.Sections;
using VarManager.Core.Assets;
using VarManager.Core.Inbox;
using VarManager.Core.Index;
using VarManager.Core.Packages;
using VarManager.Core.Settings;
using VarManager.Core.Shared;
using VarManager.Core.Sorting;
using Xunit.Abstractions;

namespace VarManager.App.Tests.Sections;

/// <summary>U2-3: the type badge, the "creator · v3" line and the location colour of list rows and tiles.</summary>
[Collection(TimingCollection.Name)]
public class TypeBadgeTests(ITestOutputHelper output)
{
    private static IndexRecord Record(string creator = "Kestrel", string package = "Hana", int? version = 3, IndexContent? content = null,
        PackageLocation location = PackageLocation.AddonPackages) => new()
        {
            Path = $@"C:\A\{creator}.{package}.{version}.var",
            Location = location,
            FullName = $"{creator}.{package}.{version}",
            Creator = creator,
            Package = package,
            Version = version,
            Size = 1024,
            Content = content,
        };

    private static PackageTypeInfo Chosen(string id) => new(PackageTypes.Current.Fallback, PackageTypes.Current.Find(id));

    [Theory]
    [InlineData("Looks", TypeBadge.Look, "Look")]
    [InlineData("Scenes", TypeBadge.Scene, "Scene")]
    [InlineData("Plugins", TypeBadge.Other, "Plugin")]
    [InlineData("Hair", TypeBadge.Clothing, "Hair")]
    [InlineData("Clothing", TypeBadge.Clothing, "Clothing")]
    [InlineData("Morphs", TypeBadge.Morph, "Morph")]
    [InlineData("Textures", TypeBadge.Texture, "Texture")]
    [InlineData("Other", TypeBadge.Other, "Other")]
    public void Every_D16_1_type_maps_to_one_of_the_seven_badges(string typeId, string kind, string label)
    {
        var badge = TypeBadge.For(Chosen(typeId), Record());

        Assert.Equal(kind, badge.Kind);
        Assert.Equal(label, badge.Label);
        Assert.Contains(badge.Kind, TypeBadge.Kinds);
    }

    [Fact]
    public void Every_type_in_the_types_file_has_a_mapping_of_its_own()
    {
        // A new type added to PackageTypes.json would fall through to "other" with its own label: this fails, to say map it.
        foreach (var type in PackageTypes.Current.Types)
            Assert.Contains(TypeBadge.For(new PackageTypeInfo(type, null), Record()).Kind, TypeBadge.Kinds);
        Assert.Equal(["Looks", "Scenes", "Plugins", "Hair", "Clothing", "Morphs", "Textures", "Other"], PackageTypes.Current.Types.Select(t => t.Id));
    }

    [Fact]
    public void An_other_package_that_ships_an_appearance_preset_is_a_preset()
    {
        var record = Record(content: new IndexContent { AppearancePresets = 2 });

        // Not a look (the user marked it, say): the rule says Other, the badge says Preset.
        var badge = TypeBadge.For(PackageTypeInfo.Of(record, isLook: false, chosenId: null), record);

        Assert.Equal(TypeBadge.PresetBadge, badge);
        Assert.Equal(TypeBadge.LookBadge, TypeBadge.For(PackageTypeInfo.Of(record, isLook: true, chosenId: null), record));
    }

    [Fact]
    public void The_badge_follows_the_detected_type_and_the_users_choice()
    {
        var record = Record(content: new IndexContent { Hair = 1, Textures = 4 });

        Assert.Equal(TypeBadge.HairBadge, TypeBadge.For(PackageTypeInfo.Of(record, false, null), record));
        Assert.Equal(TypeBadge.TextureBadge, TypeBadge.For(PackageTypeInfo.Of(record, false, "Textures"), record));
        Assert.Equal(TypeBadge.SceneBadge, TypeBadge.For(PackageTypeInfo.Of(Record(content: new IndexContent { Scenes = [new IndexScene("Saves/scene/a.json", 1)] }), false, null), record));
        Assert.Equal(TypeBadge.MorphBadge, TypeBadge.For(PackageTypeInfo.Of(Record(content: new IndexContent { Morphs = 3 }), false, null), record));
        Assert.Equal(TypeBadge.OtherBadge, TypeBadge.For(PackageTypeInfo.Of(Record(), false, null), Record()));
    }

    [Theory]
    [InlineData("Kestrel", 3, "Kestrel · v3")]
    [InlineData("Kestrel", null, "Kestrel")]
    [InlineData("", 3, "v3")]
    [InlineData(null, null, "")]
    public void The_second_line_is_creator_and_version(string? creator, int? version, string expected) =>
        Assert.Equal(expected, TypeBadge.CreatorVersion(creator, version));

    [Fact]
    public void A_row_shows_creator_and_version_under_the_name_and_its_type_badge()
    {
        var row = new PackageRowViewModel(Record(content: new IndexContent { Clothing = 2 }), "", 0);

        Assert.Equal("Hana", row.RowTitle);
        Assert.Equal("Kestrel · v3", row.CreatorVersionText);
        Assert.Equal("Kestrel · v3", row.RowSubtitle);
        // Before the Library sets the type, the rule gives it.
        Assert.Equal(TypeBadge.Clothing, row.TypeKind);
        Assert.Equal("Clothing", row.TypeLabel);
    }

    [Fact]
    public void A_look_row_has_the_look_badge()
    {
        var record = Record(content: new IndexContent { AppearancePresets = 1, Hair = 1 });
        var row = new PackageRowViewModel(record, "", 0, look: new LookVerdict(true, "Ships an appearance preset", false));

        Assert.Equal(TypeBadge.Look, row.TypeKind);
    }

    [Fact]
    public void Setting_the_type_updates_the_badge()
    {
        var record = Record(content: new IndexContent { Clothing = 2 });
        var row = new PackageRowViewModel(record, "", 0) { Type = PackageTypeInfo.Of(record, false, null) };
        var changed = new List<string?>();
        row.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        row.Type = PackageTypeInfo.Of(record, false, "Morphs");

        Assert.Equal(TypeBadge.Morph, row.TypeKind);
        Assert.Equal("Morph", row.TypeLabel);
        Assert.Contains(nameof(PackageRowViewModel.TypeKind), changed);
        Assert.Contains(nameof(PackageRowViewModel.TypeLabel), changed);
    }

    [Theory]
    [InlineData(new[] { PackageLocation.AddonPackages }, PackageLocation.AddonPackages, LocationKinds.Installed, "Installed")]
    [InlineData(new[] { PackageLocation.AddonPackages, PackageLocation.Archive }, PackageLocation.Archive, LocationKinds.Installed, "Installed")]
    [InlineData(new[] { PackageLocation.Archive }, PackageLocation.Archive, LocationKinds.Archive, "Archived")]
    [InlineData(new[] { PackageLocation.Archive, PackageLocation.Keep }, PackageLocation.Archive, LocationKinds.Keep, "Kept")]
    [InlineData(new[] { PackageLocation.Inbox }, PackageLocation.Inbox, LocationKinds.Inbox, "Inbox")]
    public void The_location_colour_is_the_place_that_counts_most(PackageLocation[] locations, PackageLocation own, string kind, string label)
    {
        var row = new PackageRowViewModel(Record(location: own), "", 0, locations: locations);

        Assert.Equal(kind, row.LocationKind);
        Assert.Equal(label, row.LocationLabel);
    }

    [Fact]
    public void The_library_lists_rows_with_their_type_and_sorts_by_it()
    {
        var vm = new LibrarySectionViewModel(new ListViewState(), () => @"C:\A");
        vm.Load(new PackageIndex(
        [
            Record(package: "Scene1", content: new IndexContent { Scenes = [new IndexScene("Saves/scene/a.json", 1)] }),
            Record(package: "Dress", content: new IndexContent { Clothing = 1 }),
            Record(package: "Skin", content: new IndexContent { Textures = 3 }),
        ]));

        vm.SortBy(LibrarySectionViewModel.TypeColumn);

        Assert.Equal(["Clothing", "Scene", "Texture"], vm.Rows.Select(r => r.TypeLabel));
        Assert.Equal(["Dress", "Scene1", "Skin"], vm.Rows.Select(r => r.RowTitle));
        vm.SortBy(LibrarySectionViewModel.TypeColumn);
        Assert.Equal(["Texture", "Scene", "Clothing"], vm.Rows.Select(r => r.TypeLabel));
    }

    [Fact]
    public void Selection_carries_over_between_grid_and_list_with_the_selected_flag_the_bar_and_border_follow()
    {
        var vm = new LibrarySectionViewModel(new ListViewState(), () => @"C:\A");
        vm.Load(new PackageIndex(Enumerable.Range(1, 12).Select(i => Record(package: $"P{i:D2}"))));
        vm.GridWidth = 600;
        Assert.True(vm.IsGridMode);
        var tile = vm.TileRows[1].Items[0];
        vm.Selection.Click(tile, false, false);
        vm.Selection.Toggle(vm.TileRows[0].Items[2]);
        var selected = vm.Selection.SelectedItems.ToList();

        vm.IsListMode = true;
        // The list's rows are the same objects as the tiles, so the selected flag (the list's orange bar) carries over.
        Assert.All(selected, r => Assert.Contains(r, vm.Rows));
        Assert.Equal(selected.OrderBy(r => r.Package), vm.Rows.Where(r => r.IsSelected).OrderBy(r => r.Package));

        vm.Selection.Click(vm.Rows[5], false, true); // Shift+click in the list
        var fromList = vm.Selection.SelectedItems.ToList();
        vm.IsGridMode = true;
        Assert.Equal(fromList.OrderBy(r => r.Package), vm.TileRows.SelectMany(r => r.Items).Where(r => r.IsSelected).OrderBy(r => r.Package));
    }

    [Fact]
    public void An_inbox_row_has_the_badge_the_name_and_the_inbox_colour()
    {
        var record = Record(content: new IndexContent { Morphs = 2 }, location: PackageLocation.Inbox);
        var row = new InboxRowViewModel(new InboxItem(record, InboxClass.New, [], null, null), InboxAction.Import);

        Assert.Equal("Hana", row.RowTitle);
        Assert.Equal("Kestrel · v3", row.RowSubtitle);
        Assert.Equal(TypeBadge.Morph, row.TypeKind);
        Assert.Equal(LocationKinds.Inbox, row.LocationKind);
        Assert.Equal("Inbox", row.LocationLabel);

        // The app passes the Library's type (Looks verdict, Set type choice).
        var chosen = new InboxRowViewModel(new InboxItem(record, InboxClass.New, [], null, null), InboxAction.Import, typeOf: _ => Chosen("Looks"));
        Assert.Equal(TypeBadge.Look, chosen.TypeKind);
    }

    [Fact]
    public void An_unrecognised_inbox_file_shows_its_file_name_and_why()
    {
        var record = new IndexRecord { Path = @"C:\Inbox\some download.var", Location = PackageLocation.Inbox, Size = 10 };
        var row = new InboxRowViewModel(new InboxItem(record, InboxClass.Unrecognised, [], null, null), InboxAction.Skip);

        Assert.Equal("some download.var", row.RowTitle);
        Assert.Equal(row.Note, row.RowSubtitle);
        Assert.Equal(TypeBadge.Other, row.TypeKind);
    }

    [Fact]
    public void An_asset_tile_has_the_hair_or_clothing_badge_and_its_packages_location()
    {
        var package = Record(location: PackageLocation.Archive);
        var hair = new AssetTileViewModel(new AssetEntry(new WearableItem("Custom/Hair/Female/Kestrel/Bob/Bob.vam", "Bob"), package, false, []));
        var dress = new AssetTileViewModel(new AssetEntry(new WearableItem("Custom/Clothing/Female/Kestrel/Dress/Dress.vam", "Dress"), package, true, []));

        Assert.Equal((TypeBadge.Clothing, "Hair"), (hair.TypeKind, hair.TypeLabel));
        Assert.Equal((TypeBadge.Clothing, "Clothing"), (dress.TypeKind, dress.TypeLabel));
        Assert.Equal("Kestrel · v3", hair.CreatorVersionText);
        Assert.Equal((LocationKinds.Archive, "Archived"), (hair.LocationKind, hair.LocationLabel));
    }

    [Fact]
    public void Ten_thousand_rows_get_their_badges_lines_and_locations_quickly()
    {
        var kinds = new[]
        {
            new IndexContent { Clothing = 1 }, new IndexContent { Hair = 1 }, new IndexContent { Morphs = 1 },
            new IndexContent { Textures = 1 }, new IndexContent { AppearancePresets = 1 }, new IndexContent(),
            new IndexContent { Scenes = [new IndexScene("Saves/scene/a.json", 1)] },
        };
        var index = new PackageIndex(Enumerable.Range(1, 10_000).Select(i => Record(
            creator: $"C{i % 300}", package: $"P{i:D5}", version: i % 7 + 1, content: kinds[i % kinds.Length],
            location: i % 5 == 0 ? PackageLocation.Archive : PackageLocation.AddonPackages)));
        var vm = new LibrarySectionViewModel(new ListViewState(), () => @"C:\A");
        vm.Load(index);

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var chars = 0;
        // What the templates read for every row they show, for every row (the views only realize the visible ones).
        foreach (var row in vm.Rows)
            chars += row.TypeKind.Length + row.TypeLabel.Length + row.RowSubtitle.Length + row.LocationKind.Length + row.LocationLabel.Length;
        var read = watch.ElapsedMilliseconds;
        watch.Restart();
        vm.SortBy(LibrarySectionViewModel.TypeColumn);
        var sort = watch.ElapsedMilliseconds;
        output.WriteLine($"Badges, lines and locations of 10,000 rows: {read} ms; sorting by type: {sort} ms.");

        Assert.Equal(10_000, vm.Rows.Count);
        Assert.True(chars > 0);
        Assert.Equal(7, vm.Rows.Select(r => r.TypeLabel).Distinct().Count());
        if (Environment.GetEnvironmentVariable("VM_PERF") == "1")
        {
            Assert.True(read < 200, $"reading badges {read} ms");
            Assert.True(sort < 500, $"sorting by type {sort} ms");
        }
    }
}
