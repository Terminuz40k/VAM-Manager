using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Thumbnails;
using VarManager.Core.Index;
using VarManager.Core.Thumbnails;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Thumbnails;

public class ThumbnailViewModelTests
{
    private static readonly IndexRecord Record = new() { Path = @"C:\A\AcidBubbles.Look.1.var", Location = PackageLocation.AddonPackages, Creator = "AcidBubbles" };

    private int _loads;
    private TaskCompletionSource<ImageSource?> _pending = new();
    private CancellationToken _token;

    private ThumbnailViewModel Create() => new(Record, (_, ct) =>
    {
        _loads++;
        _token = ct;
        return _pending.Task;
    });

    [Fact]
    public void Nothing_is_loaded_until_a_view_reads_the_image()
    {
        var vm = Create();

        Assert.Equal("AB", vm.Initials);
        Assert.Equal(0, _loads);

        Assert.Null(vm.Image);
        Assert.Null(vm.Image);
        Assert.Equal(1, _loads);
    }

    [Fact]
    public async Task The_image_arrives_with_a_change_notification()
    {
        var vm = Create();
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        _ = vm.Image;

        var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[4], 4);
        _pending.SetResult(image);
        await Task.Yield();

        Assert.Same(image, vm.Image);
        Assert.True(vm.HasImage);
        Assert.True(vm.IsLoaded);
        Assert.Contains(nameof(vm.Image), changed);
        Assert.Equal(1, _loads);
    }

    [Fact]
    public async Task No_image_keeps_the_placeholder()
    {
        var vm = Create();
        _ = vm.Image;
        _pending.SetResult(null);
        await Task.Yield();

        Assert.False(vm.HasImage);
        Assert.True(vm.IsLoaded);
    }

    [Fact]
    public void A_tile_that_leaves_the_view_cancels_and_loads_again_when_back()
    {
        var vm = Create();
        _ = vm.Image;

        vm.Cancel();

        Assert.True(_token.IsCancellationRequested);
        _pending = new TaskCompletionSource<ImageSource?>();
        _ = vm.Image;
        Assert.Equal(2, _loads);
    }

    [Theory]
    [InlineData("AcidBubbles", "AB")]
    [InlineData("Driftwood", "D")]
    [InlineData("vamX_team", "VX")]
    [InlineData("Jackaroo2", "J")]
    [InlineData("dark-forest_studio", "DF")]
    [InlineData("  ", "?")]
    [InlineData(null, "?")]
    public void Initials_come_from_the_first_two_words(string? creator, string expected)
    {
        Assert.Equal(expected, Formatting.Initials(creator));
    }

    [Fact]
    public async Task The_loader_extracts_and_decodes_a_real_package_off_the_calling_thread()
    {
        using var temp = new TempDirectory();
        var path = new VarBuilder("Me", "Look", 1).AddAppearancePreset("Look").Build(temp.Combine("AddonPackages"));
        var info = new FileInfo(path);
        var record = new IndexRecord { Path = path, Location = PackageLocation.AddonPackages, Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc };
        var loader = new ThumbnailLoader(new ThumbnailCache(temp.Combine("thumbs")));

        var image = await loader.LoadAsync(record, 64, CancellationToken.None);

        Assert.NotNull(image);
        Assert.True(image.IsFrozen);
    }
}
