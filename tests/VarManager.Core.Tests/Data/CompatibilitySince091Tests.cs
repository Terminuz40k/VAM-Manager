using VarManager.Core.Builder;
using VarManager.Core.Data;
using VarManager.Core.Files;
using VarManager.Core.Logging;
using VarManager.Core.Pending;
using VarManager.Core.Settings;
using VarManager.Core.SkinBuilder;
using VarManager.Core.SkinPresets;
using VarManager.Core.TextureSets;
using VarManager.Core.User;
using VarManager.Fixtures;

namespace VarManager.Core.Tests.Data;

/// <summary>R1-8: data files exactly as version 0.9.1 wrote them, kept in tests/Fixtures/Data/0.9.1.</summary>
public sealed class Compatibility091Tests() : CompatibilitySince091Tests("0.9.1");

/// <summary>R1-10: data files exactly as version 0.9.2 wrote them, kept in tests/Fixtures/Data/0.9.2.</summary>
public sealed class Compatibility092Tests() : CompatibilitySince091Tests("0.9.2");

/// <summary>R1-12: data files exactly as version 0.9.3 wrote them, kept in tests/Fixtures/Data/0.9.3.</summary>
public sealed class Compatibility093Tests() : CompatibilitySince091Tests("0.9.3");

/// <summary>
/// R1-16: data files exactly as version 0.9.4 wrote them, kept in tests/Fixtures/Data/0.9.4. Adds
/// what 0.9.4 added: the Keep folder and its list switch (R1-13), Keep and Move back entries (R1-14)
/// and a hidden look (R1-15).
/// </summary>
public sealed class Compatibility094Tests() : CompatibilitySince094Tests("0.9.4");

/// <summary>R1-18: data files exactly as version 0.9.5 wrote them, kept in tests/Fixtures/Data/0.9.5.</summary>
public sealed class Compatibility095Tests() : CompatibilitySince094Tests("0.9.5");

/// <summary>R1-19: data files exactly as version 0.9.6 wrote them, kept in tests/Fixtures/Data/0.9.6.</summary>
public sealed class Compatibility096Tests() : CompatibilitySince096Tests("0.9.6");

/// <summary>R1-20: data files exactly as version 0.9.7 wrote them, kept in tests/Fixtures/Data/0.9.7.</summary>
public sealed class Compatibility097Tests() : CompatibilitySince097Tests("0.9.7");

/// <summary>R1-22: data files exactly as version 0.9.8 wrote them, kept in tests/Fixtures/Data/0.9.8.</summary>
public sealed class Compatibility098Tests() : CompatibilitySince098Tests("0.9.8");

/// <summary>R1-23: data files exactly as version 0.9.9 wrote them, kept in tests/Fixtures/Data/0.9.9.</summary>
public sealed class Compatibility099Tests() : CompatibilitySince099Tests("0.9.9");

/// <summary>R1-24: data files exactly as version 0.9.10 wrote them, kept in tests/Fixtures/Data/0.9.10.</summary>
public sealed class Compatibility0910Tests() : CompatibilitySince0910Tests("0.9.10");

/// <summary>R1-28: data files exactly as version 0.9.14 wrote them, kept in tests/Fixtures/Data/0.9.14.</summary>
public sealed class Compatibility0914Tests() : CompatibilitySince0914Tests("0.9.14");

/// <summary>
/// The saved data of a version from 0.9.14 on: the 0.9.13 checks plus the Skin Builder's tray, preset in
/// progress and slider profiles (T13-2 to T13-4), the genitals donors (T11-8), the nipple and genital
/// colour per body set (T5-6), and a build that left a file out (D17-6). The overridden checks ask that
/// older data starts without these; here they check that the saved values load.
/// </summary>
public abstract class CompatibilitySince0914Tests(string version) : CompatibilitySince0913Tests(version)
{
    private const string Set = "Kestrel.Hana:Custom/Atom/Person/Textures/Kestrel/Hana";
    private const string FaceMap = @"D:\Studio\example_faceD_0123456789ab.png";
    private const string Gone = "Saves/scene/Kestrel/Beach/gone.json";
    private static readonly DateTimeOffset Sent = new(2026, 12, 12, 3, 0, 0, TimeSpan.FromHours(1));

