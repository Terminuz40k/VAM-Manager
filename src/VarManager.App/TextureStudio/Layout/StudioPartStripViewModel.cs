using System.Windows.Media;
using VarManager.App.Mvvm;
using VarManager.App.Thumbnails;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio.Layout;

/// <summary>
/// The part strip above the picture (U3-1): Face, Torso, Limbs and Genitals as picture chips with a status
/// line. Exactly one available part is selected, if there is one; the picture shows it.
/// </summary>
public sealed class StudioPartStripViewModel : ObservableObject
{
    private readonly Action<StudioPart>? _changed;

    /// <param name="changed">Runs when another part is picked, by the user or with <see cref="Select"/>.</param>
    /// <param name="zones">The parts, in order; all four when null.</param>
    public StudioPartStripViewModel(Action<StudioPart>? changed = null, IReadOnlyList<string>? zones = null)
    {
        _changed = changed;
        Parts = [.. (zones ?? TextureSlots.Zones).Select(z => new StudioPart(z, this))];
    }

    public IReadOnlyList<StudioPart> Parts { get; }

    public StudioPart? Selected => Parts.FirstOrDefault(p => p.IsSelected);

    public StudioPart this[string zone] => Parts.First(p => p.Id == zone);

    /// <summary>Picks a part; one that isn't available is left alone.</summary>
    public void Select(string zone) => this[zone].IsSelected = true;

    internal void Picked(StudioPart part)
    {
        foreach (var other in Parts.Where(p => p != part))
            other.Clear();
        OnPropertyChanged(nameof(Selected));
        _changed?.Invoke(part);
    }

    internal void Lost()
    {
        if (Parts.FirstOrDefault(p => p.IsAvailable) is { } next)
            next.IsSelected = true;
        else
            OnPropertyChanged(nameof(Selected));
    }
}

/// <summary>One part of the skin in the strip.</summary>
public sealed class StudioPart : ObservableObject, IStudioSelectable
{
    private readonly StudioPartStripViewModel _strip;
    private bool _isSelected;
    private bool _isAvailable = true;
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
            SetProperty(ref _isSelected, true);
            _strip.Picked(this);
        }
    }

    /// <summary>The part can be picked; <paramref name="status"/> says how it stands.</summary>
    public void Show(string status)
    {
        Status = status;
        IsAvailable = true;
    }

    /// <summary>The part can't be picked; <paramref name="why"/> says so on the chip. A selected one hands over to the first that can.</summary>
    public void Block(string why)
    {
        Status = why;
        IsAvailable = false;
        if (!_isSelected)
            return;
        Clear();
        _strip.Lost();
    }

    internal void Clear() => SetProperty(ref _isSelected, false, nameof(IsSelected));
}
