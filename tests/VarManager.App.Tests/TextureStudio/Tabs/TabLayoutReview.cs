using VarManager.Fixtures;
using VarManager.App.TextureStudio;
using VarManager.App.TextureStudio.Layout;
using VarManager.App.TextureStudio.Tabs;
using VarManager.App.Tests.TextureStudio.Layout;

namespace VarManager.App.Tests.TextureStudio.Tabs;

/// <summary>
/// Review output for U3-2: the four picture tabs on the new page, rendered offscreen from the real screen at 1600x1000,
/// 1100x800 and 900x560. Writes PNGs to out/review/U3-2/ (or the folder in VM_REVIEW_OUT) only when VM_REVIEW is set; one class
/// per process, as the other review classes.
/// </summary>
[Collection(LargeImages.Name)]
public class TabLayoutReview
{
    private sealed class ReviewFactAttribute : FactAttribute
    {
        public ReviewFactAttribute()
        {
            if (Environment.GetEnvironmentVariable("VM_REVIEW") is not { Length: > 0 })
                Skip = "Review output: set VM_REVIEW=1 to write it.";
        }
    }

    private static readonly (string Name, double Width, double Height)[] Sizes = [("1600x1000", 1600, 1000), ("1100x800", 1100, 800), ("900x560", 900, 560)];

    private static string OutFolder()
    {
        if (Environment.GetEnvironmentVariable("VM_REVIEW_OUT") is { Length: > 0 } given)
            return given;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                return Path.Combine(dir.FullName, "out", "review", "U3-2");
        }
        throw new InvalidOperationException("repo root not found");
    }

    private static void Shoot(TabHost host, string name, bool details = false)
    {
        host.ShowDetails(details);
        foreach (var (size, width, height) in Sizes)
            host.Render(Path.Combine(OutFolder(), $"{name}_{size}.png"), width, height);
    }

    [ReviewFact]
    public void Body_swap() => StudioStage.OnSta(() =>
    {
        using var fixture = Samples.G2fFolder is { } g2f ? new StudioFixture(g2f, size: 512) : new StudioFixture(size: 512);
        TabHost.EnsureApplication();
        using var host = new TabHost(fixture);
        host.Studio.SelectedTab = host.Studio.BodySwap;
        Shoot(host, "swap_nothing");
        fixture.PickBoth();
        StudioStage.Pump(host.Studio.BodySwap.Pending);
        Shoot(host, "swap_ready");
        StudioStage.Pump(host.Studio.BodySwap.RunAsync());
        StudioStage.Pump();
        Shoot(host, "swap_done");
    });

    [ReviewFact]
    public void Cleanup() => StudioStage.OnSta(() =>
    {
        // Detection is a stand-in with a fixed list of spots (the real one needs DAZ landmarks); the tile is the real sample.
        var registry = new VarManager.Textures.Jobs.JobRegistry().Register(new CleanupReviewTests.FakeClean());
        using var fixture = Samples.G2fFolder is { } g2f ? new StudioFixture(g2f, size: 512, registry: registry) : new StudioFixture(size: 512, registry: registry);
        TabHost.EnsureApplication();
        using var host = new TabHost(fixture);
        host.Studio.SelectedTab = host.Studio.Cleanup;
        Shoot(host, "cleanup_nothing");
        fixture.PickBoth();
        host.Studio.Cleanup.SelectTile("torso");
        StudioStage.Pump(host.Studio.Cleanup.Pending);
        Shoot(host, "cleanup_ready");
        StudioStage.Pump(host.Studio.Cleanup.RunAsync());
        StudioStage.Pump(host.Studio.Cleanup.Pending);
        Shoot(host, "cleanup_found");
        host.Studio.Cleanup.SelectTool(CleanupTabViewModel.Tools.Fix);
        Shoot(host, "cleanup_brush");
        StudioStage.Pump(host.Studio.Cleanup.RunAsync());
        StudioStage.Pump();
        Shoot(host, "cleanup_done");
    });

    [ReviewFact]
    public void Brows() => StudioStage.OnSta(() =>
    {
        using var fixture = Samples.G2fFolder is { } g2f ? new StudioFixture(g2f, size: 512) : new StudioFixture(size: 512);
        TabHost.EnsureApplication();
        using var host = new TabHost(fixture);
        host.Studio.SelectedTab = host.Studio.Brows;
        Shoot(host, "brows_nothing");
        fixture.PickBoth();
        StudioStage.Pump(host.Studio.Brows.Pending);
        Shoot(host, "brows_ready");
        StudioStage.Pump(host.Studio.Brows.RunAsync());
        StudioStage.Pump(host.Studio.Brows.ResultPending);
        Shoot(host, "brows_found");
        host.Studio.Brows.SelectOperation(BrowsTabViewModel.Remove);
        StudioStage.Pump(host.Studio.Brows.Pending);
        StudioStage.Pump(host.Studio.Brows.RunAsync());
        StudioStage.Pump();
        Shoot(host, "brows_done");
    });

    [ReviewFact]
    public void Convert() => StudioStage.OnSta(() =>
    {
        // A procedural skin (no real files): the whole-set list and a real conversion.
        using var fixture = new StudioFixture(size: 256);
        TabHost.EnsureApplication();
        using var host = new TabHost(fixture);
        var tab = host.Studio.Convert;
        host.Studio.SelectedTab = tab;
        Shoot(host, "convert_nothing");
        tab.SelectRoute("v4");
        tab.Resolution = 2048;
        tab.SourceFolder = SyntheticDaz.WriteSkin(fixture.Combine("skins", "Example Skin"));
        StudioStage.Pump(tab.Pending);
        Shoot(host, "convert_ready");
        tab.SelectMode(ConvertTabViewModel.WholeSetMode);
        StudioStage.Pump(tab.SetList.Pending);
        StudioStage.Pump(tab.Pending);
        Shoot(host, "convert_set");
        StudioStage.Pump(tab.RunAsync());
        StudioStage.Pump();
        Shoot(host, "convert_done");
    });

    [ReviewFact]
    public void Skin_builder() => StudioStage.OnSta(() =>
    {
        // The real G2F figure when the samples are there, else a procedural one.
        IReadOnlyList<VarManager.Core.Shared.CharacterUvSet> characters =
        [
            new() { Character = "Example A", UvSet = "UV: Base Female", Gender = "female" },
            new() { Character = "Example B", UvSet = "UV: Base Female", Gender = "female" },
        ];
        using var fixture = Samples.G2fFolder is { } g2f ? new StudioFixture(g2f, size: 256, characters: () => characters) : new StudioFixture(size: 256, characters: () => characters);
        TabHost.EnsureApplication();
        using var host = new TabHost(fixture);
        var tab = host.Studio.SkinBuilder;
        if (Samples.G2fFolder is null)
            tab.UsePage(new SkinBuilderPage(tab, host.Studio, TimeSpan.Zero, new SkinPreviewViewModel(_ => SkinPreviewViewModelTests.Sphere(), File.OpenRead)));
        host.Studio.SelectedPage = tab;
        Shoot(host, "skinbuilder_empty");
        tab.AddFolder(SkinBuilderTrayTests.SetFolder(fixture.Combine("vmtex", "set")));
        for (var i = 0; i < 400 && tab.Page.Preview.Image is null; i++)
            StudioStage.Pump(Task.Delay(50));
        StudioStage.Pump(tab.Page.Preview.Idle);
        tab.Page.Sections.TrayOpen = false;
        Shoot(host, "skinbuilder_filled");
        tab.Page.Sections.TrayOpen = true;
        Shoot(host, "skinbuilder_tray");
    });
}
