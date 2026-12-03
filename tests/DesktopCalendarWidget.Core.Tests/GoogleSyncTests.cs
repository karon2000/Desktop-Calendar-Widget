using System.Net;
using System.Text;
using System.Text.Json;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Editing;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Core.Storage;
using DesktopCalendarWidget.Core.Sync;
using Xunit;

namespace DesktopCalendarWidget.Core.Tests;

/// <summary>테스트용 "암호화": 바이트 뒤집기 (평문이 그대로 남지 않는지도 확인)</summary>
internal sealed class FakeProtector : IDataProtector
{
    public byte[] Protect(byte[] plain) => plain.Select(b => (byte)~b).ToArray();
    public byte[] Unprotect(byte[] cipher) => cipher.Select(b => (byte)~b).ToArray();
}

internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dcw-test-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
}

public class OAuthTests
{
    [Fact]
    public void Pkce_RFC7636_예시값()
    {
        Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM",
            Pkce.Challenge("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        string v = Pkce.CreateVerifier();
        Assert.InRange(v.Length, 43, 128);
        Assert.DoesNotContain('=', v);
    }

    [Fact]
    public void 클라이언트파일_데스크톱앱만_허용()
    {
        var c = OAuthClient.Parse("""{"installed":{"client_id":"123-abc.apps.googleusercontent.com","client_secret":"GOCSPX-x","redirect_uris":["http://localhost"]}}""");
        Assert.Equal("123-abc.apps.googleusercontent.com", c.ClientId);
        Assert.Equal("GOCSPX-x", c.ClientSecret);

        var web = Assert.Throws<FormatException>(() => OAuthClient.Parse("""{"web":{"client_id":"a.apps.googleusercontent.com","client_secret":"s"}}"""));
        Assert.Contains("데스크톱 앱", web.Message);
        Assert.Throws<FormatException>(() => OAuthClient.Parse("not json"));
        Assert.Throws<FormatException>(() => OAuthClient.Parse("""{"installed":{"client_id":"x","client_secret":"s"}}"""));
    }

    [Fact]
    public void 빠진_권한_확인()
    {
        Assert.Empty(GoogleScopes.Missing(string.Join(' ', GoogleScopes.All)));
        var missing = GoogleScopes.Missing(GoogleScopes.CalendarEvents);
        Assert.Equal(2, missing.Count);
        Assert.Contains(GoogleScopes.Tasks, missing);
    }

    [Fact]
    public async Task 루프백_수신기가_코드를_받는다()
    {
        using var receiver = new LoopbackReceiver();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var wait = receiver.WaitAsync(cts.Token);

        using var http = new HttpClient();
        var favicon = await http.GetAsync(receiver.RedirectUri + "favicon.ico");
        Assert.Equal(HttpStatusCode.NotFound, favicon.StatusCode);
        Assert.False(wait.IsCompleted);

        var res = await http.GetAsync(receiver.RedirectUri + "?state=abc&code=4%2F0Ab-x&scope=a+b");
        string html = await res.Content.ReadAsStringAsync();
        Assert.Contains("로그인되었습니다", html);

        var q = await wait;
        Assert.Equal("4/0Ab-x", q["code"]);
        Assert.Equal("abc", q["state"]);
        Assert.Equal("a b", q["scope"]);
    }

    [Fact]
    public async Task 루프백_취소()
    {
        using var receiver = new LoopbackReceiver();
        using var cts = new CancellationTokenSource(200);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => receiver.WaitAsync(cts.Token));
    }

    [Fact]
    public void 토큰_파일은_암호화되어_평문이_남지_않는다()
    {
        using var dir = new TempDir();
        var store = new ProtectedFileStore(dir.Path, new FakeProtector());
        store.Write(GoogleAccount.TokenFile, new OAuthToken { RefreshToken = "1//secret-refresh", Scope = "s" });
        string raw = Encoding.UTF8.GetString(File.ReadAllBytes(store.PathOf(GoogleAccount.TokenFile)));
        Assert.DoesNotContain("secret-refresh", raw);
        Assert.Equal("1//secret-refresh", store.Read<OAuthToken>(GoogleAccount.TokenFile)!.RefreshToken);
    }
}

