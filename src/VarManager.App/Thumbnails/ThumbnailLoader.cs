using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.Core.Index;
using VarManager.Core.TextureSets;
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

    /// <summary>Width of the images cached for texture previews (T8-1); tiles decode them smaller.</summary>
    public const int TexturePreviewWidth = 256;

    /// <summary>A texture bigger than this isn't decoded for a preview (it would be buffered whole); the tile shows its placeholder.</summary>
    public const long MaxPreviewBytes = 64L * 1024 * 1024;

    /// <summary>
    /// A texture set's thumbnail (T8-1): the preset or scene's own .jpg when it has one, else a small
    /// image made from one of its maps (a diffuse map first), cached in the thumbs folder for packages.
    /// Null when there is nothing to show.
    /// </summary>
    public async Task<ImageSource?> LoadTextureSetAsync(TextureSetEntry set, int decodeWidth, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var path = TextureSetImagePath(set);
                return path is null ? null : Decode(path, decodeWidth);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private string? TextureSetImagePath(TextureSetEntry set)
    {
        if (set.ThumbnailItem is { } item)
        {
            if (set.Package is { } package)
            {
                if (_cache.Get(package, item).ImagePath is { } own)
                    return own;
            }
            else
            {
                var jpg = Path.ChangeExtension(item, ".jpg");
                if (File.Exists(jpg))
                    return jpg;
            }
        }

        var map = set.PreviewMap;
        if (map?.Package is { } holder && map.Entry is { } entry)
            return _cache.GetRendered(holder, entry, RenderPreview, MaxPreviewBytes).ImagePath;
        // A loose texture is decoded straight from its file (at the tile's width).
        if (map?.Package is null && map?.Input is { } file)
        {
            var info = new FileInfo(file);
            return info.Exists && info.Length <= MaxPreviewBytes ? file : null;
        }
        return null;
    }

    /// <summary>Decodes a texture at <see cref="TexturePreviewWidth"/> and writes it as a JPEG; false when it can't be decoded.</summary>
    public static bool RenderPreview(Stream source, Stream target)
    {
        try
        {
            if (source.CanSeek && source.Length > MaxPreviewBytes)
                return false;
            // Zip entry streams can't seek; WPF's decoders want to. Never buffer more than the cap.
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int n;
            while ((n = source.Read(chunk, 0, chunk.Length)) > 0)
            {
                if (buffer.Length + n > MaxPreviewBytes)
                    return false;
                buffer.Write(chunk, 0, n);
            }
            buffer.Position = 0;
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = TexturePreviewWidth;
            image.StreamSource = buffer;
            image.EndInit();
            image.Freeze();
            var encoder = new JpegBitmapEncoder { QualityLevel = 85 };
            encoder.Frames.Add(BitmapFrame.Create(image));
            encoder.Save(target);
            return true;
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or InvalidOperationException or ArgumentException or OverflowException)
        {
            return false;
        }
    }

    /// <summary>
    /// U2-4: the same image as <see cref="LoadAsync"/>, for the enlarged preview: decoded at its own width,
    /// but no wider than <paramref name="maxWidth"/> (never scaled up). Null when there is none.
    /// </summary>
    public async Task<ImageSource?> LoadLargeAsync(IndexRecord record, int maxWidth, CancellationToken cancellationToken, string? item = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = _cache.Get(record, item);
                return result.ImagePath is null ? null : Decode(result.ImagePath, maxWidth, upTo: true);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <param name="upTo">Decode at the image's own width when that is narrower than <paramref name="decodeWidth"/>.</param>
    private static ImageSource? Decode(string path, int decodeWidth, bool upTo = false)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (upTo)
            {
                var own = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;
                decodeWidth = own > 0 ? Math.Min(own, decodeWidth) : decodeWidth;
                stream.Position = 0;
            }
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.DecodePixelWidth = decodeWidth;
            image.StreamSource = stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or FileFormatException or NotSupportedException or UnauthorizedAccessException or InvalidOperationException)
        {
            // A broken .jpg in a package shows the placeholder instead.
            return null;
        }
    }
}
