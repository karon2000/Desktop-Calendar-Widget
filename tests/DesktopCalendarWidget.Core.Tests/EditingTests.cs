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

public class RepeatRuleTests
{
    private static readonly DateTime Tue = new(2026, 12, 8, 10, 0, 0);   // 화요일

    [Fact]
    public void 단순_규칙_읽고_다시_쓰기()
    {
        var weekly = RepeatRule.Parse(new[] { "RRULE:FREQ=WEEKLY;BYDAY=TU" }, Tue);
        Assert.Equal(RepeatFrequency.Weekly, weekly.Frequency);
        Assert.Equal("RRULE:FREQ=WEEKLY;BYDAY=TU", weekly.ToRRule(Tue, false));
        Assert.Equal("매주 화요일", weekly.Describe(Tue));

        var monthly = RepeatRule.Parse(new[] { "EXDATE;VALUE=DATE:20270120", "RRULE:FREQ=MONTHLY;UNTIL=20271220" }, new DateTime(2026, 12, 20));
        Assert.Equal((RepeatFrequency.Monthly, new DateOnly(2027, 12, 20)), (monthly.Frequency, monthly.Until));
        Assert.Equal("RRULE:FREQ=MONTHLY;UNTIL=20271220", monthly.ToRRule(new DateTime(2026, 12, 20), allDay: true));

        var count = RepeatRule.Parse(new[] { "RRULE:FREQ=DAILY;INTERVAL=2;COUNT=10" }, Tue);
        Assert.Equal((2, 10), (count.Interval, count.Count!.Value));
        Assert.Equal("2일마다, 10회", count.Describe(Tue));
        Assert.Equal(RepeatFrequency.None, RepeatRule.Parse(null, Tue).Frequency);
    }

    [Fact]
    public void 복잡한_규칙은_원문_유지()
    {
        var r = RepeatRule.Parse(new[] { "RRULE:FREQ=WEEKLY;BYDAY=MO,WE" }, Tue);
        Assert.Equal(RepeatFrequency.Custom, r.Frequency);
        Assert.Equal("RRULE:FREQ=WEEKLY;BYDAY=MO,WE", r.ToRRule(Tue, false));
        Assert.Equal(RepeatFrequency.Custom, RepeatRule.Parse(new[] { "RRULE:FREQ=MONTHLY;BYDAY=2TU" }, Tue).Frequency);
    }

    [Fact]
    public void 시간_일정의_종료일은_그날_끝_UTC()
    {
        string s = RepeatRule.FormatUntil(new DateOnly(2027, 3, 31), allDay: false);
        var expected = new DateTime(2027, 3, 31, 23, 59, 59, DateTimeKind.Local).ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'");
        Assert.Equal(expected, s);
        Assert.Equal(new DateOnly(2027, 3, 31), RepeatRule.ParseUntil(s));
    }

    [Fact]
    public void 이후_모두_원본_끝내기()
    {
        var allDay = RepeatRule.EndBefore(new[] { "RRULE:FREQ=MONTHLY;COUNT=12", "EXDATE;VALUE=DATE:20270120" }, new DateTime(2027, 3, 20), allDay: true);
        Assert.Equal("RRULE:FREQ=MONTHLY;UNTIL=20270319", allDay[0]);
        Assert.Equal("EXDATE;VALUE=DATE:20270120", allDay[1]);

        var occ = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Local);
        var timed = RepeatRule.EndBefore(new[] { "RRULE:FREQ=WEEKLY;BYDAY=TU;UNTIL=20271231T000000Z" }, occ, allDay: false);
        Assert.Equal("RRULE:FREQ=WEEKLY;BYDAY=TU;UNTIL=" + occ.AddSeconds(-1).ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'"), timed[0]);
    }

    [Fact]
    public void 반복_줄_합치기()
    {
        Assert.Empty(RepeatRule.Merge(new[] { "RRULE:FREQ=DAILY", "EXDATE:x" }, null));
        Assert.Equal(new[] { "RRULE:FREQ=WEEKLY;BYDAY=TU", "EXDATE:x" }, RepeatRule.Merge(new[] { "RRULE:FREQ=DAILY", "EXDATE:x" }, "RRULE:FREQ=WEEKLY;BYDAY=TU"));
    }

    [Fact]
    public void 입력_검사()
    {
        var d = new EventDraft { Title = " ", CalendarId = "c", Start = Tue, End = Tue };
        Assert.Equal("제목을 입력하세요.", d.Validate());
        Assert.NotNull((d with { Title = "a", End = Tue.AddHours(-1) }).Validate());
        Assert.NotNull((d with { Title = "a", IsAllDay = true, Start = Tue.Date, End = Tue.Date }).Validate());
        Assert.NotNull((d with { Title = "a", Reminders = new EventReminders(false, new[] { 1, 2, 3, 4, 5, 6 }) }).Validate());
        Assert.Null((d with { Title = "a" }).Validate());
    }
}

