using System.Collections.Specialized;
using System.ComponentModel;
using VarManager.App.Mvvm;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.SkinPresets;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio.Tabs;

/// <summary>
/// U3-3: the Skin Builder on the page of the other tabs: the character and the slots on the left (the sent maps, the sliders and
/// the genitals blend in closed sections under them), the four parts and the skin preview on the right, and a bottom bar that
/// says how much is filled. Presentation only: <see cref="SkinBuilderViewModel"/> and <see cref="SkinGridViewModel"/> still keep the
/// tray, the slots and their files; this reads them and feeds the preview (<see cref="SkinPreviewFeed"/>) from them.
/// </summary>
public sealed class SkinBuilderPage : ObservableObject
{
    private readonly TextureStudioSectionViewModel _studio;
    private readonly SkinPreviewPicture _picture;
    private bool _syncing;
    private bool _framed;

    /// <param name="feedDelay">How long a change waits before the preview gets it; zero for none (tests).</param>
    /// <param name="preview">The preview to draw into; one over the user's G2F files when null (tests give one over a procedural figure).</param>
    public SkinBuilderPage(SkinBuilderViewModel builder, TextureStudioSectionViewModel studio, TimeSpan? feedDelay = null, SkinPreviewViewModel? preview = null)
    {
        Builder = builder;
        _studio = studio;
        Grid = builder.Grid;
        Preview = preview ?? SkinPreviewViewModel.ForG2f(() => StudioDaz.G2f(studio.DazScan), null, null);
        Feed = new SkinPreviewFeed(Grid, Preview, feedDelay);
        Sections = new SkinBuilderSections(builder);
        var nothing = new RelayCommand(() => { });
        ActionBar = new StudioActionBarViewModel(new StudioAction("Skin Builder", nothing), nothing) { HasPrimary = false };
        Parts = new StudioPartStripViewModel(OnPartPicked);
        _picture = new SkinPreviewPicture(Preview) { Content = Preview };
        Picture = _picture;
        Grid.PresetChanged += (_, _) => Sync();
        Grid.PropertyChanged += OnGridChanged;
        builder.Groups.CollectionChanged += (_, _) => Sync();
        Preview.PropertyChanged += OnPreviewChanged;
        studio.PropertyChanged += OnStudioChanged;
        Sync();
    }

    public SkinBuilderViewModel Builder { get; }

    public SkinGridViewModel Grid { get; }

    public SkinPreviewViewModel Preview { get; }

    public SkinPreviewFeed Feed { get; }

    /// <summary>The settings column: this page, drawn by <c>SkinBuilderSettingsView</c>.</summary>
    public SkinBuilderPage Settings => this;

    public SkinBuilderSections Sections { get; }

    public StudioPartStripViewModel Parts { get; }

    public StudioPictureViewModel Picture { get; }

    public StudioActionBarViewModel ActionBar { get; }

    /// <summary>The part strip's id of a region: "face", "torso", "limbs", "genitals".</summary>
    internal static string ZoneOf(SkinRegion region) => region.ToString().ToLowerInvariant();

    /// <summary>The slots that have a map, whose file is there.</summary>
    internal int FilledCount => Grid.Slots.Count(s => !s.IsEmpty);

    private void OnPartPicked(StudioPart part)
    {
        if (_syncing)
            return;
        // Face and torso have a view of their own; the limbs and the genitals are best seen on the whole figure.
        var frame = part.Id switch
        {
            "face" => Preview.ShowFaceCommand,
            "torso" => Preview.ShowTorsoCommand,
            _ => Preview.ShowBodyCommand,
        };
        frame.Execute(null);
    }