    protected override string[] BackedUpFiles => [.. base.BackedUpFiles, SkinTrayStore.FileName, SkinGridStore.FileName, SkinProfileStore.FileName];

    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        settings.Genitals.DefaultDonor = @"D:\Donors\pale_G.png";
        settings.Genitals.AddedDonors = [@"D:\Donors\pale_G.png"];
        settings.SkinBuilder.SwatchTextColor = "#00FF88";
        user.SetGenitalDonor(Set, @"D:\Donors\pale_G.png");
        user.SetTextureSetFeatureColour(Set, "vibrant");
    }

    protected override void ExtendFiles(string folder)
    {
        base.ExtendFiles(folder);
        var projects = new PackageProjectStore(folder);
        var project = Assert.Single(projects.LoadAll().Projects);
        project.PutBack = ["Custom/Atom/Person/Textures/Kestrel/Sand_D.png"];
        project.LastBuild!.LeftOut = [Gone];
        project.LastBuild.Applied = true;
        projects.Save(project, Sent);

        var tray = new SkinTrayStore(Path.Combine(folder, SkinTrayStore.FileName));
        tray.Load();
        tray.Add(new SkinTrayGroup
        {
            Id = "group1", Tool = "Convert", Source = "example", Folder = @"D:\Studio", RunId = "run1", IsSet = true, Character = "Lexi", Added = Sent,
            Items = [new SkinTrayItem { Id = "item1", Path = FaceMap, Kind = "faceD" }],
        });

        var grid = new SkinGridStore(Path.Combine(folder, SkinGridStore.FileName));
        grid.Load();
        grid.Grid.File.Slots.Add(new SkinSlotEntry { Slot = SkinPreset.TextureKey(SkinRegion.Face, SkinMap.Diffuse), Path = FaceMap, Kind = "faceD", Source = "example" });
        grid.Grid.File.Edited = true;
        grid.Grid.File.Character = "Lexi";
        grid.Grid.File.CharacterChosen = true;
        grid.Grid.File.AutoBlendGenitalHueOffset = 0.25f;
        grid.Save();

        var profiles = new SkinProfileStore(Path.Combine(folder, SkinProfileStore.FileName));
        profiles.Load();
        profiles.Attach(profiles.Add("Evening", grid.Grid.Sliders), new SkinSetIdentity(FaceMap, "example"));
    }

    [Fact]
    public override void A_0_9_13_project_is_not_asked_about_left_out_files_and_is_saved_without_the_new_field()
    {
        var project = Assert.Single(new PackageProjectStore(CopySaved()).LoadAll().Projects);
        Assert.Equal(["Custom/Atom/Person/Textures/Kestrel/Sand_D.png"], project.PutBack);
        Assert.Equal([Gone], project.LastBuild!.LeftOut);
        Assert.True(project.LastBuild.Applied);
        Assert.False(project.Builds[0].Applied);
    }

    [Fact]
    public override void A_data_folder_without_the_Skin_Builder_tray_loads_with_an_empty_tray_and_saving_one_keeps_the_rest()
    {
        var folder = CopySaved();
        var tray = new SkinTrayStore(Path.Combine(folder, SkinTrayStore.FileName));
        Assert.Equal(DataFileLoadStatus.Loaded, tray.Load().Status);
        var group = Assert.IsType<SkinTrayGroup>(tray.FindSame([FaceMap]));
        Assert.Equal(("Convert", "example", "Lexi", true, Sent), (group.Tool, group.Source, group.Character, group.IsSet, group.Added));
        Assert.Equal("faceD", Assert.Single(group.Items).Kind);

        var grid = new SkinGridStore(Path.Combine(folder, SkinGridStore.FileName));
        Assert.Equal(DataFileLoadStatus.Loaded, grid.Load().Status);
        Assert.Equal(FaceMap, grid.Grid[SkinRegion.Face, SkinMap.Diffuse]?.Path);
        Assert.Equal(("Lexi", true, 0.25f), (grid.Grid.File.Character, grid.Grid.File.CharacterChosen, grid.Grid.File.AutoBlendGenitalHueOffset));

        var profiles = new SkinProfileStore(Path.Combine(folder, SkinProfileStore.FileName));
        Assert.Equal(DataFileLoadStatus.Loaded, profiles.Load().Status);
        Assert.Equal("Evening", profiles.AttachedTo(new SkinSetIdentity(FaceMap, "example"))?.Name);
    }

    [Fact]
    public override void Genitals_donor_choices_start_empty_and_saving_them_keeps_the_rest()
    {
        var folder = CopySaved();
        var settings = new SettingsStore(folder).Load().Value;
        Assert.Equal(@"D:\Donors\pale_G.png", settings.Genitals.DefaultDonor);
        Assert.Equal([@"D:\Donors\pale_G.png"], settings.Genitals.AddedDonors);
        var user = new UserStore(folder);
        user.Load();
        Assert.Equal(@"D:\Donors\pale_G.png", user.GenitalDonor(Set));
        Assert.Equal("vibrant", user.TextureSetFeatureColour(Set));
    }

    [Fact]
    public override void The_swatch_count_colour_starts_at_the_default_and_saving_it_keeps_the_rest() =>
        Assert.Equal("#00FF88", new SettingsStore(CopySaved()).Load().Value.SkinBuilder.SwatchTextColor);
}

/// <summary>R1-27: data files exactly as version 0.9.13 wrote them, kept in tests/Fixtures/Data/0.9.13.</summary>
public sealed class Compatibility0913Tests() : CompatibilitySince0913Tests("0.9.13");

