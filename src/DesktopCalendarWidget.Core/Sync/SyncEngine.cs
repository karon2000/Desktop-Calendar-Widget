using DesktopCalendarWidget.Core.Data;
using DesktopCalendarWidget.Core.Diagnostics;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Core.Storage;

namespace DesktopCalendarWidget.Core.Sync;

/// <summary>
/// 구글 동기화 + 캐시 (설계 §7.2·§7.3).
/// - 일정: 월 단위 메모리 + cache\events\yyyy-MM.dat (DPAPI 암호화)
/// - 캘린더·할 일 목록: cache\meta.dat, 할 일: cache\tasks.dat
/// - 캘린더 하나가 실패해도 그 캘린더의 기존 캐시는 유지
/// 로그에는 건수·상태만 기록 (제목·캘린더 이름·ID 없음).
/// </summary>
public sealed class SyncEngine : ICalendarDataSource
{
    internal const string MetaFile = "cache/meta.dat";
    internal const string TasksFile = "cache/tasks.dat";
    internal static string MonthFile(YearMonth m) => $"cache/events/{m}.dat";

    private static readonly TimeSpan RecentlyFetched = TimeSpan.FromMinutes(2);
    private const int CompletedTaskDays = 30;

    private readonly IGoogleApi _api;
    private readonly GoogleAccount? _account;
    private readonly ProtectedFileStore _store;
    private readonly IVisibilitySettings _settings;
    private HashSet<string> _excluded = new();
    private readonly Func<DateTime> _now;
    private readonly SemaphoreSlim _syncLock = new(1, 1);
    private readonly object _gate = new();

    private List<GoogleCalendarEntry> _calendars = new();
    private List<TaskListInfo> _taskLists = new();
    private List<TaskItem> _tasks = new();
    private readonly Dictionary<YearMonth, MonthData> _months = new();
    private readonly HashSet<YearMonth> _missingOnDisk = new();

    private bool _networkAvailable = true;
    private bool _offline;
    private bool _failed;
    private bool _syncing;
    private string _lastError = "";
    private DateTime? _lastSuccess;

    public SyncEngine(IGoogleApi api, GoogleAccount? account, ProtectedFileStore store, IVisibilitySettings settings, Func<DateTime>? now = null)
    {
        _api = api;
        _account = account;
        _store = store;
        _settings = settings;
        _now = now ?? (() => DateTime.Now);
        LoadMeta();
    }

    public event EventHandler? Changed;

    public GoogleAccount? Account => _account;

    /// <summary>공휴일 캘린더를 받을지 (여러 계정이면 한 계정만)</summary>
    public bool FetchHolidays { get; set; } = true;

    /// <summary>
    /// 다른 계정에서 이미 보여 주는 캘린더 (같은 캘린더가 두 계정에 공유된 경우 한 번만 표시).
    /// 이 계정에서는 목록·표시·받기에서 모두 뺀다. Changed를 일으키지 않음.
    /// </summary>
    public void SetExcludedCalendars(IEnumerable<string> ids)
    {
        lock (_gate) _excluded = ids.ToHashSet();
    }

    /// <summary>제외 처리 전의 캘린더 목록 (계정 간 중복 판단용)</summary>
    public IReadOnlyList<GoogleCalendarEntry> RawCalendars
    {
        get { lock (_gate) return _calendars.Where(c => c.Info.Id != _settings.HolidayCalendarId).ToList(); }
    }

    /// <summary>ImportRange 등에서 쓰는 화면 동작이 아니라 계정 존재 여부만 (테스트에서는 계정 없이 항상 로그인 상태)</summary>
    private bool IsSignedIn => _account?.IsSignedIn ?? true;

    // ------------------------------------------------------------------ 상태

    public DataSourceStatus Status
    {
        get
        {
            lock (_gate)
            {
                bool signedIn = IsSignedIn;
                string description =
                    !signedIn ? (_account?.HasClient == true ? "구글 계정에 로그인하지 않았습니다" : "OAuth 클라이언트(client_secret.json)가 설정되지 않았습니다")
                    : _offline ? "오프라인 — 캐시된 데이터를 표시 중"
                    : _failed ? $"마지막 동기화 실패: {_lastError}"
                    : _lastSuccess is { } t ? $"마지막 동기화 {t:HH:mm}"
                    : "아직 동기화하지 않았습니다";
                return new DataSourceStatus(signedIn, _offline, _failed && signedIn, description) { IsSyncing = _syncing };
            }
        }
    }