public class GoogleMapperTests
{
    private static JsonElement J(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void 종일_일정()
    {
        var e = GoogleMapper.ToEvent(J("""{"id":"a","summary":"출장","start":{"date":"2026-12-09"},"end":{"date":"2026-12-12"},"colorId":"11"}"""), "cal")!;
        Assert.True(e.IsAllDay);
        Assert.Equal(new DateTime(2026, 12, 9), e.Start);
        Assert.Equal(new DateTime(2026, 12, 12), e.End);
        Assert.Equal("#D50000", e.ColorHex);
        Assert.True(e.OccursOn(new DateOnly(2026, 12, 11)));
        Assert.False(e.OccursOn(new DateOnly(2026, 12, 12)));
    }

    [Fact]
    public void 시간_일정은_현지시각으로()
    {
        var e = GoogleMapper.ToEvent(J("""{"id":"b","summary":"회의","start":{"dateTime":"2026-12-03T01:00:00Z"},"end":{"dateTime":"2026-12-03T02:30:00Z"},"recurringEventId":"r1"}"""), "cal")!;
        Assert.False(e.IsAllDay);
        Assert.Equal(new DateTimeOffset(2026, 12, 3, 1, 0, 0, TimeSpan.Zero).LocalDateTime, e.Start);
        Assert.Equal(TimeSpan.FromMinutes(90), e.End - e.Start);
        Assert.Equal("r1", e.RecurringEventId);
        Assert.Null(e.ColorHex);
    }

    [Fact]
    public void 취소된_일정과_근무위치는_제외_제목없음_처리()
    {
        Assert.Null(GoogleMapper.ToEvent(J("""{"id":"c","status":"cancelled"}"""), "cal"));
        Assert.Null(GoogleMapper.ToEvent(J("""{"id":"d","eventType":"workingLocation","start":{"date":"2026-12-03"},"end":{"date":"2026-12-04"}}"""), "cal"));
        var e = GoogleMapper.ToEvent(J("""{"id":"e","start":{"date":"2026-12-03"},"end":{"date":"2026-12-04"}}"""), "cal")!;
        Assert.Equal("(제목 없음)", e.Title);
    }

    [Fact]
    public void 공휴일_분류()
    {
        var pub = GoogleMapper.ToEvent(J("""{"id":"h1","summary":"기독탄신일","description":"공휴일","start":{"date":"2026-12-25"},"end":{"date":"2026-12-26"}}"""), "hol")!;
        var obs = GoogleMapper.ToEvent(J("""{"id":"h2","summary":"어버이날","description":"기념일\n기념일을 숨기려면 Google Calendar 설정 > 대한민국의 휴일로 이동하세요.","start":{"date":"2026-05-08"},"end":{"date":"2026-05-09"}}"""), "hol")!;
        Assert.Equal(HolidayKind.Public, Assert.Single(GoogleMapper.ToHolidays(pub)).Kind);
        Assert.Equal(HolidayKind.Observance, Assert.Single(GoogleMapper.ToHolidays(obs)).Kind);
        // 여러 날짜 공휴일 → 날마다
        var multi = GoogleMapper.ToEvent(J("""{"id":"h3","summary":"추석 연휴","description":"공휴일","start":{"date":"2026-09-24"},"end":{"date":"2026-09-27"}}"""), "hol")!;
        Assert.Equal(3, GoogleMapper.ToHolidays(multi).Count());
    }

    [Fact]
    public void 할일_마감일은_날짜부분만()
    {
        var t = GoogleMapper.ToTask(J("""{"id":"t","title":"장보기","status":"needsAction","due":"2026-12-03T00:00:00.000Z","position":"0001"}"""), "L")!;
        Assert.Equal(new DateOnly(2026, 12, 3), t.Due);
        Assert.False(t.IsCompleted);
        var done = GoogleMapper.ToTask(J("""{"id":"u","title":"우편","status":"completed","completed":"2026-12-02T05:00:00.000Z"}"""), "L")!;
        Assert.True(done.IsCompleted);
        Assert.NotNull(done.CompletedAt);
        Assert.Null(done.Due);
        Assert.Null(GoogleMapper.ToTask(J("""{"id":"v","title":"","status":"needsAction"}"""), "L"));
        Assert.Null(GoogleMapper.ToTask(J("""{"id":"w","title":"x","deleted":true}"""), "L"));
    }

    [Fact]
    public void 캘린더_목록()
    {
        var c = GoogleMapper.ToCalendar(J("""{"id":"me@example.com","summary":"me@example.com","summaryOverride":"내 캘린더","backgroundColor":"#9fe1e7","accessRole":"owner","primary":true,"selected":true}"""))!;
        Assert.Equal("내 캘린더", c.Info.Name);
        Assert.Equal("#9FE1E7", c.Info.ColorHex);
        Assert.True(c.Info.IsPrimary && c.Info.CanWrite && c.SelectedInGoogle);
        var ro = GoogleMapper.ToCalendar(J("""{"id":"x","summary":"공유","accessRole":"reader"}"""))!;
        Assert.False(ro.Info.CanWrite);
        Assert.False(ro.SelectedInGoogle);
    }
}

public class SyncWindowPlannerTests
{
    [Fact]
    public void 주기_동기화_범위_합치기()
    {
        var m = SyncWindowPlanner.Periodic(new YearMonth(2026, 12), new YearMonth(2026, 12));
        Assert.Equal(new[] { new YearMonth(2026, 11), new YearMonth(2026, 12), new YearMonth(2027, 1) }, m);

        var far = SyncWindowPlanner.Periodic(new YearMonth(2028, 7), new YearMonth(2026, 12));
        Assert.Equal(6, far.Count);
        var ranges = SyncWindowPlanner.Ranges(far);
        Assert.Equal(2, ranges.Count);
        Assert.Equal((new YearMonth(2026, 11), new YearMonth(2027, 1)), ranges[0]);
        Assert.Equal((new YearMonth(2028, 6), new YearMonth(2028, 8)), ranges[1]);
    }

