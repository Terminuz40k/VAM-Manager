using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace VarManager.App;

/// <summary>
/// A share from 0 to 1 as a star width, for a two-part bar: the share itself, or with the
/// parameter "rest" what is left of it.
/// </summary>
public sealed class ShareToStarConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var share = value is double d && double.IsFinite(d) ? Math.Clamp(d, 0, 1) : 0;
        return new GridLength(parameter as string == "rest" ? 1 - share : share, GridUnitType.Star);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
