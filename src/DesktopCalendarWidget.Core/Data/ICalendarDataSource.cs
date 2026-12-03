using DesktopCalendarWidget.Core.Domain;

namespace DesktopCalendarWidget.Core.Data;

/// <summary>기간 하나에 대한 화면용 데이터</summary>
public sealed record CalendarSnapshot(
    IReadOnlyList<CalendarInfo> Calendars,
    IReadOnlyList<CalendarEvent> Events,
    IReadOnlyList<HolidayEntry> Holidays,
    IReadOnlyList<TaskListInfo> TaskLists,
    IReadOnlyList<TaskItem> Tasks)
{
    public static CalendarSnapshot Empty { get; } = new(
        Array.Empty<CalendarInfo>(), Array.Empty<CalendarEvent>(), Array.Empty<HolidayEntry>(),
        Array.Empty<TaskListInfo>(), Array.Empty<TaskItem>());
}

/// <summary>
/// 화면이 데이터를 받아오는 곳. 3-2부터 구글 동기화 + 캐시(SyncEngine), 화면 확인용 가짜 데이터(--fake).
/// 화면은 GetSnapshot으로 가진 데이터를 바로 그리고, SyncAsync가 끝나면 Changed를 받아 다시 그린다.
/// </summary>
public interface ICalendarDataSource
{
    /// <summary>메모리·캐시에 있는 from~to(포함) 일정·공휴일과 할 일 전체 (네트워크 없음, 즉시)</summary>
    CalendarSnapshot GetSnapshot(DateOnly from, DateOnly to);

    /// <summary>
    /// 지정한 달을 구글에서 받아옴. full이면 캘린더 목록·할 일도 함께.
    /// full이 아니면 최근 2분 안에 받은 달은 건너뜀 (달 이동을 빠르게 반복할 때).
    /// </summary>
    Task SyncAsync(IReadOnlyCollection<YearMonth> months, bool full, CancellationToken ct = default);

    /// <summary>기간 불러오기 (최대 36개월). progress: (끝난 호출 수, 전체 호출 수)</summary>
    Task ImportRangeAsync(YearMonth from, YearMonth to, IProgress<(int Done, int Total)>? progress, CancellationToken ct = default);

    /// <summary>할 일 완료/미완료 전환. 오프라인이면 OfflineException.</summary>
    Task SetTaskCompletedAsync(TaskItem task, bool completed, CancellationToken ct = default);

    DataSourceStatus Status { get; }

    /// <summary>데이터나 상태가 바뀜 (작업 스레드에서 올 수 있음)</summary>
    event EventHandler? Changed;
}

public sealed record DataSourceStatus(bool IsSignedIn, bool IsOffline, bool LastSyncFailed, string Description)
{
    public bool IsSyncing { get; init; }
}
