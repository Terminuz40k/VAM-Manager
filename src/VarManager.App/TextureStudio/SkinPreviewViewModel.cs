using System.IO;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VarManager.App.Mvvm;
using VarManager.Core.SkinPresets;
using VarManager.Textures.Daz;
using VarManager.Textures.Preview;

namespace VarManager.App.TextureStudio;

/// <summary>
/// The Skin Builder's desktop preview (T13-5): the G2F figure with a slot set's maps, shaded with the
/// skin sliders. Approximate by design; the final check is in VaM.
/// <para>Rendering runs off the UI thread, latest request wins. A camera, size or map change rasterizes
/// the figure and samples the maps again; a slider change only re-shades (tens of milliseconds), so
/// sliders update while they move. While the camera is dragged, the view renders at half size.</para>
/// <para>Input: <see cref="SetSlotsAsync"/> with paths per region and map (a file, a package entry, or
/// a path relative to the VaM folder, as preset URLs are) and <see cref="Shading"/>, or
/// <see cref="LoadPresetAsync"/> with a skin preset. The Skin Builder tab (T13-3, T13-4) feeds both.</para>
/// </summary>
public sealed class SkinPreviewViewModel : ObservableObject
{
    public const string ApproximateNote = "Approximate preview: the final check is in VaM.";

    private readonly Func<CancellationToken, PreviewMesh> _loadMesh;
    private readonly Func<string, Stream> _openUrl;
    private readonly object _gate = new();
    private readonly Dictionary<string, PreviewTexture> _textures = new(StringComparer.OrdinalIgnoreCase);

    private Task<PreviewMesh>? _mesh;
    private PreviewMaps _maps = new();
    private int _mapsVersion;
    private int _slotsRequest;
    private SkinShading _shading = SkinShading.FromProfile(SkinProfiles.VamDefault);
    private PreviewCamera? _camera;
    private int _width = 480;
    private int _height = 640;
    private bool _interactive;
    private bool _dirty;
    private Task _worker = Task.CompletedTask;
    private ImageSource? _image;
    private string? _status;
    private double _shadeMilliseconds;
    private double _rasterMilliseconds;

    /// <param name="loadMesh">Builds the figure (on a worker thread, once); throws with a message the status line shows when it can't.</param>
    /// <param name="openUrl">Opens a slot path for reading.</param>
    public SkinPreviewViewModel(Func<CancellationToken, PreviewMesh> loadMesh, Func<string, Stream> openUrl)
    {
        _loadMesh = loadMesh;
        _openUrl = openUrl;
        ShowFaceCommand = new RelayCommand(() => SetCamera(mesh => PreviewCamera.Face(mesh)));
        ShowTorsoCommand = new RelayCommand(() => SetCamera(mesh => PreviewCamera.Torso(mesh)));
        ShowBodyCommand = new RelayCommand(() => SetCamera(mesh => PreviewCamera.FullBody(mesh, (float)_width / _height)));
    }

    /// <summary>
    /// A preview over the user's G2F files from the DAZ library scan (Settings), reading slot paths
    /// relative to <paramref name="vamRoot"/> and package references in <paramref name="packagesFolder"/>.
    /// </summary>
    public static SkinPreviewViewModel ForG2f(G2fFiles files, string? vamRoot, string? packagesFolder) =>
        new(_ =>
        {
            if (files.Figure is null || files.UvSet is null)
                throw new InvalidOperationException("The preview needs the G2F figure: " + files.Text);
            return PreviewMesh.FromDsf(DsfReader.LoadGeometry(files.Figure), DsfReader.LoadUvSet(files.UvSet));
        }, url => PreviewMaps.OpenUrl(url, vamRoot, packagesFolder));

    /// <summary>
    /// A preview over the G2F files as they are when the figure is first needed (U3-3): the DAZ scan may end after the screen is made,
    /// and <see cref="Retry"/> draws again when it has.
    /// </summary>
    public static SkinPreviewViewModel ForG2f(Func<G2fFiles> files, string? vamRoot, string? packagesFolder) =>
        new(_ =>
        {
            var found = files();
            if (found.Figure is null || found.UvSet is null)
                throw new InvalidOperationException("The preview needs the G2F figure: " + found.Text);
            return PreviewMesh.FromDsf(DsfReader.LoadGeometry(found.Figure), DsfReader.LoadUvSet(found.UvSet));
        }, url => PreviewMaps.OpenUrl(url, vamRoot, packagesFolder));

