using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Editing;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Core.Storage;
using DesktopCalendarWidget.Core.Sync;
using Xunit;

namespace DesktopCalendarWidget.Core.Tests;

public class AccountHubTests
{
    private const string Holiday = LinkedAccountSettings.DefaultHolidayCalendarId;
    private static readonly YearMonth Dec = new(2026, 12);
    private static readonly DateOnly From = new(2026, 11, 29);
    private static readonly DateOnly To = new(2027, 1, 9);

    private static CalendarEvent Ev(string cal, string id, int day) =>
        new() { Id = id, CalendarId = cal, Title = "t", Start = new DateTime(2026, 12, day, 9, 0, 0), End = new DateTime(2026, 12, day, 10, 0, 0) };

    /// <summary>A: 내 캘린더 + 공유받은 "family"(읽기 전용). B: "family"의 주인(쓰기 가능)</summary>
    private static (FakeGoogleApi A, FakeGoogleApi B) TwoApis()
    {
        var a = new FakeGoogleApi();
        a.Calendars.Add(new(new CalendarInfo("a@x", "A", "#111111", IsPrimary: true), true));
        a.Calendars.Add(new(new CalendarInfo("family", "가족", "#222222", CanWrite: false), true));
        a.Calendars.Add(new(new CalendarInfo(Holiday, "휴일", "#444444", CanWrite: false), true));
        a.Events["a@x"] = new() { Ev("a@x", "a1", 3) };
        a.Events["family"] = new() { Ev("family", "f1", 4) };
        a.Lists.Add(new TaskListInfo("LA", "A 할 일"));
        a.Tasks.Add(new TaskItem { Id = "ta", ListId = "LA", Title = "a" });

        var b = new FakeGoogleApi();
        b.Calendars.Add(new(new CalendarInfo("b@x", "B", "#333333", IsPrimary: true), true));
        b.Calendars.Add(new(new CalendarInfo("family", "가족", "#222222", CanWrite: true), true));
        b.Calendars.Add(new(new CalendarInfo(Holiday, "휴일", "#444444", CanWrite: false), true));
        b.Events["b@x"] = new() { Ev("b@x", "b1", 5) };
        b.Events["family"] = new() { Ev("family", "f1", 4) };
        b.Lists.Add(new TaskListInfo("LB", "B 할 일"));
        b.Tasks.Add(new TaskItem { Id = "tb", ListId = "LB", Title = "b" });
        return (a, b);
    }

    private static AccountHub MakeHub(TempDir dir, AccountSettings settings, Dictionary<string, FakeGoogleApi> apis)
    {
        var root = new ProtectedFileStore(dir.Path, new FakeProtector());
        return new AccountHub(settings, root, linked =>
        {
            var store = new ProtectedFileStore(root.PathOf(AccountHub.DirectoryOf(linked.Key)), new FakeProtector());
            var api = apis[linked.Key];
            var engine = new SyncEngine(api, null, store, linked);
            return new AccountSlot(linked, null, api, engine, new CalendarEditor(api, engine, "Asia/Seoul"));
        }, () => { });
    }

    private static AccountSettings TwoLinked() => new()
    {
        Linked = { new LinkedAccountSettings { Key = "a", Email = "a@x" }, new LinkedAccountSettings { Key = "b", Email = "b@x" } },
    };