    public bool IsOffline { get { lock (_gate) return _offline; } }

    /// <summary>NetworkChange 감지 결과. 연결되면 호출한 쪽에서 동기화를 시작.</summary>
    public void SetNetworkAvailable(bool available)
    {
        lock (_gate)
        {
            _networkAvailable = available;
            if (!available) _offline = true;
        }
        CoreLog.Info($"네트워크 {(available ? "연결" : "끊김")}");
        RaiseChanged();
    }

    // ------------------------------------------------------------------ 캘린더·목록 표시 선택 (계정 창)

    public IReadOnlyList<GoogleCalendarEntry> AllCalendars
    {
        get { lock (_gate) return _calendars.Where(c => c.Info.Id != _settings.HolidayCalendarId && !_excluded.Contains(c.Info.Id)).ToList(); }
    }

    public IReadOnlyList<TaskListInfo> AllTaskLists { get { lock (_gate) return _taskLists.ToList(); } }

    /// <summary>설정에 목록이 비어 있으면 구글 캘린더 앱에서 체크된 캘린더를 표시</summary>
    public bool IsCalendarVisible(string id)
    {
        lock (_gate) return VisibleCalendarIds().Contains(id);
    }

    public void SetCalendarVisible(string id, bool visible)
    {
        lock (_gate)
        {
            var set = VisibleCalendarIds();
            if (visible) set.Add(id); else set.Remove(id);
            _settings.VisibleCalendarIds = set.ToList();
        }
        RaiseChanged();
    }

    public bool IsTaskListVisible(string id)
    {
        lock (_gate) return VisibleTaskListIds().Contains(id);
    }

    public void SetTaskListVisible(string id, bool visible)
    {
        lock (_gate)
        {
            var set = VisibleTaskListIds();
            if (visible) set.Add(id); else set.Remove(id);
            _settings.VisibleTaskListIds = set.ToList();
        }
        RaiseChanged();
    }

    /// <summary>
    /// 설정에 고른 목록이 있으면 그것, 없으면 구글 캘린더 앱에서 체크된 캘린더.
    /// 고른 목록이 지금 계정의 캘린더와 하나도 겹치지 않으면(다른 계정으로 다시 로그인) 구글 체크 상태를 따름.
    /// </summary>
    private HashSet<string> VisibleCalendarIds()
    {
        var chosen = _settings.VisibleCalendarIds.ToHashSet();
        bool useChosen = chosen.Count > 0 && (_calendars.Count == 0 || _calendars.Any(c => chosen.Contains(c.Info.Id)));
        var ids = useChosen
            ? chosen
            : _calendars.Where(c => c.SelectedInGoogle || c.Info.IsPrimary).Select(c => c.Info.Id).ToHashSet();
        ids.Remove(_settings.HolidayCalendarId);
        ids.ExceptWith(_excluded);
        return ids;
    }

    private HashSet<string> VisibleTaskListIds()
    {
        var chosen = _settings.VisibleTaskListIds.ToHashSet();
        bool useChosen = chosen.Count > 0 && (_taskLists.Count == 0 || _taskLists.Any(l => chosen.Contains(l.Id)));
        return useChosen ? chosen : _taskLists.Select(l => l.Id).ToHashSet();
    }

    // ------------------------------------------------------------------ 화면용 데이터

    public CalendarSnapshot GetSnapshot(DateOnly from, DateOnly to)
    {
        lock (_gate)
        {
            var visible = VisibleCalendarIds();
            DateTime rangeStart = from.ToDateTime(TimeOnly.MinValue);
            DateTime rangeEnd = to.AddDays(1).ToDateTime(TimeOnly.MinValue);

            var events = new List<CalendarEvent>();
            var seen = new HashSet<(string, string)>();
            var holidays = new List<HolidayEntry>();
            var holidaySeen = new HashSet<(DateOnly, string)>();

            for (var m = YearMonth.From(from); m <= YearMonth.From(to); m = m.AddMonths(1))
            {
                if (GetMonth(m) is not { } data) continue;
                foreach (var (calId, list) in data.Events)
                {
                    if (!visible.Contains(calId)) continue;
                    foreach (var e in list)
                        if (SyncWindowPlanner.Overlaps(e, rangeStart, rangeEnd) && seen.Add((calId, e.Id)))
                            events.Add(e);
                }
                foreach (var h in data.Holidays)
                    if (h.Date >= from && h.Date <= to && holidaySeen.Add((h.Date, h.Name)))
                        holidays.Add(h);
            }

            var lists = VisibleTaskListIds();
            return new CalendarSnapshot(
                _calendars.Select(c => c.Info).Where(c => visible.Contains(c.Id)).ToList(),
                events,
                holidays,
                _taskLists.Where(l => lists.Contains(l.Id)).ToList(),
                _tasks.Where(t => lists.Contains(t.ListId)).ToList());
        }
    }

