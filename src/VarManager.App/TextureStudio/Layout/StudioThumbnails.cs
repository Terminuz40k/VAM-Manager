using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Thumbnails;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>
/// Small pictures of map files on disk (U3-1), for the results and the part chips: decoded at the size shown,
/// on the thread pool, two at a time, so a set of 4K maps neither blocks the screen nor fills the memory.
/// </summary>
public static class StudioThumbnails
{
    /// <summary>Twice the size shown, so they stay sharp at 150% and 200% scaling.</summary>
    public const int ResultPixels = 192;
    public const int PartPixels = 96;

    private static readonly SemaphoreSlim Gate = new(2);

    /// <summary>A thumbnail of a file (or of a package entry named as a job names it), loaded when it is first shown; <paramref name="placeholder"/> shows until then, and when there is none.</summary>
    public static ThumbnailViewModel ForFile(string path, int pixels, string placeholder = "") =>
        new(placeholder, ct => LoadAsync(path, pixels, ct));

    /// <summary>Null when the file is gone or can't be read.</summary>
    public static async Task<ImageSource?> LoadAsync(string path, int pixels, CancellationToken cancellationToken)
    {
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Decode(path, pixels), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static MemoryStream CopyOf(Stream source)
    {
        using (source)
        {
            var copy = new MemoryStream();
            source.CopyTo(copy);
            copy.Position = 0;
            return copy;
        }
    }

    private static ImageSource? Decode(string path, int pixels)
    {
        try
        {
            // A plain file, or an entry of a package as a job names it ("...\x.var:/Custom/..."): read through the job runner's reader.
            using var stream = File.Exists(path) ? (Stream)File.OpenRead(path) : CopyOf(VarManager.Textures.Jobs.JobInput.Resolve(path, Path.GetTempPath(), null).OpenRead());
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = pixels;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or FileFormatException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or OverflowException
            or System.Runtime.InteropServices.COMException
            or VarManager.Textures.Jobs.JobException or InvalidDataException)
        {
            return null;
        }
    }
}