/// <summary>
/// The saved data of a version from 0.9.13 on: the 0.9.12 checks plus a package project's build records
/// (D17-4), the Cleanup tab's sensitivity, a switched-off mask and a removed spot (T7-7), and a strip
/// record of a preload-morphs change (D18-3).
/// </summary>
public abstract class CompatibilitySince0913Tests(string version) : CompatibilitySince0912Tests(version)
{
    private const string Look = "Kestrel.Hana:Custom/Atom/Person/Textures/Kestrel/Hana";
    private const string PreloadPackage = "Kestrel.MorphPack.4";
    private static readonly DateTimeOffset Saved = new(2026, 12, 11, 1, 30, 0, TimeSpan.FromHours(1));
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('b', 64);
    private static readonly string HashC = new('c', 64);

    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        user.RecordStrip(new StripRecord
        {
            FullName = PreloadPackage,
            StrippedAt = Saved,
            PreloadMorphs = "false",
            OriginalSha256 = HashA,
            StrippedSha256 = HashB,
            ArchiveCopy = @"D:\VamArchive\Kestrel\Kestrel.MorphPack.4.var",
        });
    }

    protected override void ExtendFiles(string folder)
    {
        base.ExtendFiles(folder);
        var choices = new CleanupChoicesStore(Path.Combine(folder, CleanupChoicesStore.FileName));
        choices.Load();
        choices.SetSpots(Look, "torso", [new CleanupSpot { Id = "b12", X = 1024.5, Y = 2048, Radius = 6.5, Resolution = 4096, Removed = true }]);
        choices.SetMasks(Look, "torso",
        [
            new CleanupMask { Role = "protect", File = "protect_0123456789abcdef.png", Resolution = 4096 },
            new CleanupMask { Role = "fix", File = "fix_fedcba9876543210.png", Resolution = 4096, Region = "areola_l", Op = "add", Off = true },
        ]);
        choices.SetSensitivity(Look, "torso", 0.55);

        var projects = new PackageProjectStore(folder);
        var project = Assert.Single(projects.LoadAll().Projects);
        project.Builds =
        [
            new PackageBuildRecord { Version = 2, Built = Saved.AddDays(-1), FileName = "Kestrel.Beach_Scene.2.var", Sha256 = HashC, Size = 2048, Trimmed = true },
            new PackageBuildRecord
            {
                Version = 3,
                Built = Saved,
                FileName = "Kestrel.Beach_Scene.3.var",
                Sha256 = HashA,
                Size = 4096,
                MetaJson = "{\"creatorName\":\"Kestrel\",\"packageName\":\"Beach_Scene\"}",
                Files = [new BuiltFile { Path = "Custom/Atom/Person/Textures/Kestrel/Sand_D.png", Size = 1000, ModifiedUtc = new DateTime(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc), Sha256 = HashB, PackagedSha256 = HashB }],
                ReferenceIssues = ["Gale.NeckPack.1: missing"],
                Warnings = ["Licence: CC BY"],
            },
        ];
        projects.Save(project, Saved);
    }

    [Fact]
    public void The_build_records_from_0_9_13_load()
    {
        var project = Assert.Single(new PackageProjectStore(CopySaved()).LoadAll().Projects);
        Assert.Equal([2, 3], project.Builds.Select(b => b.Version));
        var old = project.Builds[0];
        Assert.True(old.Trimmed);
        Assert.Equal(("Kestrel.Beach_Scene.2.var", HashC, 2048L), (old.FileName, old.Sha256, old.Size));
        var last = Assert.IsType<PackageBuildRecord>(project.LastBuild);
        Assert.False(last.Trimmed);
        Assert.Equal(Saved, last.Built);
        Assert.Contains("Beach_Scene", last.MetaJson);
        var file = Assert.Single(last.Files);
        Assert.Equal(("Custom/Atom/Person/Textures/Kestrel/Sand_D.png", 1000L, HashB, HashB), (file.Path, file.Size, file.Sha256, file.PackagedSha256));
        Assert.Equal(["Gale.NeckPack.1: missing"], last.ReferenceIssues);
        Assert.Equal(["Licence: CC BY"], last.Warnings);
    }

    /// <summary>D17-6 adds <c>leftOut</c> to a build record and reads the records to find cleaned-up files.</summary>
    [Fact]
    public virtual void A_0_9_13_project_is_not_asked_about_left_out_files_and_is_saved_without_the_new_field()
    {
        var folder = CopySaved();
        var store = new PackageProjectStore(folder);
        var project = Assert.Single(store.LoadAll().Projects);
        Assert.All(project.Builds, b => Assert.True(b is { LeftOut: null, FromArchive: null, Applied: false }));
        Assert.Null(project.PutBack);
        var (file, leftOut) = Assert.Single(project.RecordedFiles());
        Assert.Equal(("Custom/Atom/Person/Textures/Kestrel/Sand_D.png", HashB, false), (file.Path, file.Sha256, leftOut));

        store.Save(project, Saved);
        foreach (var field in new[] { "leftOut", "fromArchive", "applied", "putBack" })
            Assert.DoesNotContain($"\"{field}\"", File.ReadAllText(store.PathOf(project.Id)));
        project.LastBuild!.LeftOut = ["Saves/scene/Kestrel/Beach/gone.json"];
        store.Save(project, Saved);
        var again = Assert.Single(new PackageProjectStore(folder).LoadAll().Projects);
        Assert.Equal(["Saves/scene/Kestrel/Beach/gone.json"], again.LastBuild!.LeftOut);
        Assert.Equal(project.Builds.Select(b => b.Version), again.Builds.Select(b => b.Version));
    }

    [Fact]
    public void The_cleanup_sensitivity_mask_off_and_removed_spot_from_0_9_13_load()
    {
        var choices = new CleanupChoicesStore(Path.Combine(CopySaved(), CleanupChoicesStore.FileName));
        Assert.Equal(DataFileLoadStatus.Loaded, choices.Load().Status);
        Assert.Equal(0.55, choices.Sensitivity(Look, "torso"));
        var spot = Assert.Single(choices.Spots(Look, "torso"));
        Assert.True(spot.Removed);
        var masks = choices.Masks(Look, "torso");
        Assert.True(masks.Single(m => m.Role == "fix").Off);
        Assert.Null(masks.Single(m => m.Role == "protect").Off);
    }

    [Fact]
    public void The_preload_morphs_strip_record_from_0_9_13_loads()
    {
        var user = new UserStore(CopySaved());
        user.Load();
        var strip = Assert.IsType<StripRecord>(user.ActiveStrip(PreloadPackage));
        Assert.Equal(("false", HashA, HashB), (strip.PreloadMorphs, strip.OriginalSha256, strip.StrippedSha256));
        Assert.Empty(strip.Dependencies);
    }
}

/// <summary>R1-26: data files exactly as version 0.9.12 wrote them, kept in tests/Fixtures/Data/0.9.12.</summary>
public sealed class Compatibility0912Tests() : CompatibilitySince0912Tests("0.9.12");

/// <summary>The saved data of a version from 0.9.12 on: the 0.9.11 checks plus the package project's reference options and fixes (D17-3).</summary>
public abstract class CompatibilitySince0912Tests(string version) : CompatibilitySince0911Tests(version)
{
    private const string ProjectId = "5b0c2d1e-7a4f-4c3b-9e21-6f8d0a1b2c3d";
    private static readonly DateTimeOffset Saved = new(2026, 12, 10, 22, 0, 0, TimeSpan.FromHours(1));

    protected override void ExtendFiles(string folder)
    {
        base.ExtendFiles(folder);
        var projects = new PackageProjectStore(folder);
        var project = Assert.Single(projects.LoadAll().Projects);
        project.StandardReferenceOption = ReferenceOptions.Minimum;
        project.ScriptReferenceOption = ReferenceOptions.Latest;
        project.ReferenceFixes["Gale.NeckPack.1:/Custom/Atom/Person/Morphs/female/Gale/ThinNeck.vmi"] = "Custom/Atom/Person/Morphs/female/Gale/ThinNeck.vmi";
        projects.Save(project, Saved);
    }

    [Fact]
    public void The_reference_options_and_fixes_from_0_9_12_load()
    {
        var project = Assert.Single(new PackageProjectStore(CopySaved()).LoadAll().Projects);
        Assert.Equal(ProjectId, project.Id);
        Assert.Equal((ReferenceOptions.Minimum, ReferenceOptions.Latest), (project.StandardReferenceOption, project.ScriptReferenceOption));
        Assert.Equal("Custom/Atom/Person/Morphs/female/Gale/ThinNeck.vmi",
            project.ReferenceFixes["Gale.NeckPack.1:/Custom/Atom/Person/Morphs/female/Gale/ThinNeck.vmi"]);
    }
}

/// <summary>R1-25: data files exactly as version 0.9.11 wrote them, kept in tests/Fixtures/Data/0.9.11.</summary>
public sealed class Compatibility0911Tests() : CompatibilitySince0911Tests("0.9.11");

/// <summary>The saved data of a version from 0.9.11 on: the 0.9.10 checks plus the detail pane's last tab (U2-4).</summary>
public abstract class CompatibilitySince0911Tests(string version) : CompatibilitySince0910Tests(version)
{
    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        settings.Ui.DetailTab = "dependencies";
    }

    [Fact]
    public void The_detail_tab_from_0_9_11_loads()
    {
        var settings = new SettingsStore(CopySaved()).Load().Value;
        Assert.Equal("dependencies", settings.Ui.DetailTab);
    }
}

