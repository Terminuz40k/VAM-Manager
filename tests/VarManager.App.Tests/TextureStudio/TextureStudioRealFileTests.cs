using VarManager.App.TextureStudio;
using VarManager.Core.TextureSets;
using VarManager.Textures.Daz;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Masks;
using VarManager.Textures.Uv;

namespace VarManager.App.Tests.TextureStudio;

/// <summary>
/// T9-1 acceptance on the real G2F figure: every tab's job, built in the UI over procedural maps, runs
/// to the end in the real job handler, with the user's Genesis2Female.dsf and Base Female.dsf from
/// samples/ (DAZ content, never in git). Skipped when the samples aren't there.
/// </summary>
public class TextureStudioRealFileTests
{
    /// <summary>Every variant but Convert, which runs on the synthetic V4 library in <see cref="TextureStudioJobTests"/> (no V4 kit in samples/).</summary>
    public static TheoryData<string, string> Variants
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var row in TextureStudioJobTests.Variants)
            {
                if ((string)row[0] != "convert")
                    data.Add((string)row[0], (string)row[1]);
            }
            return data;
        }
    }

    [SamplesTheory]
    [MemberData(nameof(Variants))]
    public void Each_tab_job_runs_with_the_real_handler_on_the_real_figure(string tab, string variant)
    {
        using var fixture = new StudioFixture(Samples.G2fFolder, faceDiffuse: size => FaceWithBrows(Samples.G2fFolder!, size));
        var view = TextureStudioJobTests.Arrange(fixture, tab, variant);
        Assert.True(view.CanBuild, view.ProblemsText);

        var result = JobRunner.Run(JobFile.Parse(view.JobJson), fixture.Data);

        Assert.NotEmpty(result.Files);
        Assert.All(result.Files, f => Assert.StartsWith(fixture.Paths.Roots.Staging, f.Path, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// T9-5 from the screen: the Body swap tab's combined job (tone match, then the neck seam, face
    /// direction) runs through Run with the real handlers, lists its outputs, shows the seam strip and
    /// is in the history; Re-run gives the same files. A second run cancelled once the tone step has
    /// written its files keeps nothing of either step.
    /// </summary>
    [SamplesFact]
    public async Task Body_swap_tone_and_seam_run_from_the_screen_and_cancel_keeps_nothing()
    {
        using var fixture = new StudioFixture(Samples.G2fFolder);
        var tab = (BodySwapTabViewModel)TextureStudioJobTests.Arrange(fixture, "body-swap", "face");
        Assert.True(tab.CanBuild, tab.ProblemsText);
        var output = tab.OutputFolder!;

        await tab.RunAsync().WaitAsync(TextureStudioRunTests.Limit);

        Assert.StartsWith("Done in ", tab.RunStatus);
        var names = tab.RunOutputs.Select(o => o.Name).ToList();
        Assert.Contains(names, n => n.StartsWith("faceD_tone_", StringComparison.Ordinal) && !n.Contains("_neckseam_", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("faceD_tone_", StringComparison.Ordinal) && n.Contains("_neckseam_", StringComparison.Ordinal));
        Assert.Contains(names, n => n.StartsWith("body-swap_report_", StringComparison.Ordinal));
        Assert.True(tab.HasReviewSheet);
        Assert.Contains("neck-seam_strip_", tab.ReviewSheetPath);
        var first = Assert.Single(tab.History);
        Assert.Equal(StudioRunResults.Done, first.Run.Result);
        var files = Directory.GetFiles(output).Select(File.ReadAllBytes).ToList();
        await tab.RerunAsync(first).WaitAsync(TextureStudioRunTests.Limit);
        Assert.Equal(files, Directory.GetFiles(output).Select(File.ReadAllBytes).ToList());

        // Cancel in the middle: another strength, so another output folder.
        tab.Strength = 0.5;
        var cancelled = tab.OutputFolder!;
        Assert.NotEqual(output, cancelled);
        var running = tab.RunAsync();
        var deadline = DateTime.UtcNow + TextureStudioRunTests.Limit;
        while (!(Directory.Exists(cancelled) && Directory.GetFiles(cancelled, "tone-log_*").Length > 0) && DateTime.UtcNow < deadline && !running.IsCompleted)
            await Task.Delay(5);
        tab.CancelCommand.Execute(null);
        await running.WaitAsync(TextureStudioRunTests.Limit);
        Assert.StartsWith("Cancelled.", tab.RunStatus);
        Assert.False(Directory.Exists(cancelled) && Directory.EnumerateFileSystemEntries(cancelled).Any());
        Assert.Equal(StudioRunResults.Cancelled, tab.History[0].Run.Result);
    }

    /// <summary>
    /// A face diffuse with dark brows painted into the brow search areas of the real figure (made at run
    /// time from the user's files, never stored), so the brow jobs find something to remove.
    /// </summary>
    internal static byte[] FaceWithBrows(string dazRoot, int size)
    {
        var files = StudioDaz.G2f(DazLibraryScanner.Scan(dazRoot));
        var source = MaskSourceFiles.Open(files.Figure!, files.UvSet!);
        var maps = UvTileMapBuilder.Build(source.Geometry, source.UvSet, MaskSourceFiles.FigureTile("face"), size);
        var generator = new RegionMaskGenerator(source.Geometry);
        var left = generator.Generate(maps, "brow_search_L")[0];
        var right = generator.Generate(maps, "brow_search_R")[0];
        var face = ImageIO.Load(new MemoryStream(StudioFixture.Skin(size, 0.86f, 0.68f, 0.58f, 1))).Image;
        for (var i = 0; i < face.Width * face.Height; i++)
        {
            if (Math.Max(left[i], right[i]) <= 0.5f)
                continue;
            face[0][i] = 0.28f;
            face[1][i] = 0.2f;
            face[2][i] = 0.16f;
        }
        return ImageIO.EncodePng(face);
    }
}

/// <summary>The user's samples/ folder (git-ignored), or the folder in VM_SAMPLES for a worktree.</summary>
internal static class Samples
{
    public static string? Root
    {
        get
        {
            if (Environment.GetEnvironmentVariable("VM_SAMPLES") is { Length: > 0 } configured)
                return Directory.Exists(configured) ? configured : null;
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                if (File.Exists(Path.Combine(dir.FullName, "VarManager.slnx")))
                {
                    var samples = Path.Combine(dir.FullName, "samples");
                    return Directory.Exists(samples) ? samples : null;
                }
            }
            return null;
        }
    }

    /// <summary>samples/Starter essentials, laid out like a DAZ library with the G2F figure and its UV sets; null when absent.</summary>
    public static string? G2fFolder =>
        Root is { } root && File.Exists(Path.Combine(root, "Starter essentials", "Genesis 2", "Female", "Genesis2Female.dsf"))
            ? Path.Combine(root, "Starter essentials")
            : null;
}

/// <summary>A theory that needs the G2F files in samples/: skipped, not passed, when it isn't there.</summary>
internal sealed class SamplesTheoryAttribute : TheoryAttribute
{
    public SamplesTheoryAttribute()
    {
        if (Samples.G2fFolder is null)
            Skip = "samples/Starter essentials/Genesis 2 not found (set VM_SAMPLES to point at samples/).";
    }
}

/// <summary>A fact that needs the G2F files in samples/: skipped, not passed, when they aren't there.</summary>
internal sealed class SamplesFactAttribute : FactAttribute
{
    public SamplesFactAttribute()
    {
        if (Samples.G2fFolder is null)
            Skip = "samples/Starter essentials/Genesis 2 not found (set VM_SAMPLES to point at samples/).";
    }
}
