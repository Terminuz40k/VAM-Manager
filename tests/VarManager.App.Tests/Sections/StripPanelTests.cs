using VarManager.App.Sections;
using VarManager.Core.Index;
using VarManager.Core.Settings;
using VarManager.Core.Strip;

namespace VarManager.App.Tests.Sections;

/// <summary>D11-2: the strip panel in the detail pane, and the strip settings.</summary>
public sealed class StripPanelTests
{
    private static readonly IndexRecord Look = new()
    {
        Path = @"C:\VaM\AddonPackages\Kestrel.Hana.1.var",
        Location = PackageLocation.AddonPackages,
        FullName = "Kestrel.Hana.1",
        Dependencies = ["Missing.Skin.1", "Plug.In.2", "Gale.Bob.3"],
    };

    private static readonly IReadOnlyList<StripCandidate> Candidates =
    [
        new("Missing.Skin.1", true, [], 0, [new StripUse("Saves/scene/Hana.json", "Missing.Skin.1:/skin_D.jpg", StripUseKind.Character)]),
        new("Plug.In.2", true, [], 0, [new StripUse("Saves/scene/Hana.json", "Plug.In.2:/Pose.cs", StripUseKind.Plugin)]),
        new("Gale.Bob.3", false, ["Gale.Base.1"], 1, []),
    ];

    private readonly StripSettings _settings = new();
    private readonly List<IReadOnlyList<string>> _planned = [];
    private readonly List<StripPlan> _staged = [];

    private StripPanelViewModel Panel() => new(Look, new StripActions(
        _ => Task.FromResult(Candidates),
        (record, _, names) =>
        {
            _planned.Add(names);
            var problem = names.Count == 0 ? "Tick the dependencies to strip." : null;
            return Task.FromResult(new StripPlan(record, names, problem is null ? new() { RemoveDependencies = [.. names] } : null, "archive", false,
                problem is null ? "{ }" : null, names.Contains("Missing.Skin.1") ? ["Missing.Skin.1 is used by the character"] : [], problem));
        },
        plan =>
        {
            _staged.Add(plan);
            return "Staged. Apply it on the Pending screen.";
        },
        () => _settings));

    [Fact]
    public async Task Opening_ticks_missing_dependencies_but_keeps_plugins_and_says_what_each_is()
    {
        var panel = Panel();

        await panel.OpenAsync();

        Assert.True(panel.IsOpen);
        Assert.Equal([true, false, false], panel.Rows.Select(r => r.IsChecked));
        Assert.Equal("Missing · used by the character (1 file)", panel.Rows[0].Detail);
        Assert.Equal("Missing · plugin (1 file), kept by Settings", panel.Rows[1].Detail);
        Assert.Equal("Installed · not used by the package · with 1 nested, 1 missing", panel.Rows[2].Detail);
        Assert.Equal(["Missing.Skin.1"], _planned.Last());
        Assert.Equal(["Missing.Skin.1 is used by the character"], panel.Warnings);
        Assert.Equal("Strip 1 dependency", panel.StageText);
        Assert.True(panel.HasNewMeta);
    }

    [Fact]
    public async Task Ticking_plans_again_and_staging_reports_back()
    {
        var panel = Panel();
        await panel.OpenAsync();

        panel.Rows[0].IsChecked = false;
        await Task.Yield();
        Assert.Empty(_planned.Last());
        Assert.False(panel.StageCommand.CanExecute(null));
        Assert.Equal("Tick the dependencies to strip.", panel.Problem);

        panel.Rows[1].IsChecked = true;
        panel.Rows[2].IsChecked = true;
        await Task.Yield();
        Assert.Equal(["Plug.In.2", "Gale.Bob.3"], _planned.Last());
        Assert.Equal("Strip 2 dependencies", panel.StageText);
        Assert.Empty(panel.Warnings);

        panel.StageCommand.Execute(null);

        Assert.Equal(["Plug.In.2", "Gale.Bob.3"], Assert.Single(_staged).Strip);
        Assert.Equal("Staged. Apply it on the Pending screen.", panel.Status);
    }

    [Fact]
    public async Task Without_keeping_plugins_a_missing_plugin_is_ticked_too()
    {
        _settings.KeepPluginDependencies = false;
        var panel = Panel();

        await panel.OpenAsync();

        Assert.Equal([true, true, false], panel.Rows.Select(r => r.IsChecked));
        Assert.Equal("Missing · plugin (1 file)", panel.Rows[1].Detail);
    }

    [Fact]
    public void Strip_settings_are_saved_when_changed()
    {
        var settings = new AppSettings();
        var saves = 0;
        var vm = new SettingsSectionViewModel(settings, _ => saves++, _ => null, "data");

        Assert.True(vm.KeepPluginDependencies);
        Assert.Equal(StripUsePolicy.WarnIfCharacter, vm.SelectedStripUse.Value);
        Assert.Equal(4, vm.StripUseOptions.Count);

        vm.KeepPluginDependencies = false;
        vm.SelectedStripUse = vm.StripUseOptions.Single(o => o.Value == StripUsePolicy.Block);

        Assert.False(settings.Strip.KeepPluginDependencies);
        Assert.Equal(StripUsePolicy.Block, settings.Strip.WhenUsed);
        Assert.Equal(2, saves);
    }
}
