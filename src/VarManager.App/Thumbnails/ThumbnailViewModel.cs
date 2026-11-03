using System.Windows.Media;
using VarManager.App.Mvvm;
using VarManager.Core.Index;

namespace VarManager.App.Thumbnails;

/// <summary>
/// A package's thumbnail for a tile or the detail pane. Loading starts the first time a view
/// reads <see cref="Image"/>; with virtualization only tiles in view do, so thumbnails are
/// extracted as tiles come into view. Until then (and when there is no image) the view shows
/// <see cref="Initials"/>.
/// </summary>
public sealed class ThumbnailViewModel : ObservableObject
{
    private readonly IndexRecord _record;
    private readonly Func<IndexRecord, CancellationToken, Task<ImageSource?>> _load;
    private CancellationTokenSource? _loading;
    private ImageSource? _image;
    private bool _started;
    private bool _done;

    public ThumbnailViewModel(IndexRecord record, Func<IndexRecord, CancellationToken, Task<ImageSource?>> load)
    {
        _record = record;
        _load = load;
        Initials = Formatting.Initials(record.Creator);
    }

    /// <summary>The creator's initials for the placeholder.</summary>
    public string Initials { get; }

    /// <summary>The image once loaded; reading it the first time starts the load.</summary>
    public ImageSource? Image
    {
        get
        {
            if (!_started)
                _ = LoadAsync();
            return _image;
        }
    }

    public bool HasImage => _image is not null;

    /// <summary>True once loading finished, with or without an image.</summary>
    public bool IsLoaded => _done;

    /// <summary>The tile left the view before its thumbnail arrived: stop, and load again when it's back.</summary>
    public void Cancel()
    {
        if (_done || _loading is null)
            return;
        _loading.Cancel();
        _started = false;
    }

    private async Task LoadAsync()
    {
        _started = true;
        var loading = new CancellationTokenSource();
        _loading = loading;
        try
        {
            var image = await _load(_record, loading.Token);
            if (loading.IsCancellationRequested)
                return;
            _image = image;
            _done = true;
            OnPropertyChanged(nameof(Image));
            OnPropertyChanged(nameof(HasImage));
            OnPropertyChanged(nameof(IsLoaded));
        }
        catch (OperationCanceledException)
        {
            // Cancel() reset _started; the next read starts again.
        }
    }
}