    private void OnGridChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SkinGridViewModel.SummaryText) or nameof(SkinGridViewModel.UvText))
            Sync();
    }

    private void OnPreviewChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SkinPreviewViewModel.Image) or nameof(SkinPreviewViewModel.Status))
            Sync();
    }

    private void OnStudioChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The DAZ files turned up: the figure can be made now.
        if (e.PropertyName == nameof(TextureStudioSectionViewModel.DazScan) && Preview.Status is not null)
            Preview.Retry();
    }

    /// <summary>Puts the part strip, the picture and the bottom bar in step with the grid and the preview.</summary>
    internal void Sync()
    {
        SyncParts();
        SyncPicture();
        SyncBar();
        Sections.Refresh();
    }

    private void SyncParts()
    {
        _syncing = true;
        try
        {
            Parts.Update(() =>
            {
                foreach (var row in Grid.Rows)
                {
                    var filled = row.Slots.Count(s => !s.IsEmpty);
                    var part = Parts.Parts.First(p => p.Id == row.Title.ToLowerInvariant());
                    part.Show(filled == 0 ? "empty" : $"{filled} of {row.Slots.Count} maps");
                }
            });
        }
        finally
        {
            _syncing = false;
        }
    }

    private void SyncPicture()
    {
        var picture = _picture;
        var filled = FilledCount;
        var status = Preview.Status;
        picture.EmptyTitle = "Nothing to preview yet";
        picture.EmptyText = "Fill the slots, or press Fill grid on a group sent from another tab. The skin then shows here on the body.";
        picture.Note = Grid.HasUvProblem ? "The maps and the character use different UV sets, so the skin may not line up on the body." : null;
        if (filled == 0)
        {
            picture.Problem = null;
            picture.IsLoading = false;
            picture.HasPicture = false;
            return;
        }
        if (status is not null && status.StartsWith(UnavailablePrefix, StringComparison.Ordinal))
        {
            picture.Problem = "The preview needs the G2F figure from your DAZ files. " + status[UnavailablePrefix.Length..];
            picture.IsLoading = false;
            picture.HasPicture = false;
            return;
        }
        picture.Problem = null;
        if (Preview.Image is not null && !_framed)
        {
            // The first picture: the part the strip shows is framed, so the strip and the camera agree.
            _framed = true;
            if (Parts.Selected is { } shown)
                OnPartPicked(shown);
        }
        picture.HasPicture = Preview.Image is not null;
        picture.IsLoading = Preview.Image is null;
    }

    private const string UnavailablePrefix = "Preview unavailable: ";

    private void SyncBar()
    {
        var bar = ActionBar;
        var filled = FilledCount;
        var total = Grid.Slots.Count();
        if (filled == 0)
        {
            bar.ShowReady("Nothing in the slots yet", "Send maps from the other tabs and press Fill grid, or press a slot to pick a file.");
            return;
        }
        var character = Grid.Model.File.Character;
        var status = $"{filled} of {total} maps" + (character.Length > 0 ? $", for {character}" : "");
        var problems = new List<string>();
        var gone = Grid.Slots.Where(s => s.IsMissing).Select(s => s.Title).ToList();
        if (gone.Count > 0)
            problems.Add($"The file is gone for {string.Join(", ", gone)}. Pick it again or empty the slot.");
        if (Grid.HasUvProblem)
            problems.Add(Grid.UvText);
        if (problems.Count > 0)
        {
            bar.ShowBlocked(problems, status);
            return;
        }
        var empty = Grid.Rows.Where(r => r.Slots.All(s => s.IsEmpty)).Select(r => r.Title).ToList();
        bar.ShowReady(status, empty.Count > 0 ? $"Nothing yet for the {string.Join(" and the ", empty).ToLowerInvariant()}." : null);
    }
}

/// <summary>The skin preview as the picture area's content: its own frame buttons and zoom, over the preview's camera.</summary>
public sealed class SkinPreviewPicture : StudioPictureViewModel
{
    private readonly SkinPreviewViewModel _preview;

    public SkinPreviewPicture(SkinPreviewViewModel preview)
    {
        _preview = preview;
        Actions =
        [
            new StudioAction("Face", preview.ShowFaceCommand, "Frame the face.", Id: "SkinPreviewFace"),
            new StudioAction("Torso", preview.ShowTorsoCommand, "Frame the torso.", Id: "SkinPreviewTorso"),
            new StudioAction("Body", preview.ShowBodyCommand, "Frame the whole figure.", Id: "SkinPreviewBody"),
        ];
        Zoom = preview.Magnification;
        preview.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SkinPreviewViewModel.Magnification))
                Zoom = _preview.Magnification;
        };
        ZoomRequested = factor => _preview.Zoom(1 / factor);
        FitRequested = () => _preview.ShowBodyCommand.Execute(null);
    }
}

/// <summary>The closed sections under the Skin Builder's slots: the maps sent from the other tabs, the skin sliders and the genitals blend.</summary>
public sealed class SkinBuilderSections : ObservableObject
{
    private bool _trayOpen;
    private int _knownMaps;

    public SkinBuilderSections(SkinBuilderViewModel builder)
    {
        Builder = builder;
        Grid = builder.Grid;
        Grid.Sliders.PropertyChanged += (_, _) => OnPropertyChanged(nameof(SlidersSummary));
    }

    public SkinBuilderViewModel Builder { get; }

    public SkinGridViewModel Grid { get; }

    public SkinSlidersViewModel Sliders => Grid.Sliders;

    /// <summary>The tray is open: it opens by itself when maps arrive, and the user can close it.</summary>
    public bool TrayOpen
    {
        get => _trayOpen;
        set => SetProperty(ref _trayOpen, value);
    }

    public string TraySummary => Builder.MapCount == 0 ? "empty" : Plural(Builder.MapCount, "map");

    public string SlidersSummary => Grid.Sliders.IsChanged ? "changed" : Grid.Sliders.SelectedProfile?.Name ?? "";

    public string BlendSummary => Grid.AutoBlendTextures || Grid.AutoBlendSurface ? "on" : "off";

    /// <summary>The Skin Builder is shown, or something changed: the summaries are read again, and the tray opens when maps came.</summary>
    internal void Refresh()
    {
        var maps = Builder.MapCount;
        if (maps > _knownMaps)
            TrayOpen = true;
        _knownMaps = maps;
        foreach (var name in new[] { nameof(TraySummary), nameof(SlidersSummary), nameof(BlendSummary) })
            OnPropertyChanged(name);
    }

    private static string Plural(int n, string what) => n == 1 ? $"1 {what}" : $"{n} {what}s";
}
