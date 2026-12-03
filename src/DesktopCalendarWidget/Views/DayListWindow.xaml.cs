using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using DesktopCalendarWidget.Core.Calendar;
using DesktopCalendarWidget.ViewModels;
using static DesktopCalendarWidget.Native.NativeMethods;

namespace DesktopCalendarWidget.Views;

/// <summary>
/// 그날 전체 목록 (칸 클릭 / "+N" 클릭). 위젯과 별개의 일반 창 — 열려 있어도 위젯은 클릭 통과.
/// 다른 곳을 클릭하면(창이 비활성화되면) 닫힌다.
/// </summary>
public partial class DayListWindow : Window
{
    private static readonly CultureInfo Ko = CultureInfo.GetCultureInfo("ko-KR");

    private readonly DayCellViewModel _cell;
    private readonly WidgetViewModel _vm;

    public DayListWindow(DayCellViewModel cell, WidgetViewModel vm)
    {
        InitializeComponent();
        _cell = cell;
        _vm = vm;
        DateOnly d = cell.Date;
        Header.Text = $"{d.Month}월 {d.Day}일 ({Ko.DateTimeFormat.GetAbbreviatedDayName(d.DayOfWeek)})";
        SubHeader.Text = string.Join("  ", new[] { cell.LunarText, cell.HolidayText }.Where(s => s is not null));
        if (SubHeader.Text.Length == 0) SubHeader.Visibility = Visibility.Collapsed;

        var rows = cell.AllItems.Select(i => new Row(
            i,
            i.DisplayText,
            DayItemViewModel.BrushFor(i.ColorHex),
            i.Kind == DayItemKind.Event ? TimeText(i, d) : "",
            i.IsCompleted)).ToList();
        List.ItemsSource = rows;
        Empty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        bool closing = false;
        Closing += (_, _) => closing = true;
        Deactivated += (_, _) => { if (IsLoaded && !closing) Close(); };
    }

    private static string TimeText(DayItem item, DateOnly day)
    {
        var e = item.Event!;
        if (e.IsAllDay)
        {
            int days = (int)(e.End.Date - e.Start.Date).TotalDays;
            return days > 1 ? $"종일 ({e.Start:M/d}~{e.End.AddDays(-1):M/d})" : "종일";
        }
        string start = DateOnly.FromDateTime(e.Start) == day ? e.Start.ToString("HH:mm") : "…";
        string end = DateOnly.FromDateTime(e.End) == day ? e.End.ToString("HH:mm") : "…";
        return $"{start}~{end}";
    }

    /// <summary>마우스 커서 근처에 열기 (화면 밖으로 나가지 않게)</summary>
    public void ShowNear()
    {
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = -32000;
        Show();
        GetCursorPos(out POINT p);
        RECT work = GetMonitorInfoEx(MonitorFromPoint(p, MONITOR_DEFAULTTONEAREST)).rcWork;
        double scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        double w = ActualWidth * scale, h = ActualHeight * scale;
        int x = (int)Math.Clamp(p.X + 12, work.Left, Math.Max(work.Left, work.Right - w));
        int y = (int)Math.Clamp(p.Y + 12, work.Top, Math.Max(work.Top, work.Bottom - h));
        // 물리 픽셀로 직접 이동 (모니터마다 배율이 달라도 정확)
        IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER);
        Activate();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    // 편집 창을 열면 이 창은 닫음 (어차피 비활성화되면 닫힘)
    private void OnRowClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row row }) return;
        Close();
        _vm.EditItem(row.Item, _cell.Date);
    }

    private void OnAddEvent(object sender, RoutedEventArgs e)
    {
        Close();
        _vm.AddEvent(_cell.Date);
    }

    private void OnAddTask(object sender, RoutedEventArgs e)
    {
        Close();
        _vm.AddTaskOn(_cell.Date);
    }

    public sealed record Row(DayItem Item, string Text, Brush Bar, string Time, bool IsCompleted);
}