public class EventJsonTests
{
    [Fact]
    public void 종일_본문은_dateTime을_지움()
    {
        var d = new EventDraft { Title = "월세", CalendarId = "c", IsAllDay = true, Start = new(2026, 12, 20), End = new(2026, 12, 21) };
        using var doc = JsonDocument.Parse(EventJson.Build(d, null, new[] { "RRULE:FREQ=MONTHLY" }));
        var start = doc.RootElement.GetProperty("start");
        Assert.Equal("2026-12-20", start.GetProperty("date").GetString());
        Assert.Equal(JsonValueKind.Null, start.GetProperty("dateTime").ValueKind);
        Assert.Equal("RRULE:FREQ=MONTHLY", doc.RootElement.GetProperty("recurrence")[0].GetString());
        Assert.True(doc.RootElement.GetProperty("reminders").GetProperty("useDefault").GetBoolean());
    }

    [Fact]
    public void 시간_본문과_알림()
    {
        var start = new DateTime(2026, 12, 24, 14, 0, 0);
        var d = new EventDraft
        {
            Title = "병원", CalendarId = "c", Start = start, End = start.AddHours(1),
            Reminders = new EventReminders(false, new[] { 10, 60, 10 }),
        };
        using var doc = JsonDocument.Parse(EventJson.Build(d, "Asia/Seoul", null));
        var s = doc.RootElement.GetProperty("start");
        Assert.Equal(JsonValueKind.Null, s.GetProperty("date").ValueKind);
        Assert.Equal(start, DateTimeOffset.Parse(s.GetProperty("dateTime").GetString()!).LocalDateTime);
        Assert.Equal("Asia/Seoul", s.GetProperty("timeZone").GetString());
        var overrides = doc.RootElement.GetProperty("reminders").GetProperty("overrides");
        Assert.Equal(2, overrides.GetArrayLength());   // 중복 제거
        Assert.False(doc.RootElement.TryGetProperty("recurrence", out _));
    }

    [Fact]
    public void 전체_일정_읽기()
    {
        using var doc = JsonDocument.Parse("""
        {"id":"base_20261215T010000Z","summary":"피드메이커","start":{"dateTime":"2026-12-15T10:00:00+09:00","timeZone":"Asia/Seoul"},
         "end":{"dateTime":"2026-12-15T11:00:00+09:00"},"recurringEventId":"base",
         "originalStartTime":{"dateTime":"2026-12-15T10:00:00+09:00"},
         "reminders":{"useDefault":false,"overrides":[{"method":"popup","minutes":30}]}}
        """);
        var f = EventJson.Parse(doc.RootElement, "c");
        Assert.Equal("base", f.RecurringEventId);
        Assert.Equal(new DateTimeOffset(2026, 12, 15, 1, 0, 0, TimeSpan.Zero).LocalDateTime, f.OriginalStart);
        Assert.Equal(new[] { 30 }, f.Draft.Reminders.Minutes);
        Assert.False(f.Draft.Reminders.UseDefault);
        Assert.Equal("Asia/Seoul", f.TimeZone);
    }
}

public class CalendarEditorTests
{
    private static readonly DateTime Occ = new(2026, 12, 15, 10, 0, 0);   // 셋째 회차 (원본 시작 12/1)

    private static (CalendarEditor editor, FakeGoogleApi api, SyncEngine engine, TempDir dir) Make()
    {
        var dir = new TempDir();
        var api = new FakeGoogleApi();
        api.Calendars.Add(new(new CalendarInfo("c", "나", "#111111", IsPrimary: true), true));
        var engine = new SyncEngine(api, null, new ProtectedFileStore(dir.Path, new FakeProtector()), new AccountSettings());
        var masterDraft = new EventDraft { Title = "회의", CalendarId = "c", Start = new(2026, 12, 1, 10, 0, 0), End = new(2026, 12, 1, 11, 0, 0) };
        api.Full["base"] = new FullEvent { Id = "base", Draft = masterDraft, Recurrence = new[] { "RRULE:FREQ=WEEKLY;BYDAY=TU" } };
        api.Full["base_3"] = new FullEvent
        {
            Id = "base_3", RecurringEventId = "base", OriginalStart = Occ,
            Draft = masterDraft with { Start = Occ, End = Occ.AddHours(1) },
        };
        return (new CalendarEditor(api, engine, "Asia/Seoul"), api, engine, dir);
    }

    private static CalendarEvent Shown => new() { Id = "base_3", CalendarId = "c", Title = "회의", Start = Occ, End = Occ.AddHours(1), RecurringEventId = "base" };

