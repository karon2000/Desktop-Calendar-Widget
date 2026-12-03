using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Editing;

namespace DesktopCalendarWidget.Core.Google;

/// <summary>캘린더 목록 한 항목 (+ 구글 캘린더 앱의 "표시" 체크 상태)</summary>
public sealed record GoogleCalendarEntry(CalendarInfo Info, bool SelectedInGoogle);

/// <summary>SyncEngine이 쓰는 구글 API (테스트에서는 가짜로 교체)</summary>
public interface IGoogleApi
{
    Task<IReadOnlyList<GoogleCalendarEntry>> GetCalendarsAsync(CancellationToken ct);

    /// <summary>[from, to) 기간에 걸친 일정 (반복 일정은 회차별로 펼침, 취소된 회차 제외)</summary>
    Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct);

    Task<IReadOnlyList<TaskListInfo>> GetTaskListsAsync(CancellationToken ct);

    /// <summary>목록의 할 일 전체 (완료 항목은 completedMin 이후만)</summary>
    Task<IReadOnlyList<TaskItem>> GetTasksAsync(string listId, DateTimeOffset completedMin, CancellationToken ct);

    Task<TaskItem> SetTaskCompletedAsync(TaskItem task, bool completed, CancellationToken ct);

    // ------------------------------------------------------------------ 편집 (3-3)

    Task<FullEvent> GetEventAsync(string calendarId, string eventId, CancellationToken ct);
    /// <summary>반환: 새 일정 ID</summary>
    Task<string> InsertEventAsync(string calendarId, string json, CancellationToken ct);
    Task PatchEventAsync(string calendarId, string eventId, string json, CancellationToken ct);
    Task MoveEventAsync(string calendarId, string eventId, string destinationCalendarId, CancellationToken ct);
    /// <summary>이미 지워진 일정(404·410)은 성공으로 봄</summary>
    Task DeleteEventAsync(string calendarId, string eventId, CancellationToken ct);
    /// <summary>캘린더의 시간대 (IANA). 반복 일정에는 시간대가 필요</summary>
    Task<string?> GetCalendarTimeZoneAsync(string calendarId, CancellationToken ct);

    Task<TaskItem> InsertTaskAsync(TaskDraft draft, CancellationToken ct);
    Task<TaskItem> UpdateTaskAsync(TaskItem original, TaskDraft draft, CancellationToken ct);
    Task DeleteTaskAsync(TaskItem task, CancellationToken ct);
}
