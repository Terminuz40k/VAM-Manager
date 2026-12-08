using System.Windows;
using System.Windows.Controls;

namespace VarManager.App.Shell;

/// <summary>Picks the sidebar template for a group entry: a section, or a greyed planned entry (U1-3).</summary>
public sealed class SidebarEntryTemplateSelector : DataTemplateSelector
{
    public DataTemplate? SectionTemplate { get; set; }

    public DataTemplate? PlannedTemplate { get; set; }

    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item switch
    {
        PlannedMenuEntryViewModel => PlannedTemplate,
        SectionViewModel => SectionTemplate,
        _ => base.SelectTemplate(item, container),
    };
}