    /// <summary>Draws again, for example after the figure's files turned up.</summary>
    public void Retry() => Request();

    /// <summary>How close the camera is compared with the last frame: 1 after Face, Torso or Body; the wheel and the zoom buttons change it.</summary>
    public double Magnification
    {
        get => _magnification;
        private set => SetProperty(ref _magnification, value);
    }

    private double _magnification = 1;

    public ICommand ShowFaceCommand { get; }

    public ICommand ShowTorsoCommand { get; }

    public ICommand ShowBodyCommand { get; }

    public string Note => ApproximateNote;

    /// <summary>The latest render (frozen, BGRA), or null before the first.</summary>
    public ImageSource? Image
    {
        get => _image;
        private set => SetProperty(ref _image, value);
    }

    /// <summary>What's wrong or missing (the figure, a map that didn't load), or null.</summary>
    public string? Status
    {
        get => _status;
        private set => SetProperty(ref _status, value);
    }

    /// <summary>How long the last slider change took to shade.</summary>
    public double ShadeMilliseconds
    {
        get => _shadeMilliseconds;
        private set => SetProperty(ref _shadeMilliseconds, value);
    }

    /// <summary>How long the last camera, size or map change took to rasterize and sample.</summary>
    public double RasterMilliseconds
    {
        get => _rasterMilliseconds;
        private set => SetProperty(ref _rasterMilliseconds, value);
    }

    /// <summary>The latest frame's pixels, for tests and the swatch (T13-6).</summary>
    public SkinPreviewFrame? LastFrame { get; private set; }

    /// <summary>The slider values; setting them re-shades.</summary>
    public SkinShading Shading
    {
        get => _shading;
        set
        {
            if (SetProperty(ref _shading, value))
                Request();
        }
    }

    public PreviewCamera? Camera => _camera;

    /// <summary>Completes when the renders asked for so far are done.</summary>
    public Task Idle
    {
        get
        {
            lock (_gate)
                return _worker;
        }
    }

    /// <summary>The view's size in device pixels.</summary>
    public void SetViewport(int width, int height)
    {
        width = Math.Clamp(width, 16, 4096);
        height = Math.Clamp(height, 16, 4096);
        if (width == _width && height == _height)
            return;
        _width = width;
        _height = height;
        Request();
    }

    /// <summary>True while the camera is being dragged: renders at half size until it ends.</summary>
    public bool Interactive
    {
        get => _interactive;
        set
        {
            if (SetProperty(ref _interactive, value))
                Request();
        }
    }

    /// <summary>Turns the camera by <paramref name="yaw"/> and <paramref name="pitch"/> degrees.</summary>
    public void Orbit(double yaw, double pitch)
    {
        if (_camera is null)
            return;
        _camera = _camera.Orbit((float)yaw, (float)pitch);
        Request();
    }

    /// <summary>Moves the camera closer (below 1) or further away.</summary>
    public void Zoom(double factor)
    {
        if (_camera is null)
            return;
        _camera = _camera.Zoom((float)factor);
        Magnification = Math.Round(_magnification / factor, 4);
        Request();
    }

    private void SetCamera(Func<PreviewMesh, PreviewCamera> frame)
    {
        if (_mesh is { IsCompletedSuccessfully: true } mesh)
        {
            _camera = frame(mesh.Result);
            Magnification = 1;
            Request();
        }
    }

    /// <summary>A preset's maps and sliders (missing sliders at VaM's defaults).</summary>
    public Task LoadPresetAsync(SkinPreset preset)
    {
        Shading = SkinShading.FromPreset(preset);
        return SetSlotsAsync(PreviewMaps.SlotsOf(preset));
    }

