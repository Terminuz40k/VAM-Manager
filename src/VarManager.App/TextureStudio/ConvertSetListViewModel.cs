using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.Textures.Converter;
using VarManager.Textures.Imaging;
using VarManager.Textures.Jobs;
using VarManager.Textures.Review;

namespace VarManager.App.TextureStudio;

/// <summary>
/// One image of a set on the Convert tab's review list (T11-13b): its thumbnail, its name, and its class
/// with a picker of the route's classes, preselected with the classifier's class and why.
/// </summary>
public sealed class ConvertSetRow : ObservableObject
{
    private readonly Action _changed;
    private IReadOnlyList<SetClass> _classes = [];
    private SetClass _found = SetClass.Skip;
    private string _foundReason = "";
    private SetClass _selected = SetClass.Skip;
    private string? _result;

    internal ConvertSetRow(string source, string name, SetImageStats? stats, ImageSource? thumbnail, string? unreadable, Action changed)
    {
        Source = source;
        Name = name;
        Stats = stats;
        Thumbnail = thumbnail;
        Unreadable = unreadable;
        _changed = changed;
    }

    /// <summary>The input as the job writes it: a full path, or <c>C:\...\Creator.Package.1.var:/Custom/...</c>.</summary>
    public string Source { get; }

    /// <summary>The file name without its extension (what the classifier and the output names use).</summary>
    public string Name { get; }

    /// <summary>The file name shown: the last part of the input.</summary>
    public string FileName => StudioSourceRow.FileName(Source);

    /// <summary>A small thumbnail (at most <see cref="ConvertSetListViewModel.ThumbnailSize"/> px), decoded off the UI thread and frozen; null when unreadable.</summary>
    public ImageSource? Thumbnail { get; }

    /// <summary>The layout statistics, null when the image couldn't be read.</summary>
    internal SetImageStats? Stats { get; }

    /// <summary>Why the image couldn't be read, or null. An unreadable image is listed, never converted.</summary>
    public string? Unreadable { get; }

    public bool IsReadable => Unreadable is null;

    /// <summary>The classes the picker offers: every class of the route (only "skip" for an unreadable image).</summary>
    public IReadOnlyList<SetClass> Classes
    {
        get => _classes;
        private set => SetProperty(ref _classes, value);
    }

    /// <summary>The classifier's class.</summary>
    public SetClass Found
    {
        get => _found;
        private set => SetProperty(ref _found, value);
    }

    /// <summary>The class the image converts as; setting another than <see cref="Found"/> goes into the job's <c>classes</c>.</summary>
    public SetClass Selected
    {
        get => _selected;
        set
        {
            if (value is null || !_classes.Contains(value))
                return;
            if (SetProperty(ref _selected, value))
            {
                RaiseClassChanged();
                _changed();
            }
        }
    }

    /// <summary>True when the user picked another class than the classifier's.</summary>
    public bool IsChanged => _selected != _found;

    /// <summary>Why the image has its class: the classifier's reason, or that the user changed it (and what was found).</summary>
    public string Reason => Unreadable is { } why
        ? $"Can't be read, so it isn't converted: {why}"
        : IsChanged ? $"Changed by you. Found: {_found.Label} ({_foundReason})" : _foundReason;

    /// <summary>The file's result in the last run of this list (from the set report: converted, skipped and why), or null.</summary>
    public string? Result
    {
        get => _result;
        internal set
        {
            if (SetProperty(ref _result, value))
                OnPropertyChanged(nameof(HasResult));
        }
    }

    public bool HasResult => _result is not null;

    /// <summary>
    /// The classifier's class and reason for the route: the selection follows it unless the user changed it
    /// to a class the route still has.
    /// </summary>
    internal void Classify(IReadOnlyList<SetClass> classes, SetClass found, string reason)
    {
        var keep = IsChanged && classes.Contains(_selected) ? _selected : null;
        Classes = classes;
        Found = found;
        _foundReason = reason;
        _selected = keep ?? found;
        OnPropertyChanged(nameof(Selected));
        RaiseClassChanged();
    }

    /// <summary>Back to the classifier's class, without calling back (the list refreshes once).</summary>
    internal void Reset()
    {
        _selected = _found;
        OnPropertyChanged(nameof(Selected));
        RaiseClassChanged();
    }

