using DesktopCalendarWidget.Core.Domain;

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
}
