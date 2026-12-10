using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace VarManager.App.Sections;

/// <summary>
/// The row style of the package lists (Library, Looks, Inbox). Built at runtime on the row style the Fluent
/// theme gives the DataGrid (a RowStyle set in XAML would replace it and lose its colours), with
/// <c>PackageRowTemplate</c> from Themes/Shell.xaml: the row paints a light fill and, since U2-3, an orange
/// bar on its left while its item's IsSelected is true.
/// </summary>
public static class PackageRowStyle
{
    public const string TemplateKey = "PackageRowTemplate";

    /// <summary>Gives the grid the row style once; <paramref name="toolTipPath"/> binds the row's tooltip when set.</summary>
    public static void Apply(DataGrid grid, string? toolTipPath = null)
    {
        var template = grid.FindResource(TemplateKey);
        if (grid.RowStyle is { } current && current.Setters.OfType<Setter>().Any(s => s.Property == Control.TemplateProperty && ReferenceEquals(s.Value, template)))
            return;

        var theme = grid.RowStyle ?? grid.TryFindResource(typeof(DataGridRow)) as Style;
        var row = new Style(typeof(DataGridRow), theme);
        row.Setters.Add(new Setter(Control.TemplateProperty, template));
        if (toolTipPath is not null)
            row.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(toolTipPath)));
        var selected = new DataTrigger { Binding = new Binding("IsSelected"), Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("SubtleFillColorSecondaryBrush")));
        row.Triggers.Add(selected);
        grid.RowStyle = row;
    }
}
