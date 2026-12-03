using System;
using System.Windows;
using System.Windows.Media;
using DesktopCalendarWidget.Core.Settings;

namespace DesktopCalendarWidget.Themes;

/// <summary>
/// 외관 설정 → 앱 전역 브러시 리소스. XAML은 DynamicResource로 참조하므로 설정을 바꾸면 바로 반영된다.
/// 배경 투명도는 배경 브러시에만 적용하고 글자 브러시는 항상 불투명.
/// </summary>
internal static class ThemeResources
{
    public static void Apply(ResourceDictionary res, AppearanceSettings a)
    {
        double op = Math.Clamp(a.BackgroundOpacity, 0, 1);
        Color weekday = Parse(a.WeekdayBackground, Color.FromRgb(0x2A, 0x7F, 0xA8));
        Color weekend = Parse(a.WeekendBackground, Color.FromRgb(0xA0, 0x60, 0x3A));
        Color text = Parse(a.TextColor, Colors.White);

        res["WeekdayBrush"] = Brush(weekday, op);
        res["WeekendBrush"] = Brush(weekend, op);
        // 상단 바·머리 줄은 평일색을 조금 어둡고 진하게
        res["TopBarBrush"] = Brush(Darken(weekday, 0.75), Math.Min(1, op + 0.15));
        res["HeaderBrush"] = Brush(Darken(weekday, 0.85), Math.Min(1, op + 0.1));
        res["HeaderWeekendBrush"] = Brush(Darken(weekend, 0.85), Math.Min(1, op + 0.1));
        res["PanelBrush"] = Brush(Darken(weekday, 0.7), Math.Min(1, op + 0.1));
        res["GridLineBrush"] = Brush(text, 0.35);   // 칸 사이 얇은 반투명 선
        res["HoverBrush"] = Brush(text, 0.18);
        res["TabBrush"] = Brush(Darken(weekday, 0.6), 1);

        res["TextBrush"] = Brush(text, 1);
        res["SubTextBrush"] = Brush(text, 0.75);
        res["HolidayBrush"] = Brush(Parse(a.HolidayTextColor, Color.FromRgb(0xFF, 0xC2, 0x4A)), 1);
        res["TodayBorderBrush"] = Brush(Parse(a.TodayBorderColor, Color.FromRgb(0xFF, 0xFF, 0xC0)), 1);
        res["BoundaryBrush"] = Brush(Parse(a.MonthBoundaryColor, Colors.White), 0.95);
        res["AlertBrush"] = Brush(Color.FromRgb(0xFF, 0x4D, 0x4D), 1);

        res["WidgetFontFamily"] = new FontFamily(string.IsNullOrWhiteSpace(a.FontFamily) ? "Malgun Gothic" : a.FontFamily);
    }

    private static SolidColorBrush Brush(Color c, double opacity)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)Math.Round(opacity * 255), c.R, c.G, c.B));
        b.Freeze();
        return b;
    }

    private static Color Darken(Color c, double f) =>
        Color.FromRgb((byte)(c.R * f), (byte)(c.G * f), (byte)(c.B * f));

    private static Color Parse(string? hex, Color fallback)
    {
        try
        {
            return string.IsNullOrWhiteSpace(hex) ? fallback : (Color)ColorConverter.ConvertFromString(hex);
        }
        catch (FormatException)
        {
            return fallback;
        }
    }
}