    [Fact]
    public async Task 이후_모두는_원본을_끝내고_새로_만든다()
    {
        var (editor, api, _, dir) = Make();
        using var _d = dir;
        var ctx = await editor.LoadEventAsync(Shown);
        Assert.True(ctx.IsRecurring);
        Assert.Equal(RepeatFrequency.Weekly, ctx.Draft.Repeat.Frequency);

        await editor.SaveEventAsync(ctx, ctx.Draft with { Title = "주간 회의", Start = Occ.AddHours(1), End = Occ.AddHours(2) }, EditScope.Following);
        var edits = api.Calls.Where(c => !c.StartsWith("get")).ToList();
        Assert.StartsWith("patch base ", edits[0]);
        Assert.Contains("UNTIL=", edits[0]);
        Assert.StartsWith("insert c ", edits[1]);
        Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=TU", edits[1]);
        using var body = JsonDocument.Parse(edits[1]["insert c ".Length..]);
        Assert.Equal("주간 회의", body.RootElement.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task 이후_모두_두번째_단계가_실패하면_되돌림()
    {
        var (editor, api, _, dir) = Make();
        using var _d = dir;
        var ctx = await editor.LoadEventAsync(Shown);
        api.FailInsert = true;
        await Assert.ThrowsAsync<GoogleApiException>(() => editor.SaveEventAsync(ctx, ctx.Draft, EditScope.Following));
        var patches = api.Calls.Where(c => c.StartsWith("patch base ")).ToList();
        Assert.Equal(2, patches.Count);
        Assert.Contains("UNTIL=", patches[0]);
        Assert.DoesNotContain("UNTIL=", patches[1]);   // 원래 반복으로
    }

    [Fact]
    public async Task 모든_회차는_원본을_같은_만큼_옮김()
    {
        var (editor, api, _, dir) = Make();
        using var _d = dir;
        var ctx = await editor.LoadEventAsync(Shown);
        // 회차를 같은 날 14시로 → 원본도 12/1 14시
        await editor.SaveEventAsync(ctx, ctx.Draft with { Start = Occ.Date.AddHours(14), End = Occ.Date.AddHours(15) }, EditScope.All);
        var patch = api.Calls.Single(c => c.StartsWith("patch base "));
        using var doc = JsonDocument.Parse(patch["patch base ".Length..]);
        Assert.Equal(new DateTime(2026, 12, 1, 14, 0, 0), DateTimeOffset.Parse(doc.RootElement.GetProperty("start").GetProperty("dateTime").GetString()!).LocalDateTime);
    }

    [Fact]
    public async Task 이_회차만_수정과_삭제_범위()
    {
        var (editor, api, _, dir) = Make();
        using var _d = dir;
        var ctx = await editor.LoadEventAsync(Shown);
        await editor.SaveEventAsync(ctx, ctx.Draft with { Title = "x" }, EditScope.This);
        var patch = api.Calls.Single(c => c.StartsWith("patch "));
        Assert.StartsWith("patch base_3 ", patch);
        Assert.DoesNotContain("recurrence", patch);

        api.Calls.Clear();
        await editor.DeleteEventAsync(ctx, EditScope.This);
        await editor.DeleteEventAsync(ctx, EditScope.All);
        await editor.DeleteEventAsync(ctx, EditScope.Following);
        Assert.Equal("delete base_3", api.Calls[0]);
        Assert.Equal("delete base", api.Calls[1]);
        Assert.StartsWith("patch base ", api.Calls[2]);
        Assert.Contains("UNTIL=", api.Calls[2]);
    }

    [Fact]
    public async Task 첫_회차의_이후_모두는_전체와_같음()
    {
        var (editor, api, _, dir) = Make();
        using var _d = dir;
        var first = Shown with { Id = "base_1", Start = new(2026, 12, 1, 10, 0, 0), End = new(2026, 12, 1, 11, 0, 0) };
        api.Full["base_1"] = api.Full["base_3"] with { Id = "base_1", OriginalStart = first.Start, Draft = api.Full["base"].Draft };
        var ctx = await editor.LoadEventAsync(first);
        Assert.True(ctx.IsFirstOccurrence);
        await editor.DeleteEventAsync(ctx, EditScope.Following);
        Assert.Contains("delete base", api.Calls);
    }

    [Fact]
    public async Task 새_일정과_캘린더_옮기기()
    {
        var (editor, api, _, dir) = Make();
        using var _d = dir;
        var d = new EventDraft { Title = "새 일정", CalendarId = "c", IsAllDay = true, Start = new(2026, 12, 20), End = new(2026, 12, 21),
            Repeat = new RepeatRule(RepeatFrequency.Monthly) };
        await editor.SaveEventAsync(null, d, EditScope.All);
        Assert.Contains("RRULE:FREQ=MONTHLY", Assert.Single(api.Calls, c => c.StartsWith("insert c ")));

        api.Full["single"] = new FullEvent { Id = "single", Draft = d with { Repeat = RepeatRule.None } };
        var ctx = await editor.LoadEventAsync(new CalendarEvent { Id = "single", CalendarId = "c", Title = "a", Start = d.Start, End = d.End, IsAllDay = true });
        await editor.SaveEventAsync(ctx, ctx.Draft with { CalendarId = "work" }, EditScope.All);
        Assert.Contains("move single work", api.Calls);
    }

    [Fact]
    public async Task 오프라인이면_편집_차단()
    {
        var (editor, api, engine, dir) = Make();
        using var _d = dir;
        engine.SetNetworkAvailable(false);
        await Assert.ThrowsAsync<OfflineException>(() => editor.LoadEventAsync(Shown));
        await Assert.ThrowsAsync<OfflineException>(() => editor.SaveTaskAsync(null, new TaskDraft { Title = "a", ListId = "L" }));
        Assert.Empty(api.Calls);
    }

    [Fact]
    public async Task 편집중_연결이_끊기면_오프라인_표시()
    {
        var (editor, api, engine, dir) = Make();
        using var _d = dir;
        var ctx = await editor.LoadEventAsync(Shown);
        api.Offline = true;
        await Assert.ThrowsAsync<OfflineException>(() => editor.SaveEventAsync(ctx, ctx.Draft, EditScope.This));
        Assert.True(engine.Status.IsOffline);
    }

    [Fact]
    public async Task 할일_등록_수정_목록이동_삭제()
    {
        var (editor, api, engine, dir) = Make();
        using var _d = dir;
        var from = new DateOnly(2026, 11, 29);
        var to = new DateOnly(2027, 1, 9);
        api.Lists.Add(new TaskListInfo("L1", "내 할 일"));
        api.Lists.Add(new TaskListInfo("L2", "업무"));
        await engine.SyncAsync(Array.Empty<YearMonth>(), full: true);
        var created = await editor.SaveTaskAsync(null, new TaskDraft { Title = "장보기", ListId = "L1", Due = new DateOnly(2026, 12, 20) });
        Assert.Contains(engine.GetSnapshot(from, to).Tasks, t => t.Id == "nt");

        var moved = await editor.SaveTaskAsync(created, TaskDraft.From(created) with { ListId = "L2" });
        var tasks = engine.GetSnapshot(from, to).Tasks;
        Assert.DoesNotContain(tasks, t => t.Id == "nt");
        Assert.Contains(tasks, t => t.Id == "moved" && t.ListId == "L2");

        await editor.DeleteTaskAsync(moved);
        Assert.Empty(engine.GetSnapshot(from, to).Tasks);
    }
}

public class EditApiTests
{
    private sealed class Handler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, HttpResponseMessage> Respond { get; set; } = _ => new HttpResponseMessage(HttpStatusCode.NoContent);
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(Respond(r));
    }

    private static (GoogleApiClient, Handler, TempDir) Make()
    {
        var dir = new TempDir();
        var store = new ProtectedFileStore(dir.Path, new FakeProtector());
        store.Write(GoogleAccount.ClientFile, new OAuthClient("id.apps.googleusercontent.com", "sec"));
        store.Write(GoogleAccount.TokenFile, new OAuthToken { RefreshToken = "R", AccessToken = "A", AccessTokenExpiresAt = DateTimeOffset.UtcNow.AddHours(1) });
        var h = new Handler();
        var http = new HttpClient(h);
        return (new GoogleApiClient(http, new GoogleAccount(store, http)), h, dir);
    }

    [Fact]
    public async Task 삭제는_빈_응답과_이미_삭제된_것도_성공()
    {
        var (api, h, dir) = Make();
        using var _d = dir;
        await api.DeleteEventAsync("c", "e", default);
        h.Respond = _ => new HttpResponseMessage(HttpStatusCode.Gone) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        await api.DeleteEventAsync("c", "e", default);
        await api.DeleteTaskAsync(new TaskItem { Id = "t", ListId = "L", Title = "x" }, default);
    }

    [Fact]
    public void 할일_본문_마감일()
    {
        using var doc = JsonDocument.Parse(GoogleApiClient.TaskJson(new TaskDraft { Title = " 월세 ", ListId = "L", Due = new DateOnly(2026, 12, 20) }));
        Assert.Equal("월세", doc.RootElement.GetProperty("title").GetString());
        Assert.Equal("2026-12-20T00:00:00.000Z", doc.RootElement.GetProperty("due").GetString());
        using var none = JsonDocument.Parse(GoogleApiClient.TaskJson(new TaskDraft { Title = "a", ListId = "L" }));
        Assert.Equal(JsonValueKind.Null, none.RootElement.GetProperty("due").ValueKind);
    }
}