    [Fact]
    public void 기간_불러오기는_36개월까지_12개월씩_나눔()
    {
        var months = SyncWindowPlanner.Range(new YearMonth(2026, 12), new YearMonth(2029, 11));
        Assert.Equal(36, months.Count);
        Assert.Equal(3, SyncWindowPlanner.Ranges(months).Count);
        Assert.Throws<ArgumentException>(() => SyncWindowPlanner.Range(new YearMonth(2026, 12), new YearMonth(2029, 12)));
        // 거꾸로 넣어도 됨
        Assert.Equal(2, SyncWindowPlanner.Range(new YearMonth(2027, 1), new YearMonth(2026, 12)).Count);
    }
}

/// <summary>SyncEngine 테스트용 가짜 구글</summary>
internal sealed class FakeGoogleApi : IGoogleApi
{
    public List<GoogleCalendarEntry> Calendars { get; } = new();
    public Dictionary<string, List<CalendarEvent>> Events { get; } = new();
    public List<TaskListInfo> Lists { get; } = new();
    public List<TaskItem> Tasks { get; } = new();
    public HashSet<string> FailingCalendars { get; } = new();
    public bool Offline { get; set; }
    public List<(string Cal, DateTimeOffset From, DateTimeOffset To)> EventCalls { get; } = new();

    public Task<IReadOnlyList<GoogleCalendarEntry>> GetCalendarsAsync(CancellationToken ct)
    {
        if (Offline) throw new OfflineException("x");
        return Task.FromResult<IReadOnlyList<GoogleCalendarEntry>>(Calendars.ToList());
    }

    public Task<IReadOnlyList<CalendarEvent>> GetEventsAsync(string calendarId, DateTimeOffset from, DateTimeOffset to, CancellationToken ct)
    {
        if (Offline) throw new OfflineException("x");
        EventCalls.Add((calendarId, from, to));
        if (FailingCalendars.Contains(calendarId)) throw new GoogleApiException(500, "backendError");
        var list = Events.GetValueOrDefault(calendarId) ?? new();
        return Task.FromResult<IReadOnlyList<CalendarEvent>>(list
            .Where(e => SyncWindowPlanner.Overlaps(e, from.LocalDateTime, to.LocalDateTime)).ToList());
    }