    [Fact]
    public async Task 두_계정을_합쳐_보여주고_공유_캘린더는_한_번만()
    {
        using var dir = new TempDir();
        var (a, b) = TwoApis();
        var hub = MakeHub(dir, TwoLinked(), new() { ["a"] = a, ["b"] = b });

        await hub.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);
        await hub.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);   // 첫 동기화 뒤 중복 판단 반영
        var s = hub.GetSnapshot(From, To);

        Assert.Equal(new[] { "a1", "b1", "f1" }, s.Events.Select(e => e.Id).OrderBy(x => x));
        Assert.Equal(new[] { "ta", "tb" }, s.Tasks.Select(t => t.Id).OrderBy(x => x));
        Assert.Single(s.Calendars, c => c.Id == "family");

        // 공유 캘린더는 쓰기 권한이 있는 B 계정에만
        var accounts = hub.Accounts;
        Assert.DoesNotContain(accounts[0].Engine.AllCalendars, c => c.Info.Id == "family");
        Assert.Contains(accounts[1].Engine.AllCalendars, c => c.Info.Id == "family");
        Assert.Same(accounts[1], hub.SlotForCalendar("family"));
        Assert.Same(accounts[0], hub.SlotForCalendar("a@x"));

        // 두 번째 동기화에서는 A가 family를 받지 않음
        a.EventCalls.Clear();
        await hub.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);
        Assert.DoesNotContain(a.EventCalls, c => c.Cal == "family");
    }

    [Fact]
    public async Task 공휴일은_첫_계정만_받음()
    {
        using var dir = new TempDir();
        var (a, b) = TwoApis();
        var hub = MakeHub(dir, TwoLinked(), new() { ["a"] = a, ["b"] = b });

        await hub.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);

        Assert.Contains(a.EventCalls, c => c.Cal == Holiday);
        Assert.DoesNotContain(b.EventCalls, c => c.Cal == Holiday);
    }

    [Fact]
    public async Task 할_일_완료는_그_목록의_계정으로()
    {
        using var dir = new TempDir();
        var (a, b) = TwoApis();
        var hub = MakeHub(dir, TwoLinked(), new() { ["a"] = a, ["b"] = b });
        await hub.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);

        a.Offline = true;   // A로 잘못 가면 실패함
        var tb = hub.GetSnapshot(From, To).Tasks.Single(t => t.Id == "tb");
        await hub.SetTaskCompletedAsync(tb, true);

        Assert.True(hub.GetSnapshot(From, To).Tasks.Single(t => t.Id == "tb").IsCompleted);
        Assert.Same(hub.Accounts[1], hub.SlotForTaskList("LB"));
        Assert.Equal(2, hub.AllTaskLists.Count);
    }

    [Fact]
    public void 한_계정_구조를_옮김()
    {
        using var dir = new TempDir();
        var root = new ProtectedFileStore(dir.Path, new FakeProtector());
        root.Write(GoogleAccount.TokenFile, new OAuthToken { RefreshToken = "r", AccountName = "me@x" });
        root.Write("cache/meta.dat", new { calendars = Array.Empty<object>() });
        var settings = new AccountSettings { VisibleCalendarIds = { "me@x" }, VisibleTaskListIds = { "L1" } };

        string? createdKey = null;
        var hub = new AccountHub(settings, root, linked =>
        {
            createdKey = linked.Key;
            var store = new ProtectedFileStore(root.PathOf(AccountHub.DirectoryOf(linked.Key)), new FakeProtector());
            var api = new FakeGoogleApi();
            var engine = new SyncEngine(api, null, store, linked);
            return new AccountSlot(linked, null, api, engine, new CalendarEditor(api, engine, null));
        }, () => { });

        var linked = Assert.Single(settings.Linked);
        Assert.Equal(createdKey, linked.Key);
        Assert.Equal("me@x", linked.Email);
        Assert.Equal(new[] { "me@x" }, linked.VisibleCalendarIds);
        Assert.Equal(new[] { "L1" }, linked.VisibleTaskListIds);
        Assert.Empty(settings.VisibleCalendarIds);
        Assert.False(File.Exists(root.PathOf(GoogleAccount.TokenFile)));
        Assert.True(File.Exists(root.PathOf($"accounts/{linked.Key}/{GoogleAccount.TokenFile}")));
        Assert.True(File.Exists(root.PathOf($"accounts/{linked.Key}/cache/meta.dat")));
        Assert.Single(hub.Accounts);
    }

    [Fact]
    public async Task 계정을_빼면_폴더와_설정에서_삭제()
    {
        using var dir = new TempDir();
        var (a, b) = TwoApis();
        var settings = TwoLinked();
        var hub = MakeHub(dir, settings, new() { ["a"] = a, ["b"] = b });
        await hub.SyncAsync(SyncWindowPlanner.Around(Dec), full: true);
        Assert.True(Directory.Exists(Path.Combine(dir.Path, "accounts", "b")));

        await hub.RemoveAccountAsync(hub.Accounts[1]);

        Assert.Single(hub.Accounts);
        Assert.Single(settings.Linked);
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "accounts", "b")));
        Assert.DoesNotContain(hub.GetSnapshot(From, To).Events, e => e.Id == "b1");
    }

    [Fact]
    public void 계정이_없으면_로그인_안내()
    {
        using var dir = new TempDir();
        var hub = MakeHub(dir, new AccountSettings(), new());
        Assert.False(hub.Status.IsSignedIn);
        Assert.Throws<AuthRequiredException>(() => hub.EnsureCanEdit());
    }
}
