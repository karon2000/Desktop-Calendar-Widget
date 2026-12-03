using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Core.Editing;

/// <summary>알림: 캘린더 기본 알림을 쓰거나, 직접 지정한 "몇 분 전" 목록 (최대 5개, 팝업)</summary>
public sealed record EventReminders(bool UseDefault, IReadOnlyList<int> Minutes)
{
    public const int Max = 5;
    public static EventReminders Default { get; } = new(true, Array.Empty<int>());
}

/// <summary>일정 편집 창의 값 (새 일정·수정 공용)</summary>
public sealed record EventDraft
{
    public required string Title { get; init; }
    public required string CalendarId { get; init; }
    public bool IsAllDay { get; init; }
    /// <summary>시간 일정: 현지 시각. 종일: 첫날 0시</summary>
    public required DateTime Start { get; init; }
    /// <summary>시간 일정: 현지 시각. 종일: 마지막 날 다음 날 0시 (구글과 같이 끝 미포함)</summary>
    public required DateTime End { get; init; }
    public string? Location { get; init; }
    public string? Description { get; init; }
    public EventReminders Reminders { get; init; } = EventReminders.Default;
    public RepeatRule Repeat { get; init; } = RepeatRule.None;

    /// <summary>저장 전 검사. 문제가 있으면 사용자에게 보여 줄 문장</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(Title)) return "제목을 입력하세요.";
        if (End < Start) return "끝나는 시각이 시작보다 빠릅니다.";
        if (IsAllDay && End <= Start) return "종일 일정은 하루 이상이어야 합니다.";
        if (Reminders.Minutes.Count > EventReminders.Max) return $"알림은 최대 {EventReminders.Max}개입니다.";
        if (Reminders.Minutes.Any(m => m < 0 || m > 40320)) return "알림은 0분~4주 전 사이여야 합니다.";
        if (Repeat.Until is { } u && u < DateOnly.FromDateTime(Start)) return "반복 종료 날짜가 시작보다 빠릅니다.";
        if (Repeat.Count is < 1 or > 730) return "반복 횟수는 1~730회입니다.";
        return null;
    }
}

/// <summary>구글에서 받은 일정 전체 (편집 창을 열 때 조회)</summary>
public sealed record FullEvent
{
    public required string Id { get; init; }
    public required EventDraft Draft { get; init; }
    /// <summary>반복 일정의 회차면 원본 ID</summary>
    public string? RecurringEventId { get; init; }
    /// <summary>회차의 원래 시작 (회차만 옮긴 경우에도 원래 자리)</summary>
    public DateTime? OriginalStart { get; init; }
    /// <summary>원본 일정의 반복 줄 (RRULE, EXDATE …). 회차·단일 일정은 빈 목록</summary>
    public IReadOnlyList<string> Recurrence { get; init; } = Array.Empty<string>();
    public string? TimeZone { get; init; }
    public string? EventType { get; init; }
}

/// <summary>할 일 편집 창의 값</summary>
public sealed record TaskDraft
{
    public required string Title { get; init; }
    public required string ListId { get; init; }
    public DateOnly? Due { get; init; }
    public string? Notes { get; init; }

    public string? Validate() => string.IsNullOrWhiteSpace(Title) ? "제목을 입력하세요." : null;

    public static TaskDraft From(TaskItem t) => new() { Title = t.Title, ListId = t.ListId, Due = t.Due, Notes = t.Notes };
}

/// <summary>반복 일정을 고치거나 지울 때 범위</summary>
public enum EditScope
{
    /// <summary>이 일정만</summary>
    This,
    /// <summary>이 일정 및 이후 일정</summary>
    Following,
    /// <summary>모든 일정</summary>
    All,
}