    public Task<IReadOnlyList<TaskListInfo>> GetTaskListsAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TaskListInfo>>(Lists.ToList());

    public Task<IReadOnlyList<TaskItem>> GetTasksAsync(string listId, DateTimeOffset completedMin, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<TaskItem>>(Tasks.Where(t => t.ListId == listId).ToList());

    public Task<TaskItem> SetTaskCompletedAsync(TaskItem task, bool completed, CancellationToken ct)
    {
        if (Offline) throw new OfflineException("x");
        return Task.FromResult(task with { IsCompleted = completed, CompletedAt = completed ? DateTime.Now : null });
    }

    // ---- 편집: 호출 기록
    public List<string> Calls { get; } = new();
    public Dictionary<string, FullEvent> Full { get; } = new();
    public bool FailInsert { get; set; }

    public Task<FullEvent> GetEventAsync(string calendarId, string eventId, CancellationToken ct)
    {
        Calls.Add($"get {eventId}");
        return Task.FromResult(Full[eventId]);
    }

    public Task<string> InsertEventAsync(string calendarId, string json, CancellationToken ct)
    {
        Calls.Add($"insert {calendarId} {json}");
        if (FailInsert) throw new GoogleApiException(500, "backendError");
        return Task.FromResult("new1");
    }

    public Task PatchEventAsync(string calendarId, string eventId, string json, CancellationToken ct)
    {
        if (Offline) throw new OfflineException("x");
        Calls.Add($"patch {eventId} {json}");
        return Task.CompletedTask;
    }

    public Task MoveEventAsync(string calendarId, string eventId, string destinationCalendarId, CancellationToken ct)
    {
        Calls.Add($"move {eventId} {destinationCalendarId}");
        return Task.CompletedTask;
    }

    public Task DeleteEventAsync(string calendarId, string eventId, CancellationToken ct)
    {
        Calls.Add($"delete {eventId}");
        return Task.CompletedTask;
    }

    public Task<string?> GetCalendarTimeZoneAsync(string calendarId, CancellationToken ct) => Task.FromResult<string?>("Asia/Seoul");

    public Task<TaskItem> InsertTaskAsync(TaskDraft draft, CancellationToken ct)
    {
        Calls.Add($"task.insert {draft.ListId}");
        return Task.FromResult(new TaskItem { Id = "nt", ListId = draft.ListId, Title = draft.Title, Due = draft.Due, Notes = draft.Notes });
    }

    public Task<TaskItem> UpdateTaskAsync(TaskItem original, TaskDraft draft, CancellationToken ct)
    {
        Calls.Add($"task.update {original.Id} {draft.ListId}");
        string id = draft.ListId == original.ListId ? original.Id : "moved";
        return Task.FromResult(original with { Id = id, ListId = draft.ListId, Title = draft.Title, Due = draft.Due, Notes = draft.Notes });
    }

    public Task DeleteTaskAsync(TaskItem task, CancellationToken ct)
    {
        Calls.Add($"task.delete {task.Id}");
        return Task.CompletedTask;
    }
}

public class SyncEngineTests
{
    private const string Holiday = "ko.south_korea#holiday@group.v.calendar.google.com";

    private static CalendarEvent Ev(string cal, string id, DateTime start, DateTime end, bool allDay = false, string title = "t", string? desc = null) =>
        new() { Id = id, CalendarId = cal, Title = title, Start = start, End = end, IsAllDay = allDay, Description = desc };