    // ------------------------------------------------------------------ 동기화

    public Task SyncAsync(IReadOnlyCollection<YearMonth> months, bool full, CancellationToken ct = default) =>
        RunAsync(months, full, skipRecent: !full, progress: null, ct);

    public Task ImportRangeAsync(YearMonth from, YearMonth to, IProgress<(int Done, int Total)>? progress, CancellationToken ct = default) =>
        RunAsync(SyncWindowPlanner.Range(from, to), full: false, skipRecent: false, progress, ct, throwOnError: true);

    private async Task RunAsync(IReadOnlyCollection<YearMonth> months, bool full, bool skipRecent,
        IProgress<(int, int)>? progress, CancellationToken ct, bool throwOnError = false)
    {
        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        lock (_gate) _syncing = true;
        RaiseChanged();
        int errors = 0;
        try
        {
            if (!IsSignedIn) return;
            lock (_gate)
            {
                if (!_networkAvailable)
                {
                    _offline = true;
                    if (throwOnError) throw new OfflineException("오프라인 상태입니다.");
                    return;
                }
            }

            if (full || _calendars.Count == 0)
                errors += await RefreshCalendarsAsync(ct).ConfigureAwait(false);

            var targets = months;
            if (skipRecent)
            {
                DateTime now = _now();
                lock (_gate)
                    targets = months.Where(m => GetMonth(m) is not { } d || now - d.FetchedAt > RecentlyFetched).ToList();
            }
            errors += await FetchMonthsAsync(targets, progress, ct).ConfigureAwait(false);

            if (full)
                errors += await RefreshTasksAsync(ct).ConfigureAwait(false);

            lock (_gate)
            {
                _offline = false;
                _failed = errors > 0;
                if (errors == 0) _lastSuccess = _now();
                else _lastError = $"{errors}건 오류 (로그 참고)";
            }
            CoreLog.Info($"동기화 {(full ? "전체" : "부분")}: {targets.Count}개월, 오류 {errors}");
            if (throwOnError && errors > 0) throw new GoogleApiException(0, $"{errors}건 실패");
        }
        catch (AuthRequiredException ex)
        {
            CoreLog.Warn("동기화 중단: 로그인 필요");
            lock (_gate) { _failed = true; _lastError = ex.Message; }
            if (throwOnError) throw;
        }
        catch (OfflineException ex)
        {
            CoreLog.Warn($"동기화 중단: 연결 실패 ({ex.InnerException?.GetType().Name})");
            lock (_gate) _offline = true;
            if (throwOnError) throw;
        }
        catch (OperationCanceledException)
        {
            CoreLog.Info("동기화 취소");
            if (throwOnError) throw;
        }
        catch (Exception ex) when (ex is not GoogleApiException || !throwOnError)
        {
            CoreLog.Error("동기화 실패", ex);
            lock (_gate) { _failed = true; _lastError = ex is GoogleApiException g ? $"구글 오류 {g.StatusCode}" : "알 수 없는 오류"; }
            if (throwOnError) throw;
        }
        finally
        {
            lock (_gate) _syncing = false;
            _syncLock.Release();
            RaiseChanged();
        }
    }

    private async Task<int> RefreshCalendarsAsync(CancellationToken ct)
    {
        var calendars = await _api.GetCalendarsAsync(ct).ConfigureAwait(false);
        lock (_gate) _calendars = calendars.ToList();
        var primary = calendars.FirstOrDefault(c => c.Info.IsPrimary);
        _account?.SetAccountName(primary?.Info.Id);
        SaveMeta();
        CoreLog.Info($"캘린더 목록: {calendars.Count}개 (표시 {AllCalendars.Count(c => IsCalendarVisible(c.Info.Id))}개)");
        return 0;
    }

