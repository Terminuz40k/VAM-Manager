using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.Core.Index;
using VarManager.Core.Thumbnails;

namespace VarManager.App.Thumbnails;

/// <summary>
/// Extracts (through <see cref="ThumbnailCache"/>) and decodes thumbnails on the thread pool, a
/// couple at a time so a fast scroll doesn't flood the disk. The images are frozen, so the UI
/// thread can use them.
/// </summary>
public sealed class ThumbnailLoader
{
    public const int MaxConcurrent = 2;

    private readonly ThumbnailCache _cache;
    private readonly SemaphoreSlim _gate = new(MaxConcurrent);

    public ThumbnailLoader(ThumbnailCache cache)
    {
        _cache = cache;
    }

    /// <summary>
    /// The decoded thumbnail, or null when the package has none. With <paramref name="item"/> (an
    /// entry such as a hair item's .vam), that item's own .jpg (D15-3). Cancelled when the tile leaves the view.
    /// </summary>
    public async Task<ImageSource?> LoadAsync(IndexRecord record, int decodeWidth, CancellationToken cancellationToken, string? item = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = _cache.Get(record, item);
                return result.ImagePath is null ? null : Decode(result.ImagePath, decodeWidth);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private static ImageSource? Decode(string path, int decodeWidth)
    {
        try
        {
            using var stream = File.OpenRead(path);
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = decodeWidth;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
        {
            // A broken .jpg in a package shows the placeholder instead.
            return null;
        }
    }
}
