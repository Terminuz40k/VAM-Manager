using System.Collections.Concurrent;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;

namespace VarManager.App.TextureStudio;

/// <summary>
/// A choice in a source row (T11-10): the files that fit one input, and on Convert a "Convert all"
/// entry. Built with the row off the UI thread; choosing calls back to the tab, which refreshes.
/// </summary>
public sealed class StudioSourcePicker : ObservableObject
{
    private readonly Action<StudioPickerItem>? _chosen;
    private StudioPickerItem? _selected;

    /// <param name="items">The entries, in the order shown.</param>
    /// <param name="selected">The entry chosen before (shown chosen, without calling back), or null.</param>
    /// <param name="chosen">Runs when the user picks an entry.</param>
    public StudioSourcePicker(IReadOnlyList<StudioPickerItem> items, StudioPickerItem? selected, Action<StudioPickerItem>? chosen)
    {
        Items = items;
        _selected = selected;
        _chosen = chosen;
    }

    public IReadOnlyList<StudioPickerItem> Items { get; }

    /// <summary>The entry chosen; null until the user picks one.</summary>
    public StudioPickerItem? Selected
    {
        get => _selected;
        set
        {
            if (value is not null && SetProperty(ref _selected, value))
                _chosen?.Invoke(value);
        }
    }

    /// <summary>What the picker says while nothing is chosen.</summary>
    public string Placeholder => "Choose a file…";
}

/// <summary>One entry of a <see cref="StudioSourcePicker"/>: a file (with a small thumbnail), or "Convert all".</summary>
public sealed class StudioPickerItem : ObservableObject
{
    private const int MaxThumbnails = 500;

    private static readonly ConcurrentDictionary<string, ImageSource?> Thumbnails = new(StringComparer.OrdinalIgnoreCase);

    private ImageSource? _thumbnail;
    private bool _loading;

    /// <param name="value">What the tab stores for this entry: the file's full path, or a token such as "*".</param>
    /// <param name="file">The image file shown as a thumbnail, or null.</param>
    public StudioPickerItem(string value, string label, string? toolTip, string? file)
    {
        Value = value;
        Label = label;
        ToolTip = toolTip;
        File = file;
    }

    public string Value { get; }

    public string Label { get; }

    public string? ToolTip { get; }

    public string? File { get; }

    public bool HasFile => File is not null;

    /// <summary>A 48 px thumbnail of the file, decoded off the UI thread on first use; null until then or when it can't be read.</summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (_thumbnail is null && !_loading && File is { } file)
            {
                _loading = true;
                var key = Key(file);
                if (key is not null && Thumbnails.TryGetValue(key, out var cached))
                    _thumbnail = cached;
                else
                    _ = LoadAsync(file, key);
            }
            return _thumbnail;
        }
    }

    public override string ToString() => Label;

    private async Task LoadAsync(string file, string? key)
    {
        var image = await Task.Run(() => Decode(file));
        if (key is not null)
        {
            // A small cache: a long session browsing folders never holds more than a few hundred thumbnails.
            if (Thumbnails.Count >= MaxThumbnails)
                Thumbnails.Clear();
            Thumbnails[key] = image;
        }
        _thumbnail = image;
        OnPropertyChanged(nameof(Thumbnail));
    }

    /// <summary>The cache key: the path with its size and time, so a changed file is decoded again.</summary>
    private static string? Key(string file)
    {
        try
        {
            var info = new FileInfo(file);
            return info.Exists ? $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}" : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static ImageSource? Decode(string file)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = 48;
            image.UriSource = new Uri(file);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException or FileFormatException or UriFormatException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
