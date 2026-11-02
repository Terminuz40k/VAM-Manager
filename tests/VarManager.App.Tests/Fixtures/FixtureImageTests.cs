using System.Windows.Media.Imaging;
using VarManager.Fixtures;

namespace VarManager.App.Tests.Fixtures;

public class FixtureImageTests
{
    [Fact]
    public void The_fixture_thumbnail_is_a_JPEG_that_WPF_can_decode()
    {
        using var stream = new MemoryStream(VarBuilder.TinyJpeg);

        var decoder = new JpegBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

        var frame = Assert.Single(decoder.Frames);
        Assert.Equal(1, frame.PixelWidth);
        Assert.Equal(1, frame.PixelHeight);
    }
}
