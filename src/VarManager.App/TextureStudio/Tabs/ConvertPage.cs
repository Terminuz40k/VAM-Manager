using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using VarManager.App.Mvvm;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio.Tabs;

/// <summary>What the whole-set view draws: the images of the set, each with its class.</summary>
public sealed class ConvertSetPane(ConvertSetListViewModel list)
{
    public ConvertSetListViewModel List { get; } = list;
}

/// <summary>
/// U3-2: Convert on the page: a card for the folder or package (no library to pick from), the settings of the conversion, the four
/// parts (unknown until a run has made them) and, for a whole set, the list of its images and classes in the picture area.
/// </summary>
public sealed class ConvertPage : StudioTabPage
{
    private readonly ConvertTabViewModel _tab;
    private readonly StudioSourceCardViewModel _card;
    private readonly StudioPictureView _set;
    private readonly StudioPreviewPicture _picture;
    private readonly Dictionary<string, string> _thumbnails = [];

    public ConvertPage(ConvertTabViewModel tab, TextureStudioSectionViewModel studio)
        : base(tab, studio, () => tab.IsWholeSet ? "Convert the set" : "Convert the skin", "Convert again",
            "Converts the skin into VaM's G2F layout. The new maps go to the staging folder in VarManagerData; nothing goes into VaM.", "RunJob",
            Card(tab))
    {
        _tab = tab;
        _card = Cards[0];
        _set = new StudioPictureView("set", "Images and classes", new ConvertSetPane(tab.SetList), "Every image of the set, with the class it converts as.")
        {
            IsFirst = true,
            IsOfPart = false,
            IsAvailable = tab.IsWholeSet,
        };
        _picture = new StudioPreviewPicture(tab.Preview, Results, _set)
        {
            EmptyTitle = "Nothing converted yet",
            EmptyText = "Choose the folder with the skin's images, then press the button. The converted tiles show here.",
            BeforeNote = "",
        };
        // Before / after and Light it need a converted tile to compare with (U3-3).
        _picture.ModesReady = () => tab.Preview.Sources.Tiles.Any(t => t.HasAfter);
        _picture.Rebuild();
        Picture = _picture;
        Parts = new StudioPartStripViewModel(p => _picture.ShowPart(p.Id));
        tab.PropertyChanged += OnConvertChanged;
        tab.SetList.PropertyChanged += (_, _) => SetChanged();
        tab.SetList.Rows.CollectionChanged += (_, _) => SetChanged();
        tab.Sources.CollectionChanged += OnSourcesChanged;
        Attach();
        FollowFolder();
        SetChanged();
        if (tab.IsWholeSet)
            _picture.ShowView(_set.Id);
    }

    private static StudioSourceCardViewModel Card(ConvertTabViewModel tab)
    {
        var package = new RelayCommand(() => tab.BrowsePackageCommand.Execute(null), () => tab.IsWholeSet && tab.BrowsePackageCommand.CanExecute(null));
        return StudioSourceCardViewModel.ForFolder("Convert the skin in", "skin folder",
        [
            new StudioAction("Browse…", tab.BrowseCommand, "Choose a folder with the skin's images.", Id: "ConvertBrowse"),
            new StudioAction("Package…", package, "Choose a .var package: its images are read, the package is never changed. For a whole set.", Id: "ConvertPackage"),
        ], "Choose the folder with the skin's images.");
    }

    public override string ToString() => "Convert";

    /// <summary>The slots a source has several files for: one picker each, kept with the settings.</summary>
    public IReadOnlyList<StudioSourceRow> PickRows => [.. _tab.Sources.Where(r => r.HasPicker)];

    public bool HasPickRows => PickRows.Count > 0;

    public bool ShowsGenitalsTick => _tab.Genitals is not null;

    public bool ShowsUvSet => _tab.NeedsUvSet;

    protected override string NothingChosenText => "Choose the folder with the skin's images.";

    protected override (string Status, string? Detail) ReadyText() =>
        ($"Ready: convert {_tab.OutputName}" + (_tab.SelectedRoute is { } route ? $" for {route.Name}" : ""), null);

    protected override string DoneText(int files) => $"{StudioNames.Count(files, "file")} {(files == 1 ? "is" : "are")} ready.";

    private void OnConvertChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ConvertTabViewModel.IsWholeSet):
                _set.IsAvailable = _tab.IsWholeSet;
                if (_tab.IsWholeSet)
                    _picture.ShowView(_set.Id);
                RelayCommand.RaiseCanExecuteChanged();
                Sync();
                break;
            case nameof(ConvertTabViewModel.SourceFolder) or nameof(ConvertTabViewModel.OutputName):
                FollowFolder();
                Sync();
                break;
            case nameof(ConvertTabViewModel.NeedsUvSet):
                OnPropertyChanged(nameof(ShowsUvSet));
                break;
            case nameof(StudioTabViewModel.Problems) or nameof(StudioTabViewModel.Job) or nameof(StudioTabViewModel.IsRefreshing):
                FollowFolder();
                break;
        }
    }

    private void OnSourcesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        OnPropertyChanged(nameof(PickRows));
        OnPropertyChanged(nameof(HasPickRows));
        FollowFolder();
    }

    /// <summary>The card says which folder it is, how many pictures were found and what is wrong with it.</summary>
    private void FollowFolder()
    {
        var folder = _tab.SourceFolder;
        var name = _tab.IsWholeSet && folder.EndsWith(".var", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(folder) : null;
        if (!string.Equals(_card.Folder ?? "", folder, StringComparison.Ordinal))
            _card.UseFolder(folder, name);
        _card.FileCount = folder.Length == 0 ? null : _tab.IsWholeSet && _tab.SetList.HasRows ? _tab.SetList.Rows.Count : null;
        _card.Problem = folder.Length > 0 && _tab.Job is null && !_tab.IsRefreshing ? _tab.Problems.FirstOrDefault() : null;
    }

    private void SetChanged()
    {
        var list = _tab.SetList;
        _set.HasPicture = list.HasRows || list.IsLoading || list.Problem is not null;
        FollowFolder();
    }

    protected override void UpdateParts()
    {
        if (Parts is not { } strip)
            return;
        var tiles = _tab.Preview.Sources.Tiles;
        _picture.Rebuild();
        strip.Update(() =>
        {
            foreach (var part in strip.Parts)
            {
                var tile = tiles.FirstOrDefault(t => t.Zone == part.Id);
                if (tile is null || !tile.HasAfter)
                {
                    part.Block("made when you convert");
                    continue;
                }
                part.Show("converted");
                var shown = tile.Map(TextureSlots.Diffuse) is { } diffuse ? diffuse.After : null;
                if (shown is not null && _thumbnails.GetValueOrDefault(part.Id) != shown)
                {
                    _thumbnails[part.Id] = shown;
                    part.Thumbnail = StudioThumbnails.ForFile(shown, StudioThumbnails.PartPixels, part.Label[..1]);
                }
            }
        });
    }
}
