using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using VarManager.App.Mvvm;
using VarManager.App.Thumbnails;
using VarManager.Core.SkinBuilder;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>A file a run made (U3-1), as the results view takes it.</summary>
/// <param name="Path">The file.</param>
/// <param name="Skin">The skin it belongs to; the maps are grouped by it.</param>
/// <param name="Kind">What the map is (<see cref="SkinTrayKinds"/>); null for a file that isn't a finished map.</param>
public sealed record StudioResultFile(string Path, string Skin, string? Kind)
{
    /// <summary>
    /// A run's files: the finished maps with their kinds, as Send to Skin Builder finds them
    /// (<see cref="SkinTrayGather.FromRun"/>), then everything else, in the order the run wrote them.
    /// It may read the run's report from disk, so call it off the UI thread.
    /// </summary>
    /// <param name="tool">The tab that ran the job (<see cref="SkinTrayTools"/>).</param>
    /// <param name="skin">The look's or skin's name.</param>
    /// <param name="skinOf">The skin a map belongs to, when the run made several (a set job); null puts all in <paramref name="skin"/>.</param>
    public static IReadOnlyList<StudioResultFile> FromRun(string tool, string skin, string folder, IReadOnlyList<string> outputs,
        IReadOnlyList<SkinTrayHint>? hints = null, string? jobText = null, Func<string, string?>? skinOf = null)
    {
        var maps = SkinTrayGather.FromRun(tool, skin, folder, outputs, hints, jobText).Items;
        var isMap = maps.Select(m => m.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return
        [
            .. maps.Select(m => new StudioResultFile(m.Path, skinOf?.Invoke(m.Path) ?? skin, m.Kind)),
            .. outputs.Where(o => !isMap.Contains(o)).Distinct(StringComparer.OrdinalIgnoreCase).Select(o => new StudioResultFile(o, skin, null)),
        ];
    }
}

/// <summary>
/// What a run made (U3-1): the finished maps as small pictures, one group per skin, then a closed
/// "Other files" section with the check pictures, the reports and the copy of the job.
/// </summary>
public sealed class StudioResultsViewModel : ObservableObject
{
    private readonly RelayCommand _open;
    private bool _isOtherOpen;

    /// <param name="open">Opens a file in its own program (a click on a map or a file).</param>
    public StudioResultsViewModel(Action<string> open)
    {
        _open = new RelayCommand(path => { if (path is string p) open(p); });
    }

    public IReadOnlyList<StudioResultGroup> Groups { get; private set; } = [];

    public IReadOnlyList<StudioResultItem> Others { get; private set; } = [];

    /// <summary>The run made at least one file.</summary>
    public bool HasResults => HasMaps || HasOthers;

    public bool HasMaps => Groups.Count > 0;

    public bool HasOthers => Others.Count > 0;

    public bool IsEmpty => !HasMaps;

    /// <summary>Why no map is shown: nothing was run yet, or the run only made other files.</summary>
    public string EmptyText => HasOthers ? "This run made no finished maps, only the files below." : "No finished maps yet. They show here after a run.";

    public string OthersCount => Others.Count.ToString(CultureInfo.InvariantCulture);

    /// <summary>"Other files" starts closed for every run.</summary>
    public bool IsOtherOpen { get => _isOtherOpen; set => SetProperty(ref _isOtherOpen, value); }

    /// <summary>Shows a run's files, in the order given within each skin; an empty list clears the view.</summary>
    /// <param name="bySkin">
    /// One heading per skin. False for a set of very many skins with a map or two each: one run of pictures, each with its skin's name.
    /// </param>
    public void Show(IReadOnlyList<StudioResultFile> files, bool bySkin = true)
    {
        var maps = files.Where(f => f.Kind is not null).ToList();
        Groups = maps.Count == 0 ? []
            : bySkin ? [.. maps.GroupBy(f => f.Skin, StringComparer.OrdinalIgnoreCase)
                .Select(g => new StudioResultGroup(g.Key, [.. g.Select(f => new StudioResultItem(f, _open))]))]
            : [new StudioResultGroup("Finished maps", [.. maps.Select(f => new StudioResultItem(f, _open, withSkin: true))])];
        Others = [.. files.Where(f => f.Kind is null).Select(f => new StudioResultItem(f, _open))];
        IsOtherOpen = false;
        OnPropertyChanged(nameof(Groups));
        OnPropertyChanged(nameof(Others));
        OnPropertyChanged(nameof(HasMaps));
        OnPropertyChanged(nameof(HasOthers));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(OthersCount));
        OnPropertyChanged(nameof(HasResults));
    }

    /// <summary>The view as lines of at most <paramref name="columns"/> maps under their headings, so only those in sight are made.</summary>
    internal IEnumerable<object> Lines(int columns)
    {
        if (IsEmpty)
            yield return EmptyText;
        foreach (var group in Groups)
        {
            yield return group;
            foreach (var line in group.Items.Chunk(Math.Max(1, columns)))
                yield return new StudioResultLine(line);
        }
        if (HasOthers)
            yield return this;
    }
}

