using System.Globalization;
using System.Windows.Data;

namespace VarManager.App;

/// <summary>
/// U2-4: the detail pane's preview height for the pane's height: <see cref="Short"/> when the pane is under
/// <see cref="Threshold"/> (so the tabs show without scrolling), else <see cref="Tall"/>. A height not
/// measured yet counts as tall.
/// </summary>
public sealed class PreviewHeightConverter : IValueConverter
{
    public double Threshold { get; set; } = 700;

    public double Short { get; set; } = 120;

    public double Tall { get; set; } = 200;

    public double For(double paneHeight) =>
        double.IsFinite(paneHeight) && paneHeight > 0 && paneHeight < Threshold ? Short : Tall;

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        For(value is double d ? d : double.NaN);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
