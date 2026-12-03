using System;
using System.Collections.Generic;
using System.Windows.Media;
using DesktopCalendarWidget.Core.Calendar;

namespace DesktopCalendarWidget.ViewModels;

/// <summary>날짜 칸 하나 (월 이동 때마다 새로 만듦 — 칸 단위 변경 알림은 필요 없음)</summary>
public sealed class DayCellViewModel
{
    public required DateOnly Date { get; init; }
    public required int Row { get; init; }
    public required int Column { get; init; }
    public required bool IsInViewedMonth { get; init; }
    public required bool IsToday { get; init; }
    public required bool IsWeekendColumn { get; init; }
    public string? LunarText { get; init; }
    public string? HolidayText { get; init; }
    public bool IsHoliday => HolidayText is not null;

    /// <summary>"25일"</summary>
    public string DayText => $"{Date.Day}일";

    /// <summary>1일 칸이면 "9월" 탭</summary>
    public string? MonthTabText => Date.Day == 1 ? $"{Date.Month}월" : null;
    public double MonthTabOpacity => IsInViewedMonth ? 1.0 : 0.6;

    public required IReadOnlyList<DayItemViewModel> Items { get; init; }
    public required IReadOnlyList<DayItem> AllItems { get; init; }
    public int OverflowCount { get; init; }
    public string? OverflowText => OverflowCount > 0 ? $"+{OverflowCount}" : null;
}

public sealed class DayItemViewModel
{
    private static readonly Dictionary<string, SolidColorBrush> BrushCache = new(StringComparer.OrdinalIgnoreCase);

    public DayItemViewModel(DayItem item)
    {
        Item = item;
        Bar = BrushFor(item.ColorHex);
    }

    public DayItem Item { get; }
    public string Text => Item.DisplayText;
    public bool IsTask => Item.Kind == DayItemKind.Task;
    /// <summary>할 일이면 "☐"/"☑" (체크 버튼), 일정이면 null</summary>
    public string? Check => IsTask ? (Item.IsCompleted ? "☑" : "☐") : null;
    /// <summary>체크 버튼 오른쪽 글자: 일정 "1. 제목", 할 일 "제목"</summary>
    public string Label => IsTask ? Item.Title : Item.DisplayText;
    public Core.Domain.TaskItem? Task => Item.Task;
    public bool IsCompleted => Item.IsCompleted;
    public Brush Bar { get; }

    public static SolidColorBrush BrushFor(string hex)
    {
        if (BrushCache.TryGetValue(hex, out var b)) return b;
        try
        {
            b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        }
        catch (FormatException)
        {
            b = new SolidColorBrush(Colors.Gray);
        }
        b.Freeze();
        BrushCache[hex] = b;
        return b;
    }
}

/// <summary>요일 머리 칸</summary>
public sealed record WeekdayHeader(string Text, bool IsWeekend);