    /// <summary>
    /// The maps per slot; empty slots are drawn neutral. Maps already loaded are kept, so changing one slot
    /// reads one file. A map that can't be read is named in <see cref="Status"/> and drawn as empty.
    /// </summary>
    public async Task SetSlotsAsync(IReadOnlyDictionary<(SkinRegion, SkinMap), string> slots)
    {
        // Latest call wins: a slower earlier call that finishes after a later one doesn't replace its maps.
        var request = Interlocked.Increment(ref _slotsRequest);
        var wanted = slots.Where(s => !string.IsNullOrWhiteSpace(s.Value)).ToDictionary(s => s.Key, s => s.Value);
        Dictionary<(SkinRegion, SkinMap), string> missing;
        lock (_textures)
            missing = wanted.Where(s => !_textures.ContainsKey(s.Value)).ToDictionary(s => s.Key, s => s.Value);
        var (loaded, errors) = await Task.Run(() => PreviewMaps.Load(missing, _openUrl));
        if (request != Volatile.Read(ref _slotsRequest))
            return;
        var maps = new PreviewMaps();
        lock (_textures)
        {
            foreach (var (slot, url) in missing)
            {
                if (loaded[slot.Item1, slot.Item2] is { } texture)
                    _textures[url] = texture;
            }
            foreach (var (slot, url) in wanted)
                maps[slot.Item1, slot.Item2] = _textures.GetValueOrDefault(url);
            foreach (var url in _textures.Keys.Where(u => !wanted.ContainsValue(u)).ToList())
                _textures.Remove(url);
        }
        lock (_gate)
        {
            _maps = maps;
            _mapsVersion++;
        }
        Status = errors.Count == 0 ? null
            : "Not shown: " + string.Join("; ", errors.Select(e => $"{e.Key.Item1} {e.Key.Item2} ({e.Value})"));
        Request();
    }

    private void Request()
    {
        lock (_gate)
        {
            _dirty = true;
            if (_worker.IsCompleted)
                _worker = Task.Run(RenderLoop);
        }
    }

    private void RenderLoop()
    {
        while (true)
        {
            PreviewMaps maps;
            int mapsVersion;
            lock (_gate)
            {
                if (!_dirty)
                    return;
                _dirty = false;
                maps = _maps;
                mapsVersion = _mapsVersion;
            }
            try
            {
                _mesh ??= Task.Run(() => _loadMesh(CancellationToken.None));
                var mesh = _mesh.GetAwaiter().GetResult();
                _camera ??= PreviewCamera.FullBody(mesh, (float)_width / _height);
                var camera = _camera;
                var scale = _interactive ? 2 : 1;
                int width = Math.Max(16, _width / scale), height = Math.Max(16, _height / scale);
                var key = (camera, width, height, mapsVersion, scale);
                PreviewSurface surface;
                if (_cached is { } cached && cached.Key.Equals(key))
                {
                    surface = cached.Surface;
                }
                else
                {
                    surface = SkinPreviewRenderer.Rasterize(mesh, maps, camera, width, height);
                    _cached = (key, surface);
                    Post(() => RasterMilliseconds = surface.Milliseconds);
                }
                var frame = SkinPreviewRenderer.Shade(surface, _shading);
                var bitmap = BitmapSource.Create(frame.Width, frame.Height, 96, 96, PixelFormats.Bgra32, null, frame.Bgra, frame.Width * 4);
                bitmap.Freeze();
                LastFrame = frame;
                Post(() =>
                {
                    Image = bitmap;
                    ShadeMilliseconds = frame.Milliseconds;
                    if (Status is { } s && s.StartsWith(FigurePrefix, StringComparison.Ordinal))
                        Status = null;
                });
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or DsfFormatException or UnauthorizedAccessException
                or ArgumentException or InvalidDataException or NotSupportedException)
            {
                _mesh = null;
                var message = FigurePrefix + ex.Message;
                Post(() => Status = message);
                return;
            }
        }
    }

    private const string FigurePrefix = "Preview unavailable: ";

    private ((PreviewCamera, int, int, int, int) Key, PreviewSurface Surface)? _cached;

    // Results are set straight from the render thread: the image is frozen, and WPF bindings pick up
    // PropertyChanged from any thread, so Idle completes only after every result is in place.
    private static void Post(Action action) => action();
}