/// <summary>One line of maps in the results.</summary>
internal sealed record StudioResultLine(IReadOnlyList<StudioResultItem> Items);

/// <summary>
/// The results' list (U3-1), over a <see cref="StudioResultsViewModel"/>: a virtualized list of lines, so a run with
/// thousands of maps opens at once and only the pictures in sight are read. Tab enters and leaves it; the arrow
/// keys move in it.
/// </summary>
public sealed class StudioResultsList : ItemsControl
{
    /// <summary>The gap to the right of a tile; the same as its margin in StudioParts.xaml.</summary>
    private const double TileGap = 4;

    public static readonly DependencyProperty TileWidthProperty = DependencyProperty.Register(
        nameof(TileWidth), typeof(double), typeof(StudioResultsList), new PropertyMetadata(124.0, (d, _) => ((StudioResultsList)d).Build(false)));

    private readonly ObservableCollection<object> _lines = [];
    private int _columns;

    public StudioResultsList()
    {
        ItemsSource = _lines;
        Focusable = false;
        SizeChanged += (_, _) => Build(false);
        VirtualizingStackPanel.AddCleanUpVirtualizedItemHandler(this, (_, e) =>
        {
            // Out of sight before its turn came: it is read when it comes back.
            foreach (var item in (e.Value as StudioResultLine)?.Items ?? [])
                item.Thumbnail?.Cancel();
        });
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is StudioResultsViewModel old)
                PropertyChangedEventManager.RemoveHandler(old, OnResultsChanged, "");
            if (e.NewValue is StudioResultsViewModel results)
                PropertyChangedEventManager.AddHandler(results, OnResultsChanged, "");
            Build(true);
        };
    }

    public double TileWidth { get => (double)GetValue(TileWidthProperty); set => SetValue(TileWidthProperty, value); }

    private void OnResultsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StudioResultsViewModel.HasResults))
            Build(true);
        else if (e.PropertyName == nameof(StudioResultsViewModel.IsOtherOpen))
            ShowOthers();
    }

    private void Build(bool changed)
    {
        // Room for the scroll bar is kept, so it never takes a column away again.
        var room = ActualWidth - Padding.Left - Padding.Right - SystemParameters.VerticalScrollBarWidth;
        var columns = ActualWidth <= 0 ? 0 : Math.Max(1, (int)(room / (TileWidth + TileGap)));
        if (columns == _columns && !changed)
            return;
        _columns = columns;
        _lines.Clear();
        if (columns == 0 || DataContext is not StudioResultsViewModel results)
            return;
        foreach (var line in results.Lines(columns))
            _lines.Add(line);
        ShowOthers();
    }

    /// <summary>The other files come after their heading, which stays in place (and keeps the focus).</summary>
    private void ShowOthers()
    {
        if (DataContext is not StudioResultsViewModel results || _lines.IndexOf(results) is not (>= 0 and var head))
            return;
        while (_lines.Count > head + 1)
            _lines.RemoveAt(_lines.Count - 1);
        if (!results.IsOtherOpen)
            return;
        foreach (var other in results.Others)
            _lines.Add(other);
    }
}

/// <summary>The finished maps of one skin.</summary>
public sealed record StudioResultGroup(string Skin, IReadOnlyList<StudioResultItem> Items)
{
    public string CountText => StudioNames.Count(Items.Count, "map");
}

/// <summary>One file of the results: a map with its picture, or another file with what it is for.</summary>
public sealed class StudioResultItem
{
    /// <param name="withSkin">Says whose map it is, for a view without a heading per skin.</param>
    internal StudioResultItem(StudioResultFile file, ICommand open, bool withSkin = false)
    {
        Path = file.Path;
        FileName = System.IO.Path.GetFileName(file.Path);
        OpenCommand = open;
        if (file.Kind is null)
        {
            Title = StudioNames.OtherFile(file.Path);
            Detail = FileName;
            return;
        }
        (Title, Detail) = StudioNames.Kind(file.Kind);
        if (withSkin)
            (Title, Detail) = (file.Skin, $"{Title}, {Detail.ToLowerInvariant()}");
        Thumbnail = StudioThumbnails.ForFile(file.Path, StudioThumbnails.ResultPixels);
    }

    public string Path { get; }

    public string FileName { get; }

    /// <summary>The part ("Torso"), or what another file is for ("Report").</summary>
    public string Title { get; }

    /// <summary>The map in plain words ("Relief"), or another file's name.</summary>
    public string Detail { get; }

    /// <summary>A map's picture, decoded small when it is first shown; null for other files.</summary>
    public ThumbnailViewModel? Thumbnail { get; }

    /// <summary>What a screen reader says: "Torso, Relief. Open example_torso_N.png".</summary>
    public string SpokenName => $"{Title}, {Detail}. Open {FileName}";

    /// <summary>Opens the file; the parameter is <see cref="Path"/>.</summary>
    public ICommand OpenCommand { get; }
}
