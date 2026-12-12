using System.Windows.Threading;
using VarManager.Core.SkinPresets;
using VarManager.Textures.Preview;

namespace VarManager.App.TextureStudio;

/// <summary>
/// Keeps the Skin Builder's preview (<see cref="SkinPreviewViewModel"/>) in step with the grid (U3-3): the maps in the slots,
/// the character and the sliders. A change waits a moment (<see cref="Delay"/>) so a slider being dragged asks for one picture,
/// not one per step; a change of sliders alone only shades again, and the maps are read again only when a slot changed.
/// Rendering itself runs off the UI thread in the preview. A slot whose file is gone is left out (the slot says so itself).
/// </summary>
public sealed class SkinPreviewFeed : IDisposable
{
    /// <summary>How long a change waits for the next one.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(90);

    private readonly SkinGridViewModel _grid;
    private readonly SkinPreviewViewModel _preview;
    private readonly TimeSpan _delay;
    private DispatcherTimer? _timer;
    private IReadOnlyDictionary<(SkinRegion, SkinMap), string> _slots = new Dictionary<(SkinRegion, SkinMap), string>();
    private bool _sent;

    /// <param name="delay">Zero applies each change at once (tests).</param>
    public SkinPreviewFeed(SkinGridViewModel grid, SkinPreviewViewModel preview, TimeSpan? delay = null)
    {
        _grid = grid;
        _preview = preview;
        _delay = delay ?? Delay;
        grid.PresetChanged += OnChanged;
    }

    /// <summary>The maps the preview shows now, by slot.</summary>
    public IReadOnlyDictionary<(SkinRegion, SkinMap), string> Slots => _slots;

    /// <summary>Raised after the preview was given new maps or sliders.</summary>
    public event EventHandler? Applied;

    public void Dispose()
    {
        _grid.PresetChanged -= OnChanged;
        _timer?.Stop();
    }

    private void OnChanged(object? sender, EventArgs e)
    {
        if (_delay <= TimeSpan.Zero || Dispatcher.CurrentDispatcher is not { } dispatcher)
        {
            Apply();
            return;
        }
        _timer ??= new DispatcherTimer(_delay, DispatcherPriority.Background, (_, _) =>
        {
            _timer!.Stop();
            Apply();
        }, dispatcher);
        _timer.Stop();
        _timer.Start();
    }

    /// <summary>Gives the preview the grid as it is now, without waiting.</summary>
    public void Apply()
    {
        _timer?.Stop();
        var preset = SkinPreset.Create(_grid.Model.File.Character);
        _grid.Model.WriteTo(preset, entry => entry.Path);
        var slots = PreviewMaps.SlotsOf(preset)
            .Where(s => !SkinBuilderViewModel.IsMissing(s.Value))
            .ToDictionary(s => s.Key, s => s.Value);
        if (!_sent && slots.Count == 0)
        {
            // Nothing was ever filled: the preview has nothing to draw, so it isn't asked to load the figure.
            Applied?.Invoke(this, EventArgs.Empty);
            return;
        }
        _preview.Shading = SkinShading.FromPreset(preset);
        if (!_sent || !SameSlots(slots, _slots))
        {
            _sent = true;
            _slots = slots;
            _ = _preview.SetSlotsAsync(slots);
        }
        Applied?.Invoke(this, EventArgs.Empty);
    }

    private static bool SameSlots(IReadOnlyDictionary<(SkinRegion, SkinMap), string> a, IReadOnlyDictionary<(SkinRegion, SkinMap), string> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var other) && string.Equals(other, p.Value, StringComparison.OrdinalIgnoreCase));
}
