using System.Collections.Specialized;
using System.ComponentModel;
using VarManager.App.Mvvm;
using VarManager.App.TextureStudio.Layout;

namespace VarManager.App.TextureStudio.Tabs;

/// <summary>
/// U3-2: the closed sections under a tab's settings: Map files (the look's and the body's own files), Genital map, Earlier runs and
/// Technical details (the sources, Save job.json and the job). It only reads the tab and says what each holds in a word.
/// </summary>
public sealed class StudioTabSections : ObservableObject
{
    public StudioTabSections(StudioTabViewModel tab)
    {
        Tab = tab;
        tab.History.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HistorySummary));
        foreach (var maps in Maps)
            maps.PropertyChanged += OnMapsChanged;
        tab.PropertyChanged += OnTabChanged;
        tab.Sources.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasSources));
    }

    public StudioTabViewModel Tab { get; }

    private IEnumerable<LooseMapsViewModel> Maps => new[] { Tab.LookMaps, Tab.BodyMaps }.OfType<LooseMapsViewModel>();

    /// <summary>The look and the body can have files of their own (Convert's folder is its source).</summary>
    public bool HasMapFiles => Maps.Any();

    /// <summary>"all from the look", or how many files of your own are in use.</summary>
    public string MapFilesSummary
    {
        get
        {
            var own = Maps.Sum(m => m.Files.Count);
            return own == 0 ? (Tab.BodyMaps is null ? "all from the look" : "all from the look and the body") : own == 1 ? "1 file of your own" : $"{own} files of your own";
        }
    }

    public bool HasGenitals => Tab.Genitals is not null;

    public bool HasSources => Tab.Sources.Count > 0;

    public string HistorySummary => Tab.History.Count == 0 ? "none yet" : Tab.History.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private void OnMapsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(LooseMapsViewModel.HasLoose) or nameof(LooseMapsViewModel.Folder))
            OnPropertyChanged(nameof(MapFilesSummary));
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StudioTabViewModel.Genitals))
            OnPropertyChanged(nameof(HasGenitals));
    }
}