/// <summary>
/// The saved data of a version from 0.9.10 on: the 0.9.9 checks plus the backup settings (D18-4), a
/// texture set's material choice (T6-3), the health check's ignore list and last run (D18-5), the
/// Cleanup tab's choices with spots and painted masks (T9-2, T9-2b) and a package project (D17-2).
/// </summary>
public abstract class CompatibilitySince0910Tests(string version) : CompatibilitySince099Tests(version)
{
    private static readonly DateTimeOffset HealthRun = new(2026, 12, 10, 8, 30, 0, TimeSpan.FromHours(1));
    private const string Look = "Kestrel.Hana:Custom/Atom/Person/Textures/Kestrel/Hana";
    private const string ProjectId = "5b0c2d1e-7a4f-4c3b-9e21-6f8d0a1b2c3d";

    protected override bool SavedHealthCheck => true;

    protected override string[] BackedUpFiles => [.. base.BackedUpFiles, CleanupChoicesStore.FileName];

    [Fact]
    public void The_upgrade_backup_from_0_9_10_copies_the_package_projects()
    {
        var backup = UpgradeBackup.Run(CopySaved(), "9.9.9", HealthRun);
        Assert.NotNull(backup);
        Assert.True(File.Exists(Path.Combine(backup, PackageProjectStore.FolderName, ProjectId + PackageProjectStore.Extension)));
    }

    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        settings.Backup.Folder = @"D:\Backups\VarManager";
        settings.Backup.KeepCount = 7;
        settings.Backup.Daily = false;
        user.SetTextureSetMaterial("Kestrel.Hana:Custom/Atom/Person/Textures/Kestrel/Hana", "set");
        user.SetHealthIgnored(["unreadable|AddonPackages/Velvet.Noor.2", "notes|Kestrel.Hana"], ignored: true);
        user.SetHealthLastRun(HealthRun);
    }

    protected override void ExtendFiles(string folder)
    {
        base.ExtendFiles(folder);
        var choicesPath = Path.Combine(folder, CleanupChoicesStore.FileName);
        if (File.Exists(choicesPath))
            File.Delete(choicesPath);
        var choices = new CleanupChoicesStore(choicesPath);
        choices.Load();
        choices.SetSpots(Look, "torso", [new CleanupSpot { Id = "b12", X = 1024.5, Y = 2048, Radius = 6.5, Resolution = 4096 }]);
        choices.SetMasks(Look, "torso",
        [
            new CleanupMask { Role = "protect", File = "protect_0123456789abcdef.png", Resolution = 4096 },
            new CleanupMask { Role = "fix", File = "fix_fedcba9876543210.png", Resolution = 4096, Region = "areola_l", Op = "add" },
        ]);

        var projects = new PackageProjectStore(folder);
        var project = PackageProject.New(HealthRun);
        project.Id = ProjectId;
        project.Creator = "Kestrel";
        project.PackageName = "Beach_Scene";
        project.License = "CC BY";
        project.Description = "A beach at dusk";
        project.Folders = ["Saves/scene/Kestrel/Beach"];
        project.Files = ["Custom/Atom/Person/Textures/Kestrel/Sand_D.png"];
        project.Excluded = ["Saves/scene/Kestrel/Beach/old.json"];
        project.LastBuildVersion = 3;
        projects.Save(project, HealthRun);
    }

    [Fact]
    public void The_backup_settings_from_0_9_10_load()
    {
        var backup = new SettingsStore(CopySaved()).Load().Value.Backup;
        Assert.Equal(@"D:\Backups\VarManager", backup.Folder);
        Assert.Equal(7, backup.KeepCount);
        Assert.False(backup.Daily);
        Assert.True(backup.BeforeApply);
    }

    [Fact]
    public void The_material_choice_and_health_check_from_0_9_10_load()
    {
        var user = new UserStore(CopySaved());
        user.Load();
        Assert.Equal("set", user.TextureSetMaterial("kestrel.hana:Custom/Atom/Person/Textures/Kestrel/Hana"));
        Assert.Equal(["notes|Kestrel.Hana", "unreadable|AddonPackages/Velvet.Noor.2"], user.HealthIgnored().Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(HealthRun, user.HealthLastRun());
    }

    [Fact]
    public void The_cleanup_choices_from_0_9_10_load()
    {
        var choices = new CleanupChoicesStore(Path.Combine(CopySaved(), CleanupChoicesStore.FileName));
        Assert.Equal(DataFileLoadStatus.Loaded, choices.Load().Status);
        var spot = Assert.Single(choices.Spots(Look, "torso"));
        Assert.Equal(("b12", 1024.5, 2048d, 6.5, 4096), (spot.Id, spot.X, spot.Y, spot.Radius, spot.Resolution));
        Assert.Equal(["b12"], choices.Disabled(Look, "torso"));
        var masks = choices.Masks(Look, "torso");
        Assert.Equal(["fix", "protect"], masks.Select(m => m.Role));
        Assert.Equal(("fix_fedcba9876543210.png", "areola_l", "add"), (masks[0].File, masks[0].Region, masks[0].Op));
        Assert.Equal(4096, masks[1].Resolution);
    }

    [Fact]
    public void The_package_project_from_0_9_10_loads()
    {
        var load = new PackageProjectStore(CopySaved()).LoadAll();
        Assert.Empty(load.Problems);
        var project = Assert.Single(load.Projects);
        Assert.Equal(ProjectId, project.Id);
        Assert.Equal(("Kestrel", "Beach_Scene", "CC BY", "A beach at dusk"), (project.Creator, project.PackageName, project.License, project.Description));
        Assert.Equal(["Saves/scene/Kestrel/Beach"], project.Folders);
        Assert.Equal(["Custom/Atom/Person/Textures/Kestrel/Sand_D.png"], project.Files);
        Assert.Equal(["Saves/scene/Kestrel/Beach/old.json"], project.Excluded);
        Assert.Equal(3, project.LastBuildVersion);
        Assert.Equal("Last built as version 3", project.LastBuildText);
    }
}

