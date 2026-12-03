using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace DesktopCalendarWidget.ViewModels;

public static class Converters
{
    /// <summary>int &gt; 0 → Visible, 아니면 Collapsed</summary>
    public static IValueConverter PositiveToVisible { get; } = new PositiveToVisibleConverter();

    private sealed class PositiveToVisibleConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is int n && n > 0 ? Visibility.Visible : Visibility.Collapsed;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
