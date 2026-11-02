using VarManager.App.Shell;

namespace VarManager.App.Sections;

/// <summary>Folders and preferences. Placeholder until D0-2 adds the folder settings.</summary>
public sealed class SettingsSectionViewModel : SectionViewModel
{
    public const string SectionKey = "settings";

    public SettingsSectionViewModel()
        : base(SectionKey, "Settings", "", pinnedToBottom: true)
    {
    }
}