    private static FakeGoogleApi MakeApi()
    {
        var api = new FakeGoogleApi();
        api.Calendars.Add(new(new CalendarInfo("me", "나", "#111111", IsPrimary: true), true));
        api.Calendars.Add(new(new CalendarInfo("work", "업무", "#222222"), true));
        api.Calendars.Add(new(new CalendarInfo("hidden", "숨김", "#333333"), false));
        api.Calendars.Add(new(new CalendarInfo(Holiday, "휴일", "#444444"), true));
        api.Events["me"] = new()
        {
            Ev("me", "m1", new(2026, 12, 3, 10, 0, 0), new(2026, 12, 3, 11, 0, 0)),
            // 달을 넘는 종일 일정 → 12월·1월 양쪽에 있지만 화면에는 한 번만
            Ev("me", "trip", new(2026, 12, 30), new(2027, 1, 3), allDay: true),
        };
        api.Events["work"] = new() { Ev("work", "w1", new(2026, 12, 4, 9, 0, 0), new(2026, 12, 4, 10, 0, 0)) };
        api.Events["hidden"] = new() { Ev("hidden", "h1", new(2026, 12, 5, 9, 0, 0), new(2026, 12, 5, 10, 0, 0)) };
        api.Events[Holiday] = new()
        {
            Ev(Holiday, "x1", new(2026, 12, 25), new(2026, 12, 26), true, "기독탄신일", "공휴일"),
            Ev(Holiday, "x2", new(2026, 12, 22), new(2026, 12, 23), true, "동지", "기념일\n..."),
        };
        api.Lists.Add(new TaskListInfo("L1", "내 할 일"));
        api.Lists.Add(new TaskListInfo("L2", "업무"));
        api.Tasks.Add(new TaskItem { Id = "t1", ListId = "L1", Title = "장보기", Due = new DateOnly(2026, 12, 3) });
        api.Tasks.Add(new TaskItem { Id = "t2", ListId = "L2", Title = "보고서" });
        return api;
    }

    private static readonly YearMonth Dec = new(2026, 12);
    private static readonly DateOnly From = new(2026, 11, 29), To = new(2027, 1, 9);

    [Fact]
    public async Task 전체_동기화_후_화면_데이터()
    {
        using var dir = new TempDir();
        var api = MakeApi();
        var engine = new SyncEngine(api, null, new ProtectedFileStore(dir.Path, new FakeProtector()), new AccountSettings());

        await engine.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);
        var s = engine.GetSnapshot(From, To);

        // 구글에서 체크 해제된 캘린더와 공휴일 캘린더는 일정으로 나오지 않음
        Assert.Equal(new[] { "m1", "trip", "w1" }, s.Events.Select(e => e.Id).OrderBy(x => x));
        Assert.Equal(2, s.Calendars.Count);
        Assert.Contains(s.Holidays, h => h.Name == "기독탄신일" && h.Kind == HolidayKind.Public);
        Assert.Contains(s.Holidays, h => h.Name == "동지" && h.Kind == HolidayKind.Observance);
        Assert.Equal(2, s.Tasks.Count);
        Assert.False(engine.Status.LastSyncFailed);
        Assert.False(engine.Status.IsOffline);

        // 연속된 3개월은 캘린더마다 한 번에 요청 (me, work, 공휴일)
        Assert.Equal(3, api.EventCalls.Count);
    }

    [Fact]
    public async Task 캐시에서_다시_읽기_그리고_암호화()
    {
        using var dir = new TempDir();
        var store = new ProtectedFileStore(dir.Path, new FakeProtector());
        var engine = new SyncEngine(MakeApi(), null, store, new AccountSettings());
        await engine.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);

        // 새로 시작 (네트워크 없음) → 캐시만으로 표시
        var offlineApi = new FakeGoogleApi { Offline = true };
        var again = new SyncEngine(offlineApi, null, store, new AccountSettings());
        var s = again.GetSnapshot(From, To);
        Assert.Equal(3, s.Events.Count);
        Assert.Equal(2, s.Tasks.Count);

        await again.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);
        Assert.True(again.Status.IsOffline);
        Assert.Equal(3, again.GetSnapshot(From, To).Events.Count);   // 실패해도 캐시 유지

