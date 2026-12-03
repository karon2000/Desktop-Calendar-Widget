using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Core.Calendar;

public enum DayItemKind { Event, Task }

/// <summary>날짜 칸 안의 한 줄</summary>
public sealed record DayItem(
    DayItemKind Kind,
    string Title,
    string ColorHex,
    /// <summary>일정 번호 (1부터). 할 일은 0.</summary>
    int Number,
    bool IsCompleted,
    CalendarEvent? Event,
    TaskItem? Task)
{
    /// <summary>"1. 제목" / "☐ 제목" / "☑ 제목"</summary>
    public string DisplayText => Kind == DayItemKind.Event
        ? $"{Number}. {Title}"
        : $"{(IsCompleted ? "☑" : "☐")} {Title}";
}

/// <summary>칸에 표시할 항목들 + 넘친 개수 (+N)</summary>
public sealed record DayItems(IReadOnlyList<DayItem> Visible, int OverflowCount, IReadOnlyList<DayItem> All);

/// <summary>
/// 날짜 칸 안의 항목 정렬·번호·넘침 계산 (설계 문서 §1.4).
/// 순서: 종일 일정 → 시간 일정(시작 시각순) → 미완료 할 일 → 완료 할 일.
/// </summary>
public static class DayItemsComposer
{
    public static DayItems Compose(
        DateOnly date,
        IEnumerable<CalendarEvent> events,
        IEnumerable<TaskItem> tasks,
        Func<CalendarEvent, string> colorOf,
        string taskColorHex,
        int maxLines)
    {
        var dayEvents = events.Where(e => e.OccursOn(date))
            .OrderBy(e => e.IsAllDay ? 0 : 1)
            .ThenBy(e => e.IsAllDay ? e.Start.Date : e.Start)
            .ThenBy(e => e.End)
            .ThenBy(e => e.Title, StringComparer.CurrentCulture)
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .ToList();

        var dayTasks = tasks.Where(t => t.Due == date)
            .OrderBy(t => t.IsCompleted ? 1 : 0)
            .ThenBy(t => t.Position ?? "", StringComparer.Ordinal)
            .ThenBy(t => t.Title, StringComparer.CurrentCulture)
            .ToList();

        var all = new List<DayItem>(dayEvents.Count + dayTasks.Count);
        int n = 1;
        foreach (var e in dayEvents)
            all.Add(new DayItem(DayItemKind.Event, e.Title, colorOf(e), n++, false, e, null));
        foreach (var t in dayTasks)
            all.Add(new DayItem(DayItemKind.Task, t.Title, taskColorHex, 0, t.IsCompleted, null, t));

        if (maxLines <= 0)
            return new DayItems(Array.Empty<DayItem>(), all.Count, all);
        if (all.Count <= maxLines)
            return new DayItems(all, 0, all);

        // 마지막 줄은 "+N"에 양보
        int shown = maxLines - 1;
        return new DayItems(all.Take(shown).ToList(), all.Count - shown, all);
    }
}
