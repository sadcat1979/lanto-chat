using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace LantoChat.Client.Converters;

/// <summary>bool → Visibility (с возможной инверсией).</summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    /// <summary>true — инвертировать значение (true → Collapsed, false → Visible).</summary>
    public bool Invert { get; set; }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var flag = value is bool b && b;
        if (Invert) flag = !flag;
        return flag ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>bool → выравнивание: true (своё сообщение) → Right, false → Left.</summary>
public sealed class BoolToAlignmentConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is bool b && b ? HorizontalAlignment.Right : HorizontalAlignment.Left;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