        foreach (var f in Directory.GetFiles(Path.Combine(dir.Path, "cache"), "*.dat", SearchOption.AllDirectories))
        {
            string raw = Encoding.UTF8.GetString(File.ReadAllBytes(f));
            Assert.DoesNotContain("장보기", raw);
            Assert.DoesNotContain("기독탄신일", raw);
        }
    }

    [Fact]
    public async Task 캘린더_하나가_실패해도_그_캘린더_캐시는_유지()
    {
        using var dir = new TempDir();
        var api = MakeApi();
        var engine = new SyncEngine(api, null, new ProtectedFileStore(dir.Path, new FakeProtector()), new AccountSettings());
        await engine.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);

        api.FailingCalendars.Add("work");
        api.Events["me"].RemoveAll(e => e.Id == "m1");   // 구글에서 지워짐
        await engine.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);

        var ids = engine.GetSnapshot(From, To).Events.Select(e => e.Id).ToList();
        Assert.DoesNotContain("m1", ids);   // 성공한 캘린더는 반영
        Assert.Contains("w1", ids);         // 실패한 캘린더는 이전 값
        Assert.True(engine.Status.LastSyncFailed);
    }

    [Fact]
    public async Task 최근에_받은_달은_달이동때_건너뜀()
    {
        using var dir = new TempDir();
        var api = MakeApi();
        var now = new DateTime(2026, 12, 3, 12, 0, 0);
        var engine = new SyncEngine(api, null, new ProtectedFileStore(dir.Path, new FakeProtector()), new AccountSettings(), () => now);
        await engine.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);
        int calls = api.EventCalls.Count;

        await engine.SyncAsync(SyncWindowPlanner.Around(Dec), full: false);
        Assert.Equal(calls, api.EventCalls.Count);

        await engine.SyncAsync(SyncWindowPlanner.Around(Dec.AddMonths(1)), full: false);   // 2월만 새로
        Assert.Equal(calls + 3, api.EventCalls.Count);
        Assert.Equal(new DateTimeOffset(new DateTime(2027, 2, 1)), api.EventCalls[^1].From);

        now = now.AddMinutes(3);
        await engine.SyncAsync(SyncWindowPlanner.Around(Dec), full: false);
        Assert.Equal(calls + 6, api.EventCalls.Count);
    }

    [Fact]
    public async Task 표시_캘린더_선택과_할일목록_선택()
    {
        using var dir = new TempDir();
        var settings = new AccountSettings();
        var engine = new SyncEngine(MakeApi(), null, new ProtectedFileStore(dir.Path, new FakeProtector()), settings);
        await engine.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);

        Assert.DoesNotContain(engine.AllCalendars, c => c.Info.Id == Holiday);
        engine.SetCalendarVisible("work", false);
        Assert.Equal(new[] { "me" }, settings.VisibleCalendarIds);
        Assert.DoesNotContain(engine.GetSnapshot(From, To).Events, e => e.CalendarId == "work");

        engine.SetTaskListVisible("L2", false);
        Assert.Equal(new[] { "t1" }, engine.GetSnapshot(From, To).Tasks.Select(t => t.Id));
    }

    [Fact]
    public async Task 다른_계정의_선택값은_무시()
    {
        using var dir = new TempDir();
        var settings = new AccountSettings { VisibleCalendarIds = new() { "old-account-cal" }, VisibleTaskListIds = new() { "old-list" } };
        var engine = new SyncEngine(MakeApi(), null, new ProtectedFileStore(dir.Path, new FakeProtector()), settings);
        await engine.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);
        var s = engine.GetSnapshot(From, To);
        Assert.Equal(3, s.Events.Count);
        Assert.Equal(2, s.Tasks.Count);
    }

    [Fact]
    public async Task 할일_완료_전환과_오프라인_차단()
    {
        using var dir = new TempDir();
        var api = MakeApi();
        var engine = new SyncEngine(api, null, new ProtectedFileStore(dir.Path, new FakeProtector()), new AccountSettings());
        await engine.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);

        var task = engine.GetSnapshot(From, To).Tasks.Single(t => t.Id == "t1");
        await engine.SetTaskCompletedAsync(task, true);
        Assert.True(engine.GetSnapshot(From, To).Tasks.Single(t => t.Id == "t1").IsCompleted);

        engine.SetNetworkAvailable(false);
        await Assert.ThrowsAsync<OfflineException>(() => engine.SetTaskCompletedAsync(task, false));
        Assert.True(engine.Status.IsOffline);
    }

    [Fact]
    public async Task 기간_불러오기_진행률과_로그아웃시_캐시삭제()
    {
        using var dir = new TempDir();
        var api = MakeApi();
        var engine = new SyncEngine(api, null, new ProtectedFileStore(dir.Path, new FakeProtector()), new AccountSettings());
        await engine.SyncAsync(Array.Empty<YearMonth>(), full: true);

        var reports = new List<(int, int)>();
        await engine.ImportRangeAsync(new YearMonth(2028, 1), new YearMonth(2028, 12), new SyncProgress(reports));
        Assert.Equal((3, 3), reports[^1]);   // 12개월 1구간 × (me, work, 공휴일)
        Assert.True(File.Exists(Path.Combine(dir.Path, "cache", "events", "2028-07.dat")));

        engine.ClearAll();
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "cache")));
        Assert.Empty(engine.GetSnapshot(From, To).Tasks);
    }

    private sealed class SyncProgress : IProgress<(int, int)>
    {
        private readonly List<(int, int)> _list;
        public SyncProgress(List<(int, int)> list) => _list = list;
        public void Report((int, int) value) => _list.Add(value);
    }
}

