using System.Globalization;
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
    public void Show(IReadOnlyList<StudioResultFile> files)
    {
        Groups = [.. files.Where(f => f.Kind is not null)
            .GroupBy(f => f.Skin, StringComparer.OrdinalIgnoreCase)
            .Select(g => new StudioResultGroup(g.Key, [.. g.Select(f => new StudioResultItem(f, _open))]))];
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
}

/// <summary>The finished maps of one skin.</summary>
public sealed record StudioResultGroup(string Skin, IReadOnlyList<StudioResultItem> Items)
{
    public string CountText => StudioNames.Count(Items.Count, "map");
}

/// <summary>One file of the results: a map with its picture, or another file with what it is for.</summary>
public sealed class StudioResultItem
{
    internal StudioResultItem(StudioResultFile file, ICommand open)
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
