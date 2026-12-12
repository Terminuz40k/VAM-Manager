using VarManager.App.TextureStudio.Tabs;
using VarManager.Core.TextureSets;

namespace VarManager.App.TextureStudio;

public sealed partial class ConvertTabViewModel
{
    protected override StudioTabPage CreatePage() => new ConvertPage(this, Studio);

    /// <summary>
    /// A whole set makes several skins: each map is told by the run's <c>_outputs_</c> record, which skin it belongs to.
    /// The record is read when the first map asks, off the UI thread, once.
    /// </summary>
    protected override Func<string, string?>? ResultSkinOf()
    {
        var files = RunOutputs.Select(o => o.Path).ToList();
        var records = new Lazy<IReadOnlyList<(string Folder, ConvertRecord Record)>>(() => ConvertRecord.ReadAll(files));
        return path => records.Value.Select(r => r.Record.Find(path)).FirstOrDefault(f => f is not null)?.Set.Name;
    }
}