public class GoogleApiClientTests
{
    private sealed class ScriptedHandler : HttpMessageHandler
    {
        public Queue<Func<HttpRequestMessage, HttpResponseMessage>> Script { get; } = new();
        public List<string> Log { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Log.Add($"{request.Method} {request.RequestUri!.Host}{request.RequestUri.AbsolutePath} {request.Headers.Authorization?.Parameter}");
            return Task.FromResult(Script.Dequeue()(request));
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string body) =>
        new(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static (GoogleApiClient api, ScriptedHandler handler, List<TimeSpan> delays) Make(TempDir dir)
    {
        var store = new ProtectedFileStore(dir.Path, new FakeProtector());
        store.Write(GoogleAccount.ClientFile, new OAuthClient("id.apps.googleusercontent.com", "sec"));
        store.Write(GoogleAccount.TokenFile, new OAuthToken
        {
            RefreshToken = "R", AccessToken = "A1", AccessTokenExpiresAt = DateTimeOffset.UtcNow.AddHours(1), Scope = string.Join(' ', GoogleScopes.All),
        });
        var handler = new ScriptedHandler();
        var http = new HttpClient(handler);
        var delays = new List<TimeSpan>();
        var account = new GoogleAccount(store, http);
        return (new GoogleApiClient(http, account, (d, _) => { delays.Add(d); return Task.CompletedTask; }), handler, delays);
    }

    [Fact]
    public async Task 페이지_이어받기()
    {
        using var dir = new TempDir();
        var (api, h, _) = Make(dir);
        h.Script.Enqueue(_ => Json(HttpStatusCode.OK, """{"items":[{"id":"L1","title":"a"}],"nextPageToken":"p2"}"""));
        h.Script.Enqueue(r =>
        {
            Assert.Contains("pageToken=p2", r.RequestUri!.Query);
            return Json(HttpStatusCode.OK, """{"items":[{"id":"L2","title":"b"}]}""");
        });
        var lists = await api.GetTaskListsAsync(default);
        Assert.Equal(new[] { "L1", "L2" }, lists.Select(l => l.Id));
    }

    [Fact]
    public async Task 토큰_만료_401이면_갱신_후_재시도()
    {
        using var dir = new TempDir();
        var (api, h, _) = Make(dir);
        h.Script.Enqueue(_ => Json(HttpStatusCode.Unauthorized, """{"error":{"code":401,"status":"UNAUTHENTICATED"}}"""));
        h.Script.Enqueue(_ => Json(HttpStatusCode.OK, """{"access_token":"A2","expires_in":3599}"""));
        h.Script.Enqueue(_ => Json(HttpStatusCode.OK, """{"items":[]}"""));
        await api.GetTaskListsAsync(default);
        Assert.EndsWith(" A1", h.Log[0]);
        Assert.Contains("oauth2.googleapis.com/token", h.Log[1]);
        Assert.EndsWith(" A2", h.Log[2]);
    }

    [Fact]
    public async Task 갱신토큰_취소되면_로그인_필요()
    {
        using var dir = new TempDir();
        var (api, h, _) = Make(dir);
        h.Script.Enqueue(_ => Json(HttpStatusCode.Unauthorized, "{}"));
        h.Script.Enqueue(_ => Json(HttpStatusCode.BadRequest, """{"error":"invalid_grant"}"""));
        await Assert.ThrowsAsync<AuthRequiredException>(() => api.GetTaskListsAsync(default));
        Assert.False(File.Exists(Path.Combine(dir.Path, GoogleAccount.TokenFile)));
    }

    [Fact]
    public async Task 속도제한은_백오프_후_재시도_3회까지()
    {
        using var dir = new TempDir();
        var (api, h, delays) = Make(dir);
        h.Script.Enqueue(_ => Json(HttpStatusCode.TooManyRequests, "{}"));
        h.Script.Enqueue(_ => Json(HttpStatusCode.Forbidden, """{"error":{"errors":[{"reason":"rateLimitExceeded"}]}}"""));
        h.Script.Enqueue(_ => Json(HttpStatusCode.OK, """{"items":[]}"""));
        await api.GetTaskListsAsync(default);
        Assert.Equal(new[] { 1.0, 2.0 }, delays.Select(d => d.TotalSeconds));

        for (int i = 0; i < 4; i++) h.Script.Enqueue(_ => Json(HttpStatusCode.ServiceUnavailable, "{}"));
        var ex = await Assert.ThrowsAsync<GoogleApiException>(() => api.GetTaskListsAsync(default));
        Assert.Equal(503, ex.StatusCode);
    }

    [Fact]
    public async Task 권한없음_403은_재시도하지_않음()
    {
        using var dir = new TempDir();
        var (api, h, delays) = Make(dir);
        h.Script.Enqueue(_ => Json(HttpStatusCode.Forbidden, """{"error":{"errors":[{"reason":"insufficientPermissions"}]}}"""));
        var ex = await Assert.ThrowsAsync<GoogleApiException>(() => api.GetTaskListsAsync(default));
        Assert.Equal("insufficientPermissions", ex.Reason);
        Assert.Empty(delays);
    }

    [Fact]
    public async Task 할일_미완료로_되돌리기_요청_본문()
    {
        using var dir = new TempDir();
        var (api, h, _) = Make(dir);
        string? body = null;
        h.Script.Enqueue(r =>
        {
            Assert.Equal("PATCH", r.Method.Method);
            body = r.Content!.ReadAsStringAsync().Result;
            return Json(HttpStatusCode.OK, """{"id":"t","title":"x","status":"needsAction"}""");
        });
        var t = await api.SetTaskCompletedAsync(new TaskItem { Id = "t", ListId = "L", Title = "x", IsCompleted = true }, false, default);
        Assert.False(t.IsCompleted);
        Assert.Equal("""{"status":"needsAction","completed":null}""", body);
    }

    [Fact]
    public async Task 할일은_미완료와_최근완료를_따로_받아_합침()
    {
        using var dir = new TempDir();
        var (api, h, _) = Make(dir);
        var queries = new List<string>();
        h.Script.Enqueue(r =>
        {
            queries.Add(r.RequestUri!.Query);
            return Json(HttpStatusCode.OK, """{"items":[{"id":"rent","title":"월세","status":"needsAction","due":"2026-12-20T00:00:00.000Z"}]}""");
        });
        h.Script.Enqueue(r =>
        {
            queries.Add(r.RequestUri!.Query);
            return Json(HttpStatusCode.OK, """{"items":[{"id":"old","title":"월세","status":"completed","completed":"2026-11-20T01:00:00.000Z","due":"2026-11-20T00:00:00.000Z"}]}""");
        });
        var tasks = await api.GetTasksAsync("L", DateTimeOffset.Now.AddDays(-30), default);
        Assert.Equal(2, tasks.Count);
        Assert.Contains(tasks, t => t.Id == "rent" && !t.IsCompleted && t.Due == new DateOnly(2026, 12, 20));
        Assert.Contains("showCompleted=false", queries[0]);
        Assert.DoesNotContain("completedMin", queries[0]);
        Assert.Contains("completedMin", queries[1]);
    }

    [Fact]
    public async Task 연결_실패는_오프라인()
    {
        using var dir = new TempDir();
        var (api, h, _) = Make(dir);
        h.Script.Enqueue(_ => throw new HttpRequestException("no route"));
        await Assert.ThrowsAsync<OfflineException>(() => api.GetTaskListsAsync(default));
    }
}