    /// <summary>표시 중인 캘린더 + 공휴일 캘린더를 연속 구간별로 받아 달마다 나눠 저장. 반환: 실패 건수</summary>
    private async Task<int> FetchMonthsAsync(IReadOnlyCollection<YearMonth> months, IProgress<(int, int)>? progress, CancellationToken ct)
    {
        if (months.Count == 0) return 0;
        List<string> calendarIds;
        lock (_gate) calendarIds = VisibleCalendarIds().OrderBy(id => id, StringComparer.Ordinal).ToList();
        string holidayId = _settings.HolidayCalendarId;
        bool withHolidays = FetchHolidays && !string.IsNullOrWhiteSpace(holidayId);

        var ranges = SyncWindowPlanner.Ranges(months);
        int total = ranges.Count * (calendarIds.Count + (withHolidays ? 1 : 0));
        int done = 0, errors = 0, eventCount = 0;
        progress?.Report((0, total));

        foreach (var (first, last) in ranges)
        {
            var (from, to) = SyncWindowPlanner.Bounds(first, last);
            var rangeMonths = Enumerable.Range(0, (last.Year * 12 + last.Month) - (first.Year * 12 + first.Month) + 1)
                .Select(first.AddMonths).ToList();

            for (int i = 0; i < calendarIds.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                string calId = calendarIds[i];
                try
                {
                    var events = await _api.GetEventsAsync(calId, from, to, ct).ConfigureAwait(false);
                    eventCount += events.Count;
                    StoreEvents(calId, rangeMonths, events);
                }
                catch (GoogleApiException ex)
                {
                    // 캘린더 번호만 기록 (ID는 이메일일 수 있음)
                    CoreLog.Warn($"일정 받기 실패: 캘린더 #{i + 1} {first}~{last} ({ex.StatusCode} {ex.Reason})");
                    errors++;
                }
                progress?.Report((++done, total));
            }

            if (withHolidays)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var events = await _api.GetEventsAsync(holidayId, from, to, ct).ConfigureAwait(false);
                    var holidays = events.SelectMany(GoogleMapper.ToHolidays).ToList();
                    StoreHolidays(rangeMonths, holidays);
                    CoreLog.Info($"공휴일 {first}~{last}: 공휴일 {holidays.Count(h => h.Kind == HolidayKind.Public)}일, 기념일 {holidays.Count(h => h.Kind == HolidayKind.Observance)}일");
                }
                catch (GoogleApiException ex)
                {
                    CoreLog.Warn($"공휴일 캘린더 받기 실패 {first}~{last} ({ex.StatusCode} {ex.Reason})");
                    errors++;
                }
                progress?.Report((++done, total));
            }
        }

        foreach (var m in months) SaveMonth(m);
        CoreLog.Info($"일정 받음: {months.Count}개월, 캘린더 {calendarIds.Count}개, {eventCount}건");
        return errors;
    }

    private void StoreEvents(string calId, IReadOnlyList<YearMonth> months, IReadOnlyList<CalendarEvent> events)
    {
        DateTime now = _now();
        lock (_gate)
        {
            foreach (var m in months)
            {
                var data = GetOrCreateMonth(m);
                DateTime start = m.FirstDay.ToDateTime(TimeOnly.MinValue);
                DateTime end = m.AddMonths(1).FirstDay.ToDateTime(TimeOnly.MinValue);
                data.Events[calId] = events.Where(e => SyncWindowPlanner.Overlaps(e, start, end)).ToList();
                data.FetchedAt = now;
            }
        }
    }

    private void StoreHolidays(IReadOnlyList<YearMonth> months, IReadOnlyList<HolidayEntry> holidays)
    {
        lock (_gate)
        {
            foreach (var m in months)
                GetOrCreateMonth(m).Holidays = holidays.Where(h => m.Contains(h.Date)).ToList();
        }
    }

    private async Task<int> RefreshTasksAsync(CancellationToken ct)
    {
        var lists = await _api.GetTaskListsAsync(ct).ConfigureAwait(false);
        lock (_gate) _taskLists = lists.ToList();
        HashSet<string> visible;
        lock (_gate) visible = VisibleTaskListIds();

        var completedMin = new DateTimeOffset(_now().Date.AddDays(-CompletedTaskDays));
        int errors = 0;
        var fresh = new List<TaskItem>();
        var keepOld = new HashSet<string>();
        for (int i = 0; i < lists.Count; i++)
        {
            if (!visible.Contains(lists[i].Id)) continue;
            try
            {
                fresh.AddRange(await _api.GetTasksAsync(lists[i].Id, completedMin, ct).ConfigureAwait(false));
            }
            catch (GoogleApiException ex)
            {
                CoreLog.Warn($"할 일 받기 실패: 목록 #{i + 1} ({ex.StatusCode} {ex.Reason})");
                keepOld.Add(lists[i].Id);
                errors++;
            }
        }
        lock (_gate)
        {
            fresh.AddRange(_tasks.Where(t => keepOld.Contains(t.ListId)));
            _tasks = fresh;
        }
        SaveMeta();
        SaveTasks();
        CoreLog.Info($"할 일: 목록 {lists.Count}개, {fresh.Count}건 (미완료 {fresh.Count(t => !t.IsCompleted)}, 완료 {fresh.Count(t => t.IsCompleted)}, " +
                     $"마감일 있는 미완료 {fresh.Count(t => !t.IsCompleted && t.Due is not null)})");
        return errors;
    }

    // ------------------------------------------------------------------ 할 일 완료

    public async Task SetTaskCompletedAsync(TaskItem task, bool completed, CancellationToken ct = default)
    {
        if (!IsSignedIn) throw new AuthRequiredException("구글 계정에 로그인하지 않았습니다.");
        lock (_gate)
            if (!_networkAvailable || _offline) throw new OfflineException("오프라인 상태에서는 바꿀 수 없습니다.");

        TaskItem updated;
        try
        {
            updated = await _api.SetTaskCompletedAsync(task, completed, ct).ConfigureAwait(false);
        }
        catch (OfflineException)
        {
            lock (_gate) _offline = true;
            RaiseChanged();
            throw;
        }
        lock (_gate)
        {
            int i = _tasks.FindIndex(t => t.Id == task.Id && t.ListId == task.ListId);
            if (i >= 0) _tasks[i] = updated; else _tasks.Add(updated);
        }
        SaveTasks();
        RaiseChanged();
    }

    // ------------------------------------------------------------------ 편집 지원 (3-3)

    /// <summary>편집 전 확인: 로그인·온라인이 아니면 예외 (오프라인 편집은 막음 — 큐잉 없음)</summary>
    public void EnsureCanEdit()
    {
        if (!IsSignedIn) throw new AuthRequiredException("구글 계정에 로그인하지 않았습니다.");
        lock (_gate)
            if (!_networkAvailable || _offline) throw new OfflineException("오프라인 상태에서는 등록·수정·삭제할 수 없습니다.");
    }

    /// <summary>편집 API 호출이 연결 실패로 끝났을 때</summary>
    public void MarkOffline()
    {
        lock (_gate) _offline = true;
        RaiseChanged();
    }

    /// <summary>메모리에 올라와 있는 달 (반복 일정 수정 후 다시 받을 범위)</summary>
    public IReadOnlyList<YearMonth> LoadedMonths
    {
        get { lock (_gate) return _months.Keys.OrderBy(m => m).ToList(); }
    }

    /// <summary>편집 후 해당 달을 바로 다시 받음 (최근 받은 달도 다시)</summary>
    public Task RefreshMonthsAsync(IReadOnlyCollection<YearMonth> months, CancellationToken ct = default) =>
        RunAsync(months, full: false, skipRecent: false, progress: null, ct);

    /// <summary>할 일 편집 결과를 바로 반영 (다시 받지 않음)</summary>
    public void ApplyTask(TaskItem? upsert, TaskItem? removed)
    {
        lock (_gate)
        {
            if (removed is not null) _tasks.RemoveAll(t => t.Id == removed.Id && t.ListId == removed.ListId);
            if (upsert is not null)
            {
                int i = _tasks.FindIndex(t => t.Id == upsert.Id && t.ListId == upsert.ListId);
                if (i >= 0) _tasks[i] = upsert; else _tasks.Add(upsert);
            }
        }
        SaveTasks();
        RaiseChanged();
    }

    /// <summary>쓰기 가능한 캘린더 (편집 창 목록). 표시 중인 것이 먼저, 기본 캘린더가 맨 앞</summary>
    public IReadOnlyList<Domain.CalendarInfo> WritableCalendars
    {
        get
        {
            lock (_gate)
            {
                var visible = VisibleCalendarIds();
                return _calendars.Select(c => c.Info)
                    .Where(c => c.CanWrite && c.Id != _settings.HolidayCalendarId && !_excluded.Contains(c.Id))
                    .OrderByDescending(c => c.IsPrimary).ThenByDescending(c => visible.Contains(c.Id))
                    .ToList();
            }
        }
    }

    // ------------------------------------------------------------------ 캐시

    /// <summary>로그아웃·다른 계정 로그인: 메모리와 캐시 파일 모두 삭제 (개인 데이터)</summary>
    public void ClearAll()
    {
        lock (_gate)
        {
            _calendars = new();
            _taskLists = new();
            _tasks = new();
            _months.Clear();
            _missingOnDisk.Clear();
            _failed = false;
            _lastSuccess = null;
        }
        try { _store.DeleteDirectory("cache"); }
        catch (Exception ex) { CoreLog.Error("캐시 삭제 실패", ex); }
        CoreLog.Info("캐시 삭제");
        RaiseChanged();
    }

    private sealed class MonthData
    {
        public DateTime FetchedAt { get; set; }
        public Dictionary<string, List<CalendarEvent>> Events { get; set; } = new();
        public List<HolidayEntry> Holidays { get; set; } = new();
    }

    private sealed class MetaData
    {
        public List<CalendarCache> Calendars { get; set; } = new();
        public List<TaskListInfo> TaskLists { get; set; } = new();
    }

    private sealed record CalendarCache(CalendarInfo Info, bool SelectedInGoogle);

    private sealed class TasksData
    {
        public List<TaskItem> Tasks { get; set; } = new();
    }

    /// <summary>메모리에 없으면 디스크에서 읽음 (호출자가 _gate 보유)</summary>
    private MonthData? GetMonth(YearMonth m)
    {
        if (_months.TryGetValue(m, out var data)) return data;
        if (_missingOnDisk.Contains(m)) return null;
        data = _store.Read<MonthData>(MonthFile(m));
        if (data is null) { _missingOnDisk.Add(m); return null; }
        _months[m] = data;
        return data;
    }

    private MonthData GetOrCreateMonth(YearMonth m)
    {
        if (GetMonth(m) is { } d) return d;
        _missingOnDisk.Remove(m);
        return _months[m] = new MonthData();
    }

    private void SaveMonth(YearMonth m)
    {
        try
        {
            MonthData? data;
            lock (_gate) data = _months.GetValueOrDefault(m);
            if (data is not null) _store.Write(MonthFile(m), data);
        }
        catch (Exception ex) { CoreLog.Error($"캐시 저장 실패: {m}", ex); }
    }

    private void LoadMeta()
    {
        if (_store.Read<MetaData>(MetaFile) is { } meta)
        {
            _calendars = meta.Calendars.Select(c => new GoogleCalendarEntry(c.Info, c.SelectedInGoogle)).ToList();
            _taskLists = meta.TaskLists;
        }
        if (_store.Read<TasksData>(TasksFile) is { } tasks) _tasks = tasks.Tasks;
        CoreLog.Info($"캐시 읽음: 캘린더 {_calendars.Count}개, 할 일 {_tasks.Count}건");
    }

    private void SaveMeta()
    {
        try
        {
            MetaData meta;
            lock (_gate)
                meta = new MetaData
                {
                    Calendars = _calendars.Select(c => new CalendarCache(c.Info, c.SelectedInGoogle)).ToList(),
                    TaskLists = _taskLists.ToList(),
                };
            _store.Write(MetaFile, meta);
        }
        catch (Exception ex) { CoreLog.Error("캐시 저장 실패: meta", ex); }
    }

    private void SaveTasks()
    {
        try
        {
            TasksData data;
            lock (_gate) data = new TasksData { Tasks = _tasks.ToList() };
            _store.Write(TasksFile, data);
        }
        catch (Exception ex) { CoreLog.Error("캐시 저장 실패: tasks", ex); }
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
