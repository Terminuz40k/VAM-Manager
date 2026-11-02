using VarManager.App.Shell;

namespace VarManager.App.Sections;

/// <summary>The action log. Placeholder until D0-4 adds the log view.</summary>
public sealed class LogSectionViewModel : SectionViewModel
{
    public const string SectionKey = "log";

    public LogSectionViewModel()
        : base(SectionKey, "Log", "")
    {
    }
}