/// <summary>
/// The saved data of a version from 0.9.9 on: the 0.9.8 checks plus the Texture Studio job history
/// (T9-4) and used-by including stored packages (D18-6).
/// </summary>
public abstract class CompatibilitySince099Tests(string version) : CompatibilitySince098Tests(version)
{
    private static readonly DateTimeOffset RunStarted = new(2026, 12, 9, 22, 15, 0, TimeSpan.FromHours(1));

    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        settings.Ui.List("library").UsedByIncludesStored = true;
    }

    protected override void ExtendFiles(string folder)
    {
        base.ExtendFiles(folder);
        var path = Path.Combine(folder, StudioHistory.FileName);
        if (File.Exists(path))
            File.Delete(path);
        var history = new StudioHistory(path);
        history.Load();
        history.Record(new StudioRun
        {
            Id = "run-0001", Tab = "cleanup", Subject = "Kestrel.Hana:Custom/Atom/Person/Textures/Kestrel/Hana",
            SubjectLabel = "Hana", Job = "{\"type\":\"tone-match\",\"seed\":7}", JobType = "tone-match",
            Started = RunStarted, Finished = RunStarted.AddSeconds(42), Result = StudioRunResults.Done,
            OutputFolder = @"C:\VarManagerData\staging\run-0001",
            Outputs = [@"C:\VarManagerData\staging\run-0001\Hana_D.3f9a.png"],
        });
        history.Record(new StudioRun
        {
            Id = "run-0002", Tab = "convert", Subject = @"folder:D:\DAZ\Skins\V4", SubjectLabel = "V4",
            Job = "{\"type\":\"convert\"}", JobType = "convert",
            Started = RunStarted.AddMinutes(5), Finished = RunStarted.AddMinutes(6), Result = StudioRunResults.Failed,
            Message = "The source folder has no diffuse map.", OutputFolder = @"C:\VarManagerData\staging\run-0002",
        });
    }

    [Fact]
    public void Used_by_including_stored_packages_from_0_9_9_loads()
    {
        var result = new SettingsStore(CopySaved()).Load();
        Assert.True(result.Value.Ui.List("library").UsedByIncludesStored);
        Assert.False(result.Value.Ui.List("looks").UsedByIncludesStored);
    }

    [Fact]
    public void The_Texture_Studio_history_from_0_9_9_loads()
    {
        var history = new StudioHistory(Path.Combine(CopySaved(), StudioHistory.FileName));

        Assert.Equal(DataFileLoadStatus.Loaded, history.Load().Status);
        Assert.Equal(["run-0001", "run-0002"], history.Runs.Select(r => r.Id));
        var done = history.Runs[0];
        Assert.Equal("cleanup", done.Tab);
        Assert.Equal("tone-match", done.JobType);
        Assert.Equal("{\"type\":\"tone-match\",\"seed\":7}", done.Job);
        Assert.Equal(StudioRunResults.Done, done.Result);
        Assert.Equal(RunStarted, done.Started);
        Assert.Equal([@"C:\VarManagerData\staging\run-0001\Hana_D.3f9a.png"], done.Outputs);
        var failed = history.Runs[1];
        Assert.Equal(StudioRunResults.Failed, failed.Result);
        Assert.Equal("The source folder has no diffuse map.", failed.Message);
        Assert.Empty(failed.Outputs);
        Assert.Equal(["run-0002"], history.For(@"folder:d:\daz\skins\v4").Select(r => r.Id));
    }
}

/// <summary>The saved data of a version from 0.9.8 on: the 0.9.7 checks plus a sort type override (D16-1).</summary>
public abstract class CompatibilitySince098Tests(string version) : CompatibilitySince097Tests(version)
{
    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        user.SetSortType(["Kestrel.Hana"], "Hair");
    }

    [Fact]
    public void The_sort_type_override_from_0_9_8_loads()
    {
        var user = new UserStore(CopySaved());
        user.Load();
        Assert.Equal("Hair", user.SortType("Kestrel.Hana"));
        Assert.Null(user.SortType("Velvet.Noor"));
    }
}

/// <summary>The saved data of a version from 0.9.7 on: the 0.9.6 checks plus package notes (D16-2).</summary>
public abstract class CompatibilitySince097Tests(string version) : CompatibilitySince096Tests(version)
{
    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        user.SetNote([("Kestrel.Hana", 1)], "skin normal map missing, otherwise fine");
        user.SetNote([("Velvet.Noor", 2)], "v2 lost its gloss map", versionOnly: true);
    }

    [Fact]
    public void The_package_notes_from_0_9_7_load()
    {
        var user = new UserStore(CopySaved());
        user.Load();
        Assert.Equal("skin normal map missing, otherwise fine", user.Note("Kestrel.Hana", 1));
        Assert.Equal("skin normal map missing, otherwise fine", user.SharedNote("Kestrel.Hana"));
        Assert.Equal("v2 lost its gloss map", user.Note("Velvet.Noor", 2));
        Assert.True(user.HasVersionNote("Velvet.Noor", 2));
    }

    [Fact]
    public void Texture_set_favorites_start_empty_and_saving_one_keeps_the_rest()
    {
        var folder = CopySaved();
        var user = new UserStore(folder);
        user.Load();
        Assert.Empty(user.TextureSetFavorites());

        user.SetTextureSetFavorite(["Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap"], true);

        var reloaded = new UserStore(folder);
        reloaded.Load();
        Assert.True(reloaded.IsTextureSetFavorite("Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap"));
        Assert.Equal("v2 lost its gloss map", reloaded.Note("Velvet.Noor", 2));
        Assert.True(reloaded.IsHidden("Gale.Bob"));
        Assert.NotNull(reloaded.Disabled("Velvet.Noor.2"));
    }
}

/// <summary>The saved data of a version from 0.9.6 on: the 0.9.4 checks plus the DAZ library folder (T2-2).</summary>
public abstract class CompatibilitySince096Tests(string version) : CompatibilitySince094Tests(version)
{
    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        base.Extend(settings, user, entries);
        settings.Folders.DazLibrary = @"D:\DAZ Library";
    }

    [Fact]
    public void The_DAZ_library_folder_from_0_9_6_loads()
    {
        var settings = new SettingsStore(CopySaved()).Load().Value;
        Assert.Equal(@"D:\DAZ Library", settings.Folders.DazLibrary);
    }
}