    private void RaiseClassChanged()
    {
        OnPropertyChanged(nameof(IsChanged));
        OnPropertyChanged(nameof(Reason));
    }
}

/// <summary>What the Convert tab's set job needs from the review list, taken on the UI thread.</summary>
/// <param name="Sources">The readable images' inputs, in the list's order.</param>
/// <param name="Names">Their names without extension.</param>
/// <param name="Classes">The class each converts as.</param>
/// <param name="Given">The class written into the job's <c>classes</c>: the user's when changed, else null (classed at run time, the same way).</param>
/// <param name="Reasons">Why each has its class, as the list shows it.</param>
/// <param name="Unreadable">The images left out because they couldn't be read, with why.</param>
/// <param name="OutputName">The set's name: the base set's output name stem.</param>
/// <param name="Stats">The images' layout statistics.</param>
public sealed record ConvertSetSnapshot(
    IReadOnlyList<string> Sources,
    IReadOnlyList<string> Names,
    IReadOnlyList<SetClass> Classes,
    IReadOnlyList<SetClass?> Given,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<(string Name, string Why)> Unreadable,
    string OutputName,
    IReadOnlyList<SetImageStats?> Stats);

/// <summary>
/// The Convert tab's review list of a whole set (T11-13b): the images of a folder (with its subfolders)
/// or a package (read through the package reader, never changed), one row each with a thumbnail and a
/// class picker. Reading the images (layout statistics and thumbnails) runs off the UI thread once per
/// source; a route change classes them again from the statistics kept. A class changed in the list
/// calls back to the tab, which builds the set job again with it in <c>classes</c>.
/// </summary>
public sealed class ConvertSetListViewModel : ObservableObject
{
    /// <summary>The longest side of a row's thumbnail, decoded.</summary>
    public const int ThumbnailSize = 96;

    /// <summary>
    /// The most images a set is read with: more is not a skin's set (a whole drive or library chosen by
    /// mistake), and reading them all would take long.
    /// </summary>
    public const int MaxImages = 400;

    private readonly StudioWork _work;
    private readonly Action _changed;
    private string _source = "";
    private TileTable? _route;
    private bool _isLoading;
    private string? _problem;
    private int _generation;
    private bool _quiet;
    private CancellationTokenSource? _reading;

    /// <param name="work">Where the images are read (off the UI thread in the app).</param>
    /// <param name="changed">Runs when the list or a class changes: the tab builds its job again.</param>
    public ConvertSetListViewModel(StudioWork work, Action changed)
    {
        _work = work;
        _changed = changed;
        ResetCommand = new RelayCommand(ResetAll, () => Rows.Any(r => r.IsChanged));
    }

    public ObservableCollection<ConvertSetRow> Rows { get; } = [];

    /// <summary>The folder or package the rows were read from.</summary>
    public string Source => _source;

