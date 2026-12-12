using System.Windows.Media;
using VarManager.App.TextureStudio.Tabs;

namespace VarManager.App.TextureStudio;

public sealed partial class BrowsTabViewModel
{
    protected override StudioTabPage CreatePage() => new BrowsPage(this, Studio);

    /// <summary>The outline of the brows found (Find's overlay), decoded; null before Find has run for this look.</summary>
    public ImageSource? OutlineImage => _outlineKey is { } key ? _sheets.GetValueOrDefault(key) : null;

    /// <summary>The hair flow over the brows, decoded; null before Find has run for this look.</summary>
    public ImageSource? FlowImage => _flowKey is { } key ? _sheets.GetValueOrDefault(key) : null;
}
