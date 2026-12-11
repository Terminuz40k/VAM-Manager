using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using VarManager.App.Mvvm;

namespace VarManager.App.TextureStudio;

/// <summary>
/// A place on the tile to centre the view on, in texels (continuous), and how big it is. A class, not a
/// record: each click is a new focus (compared by reference), so clicking the same entry again recentres.
/// </summary>
public sealed class TileFocus(double x, double y, double radius)
{
    public double X { get; } = x;
    public double Y { get; } = y;
    public double Radius { get; } = radius;
}

/// <summary>
/// One group in the Cleanup details pane (T7-7): the spots one detection found (diffuse, normal map,
/// both, hair) or the painted masks. <see cref="Items"/> are the tab's own <see cref="CleanupCandidate"/>
/// and <see cref="CleanupMaskLayer"/> objects, so switching one on or off here is the same switch as
/// in the tab's list and on the tile.
/// </summary>
public sealed class CleanupChangeGroup : ObservableObject
{
    private readonly Func<string> _count;

    public CleanupChangeGroup(string key, string title, Brush brush, IReadOnlyList<object> items, Func<string> count)
    {
        Key = key;
        Title = title;
        Brush = brush;
        Items = items;
        _count = count;
    }

    public string Key { get; }

    public string Title { get; }

    public Brush Brush { get; }

    public IReadOnlyList<object> Items { get; }

    /// <summary>"12, 10 on".</summary>
    public string CountText => _count();

    internal void Refresh() => OnPropertyChanged(nameof(CountText));
}

/// <summary>
/// The Cleanup tab's details pane (T7-7): everything the next clean changes on the tile, grouped by
/// kind with counts: the spots found on the diffuse, on the normal map and on both, the pubic hair
/// found, and the painted fix, hair, protect and donor-area masks. Each entry can be shown or hidden
/// on the tile, switched on or off, removed, and clicked to centre the tile on it.
/// </summary>
public sealed class CleanupDetailsViewModel : ObservableObject
{
    private readonly CleanupTabViewModel _tab;
    private RelayCommand? _remove;
    private RelayCommand? _focus;

    public const string MasksKey = "masks";

    public CleanupDetailsViewModel(CleanupTabViewModel tab) => _tab = tab;

    public CleanupTabViewModel Tab => _tab;

    public ObservableCollection<CleanupChangeGroup> Groups { get; } = [];

    public bool HasChanges => Groups.Count > 0;

    /// <summary>The pane's heading line: what is listed, or why nothing is.</summary>
    public string Summary
    {
        get
        {
            if (Groups.Count == 0)
                return _tab.IsReviewing
                    ? "Nothing will be changed: no spot is ticked and nothing is painted."
                    : "Nothing yet. Find spots, or paint a mask on the tile; what the clean will change is listed here.";
            var spots = _tab.Candidates.Count(c => c.IsEnabled);
            var masks = _tab.Layers.Count(l => l.IsOn && (l.HasPaint || l.HasRegion));
            return $"The next clean changes {(spots == 1 ? "1 spot" : $"{spots} spots")} and uses {(masks == 1 ? "1 painted mask" : $"{masks} painted masks")}. Click an entry to see it on the tile.";
        }
    }

    /// <summary>Removes an entry from the changes: a spot is switched off and hidden; a mask's painting and region are cleared (Undo puts the painting back).</summary>
    public ICommand RemoveCommand => _remove ??= new RelayCommand(Remove, _ => _tab.CanRunNow);

    /// <summary>Centres the tile on an entry (a spot is selected too).</summary>
    public ICommand FocusCommand => _focus ??= new RelayCommand(Focus);

    public void Remove(object? item)
    {
        if (!_tab.CanRunNow)
            return;
        switch (item)
        {
            case CleanupCandidate c:
                _tab.RemoveSpot(c);
                break;
            case CleanupMaskLayer layer:
                _tab.RemoveLayer(layer);
                break;
        }
        Rebuild();
    }

    public void Focus(object? item)
    {
        switch (item)
        {
            case CleanupCandidate c:
                _tab.FocusOn(c);
                break;
            case CleanupMaskLayer layer:
                _tab.FocusOn(layer);
                break;
        }
    }

    /// <summary>
    /// Builds the groups again from the tab's spots and layers. Groups whose entries are the same keep
    /// their objects (only the counts are told), so the pane doesn't jump on every tick.
    /// </summary>
    public void Rebuild()
    {
        var wanted = new List<(string Key, string Title, Brush Brush, List<object> Items, Func<string> Count)>();
        foreach (var (kind, title) in new[]
        {
            (CandidateKinds.Diffuse, "Spots on the diffuse"),
            (CandidateKinds.Normal, "Bumps on the normal map"),
            (CandidateKinds.Both, "Spots on both maps"),
            (CandidateKinds.Hair, "Pubic hair"),
        })
        {
            var items = _tab.Candidates.Where(c => c.Kind == kind && !c.IsRemoved).Cast<object>().ToList();
            if (items.Count == 0)
                continue;
            wanted.Add((kind, title, CandidateColors.BrushFor(kind), items, () =>
            {
                var all = items.Cast<CleanupCandidate>().ToList();
                var on = all.Count(c => c.IsEnabled);
                return on == all.Count ? $"{all.Count}" : $"{all.Count}, {on} on";
            }));
        }
        var layers = _tab.Layers.Where(l => l.HasPaint || l.HasRegion).Cast<object>().ToList();
        if (layers.Count > 0)
        {
            wanted.Add((MasksKey, "Painted masks", Brushes.Transparent, layers, () =>
            {
                var all = layers.Cast<CleanupMaskLayer>().ToList();
                var on = all.Count(l => l.IsOn);
                return on == all.Count ? $"{all.Count}" : $"{all.Count}, {on} on";
            }));
        }

        var same = wanted.Count == Groups.Count && wanted.Zip(Groups).All(p => p.First.Key == p.Second.Key
            && p.First.Items.Count == p.Second.Items.Count && p.First.Items.Zip(p.Second.Items).All(q => ReferenceEquals(q.First, q.Second)));
        if (same)
        {
            foreach (var group in Groups)
                group.Refresh();
        }
        else
        {
            Groups.Clear();
            foreach (var (key, title, brush, items, count) in wanted)
                Groups.Add(new CleanupChangeGroup(key, title, brush, items, count));
        }
        OnPropertyChanged(nameof(HasChanges));
        OnPropertyChanged(nameof(Summary));
    }
}