/// <summary>The saved data of a version from 0.9.4 on: the 0.9.1 checks plus the Keep folder, Keep and Move back entries and hidden looks.</summary>
public abstract class CompatibilitySince094Tests(string version) : CompatibilitySince091Tests(version)
{
    protected override void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
        settings.Folders.KeepFolder = @"D:\VaM Keep";
        settings.Ui.List("looks").ShowKept = true;
        settings.Ui.List("looks").ShowHidden = true;
        user.SetHidden(["Gale.Bob"], true);
        entries.Add(new PendingEntry
        {
            Id = new Guid("11111111-0000-0000-0000-000000000004"), Action = "Keep", Title = "Keep Wren.Mia.1", StagedAt = When,
            Steps =
            [
                PendingStep.Copy(@"C:\VaM\AddonPackages\Looks\Wren.Mia.1.var", @"D:\VaM Archive\Wren\Wren.Mia.1.var"),
                PendingStep.Move(@"C:\VaM\AddonPackages\Looks\Wren.Mia.1.var", @"D:\VaM Keep\Looks\Wren.Mia.1.var"),
            ],
        });
        entries.Add(new PendingEntry
        {
            Id = new Guid("11111111-0000-0000-0000-000000000005"), Action = "MoveBack", Title = "Move Wren.Ada.1 back to AddonPackages", StagedAt = When,
            Group = "Move kept looks back to AddonPackages (1)",
            Steps = [PendingStep.Move(@"D:\VaM Keep\Wren.Ada.1.var", @"C:\VaM\AddonPackages\Wren.Ada.1.var")],
        });
    }

    [Fact]
    public void The_Keep_folder_and_hidden_looks_from_0_9_4_load()
    {
        var folder = CopySaved();
        var settings = new SettingsStore(folder).Load().Value;
        var user = new UserStore(folder);
        user.Load();

        Assert.Equal(@"D:\VaM Keep", settings.Folders.KeepFolder);
        Assert.True(settings.Ui.List("looks").ShowKept);
        Assert.True(settings.Ui.List("looks").ShowHidden);
        Assert.True(user.IsHidden("Gale.Bob"));
        Assert.False(user.IsHidden("Kestrel.Hana"));
    }

    [Fact]
    public void Keep_and_Move_back_changes_from_0_9_4_load()
    {
        var queue = new PendingQueue(CopySaved(), null!, new NoVam(), () => new QueueLocations(null, null, null));

        Assert.Equal(["Disable", "Delete", "Extract", "Keep", "MoveBack"], queue.Entries.Select(e => e.Action));
        Assert.Equal([PendingStepKind.Copy, PendingStepKind.Move], queue.Entries[3].Steps.Select(s => s.Kind));
        Assert.Equal(@"D:\VaM Keep\Looks\Wren.Mia.1.var", queue.Entries[3].Steps[1].Destination);
        Assert.Equal("Move kept looks back to AddonPackages (1)", queue.Entries[4].Group);
    }
}

/// <summary>
/// The saved data of a version from 0.9.1 on. Covers what 0.9.1 added over 0.9: the To be deleted
/// folder (R1-3), Archive and Delete entries (R1-2, R1-3) and Extract steps (R1-6). Each version keeps
/// its own folder, written once with VM_WRITE_COMPAT_FIXTURES=&lt;version&gt;; never edit a saved folder.
/// </summary>
public abstract class CompatibilitySince091Tests(string version) : IDisposable
{
    private readonly string Version = version;
    protected static readonly DateTimeOffset When = new(2026, 12, 6, 21, 0, 0, TimeSpan.FromHours(1));

    private readonly TempDirectory _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Saved => Path.Combine(FindRepoRoot(), "tests", "Fixtures", "Data", Version);

    /// <summary>Adds what a later version stores, before the files are written; nothing for 0.9.1 to 0.9.3.</summary>
    protected virtual void Extend(AppSettings settings, UserStore user, List<PendingEntry> entries)
    {
    }

    /// <summary>Writes the data files a later version adds of its own into the saved folder; nothing before 0.9.9.</summary>
    protected virtual void ExtendFiles(string folder)
    {
    }

    protected string CopySaved() => Copy();

    /// <summary>True from 0.9.10 on, when the saved user.json holds a health check (D18-5).</summary>
    protected virtual bool SavedHealthCheck => false;

    /// <summary>The top-level files the upgrade backup copies from this version's saved folder.</summary>
    protected virtual string[] BackedUpFiles => ["actions.jsonl", "pending.json", "settings.json", "user.json"];

