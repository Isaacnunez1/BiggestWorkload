using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Noctera.Core.Visual;

namespace Noctera.App.Theme;

/// <summary>True → Collapsed, false → Visible.</summary>
public sealed class InverseVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is true ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Flips a bool.</summary>
public sealed class NotConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is not true;
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => value is not true;
}

/// <summary>A list position (0, 1, 2…) as a numeral (i, ii, iii…), for lists that number their own items.</summary>
public sealed class PositionNumeralConverter : IValueConverter
{
    public object Convert(object value, Type t, object p, CultureInfo c) => value is int i ? Noctera.App.ViewModels.Format.Numeral(i + 1) : "";
    public object ConvertBack(object value, Type t, object p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>True when both bound values are equal. Used to light up the current page in the sidebar.</summary>
public sealed class EqualsConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type t, object p, CultureInfo c) => values.Length == 2 && Equals(values[0], values[1]);
    public object[] ConvertBack(object value, Type[] t, object p, CultureInfo c) => throw new NotSupportedException();
}

public static class Marble
{
    /// <summary>The obsidian ground as a WPF image, painted once at start-up.</summary>
    public static Task<BitmapSource> CreateAsync(int width = 1600, int height = 1075) => Task.Run(() =>
    {
        var pixels = MarbleGenerator.Generate(width, height);
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    });
}
