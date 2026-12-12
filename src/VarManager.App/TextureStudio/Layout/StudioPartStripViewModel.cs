using System.Windows.Media;
using VarManager.App.Mvvm;
using VarManager.App.Thumbnails;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>
/// The part strip above the picture (U3-1): Face, Torso, Limbs and Genitals as picture chips with a status
/// line. As soon as one part is available exactly one is selected, and the picture shows it. The part the user
/// picked is remembered: a look without it shows the first part it has, and the next look that has it shows it again.
/// </summary>
/// <remarks>Change the parts of a new look inside one <see cref="Update"/>, so nothing hears of the parts on the way.</remarks>
public sealed class StudioPartStripViewModel : ObservableObject
{
    private readonly Action<StudioPart>? _changed;
    private string? _wanted;
    private StudioPart? _told;
    private int _updating;

    /// <param name="changed">Runs when another part is selected, by the user, by <see cref="Select"/> or because the one before can't be shown.</param>
    /// <param name="zones">The parts, in order; all four when null. They can't be picked until <see cref="StudioPart.Show"/>.</param>
    public StudioPartStripViewModel(Action<StudioPart>? changed = null, IReadOnlyList<string>? zones = null)
    {
        _changed = changed;
        Parts = [.. (zones ?? TextureSlots.Zones).Select(z => new StudioPart(z, this))];
    }

    public IReadOnlyList<StudioPart> Parts { get; }

    public StudioPart? Selected => Parts.FirstOrDefault(p => p.IsSelected);

    public StudioPart this[string zone] => Parts.First(p => p.Id == zone);

    /// <summary>Picks a part; one that isn't available is picked when it becomes so.</summary>
    public void Select(string zone)
    {
        _wanted = this[zone].Id;
        Settle();
    }

    /// <summary>
    /// Several changes as one: <c>strip.Update(() => { strip["face"].Show("stays"); strip["torso"].Block("not in this look"); })</c>.
    /// The selection moves, and the tab hears of it, at most once, at the end.
    /// </summary>
    public void Update(Action change)
    {
        _updating++;
        try
        {
            change();
        }
        finally
        {
            _updating--;
            Settle();
        }
    }

    /// <summary>The selected part is the wanted one, or the one selected now, or the first, of those that are available.</summary>
    internal void Settle()
    {
        if (_updating > 0)
            return;
        var pick = Parts.FirstOrDefault(p => p.IsAvailable && p.Id == _wanted)
            ?? Parts.FirstOrDefault(p => p is { IsAvailable: true, IsSelected: true })
            ?? Parts.FirstOrDefault(p => p.IsAvailable);
        foreach (var part in Parts.Where(p => p != pick))
            part.Mark(false);
        pick?.Mark(true);
        if (pick == _told)
            return;
        _told = pick;
        OnPropertyChanged(nameof(Selected));
        if (pick is not null)
            _changed?.Invoke(pick);
    }
}

/// <summary>One part of the skin in the strip.</summary>
public sealed class StudioPart : ObservableObject, IStudioSelectable
{
    private readonly StudioPartStripViewModel _strip;
    private bool _isSelected;
    private bool _isAvailable;
    private string _status = "";
    private ThumbnailViewModel? _thumbnail;

    internal StudioPart(string id, StudioPartStripViewModel strip)
    {
        Id = id;
        Label = StudioNames.Part(id);
        _strip = strip;
    }

    /// <summary>The zone: "face", "torso", "limbs" or "genitals".</summary>
    public string Id { get; }

    public string Label { get; }

    /// <summary>"will change", "5 found", "new", or why the part can't be picked ("not in this look").</summary>
    public string Status
    {
        get => _status;
        private set
        {
            if (SetProperty(ref _status, value))
                OnPropertyChanged(nameof(SpokenName));
        }
    }

    public bool IsAvailable
    {
        get => _isAvailable;
        private set => SetProperty(ref _isAvailable, value);
    }

    /// <summary>What a screen reader says: "Torso, 5 found".</summary>
    public string SpokenName => _status.Length == 0 ? Label : $"{Label}, {_status}";

    /// <summary>The part's own map, small (<see cref="StudioThumbnails"/>); null shows an empty square.</summary>
    public ThumbnailViewModel? Thumbnail
    {
        get => _thumbnail;
        set => SetProperty(ref _thumbnail, value);
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            // Only picking does something: the strip clears the part picked before.
            if (!value || _isSelected || !_isAvailable)
                return;
            _strip.Select(Id);
        }
    }

    /// <summary>The part can be picked; <paramref name="status"/> says how it stands.</summary>
    public void Show(string status)
    {
        Status = status;
        IsAvailable = true;
        _strip.Settle();
    }

    /// <summary>The part can't be picked; <paramref name="why"/> says so on the chip. A selected one hands over to the first that can.</summary>
    public void Block(string why)
    {
        Status = why;
        IsAvailable = false;
        _strip.Settle();
    }

    internal void Mark(bool selected) => SetProperty(ref _isSelected, selected, nameof(IsSelected));
}