    /// <summary>True while the images are being read.</summary>
    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
                OnPropertyChanged(nameof(Status));
        }
    }

    /// <summary>Why there is no list (no images, the folder or package can't be read), or null.</summary>
    public string? Problem
    {
        get => _problem;
        private set
        {
            if (SetProperty(ref _problem, value))
                OnPropertyChanged(nameof(Status));
        }
    }

    /// <summary>A line over the list: reading, how many images and how many classes changed, or the problem.</summary>
    public string Status
    {
        get
        {
            if (_isLoading)
                return "Reading the set's images…";
            if (_problem is not null)
                return _problem;
            if (Rows.Count == 0)
                return "";
            var changed = Rows.Count(r => r.IsChanged);
            var text = Rows.Count == 1 ? "1 image" : $"{Rows.Count} images";
            return changed == 0 ? $"{text}. Check each class; change one with its picker." : $"{text}, {changed} class{(changed == 1 ? "" : "es")} changed by you.";
        }
    }

    public bool HasRows => Rows.Count > 0;

    /// <summary>Puts every class back to the classifier's.</summary>
    public ICommand ResetCommand { get; }

    /// <summary>The refresh in progress (or the last one, done); tests await it.</summary>
    public Task Pending { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// Shows the set at <paramref name="source"/> classed for <paramref name="route"/>: reads the images again
    /// only when the source changed; otherwise classes the kept rows for the route. An empty source clears the list.
    /// </summary>
    public void Load(string source, TileTable? route)
    {
        source = source.Trim();
        var sameSource = string.Equals(source, _source, StringComparison.OrdinalIgnoreCase);
        _route = route;
        if (sameSource)
        {
            if (!_isLoading)
            {
                Classify();
                Changed();
            }
            return;
        }
        _source = source;
        Pending = LoadAsync(source);
    }

    private async Task LoadAsync(string source)
    {
        var generation = ++_generation;
        // A source chosen while another is still being read: the old read stops at its next image.
        _reading?.Cancel();
        _reading?.Dispose();
        _reading = null;
        Rows.Clear();
        Problem = null;
        OnPropertyChanged(nameof(Source));
        OnPropertyChanged(nameof(HasRows));
        if (source.Length == 0)
        {
            IsLoading = false;
            Changed();
            return;
        }
        IsLoading = true;
        Changed();
        var reading = _reading = new CancellationTokenSource();
        var token = reading.Token;
        (List<ReadImage> Images, string? Problem) read;
        try
        {
            read = await _work.Run(() => Read(source, token));
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException)
        {
            read = ([], $"The set couldn't be read: {e.Message}");
        }
        if (generation != _generation)
            return;
        _reading = null;
        reading.Dispose();
        foreach (var image in read.Images)
            Rows.Add(new ConvertSetRow(image.Source, image.Name, image.Stats, image.Thumbnail, image.Unreadable, OnRowChanged));
        Problem = read.Problem;
        IsLoading = false;
        Classify();
        OnPropertyChanged(nameof(HasRows));
        Changed();
    }

    private sealed record ReadImage(string Source, string Name, SetImageStats? Stats, ImageSource? Thumbnail, string? Unreadable);

    /// <summary>Off the UI thread: every image of the folder or package, measured, with a small frozen thumbnail.</summary>
    private static (List<ReadImage> Images, string? Problem) Read(string source, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Directory.Exists(source) && !File.Exists(source))
            return ([], $"\"{source}\" doesn't exist.");
        if (File.Exists(source) && !string.Equals(Path.GetExtension(source), ".var", StringComparison.OrdinalIgnoreCase))
            return ([], "Choose a folder or a .var package.");
        var inputs = SetSources.Collect([source]);
        if (inputs.Count == 0)
            return ([], $"No images in \"{source}\".");
        if (inputs.Count > MaxImages)
            return ([], $"\"{source}\" holds {inputs.Count} images, more than a skin's set ({MaxImages} at most). Choose the skin's own folder or package.");
        var images = new List<ReadImage>();
        foreach (var input in inputs)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var resolved = JobInput.Resolve(input, Path.GetDirectoryName(Path.GetFullPath(source))!, null);
                var image = resolved.LoadImage().Image;
                images.Add(new ReadImage(input, resolved.Name, SetImageStats.Measure(image), Thumbnail(image), null));
            }
            catch (Exception e) when (e is JobException or IOException or UnauthorizedAccessException or InvalidDataException or NotSupportedException
                                          or ArgumentException or FileFormatException or InvalidOperationException)
            {
                images.Add(new ReadImage(input, SetSources.NameOf(input), null, null, e.Message));
            }
        }
        return (images, null);
    }

    /// <summary>A thumbnail at most <see cref="ThumbnailSize"/> px on a side, RGB, frozen (made off the UI thread).</summary>
    internal static BitmapSource Thumbnail(PlanarImage image)
    {
        var small = SheetImages.ToRgb(SheetImages.Fit(image, ThumbnailSize, ThumbnailSize));
        int w = small.Width, h = small.Height, stride = w * 3;
        var bytes = new byte[stride * h];
        float[] r = small[0], g = small[1], b = small[2];
        for (var i = 0; i < w * h; i++)
        {
            bytes[i * 3] = ToByte(b[i]);
            bytes[i * 3 + 1] = ToByte(g[i]);
            bytes[i * 3 + 2] = ToByte(r[i]);
        }
        var bitmap = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr24, null, bytes, stride);
        bitmap.Freeze();
        return bitmap;

        static byte ToByte(float v) => (byte)Math.Clamp((int)(v * 255f + 0.5f), 0, 255);
    }

    /// <summary>Classes the readable rows for the route (the statistics are kept), keeping the user's changes the route allows.</summary>
    private void Classify()
    {
        var readable = Rows.Where(r => r.IsReadable).ToList();
        if (_route is null)
        {
            foreach (var row in Rows)
                row.Classify([SetClass.Skip], SetClass.Skip, row.IsReadable ? "Pick the route the skin was made for." : "");
            return;
        }
        var all = SetClass.All(_route);
        var found = SetClassifier.Classify(_route, readable.Select(r => new SetImage(r.Source, r.Name, r.Stats)).ToList());
        _quiet = true;
        try
        {
            for (var i = 0; i < readable.Count; i++)
                readable[i].Classify(all, found[i].Class, found[i].Reason);
            foreach (var row in Rows.Where(r => !r.IsReadable))
                row.Classify([SetClass.Skip], SetClass.Skip, "");
        }
        finally
        {
            _quiet = false;
        }
    }

    private void OnRowChanged()
    {
        if (!_quiet)
            Changed();
    }

    private void ResetAll()
    {
        foreach (var row in Rows)
            row.Reset();
        Changed();
    }

    private void Changed()
    {
        // A result belongs to the classes it was run with.
        foreach (var row in Rows)
            row.Result = null;
        OnPropertyChanged(nameof(Status));
        RelayCommand.RaiseCanExecuteChanged();
        _changed();
    }

    /// <summary>
    /// After a run (T11-13b): each readable row's result from the set report, whose per-file lines are in the
    /// job's input order (the readable rows' order). A report that doesn't match the list is left unshown.
    /// </summary>
    internal void ShowResults(IReadOnlyList<string> results)
    {
        var readable = Rows.Where(r => r.IsReadable).ToList();
        if (results.Count != readable.Count)
            return;
        for (var i = 0; i < readable.Count; i++)
            readable[i].Result = results[i];
    }

    /// <summary>The per-file results of a set report (<c>&lt;name&gt;_set_&lt;hash&gt;.txt</c>), in file order.</summary>
    internal static IReadOnlyList<string> ReportResults(string report) =>
        report.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("     result: ", StringComparison.Ordinal))
            .Select(l => l["     result: ".Length..]).ToList();

    /// <summary>
    /// The set as the job needs it, or null with why (reading, no images, no route). Taken on the UI thread;
    /// the classes are the ones on screen.
    /// </summary>
    public ConvertSetSnapshot? Snapshot(out string? problem)
    {
        problem = null;
        if (_source.Length == 0)
        {
            problem = "Choose the folder or package with the set's images.";
            return null;
        }
        if (_isLoading)
        {
            problem = "Reading the set's images…";
            return null;
        }
        if (_problem is not null)
        {
            problem = _problem;
            return null;
        }
        var readable = Rows.Where(r => r.IsReadable).ToList();
        if (readable.Count == 0)
        {
            problem = "None of the set's images can be read.";
            return null;
        }
        var classes = readable.Select(r => r.Selected).ToList();
        var name = SetClassifier.CommonName(readable.Where((r, i) => classes[i].Kind == SetKind.Diffuse).Select(r => r.Name))
            ?? StemName(_source)
            ?? "converted";
        return new ConvertSetSnapshot(
            readable.Select(r => r.Source).ToList(),
            readable.Select(r => r.Name).ToList(),
            classes,
            readable.Select(r => r.IsChanged ? r.Selected : null).ToList(),
            readable.Select(r => r.Reason).ToList(),
            Rows.Where(r => !r.IsReadable).Select(r => (r.FileName, r.Unreadable!)).ToList(),
            name,
            readable.Select(r => r.Stats).ToList());
    }

    /// <summary>The set's name from its folder or package name, as a file name stem; null when nothing is left.</summary>
    private static string? StemName(string source)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(source);
        var stem = File.Exists(trimmed) ? Path.GetFileNameWithoutExtension(trimmed) : Path.GetFileName(trimmed);
        var clean = SetClassifier.FileStem(stem);
        return clean.Length == 0 ? null : clean;
    }
}
