using VarManager.App.TextureStudio.Tabs;

namespace VarManager.App.TextureStudio;

public sealed partial class BodySwapTabViewModel
{
    protected override StudioTabPage CreatePage() => new BodySwapPage(this, Studio);
}
