using System.ComponentModel;
using VarManager.App.TextureStudio.Layout;
using VarManager.Core.TextureSets;
using VarManager.Textures.Jobs;

namespace VarManager.App.TextureStudio.Tabs;

/// <summary>What one of the two brow pictures draws: Find's outline, or the hair flow.</summary>
public sealed class BrowsImagePane(BrowsTabViewModel tab, bool flow)
{
    public BrowsTabViewModel Tab { get; } = tab;

    public bool IsFlow { get; } = flow;
}

/// <summary>
/// U3-2: Brows on the page: the face of one look, the three things to do with the brows, and a picture that shows the brows found,
/// their hair flow and before and after zoomed on the brows. Brows only touch the face, so there is no row of parts.
/// </summary>
public sealed class BrowsPage : StudioTabPage
{
    private readonly BrowsTabViewModel _tab;
    private readonly StudioPictureView _outline;
    private readonly StudioPictureView _flow;
    private readonly StudioPreviewPicture _picture;

    public BrowsPage(BrowsTabViewModel tab, TextureStudioSectionViewModel studio)
        : base(tab, studio, () => tab.Operation switch { BrowsTabViewModel.Detect => "Find the brows", BrowsTabViewModel.Remove => "Remove the brows", _ => "Remove and regrow" }, null,
            "Runs the step. The results go to the staging folder in VarManagerData; nothing goes into VaM.", "RunJob",
            StudioSourceCardViewModel.ForStudio("Work on the face of", "look", studio.Looks, studio.LookMaps))
    {
        _tab = tab;
        _outline = new StudioPictureView("outline", "Brows found", new BrowsImagePane(tab, false), "The brows found, outlined on the face.") { IsFirst = true };
        _flow = new StudioPictureView("flow", "Hair flow", new BrowsImagePane(tab, true), "The direction the brow hairs grow in.") { IsFirst = true };
        _picture = new StudioPreviewPicture(tab.Preview, Results, _outline, _flow)
        {
            EmptyTitle = "No look chosen yet",
            EmptyText = "Choose the look whose brows you want to change. Only its face is used.",
            BeforeNote = "Before. Press the button to see the face without brows.",
        };
        Picture = _picture;
        _picture.ShowPart(TextureSlots.Face);
        tab.PropertyChanged += OnBrowsChanged;
        Attach();
        ShowImages();
        ShowFirstView();
    }

    public override string ToString() => "Brows";

    /// <summary>What the chosen operation does, in plain words.</summary>
    public string OperationHint => _tab.Operation switch
    {
        BrowsTabViewModel.Detect => BrowsTabViewModel.FindStepText,
        BrowsTabViewModel.Remove => "Takes the brows off the face normal map; the brow ridge stays.",
        _ => "Takes the brows off, then grows new hairs along the hair flow.",
    };

    public string RunHint => "Press the button, then compare the face before and after in the picture.";

    protected override string NothingChosenText => "Choose the look whose brows you want to change.";

    protected override string SubjectOf() => $"{Tab.SubjectKey}|{_tab.Operation}";

    protected override (string Status, string? Detail) ReadyText() => _tab.Operation switch
    {
        BrowsTabViewModel.Detect => ("Ready: find the brows", "Nothing changes: the brows are only outlined."),
        BrowsTabViewModel.Remove => ("Ready: remove the brows", null),
        _ => ("Ready: remove the brows and grow new ones", null),
    };

    protected override string SendLabel => "Send to Skin Builder";

    /// <summary>Finding the brows only outlines them: it makes no maps, so there is nothing to send.</summary>
    protected override bool RunMadeResults => base.RunMadeResults && !_tab.IsFindStep;

    protected override string DoneText(int files) => _tab.IsFindStep ? "The brows are outlined." : base.DoneText(files);

    private void OnBrowsChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(BrowsTabViewModel.Operation) or nameof(StudioTabViewModel.JobJson):
                OnPropertyChanged(nameof(OperationHint));
                Sync();
                if (e.PropertyName == nameof(BrowsTabViewModel.Operation))
                    ShowFirstView();
                break;
            case nameof(BrowsTabViewModel.RunLabel):
                Sync();
                break;
            case nameof(BrowsTabViewModel.OutlineImage) or nameof(BrowsTabViewModel.FlowImage):
                ShowImages();
                break;
        }
    }

    /// <summary>The outline while finding; before and after while removing.</summary>
    private void ShowFirstView() => _picture.ShowView(_tab.IsFindStep ? _outline.Id : PreviewModes.Compare);

    private void ShowImages()
    {
        const string outlineText = "The brows found are outlined here once you have found them.";
        const string flowText = "The hair flow is drawn when you find the brows.";
        _outline.Problem = _tab.OutlineImage is null ? outlineText : null;
        _outline.HasPicture = _tab.OutlineImage is not null;
        _flow.Problem = _tab.FlowImage is null ? flowText : null;
        _flow.HasPicture = _tab.FlowImage is not null;
        // Finding the brows shows them.
        if (_tab.IsFindStep && _tab.OutlineImage is not null && _picture.View != _flow.Id)
            _picture.ShowView(_outline.Id);
    }
}
