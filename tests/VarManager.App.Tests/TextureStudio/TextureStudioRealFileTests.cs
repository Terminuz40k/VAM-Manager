using VarManager.App.TextureStudio;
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
    /// A face diffuse with dark brows painted into the brow search areas of the real figure (made at run
    /// time from the user's files, never stored), so the brow jobs find something to remove.
    /// </summary>
    private static byte[] FaceWithBrows(string dazRoot, int size)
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
