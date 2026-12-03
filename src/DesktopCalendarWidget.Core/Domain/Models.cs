namespace DesktopCalendarWidget.Core.Domain;

/// <summary>구글 캘린더 하나</summary>
public sealed record CalendarInfo(string Id, string Name, string ColorHex, bool IsPrimary = false, bool CanWrite = true);

/// <summary>할 일 목록 하나</summary>
public sealed record TaskListInfo(string Id, string Name);

/// <summary>
/// 일정 한 건 (반복 일정은 회차별로 펼친 상태).
/// 종일 일정: Start/End는 날짜의 0시, End는 마지막 날 다음 날(구글과 같은 "끝 미포함" 규칙).
/// 시간 일정: 현지 시각.
/// </summary>
public sealed record CalendarEvent
{
    public required string Id { get; init; }
    public required string CalendarId { get; init; }
    public required string Title { get; init; }
    public required DateTime Start { get; init; }
    public required DateTime End { get; init; }
    public bool IsAllDay { get; init; }
    /// <summary>일정 자체 색 (없으면 캘린더 색 사용)</summary>
    public string? ColorHex { get; init; }
    public string? Location { get; init; }
    public string? Description { get; init; }
    /// <summary>반복 일정의 회차이면 원본 일정 ID</summary>
    public string? RecurringEventId { get; init; }

    /// <summary>이 날짜에 걸쳐 있는가</summary>
    public bool OccursOn(DateOnly date)
    {
        DateTime dayStart = date.ToDateTime(TimeOnly.MinValue);
        DateTime dayEnd = dayStart.AddDays(1);
        if (IsAllDay)
            return Start.Date <= dayStart && dayStart < (End > Start ? End : Start.AddDays(1));
        // 0분짜리 일정도 시작한 날에는 표시
        if (End <= Start) return Start >= dayStart && Start < dayEnd;
        return Start < dayEnd && End > dayStart;
    }
}

/// <summary>할 일 한 건. 구글 할 일의 마감일은 날짜만 있음 (시간은 API가 무시).</summary>
public sealed record TaskItem
{
    public required string Id { get; init; }
    public required string ListId { get; init; }
    public required string Title { get; init; }
    public DateOnly? Due { get; init; }
    public bool IsCompleted { get; init; }
    public DateTime? CompletedAt { get; init; }
    public string? Notes { get; init; }
    /// <summary>구글 할 일 목록 안의 순서 값 (정렬용)</summary>
    public string? Position { get; init; }
}

public enum HolidayKind
{
    /// <summary>공휴일 (빨간 날) — 표시함</summary>
    Public,
    /// <summary>기념일 (어버이날 등) — 표시 안 함</summary>
    Observance,
}

/// <summary>공휴일 캘린더의 날 하나</summary>
public sealed record HolidayEntry(DateOnly Date, string Name, HolidayKind Kind);
