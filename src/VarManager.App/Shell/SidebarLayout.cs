namespace VarManager.App.Shell;

/// <summary>One top-level area of the sidebar and the section keys it lists, in menu order.</summary>
public sealed class SidebarGroupDefinition
{
    public SidebarGroupDefinition(string key, string title, params string[] sectionKeys)
    {
        Key = key;
        Title = title;
        SectionKeys = sectionKeys;
    }

    /// <summary>Stable id, saved in settings.json when the group is collapsed.</summary>
    public string Key { get; }

    public string Title { get; }

    /// <summary>Keys of the sections in this group, in order. A key with no section shows its planned entry, if any.</summary>
    public IReadOnlyList<string> SectionKeys { get; }
}

/// <summary>
/// Where each section sits in the sidebar (U1-1): four areas on top, shared screens at the bottom.
/// This is the one place that decides the menu; sections only say who they are. A section the
/// layout doesn't mention still shows, at the end of the first group, so no screen is ever lost.
/// Keys of sections not built yet are listed so they land in the right group when they arrive;
/// until then the planned entry from Shell/PlannedMenu.json shows greyed out in their place (U1-3).
/// A group with neither a section nor a planned entry is hidden.
/// </summary>
public static class SidebarLayout
{
    public const string VarManagement = "var-management";
    public const string TextureStudio = "texture-studio";
    public const string MorphStudio = "morph-studio";
    public const string Tools = "tools";

    public static IReadOnlyList<SidebarGroupDefinition> Groups { get; } =
    [
        new(VarManagement, "Var Management",
            "looks", "library", "assets", "inbox", "cleanup", "report", "missing", "package-builder"),
        new(TextureStudio, "Texture Studio",
            "texture-body-swap", "texture-cleanup", "texture-brows", "texture-convert", "texture-convert-to-daz"),
        new(MorphStudio, "Morph Studio",
            "morph-import", "morph-export"),
        new(Tools, "Tools",
            "security-scan", "strip-dependencies", "bulk-strip", "debloat", "extract", "health-check"),
    ];

    /// <summary>Shared screens at the bottom of the bar, in order.</summary>
    public static IReadOnlyList<string> Bottom { get; } = ["pending", "log", "settings"];
}
