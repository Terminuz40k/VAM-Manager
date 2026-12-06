using VarManager.App.Sections;
using VarManager.App.Shell;
using VarManager.Core.Index;
using VarManager.Core.Settings;
using VarManager.Core.Shared;
using VarManager.Core.User;

namespace VarManager.App.Tests.Sections;

/// <summary>D6-2: the Looks section, its preset badge and the look overrides.</summary>
public sealed class LooksSectionTests : IDisposable
{
    private const string Addon = @"C:\VaM\AddonPackages";

    private readonly string _data = Path.Combine(Path.GetTempPath(), "vm-looks-" + Guid.NewGuid().ToString("N"));
    private readonly UserStore _user;
    private readonly LibrarySectionViewModel _library;
    private readonly LibrarySectionViewModel _looks;
    private PackageIndex _index;

    public LooksSectionTests()
    {
        _user = new UserStore(_data);
        _user.Load();
        _index = Index();
        _library = Section(looksOnly: false);
        _looks = Section(looksOnly: true);
        _library.Load(_index);
        _looks.Load(_index);
    }

    public void Dispose()
    {
        if (Directory.Exists(_data))
            Directory.Delete(_data, recursive: true);
    }

    /// <summary>Like the app: an override is saved and both sections reload at once.</summary>
    private LibrarySectionViewModel Section(bool looksOnly) => new(
        new ListViewState(), () => Addon,
        looks: r => LookDetection.For(r, _user),
        setLook: (records, value) =>
        {
            foreach (var r in records)
                _user.SetLookOverride(r.PackageId!, value);
            _library.Load(_index);
            _looks.Load(_index);
        },
        user: _user,
        looksOnly: looksOnly);

    private static PackageIndex Index() => new(
    [
        Rec("Kestrel.Hana.1", new IndexContent { AppearancePresets = 1 }),
        Rec("Velvet.Noor.1", new IndexContent { Scenes = [new IndexScene("Saves/scene/Noor.json", 1, 2)] }),
        Rec("Gale.Bob.3", new IndexContent { Hair = 1 }),
        Rec("Gale.Room.1", new IndexContent { Scenes = [new IndexScene("Saves/scene/Room.json", 2, 15)] }),
    ]);