    private string Copy()
    {
        var folder = _temp.Combine("VarManagerData");
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(Saved, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(folder, Path.GetRelativePath(Saved, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
        return folder;
    }

    [Fact]
    public virtual void A_data_folder_without_the_Skin_Builder_tray_loads_with_an_empty_tray_and_saving_one_keeps_the_rest()
    {
        // T13-2 adds skinbuildertray.json; no released version wrote it.
        var folder = Copy();
        var path = Path.Combine(folder, SkinTrayStore.FileName);
        Assert.False(File.Exists(path));
        var tray = new SkinTrayStore(path);
        Assert.Equal(DataFileLoadStatus.Missing, tray.Load().Status);
        Assert.Empty(tray.Groups);
        Assert.False(File.Exists(path)); // loading writes nothing

        tray.Add(new SkinTrayGroup { Tool = SkinTrayTools.Convert, Source = "example", Items = [new SkinTrayItem { Path = @"C:\x\hana_face_D_000001.png", Kind = "face-diffuse" }] });
        var reloaded = new SkinTrayStore(path);
        Assert.Equal(DataFileLoadStatus.Loaded, reloaded.Load().Status);
        Assert.Single(reloaded.Groups);

        // T13-3 adds skinbuilder.json (the skin preset being built); no released version wrote it either.
        var gridPath = Path.Combine(folder, SkinGridStore.FileName);
        Assert.False(File.Exists(gridPath));
        var grid = new SkinGridStore(gridPath);
        Assert.Equal(DataFileLoadStatus.Missing, grid.Load().Status);
        Assert.True(grid.Grid.IsEmpty);
        Assert.False(File.Exists(gridPath));
        Assert.NotNull(grid.Grid.FillFromSend(reloaded.Groups[0], _ => false));
        grid.Save();
        Assert.Equal(DataFileLoadStatus.Loaded, grid.Load().Status);
        Assert.Single(grid.Grid.Filled);

        // T13-4 adds the sliders to skinbuilder.json, and skinprofiles.json (the user's slider profiles).
        var profilesPath = Path.Combine(folder, SkinProfileStore.FileName);
        Assert.False(File.Exists(profilesPath));
        var profiles = new SkinProfileStore(profilesPath);
        Assert.Equal(DataFileLoadStatus.Missing, profiles.Load().Status);
        Assert.Equal(SkinProfiles.BuiltIn.Select(p => p.Name), profiles.All.Select(p => p.Name));
        Assert.False(File.Exists(profilesPath));
        Assert.False(grid.Grid.Sliders.IsChanged(SkinProfiles.VamDefault));
        profiles.Add("Mine", grid.Grid.Sliders);
        Assert.Equal(DataFileLoadStatus.Loaded, new SkinProfileStore(profilesPath).Load().Status);
        var user = new UserStore(folder);
        Assert.Equal(DataFileLoadStatus.Loaded, user.Load().Status);
        Assert.Equal(["keep"], user.Tags("Kestrel.Hana"));
        Assert.Equal(DataFileLoadStatus.Loaded, new SettingsStore(folder).Load().Status);
    }

    [Fact]
    public void Settings_from_0_9_1_load_with_the_To_be_deleted_folder()
    {
        var result = new SettingsStore(Copy()).Load();

        Assert.Equal(DataFileLoadStatus.Loaded, result.Status);
        Assert.Equal(@"C:\VaM", result.Value.Folders.VamRoot);
        Assert.Equal(@"D:\VaM Archive", result.Value.Folders.ArchiveRoot);
        Assert.Equal(@"D:\To be deleted", result.Value.Folders.ToBeDeletedFolder);
        Assert.Equal(["Archive", "Inbox"], result.Value.Ui.List("looks").HiddenLocations);
    }

    [Fact]
    public void Your_tags_and_archived_packages_from_0_9_1_load()
    {
        var user = new UserStore(Copy());

        Assert.Equal(DataFileLoadStatus.Loaded, user.Load().Status);
        Assert.Equal(["keep"], user.Tags("Kestrel.Hana"));
        Assert.Equal(@"D:\VaM Archive\Velvet\Velvet.Noor.2.var", user.Disabled("Velvet.Noor.2")!.ArchiveCopy);
    }

    [Fact]
    public void Texture_set_material_choices_start_empty_and_saving_one_keeps_the_rest()
    {
        // T6-3 adds textureSetMaterials to user.json; no released version wrote it.
        var folder = Copy();
        var user = new UserStore(folder);
        user.Load();
        Assert.Null(user.TextureSetMaterial("Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap"));

        user.SetTextureSetMaterial("Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap", "set");

        var reloaded = new UserStore(folder);
        Assert.Equal(DataFileLoadStatus.Loaded, reloaded.Load().Status);
        Assert.Equal("set", reloaded.TextureSetMaterial("kestrel.hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap"));
        Assert.Equal(["keep"], reloaded.Tags("Kestrel.Hana"));
        Assert.NotNull(reloaded.Disabled("Velvet.Noor.2"));
    }

    [Fact]
    public void Health_check_ignores_start_empty_and_saving_one_keeps_the_rest()
    {
        // D18-5 adds healthCheck to user.json; versions before 0.9.10 never wrote it.
        var folder = Copy();
        var user = new UserStore(folder);
        user.Load();
        if (!SavedHealthCheck)
        {
            Assert.Empty(user.HealthIgnored());
            Assert.Null(user.HealthLastRun());
        }
        var before = user.HealthIgnored().Count;

        user.SetHealthIgnored(["old-version|Gale.Bob.1"], true);
        user.SetHealthLastRun(When);

        var reloaded = new UserStore(folder);
        Assert.Equal(DataFileLoadStatus.Loaded, reloaded.Load().Status);
        Assert.Contains("old-version|Gale.Bob.1", reloaded.HealthIgnored());
        Assert.Equal(before + 1, reloaded.HealthIgnored().Count);
        Assert.Equal(When, reloaded.HealthLastRun());
        Assert.Equal(["keep"], reloaded.Tags("Kestrel.Hana"));
        Assert.NotNull(reloaded.Disabled("Velvet.Noor.2"));
    }

    [Fact]
    public virtual void Genitals_donor_choices_start_empty_and_saving_them_keeps_the_rest()
    {
        // T11-8b adds genitals to settings.json and genitalDonors to user.json; no released version wrote them.
        var folder = Copy();
        var settingsStore = new SettingsStore(folder);
        var settings = settingsStore.Load().Value;
        Assert.Null(settings.Genitals.DefaultDonor);
        Assert.Null(settings.Genitals.AddedDonors);
        var user = new UserStore(folder);
        user.Load();
        const string look = "Kestrel.Hana:/Custom/Atom/Person/Appearance/Kestrel/Preset_Skin.vap";
        Assert.Null(user.GenitalDonor(look));
        Assert.Equal(GenitalDonorKeys.FemaleBase, GenitalDonorKeys.Resolve(null, user.GenitalDonor(look), settings.Genitals.DefaultDonor));

        settings.Genitals.DefaultDonor = "Moss.Gens:/Custom/Atom/Person/Textures/Moss/Rosy/genitalsD.png";
        settings.Genitals.AddedDonors = [@"D:\Donors"];
        settingsStore.Save(settings);
        user.SetGenitalDonor(look, GenitalDonorKeys.FemaleBase);

        var reloadedSettings = new SettingsStore(folder).Load();
        Assert.Equal(DataFileLoadStatus.Loaded, reloadedSettings.Status);
        Assert.Equal(@"C:\VaM", reloadedSettings.Value.Folders.VamRoot);
        Assert.Equal([@"D:\Donors"], reloadedSettings.Value.Genitals.AddedDonors);
        var reloaded = new UserStore(folder);
        Assert.Equal(DataFileLoadStatus.Loaded, reloaded.Load().Status);
        Assert.Equal(GenitalDonorKeys.FemaleBase, reloaded.GenitalDonor(look));
        Assert.Equal(["keep"], reloaded.Tags("Kestrel.Hana"));
        Assert.NotNull(reloaded.Disabled("Velvet.Noor.2"));
    }

    [Fact]
    public virtual void The_swatch_count_colour_starts_at_the_default_and_saving_it_keeps_the_rest()
    {
        // T13-6 adds skinBuilder to settings.json; no released version wrote it.
        var folder = Copy();
        var store = new SettingsStore(folder);
        var settings = store.Load().Value;
        Assert.Null(settings.SkinBuilder.SwatchTextColor);
        Assert.Equal(SkinBuilderSettings.DefaultSwatchTextColor, settings.SkinBuilder.EffectiveSwatchTextColor());

        settings.SkinBuilder.SwatchTextColor = "#00FF80";
        store.Save(settings);

        var reloaded = new SettingsStore(folder).Load();
        Assert.Equal(DataFileLoadStatus.Loaded, reloaded.Status);
        Assert.Equal("#00FF80", reloaded.Value.SkinBuilder.EffectiveSwatchTextColor());
        Assert.Equal(@"C:\VaM", reloaded.Value.Folders.VamRoot);
        Assert.Equal(@"D:\To be deleted", reloaded.Value.Folders.ToBeDeletedFolder);
    }

    [Fact]
    public void Archive_Delete_and_Extract_changes_from_0_9_1_load()
    {
        var queue = new PendingQueue(Copy(), null!, new NoVam(), () => new QueueLocations(null, null, null));

        Assert.Equal(DataFileLoadStatus.Loaded, queue.LoadStatus);
        Assert.Equal(["Disable", "Delete", "Extract"], queue.Entries.Take(3).Select(e => e.Action));
        var delete = Assert.Single(queue.Entries[1].Steps);
        Assert.Equal(PendingStepKind.Move, delete.Kind);
        Assert.Equal(@"D:\To be deleted\Moss.Grove.1.var", delete.Destination);
        var extract = queue.Entries[2].Steps;
        Assert.All(extract, s => Assert.Equal(PendingStepKind.Extract, s.Kind));
        Assert.Equal(["Custom/Atom/Person/Morphs/female/Kestrel/Nose.vmi", "Custom/Atom/Person/Morphs/female/Kestrel/Nose.vmb"], extract.Select(s => s.Entry));
        Assert.Equal(@"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmb", extract[1].Destination);
    }

    [Fact]
    public void An_extract_in_the_action_log_from_0_9_1_reads()
    {
        var read = new ActionLog(Copy()).ReadAll();

        Assert.Equal(0, read.UnreadableLines);
        var entry = Assert.Single(read.Entries);
        Assert.Equal(FileOpKind.Extract, entry.Action);
        Assert.Equal(@"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmi", entry.Destination);
    }

    [Fact]
    public void The_upgrade_backup_from_0_9_1_keeps_what_cant_be_rebuilt()
    {
        var backup = UpgradeBackup.Run(Copy(), "9.9.9", When);

        Assert.NotNull(backup);
        Assert.EndsWith("2026-12-06 2100 " + Version + " to 9.9.9", backup);
        Assert.Equal(BackedUpFiles.Order(StringComparer.Ordinal),
            Directory.GetFiles(backup).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    /// <summary>Writes the saved files with this build's code, only when asked (VM_WRITE_COMPAT_FIXTURES=&lt;version&gt;).</summary>
    [Fact]
    public void Write_the_saved_files_when_asked()
    {
        if (Environment.GetEnvironmentVariable("VM_WRITE_COMPAT_FIXTURES") != Version)
            return;
        var folder = Saved;
        Directory.CreateDirectory(folder);

        var settings = new AppSettings();
        settings.Folders.VamRoot = @"C:\VaM";
        settings.Folders.ArchiveRoot = @"D:\VaM Archive";
        settings.Folders.ToBeDeletedFolder = @"D:\To be deleted";
        settings.Ui.List("looks").HiddenLocations = ["Archive", "Inbox"];

        var user = new UserStore(folder);
        user.Load();
        user.AddTag(["Kestrel.Hana"], "keep");
        user.RecordDisabled([("Velvet.Noor.2", new DisabledPackage { Folder = "", ArchiveCopy = @"D:\VaM Archive\Velvet\Velvet.Noor.2.var", DisabledAt = When })]);

        const string Package = @"C:\VaM\AddonPackages\Kestrel.Hana.1.var";
        const string Morph = "Custom/Atom/Person/Morphs/female/Kestrel/Nose";
        List<PendingEntry> entries =
            [
                new PendingEntry
                {
                    Id = new Guid("11111111-0000-0000-0000-000000000001"), Action = "Disable", Title = "Archive Velvet.Noor.2", StagedAt = When,
                    Steps = [PendingStep.Move(@"C:\VaM\AddonPackages\Velvet.Noor.2.var", @"D:\VaM Archive\Velvet\Velvet.Noor.2.var")],
                },
                new PendingEntry
                {
                    Id = new Guid("11111111-0000-0000-0000-000000000002"), Action = "Delete", Title = "Delete Moss.Grove.1", StagedAt = When,
                    Steps = [PendingStep.Move(@"C:\VaM\AddonPackages\Moss.Grove.1.var", @"D:\To be deleted\Moss.Grove.1.var")],
                },
                new PendingEntry
                {
                    Id = new Guid("11111111-0000-0000-0000-000000000003"), Action = "Extract", Title = "Extract morph Nose from Kestrel.Hana.1", StagedAt = When,
                    Steps =
                    [
                        PendingStep.Extract(Package, Morph + ".vmi", @"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmi"),
                        PendingStep.Extract(Package, Morph + ".vmb", @"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmb"),
                    ],
                },
            ];
        Extend(settings, user, entries);
        new SettingsStore(folder).Save(settings);
        DataFile.Save(Path.Combine(folder, PendingQueue.FileName), new PendingFile { Entries = entries });

        var log = Path.Combine(folder, ActionLog.FileName);
        if (File.Exists(log))
            File.Delete(log);
        new ActionLog(folder).Append(new ActionLogEntry
        {
            Timestamp = When, Action = FileOpKind.Extract, Result = FileOpOutcome.Done,
            Source = Package + ":/" + Morph + ".vmi", Destination = @"C:\VaM\Custom\Atom\Person\Morphs\female\Kestrel\Nose.vmi", Sha256 = new string('d', 64), Size = 82,
        });

        ExtendFiles(folder);
        DataFile.Save(Path.Combine(folder, DataFolderVersion.FileName), new DataFolderVersion { AppVersion = Version });

        foreach (var bak in Directory.GetFiles(folder, "*" + DataFile.BackupSuffix))
            File.Delete(bak);
    }

    protected sealed class NoVam : IVamProcessDetector
    {
        public bool IsVamRunning() => false;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repository root (VarManager.slnx) not found.");
    }
}