    private static IndexRecord Rec(string fullName, IndexContent content)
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
            Content = content,
        };
    }

    private static PackageRowViewModel Row(LibrarySectionViewModel vm, string package) => vm.Rows.Single(r => r.Package == package);

    private void Select(LibrarySectionViewModel vm, string package) => vm.Selection.Click(Row(vm, package), ctrl: false, shift: false);

    [Fact]
    public void Looks_lists_only_look_packages_and_the_library_lists_everything()
    {
        Assert.Equal(LibrarySectionViewModel.LooksSectionKey, _looks.Key);
        Assert.Equal("Looks", _looks.Title);
        Assert.Equal(["Hana", "Noor"], _looks.Rows.Select(r => r.Package).Order());
        Assert.Equal("2 looks", _looks.Summary);
        Assert.Equal(4, _library.TotalCount);
    }

    [Fact]
    public void Looks_without_a_preset_get_the_badge()
    {
        Assert.False(Row(_looks, "Hana").ShowsNoPresetBadge);
        Assert.Equal("Shipped", Row(_looks, "Hana").PresetText);
        Assert.True(Row(_looks, "Noor").ShowsNoPresetBadge);
        Assert.Equal("None", Row(_looks, "Noor").PresetText);
        Assert.False(Row(_library, "Bob").ShowsNoPresetBadge);
        Assert.Equal("", Row(_library, "Bob").PresetText);
        Assert.Equal("Not a look · Has a scene with 15 props", Row(_library, "Room").LookText);
    }

    [Fact]
    public void A_look_with_a_generated_preset_loses_the_badge()
    {
        _looks.GeneratedPresets = r => r.Package == "Noor" ? [@"C:\VaM\Custom\Atom\Person\Appearance\Velvet\Noor\Preset_Noor_Person.vap"] : [];
        _looks.Load(_index);

        Assert.False(Row(_looks, "Noor").ShowsNoPresetBadge);
        Assert.True(Row(_looks, "Noor").ShowsPresetCreatedBadge);
        Assert.False(Row(_looks, "Hana").ShowsPresetCreatedBadge);
        Assert.Equal("Generated", Row(_looks, "Noor").PresetText);
        Assert.True(Row(_looks, "Noor").PresetRank < Row(_looks, "Hana").PresetRank);
    }

    [Fact]
    public void The_detail_pane_lists_shipped_and_generated_presets()
    {
        _looks.GeneratedPresets = r => r.Package == "Noor" ? [@"C:\VaM\Custom\Atom\Person\Appearance\Velvet\Noor\Preset_Noor_Person.vap"] : [];
        _looks.Load(_index);

        Select(_looks, "Noor");
        var noor = Assert.IsType<PackageDetailViewModel>(_looks.Detail);
        Assert.Equal("Presets · 1 generated", noor.PresetsHeader);
        Assert.Equal("Preset_Noor_Person.vap", Assert.Single(noor.GeneratedPresets).Name);
        Assert.Contains(@"C:\VaM\Custom\Atom\Person\Appearance\Velvet\Noor", noor.GeneratedPresetsFolder);

        Select(_looks, "Hana");
        var hana = Assert.IsType<PackageDetailViewModel>(_looks.Detail);
        Assert.Equal("Presets · 1 shipped", hana.PresetsHeader);
        Assert.Equal("The package ships an appearance preset.", hana.PresetsText);
        Assert.False(hana.HasGeneratedPresets);

        Select(_library, "Bob");
        Assert.False(Assert.IsType<PackageDetailViewModel>(_library.Detail).IsLook);
    }

    [Fact]
    public async Task The_detail_pane_lists_what_a_look_bundles()
    {
        var bob = _index.Records.Single(r => r.Package == "Bob");
        var none = new Dictionary<string, string>();
        VarManager.Core.Debloat.ItemMatch Match(VarManager.Core.Debloat.AssetKind kind, string key, VarManager.Core.Debloat.MatchStatus status, VarManager.Core.Index.IndexRecord? target = null) =>
            new(new VarManager.Core.Debloat.AssetItem(kind, key, [key]), status, target, none, 2048);
        var checkedLooks = new List<string>();
        var opened = new List<string>();
        var report = new TaskCompletionSource<VarManager.Core.Debloat.BundleReport>();
        foreach (var section in new[] { _library, _looks })
        {
            section.Bundles = look =>
            {
                checkedLooks.Add(look.Package!);
                return report.Task;
            };
            section.OpenUrl = opened.Add;
        }

        Select(_library, "Bob");
        Assert.False(Assert.IsType<PackageDetailViewModel>(_library.Detail).HasBundled);
        Select(_looks, "Noor");
        var noor = Assert.IsType<PackageDetailViewModel>(_looks.Detail).Bundled!;
        Assert.True(noor.IsLoading);
        Assert.Equal("Bundled content · checking…", noor.Header);

        var look = _index.Records.Single(r => r.Package == "Noor");
        report.SetResult(VarManager.Core.Debloat.BundleReport.Build(look,
        [
            Match(VarManager.Core.Debloat.AssetKind.Hair, "Custom/Hair/Female/Gale/Bob/Bob.vam", VarManager.Core.Debloat.MatchStatus.Matched, bob),
            Match(VarManager.Core.Debloat.AssetKind.Clothing, "Custom/Clothing/Female/Moss/Dress/Dress.vam", VarManager.Core.Debloat.MatchStatus.Unmatched),
            Match(VarManager.Core.Debloat.AssetKind.Texture, "Custom/Atom/Person/Textures/Velvet/Face.jpg", VarManager.Core.Debloat.MatchStatus.Unmatched),
        ]));
        await Task.Yield();

        Assert.Equal(["Noor"], checkedLooks);
        Assert.False(noor.IsLoading);
        Assert.Equal("Bundled content · 1 can be de-bloated, 1 not installed elsewhere", noor.Header);
        Assert.Equal(["Bob", "Dress"], noor.Items.Select(i => i.Name));
        Assert.Equal("Original installed: Gale.Bob.3", noor.Items[0].Status);
        Assert.True(noor.Items[0].CanOpenOriginal);
        Assert.Equal("No original installed · probably by Moss", noor.Items[1].Status);
        Assert.Equal("1 item made by Velvet for this look", noor.OwnHeader);
        Assert.True(noor.CanDebloat);
    }

    [Fact]
    public async Task Looks_with_originals_installed_get_the_bloat_badge_and_filter_until_switched_off()
    {
        foreach (var section in new[] { _library, _looks })
        {
            section.BundledOriginals = r => r.Package is "Noor" or "Bob" ? 2 : 0;
            section.Bundles = look => Task.FromResult(VarManager.Core.Debloat.BundleReport.Empty);
            section.Load(_index);
        }

        Assert.True(Row(_looks, "Noor").CanBeDebloated);
        Assert.Equal("Can be de-bloated · 2", Row(_looks, "Noor").BloatBadgeText);
        Assert.False(Row(_looks, "Hana").CanBeDebloated);
        Assert.False(Row(_library, "Bob").CanBeDebloated); // not a look
        _looks.BloatOnly = true;
        Assert.Equal(["Noor"], _looks.Rows.Select(r => r.Package));
        Assert.Equal("Can be de-bloated", Assert.Single(_looks.Chips).Label);

        Select(_looks, "Noor");
        var pane = Assert.IsType<PackageDetailViewModel>(_looks.Detail).Bundled!;
        await Task.Yield();
        Assert.True(pane.ShowBadge);
        pane.ShowBadge = false;

        Assert.True(_user.BundleAccepted("Velvet.Noor"));
        Assert.Empty(_looks.Rows);
        _looks.BloatOnly = false;
        Assert.False(Row(_looks, "Noor").CanBeDebloated);
        Assert.False(Row(_library, "Noor").CanBeDebloated);
    }

    [Fact]
    public void Marking_a_package_takes_effect_at_once_in_both_sections()
    {
        Select(_library, "Room");
        _library.MarkLookCommand.Execute(null);

        Assert.Contains("Room", _looks.Rows.Select(r => r.Package));
        Assert.Equal("Look · marked by you", Row(_library, "Room").LookText);

        Select(_looks, "Noor");
        _looks.MarkNotLookCommand.Execute(null);

        Assert.DoesNotContain("Noor", _looks.Rows.Select(r => r.Package));
        Assert.False(Row(_library, "Noor").IsLook);
    }

    [Fact]
    public void An_override_survives_a_rescan_and_a_restart()
    {
        Select(_library, "Bob");
        _library.MarkLookCommand.Execute(null);

        // A restart: user.json from disk, and a rebuilt index.
        var user = new UserStore(_data);
        user.Load();
        var looks = new LibrarySectionViewModel(new ListViewState(), () => Addon, looks: r => LookDetection.For(r, user), looksOnly: true);
        looks.Load(Index());

        Assert.Contains("Bob", looks.Rows.Select(r => r.Package));
        Assert.Equal(LookOverride.Look, user.LookOverride("Gale.Bob"));
    }

    [Fact]
    public void Detect_automatically_is_offered_only_for_an_override_and_clears_it()
    {
        Select(_library, "Room");
        Assert.False(_library.ClearLookCommand.CanExecute(null));
        _library.MarkLookCommand.Execute(null);
        Select(_library, "Room");
        Assert.True(_library.ClearLookCommand.CanExecute(null));

        _library.ClearLookCommand.Execute(null);

        Assert.False(Row(_library, "Room").IsLook);
        Assert.Equal(LookOverride.None, _user.LookOverride("Gale.Room"));
    }

    [Fact]
    public void A_link_to_a_package_that_is_not_a_look_opens_it_in_the_library()
    {
        IndexRecord? opened = null;
        string? navigated = null;
        _looks.OpenInLibrary = r => opened = r;
        _looks.NavigateRequested += (_, key) => navigated = key;
        var bob = _index.Records.Single(r => r.Package == "Bob");

        _looks.Open(bob);

        Assert.Same(bob, opened);
        Assert.Equal(LibrarySectionViewModel.SectionKey, navigated);
    }

    [Fact]
    public void Without_look_detection_the_library_has_no_override_menu() =>
        Assert.False(new LibrarySectionViewModel(new ListViewState(), () => Addon).HasLooks);

    [Fact]
    public void Hidden_looks_leave_the_Looks_list_but_stay_in_the_Library()
    {
        var looks = _looks.Rows.Select(r => r.Package).Order().ToList();
        _looks.Selection.Select(_looks.Rows.Where(r => r.Package == "Hana"));
        Assert.Equal("Hide", _looks.HideButtonText);

        _looks.ToggleHiddenCommand.Execute(null);

        Assert.True(_user.IsHidden("Kestrel.Hana"));
        Assert.DoesNotContain("Hana", _looks.Rows.Select(r => r.Package));
        Assert.Equal(looks.Count - 1, _looks.Rows.Count);
        Assert.Contains("Hana", _library.Rows.Select(r => r.Package));

        _looks.ShowHidden = true;
        var hana = _looks.Rows.Single(r => r.Package == "Hana");
        Assert.True(hana.IsHidden);
        _looks.Selection.Select([hana]);
        Assert.Equal("Unhide", _looks.HideButtonText);
        _looks.ToggleHiddenCommand.Execute(null);

        Assert.False(_user.IsHidden("Kestrel.Hana"));
        _looks.ShowHidden = false;
        Assert.Equal(looks, _looks.Rows.Select(r => r.Package).Order());
        Assert.False(_library.ToggleHiddenCommand.CanExecute(null));
    }
}
