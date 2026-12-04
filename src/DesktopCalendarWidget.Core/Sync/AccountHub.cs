using DesktopCalendarWidget.Core.Data;
using DesktopCalendarWidget.Core.Diagnostics;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Editing;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Core.Storage;

namespace DesktopCalendarWidget.Core.Sync;

/// <summary>구글 계정 하나 분: 로그인·API·동기화 엔진·편집기</summary>
public sealed class AccountSlot
{
    public AccountSlot(LinkedAccountSettings settings, GoogleAccount? account, IGoogleApi api, SyncEngine engine, CalendarEditor editor)
    {
        Settings = settings;
        Account = account;
        Api = api;
        Engine = engine;
        Editor = editor;
    }

    public LinkedAccountSettings Settings { get; }
    public GoogleAccount? Account { get; }
    public IGoogleApi Api { get; }
    public SyncEngine Engine { get; }
    public CalendarEditor Editor { get; }

    public string Key => Settings.Key;
    /// <summary>화면 표시용 이메일 (모르면 "계정")</summary>
    public string Label => Settings.Email ?? Account?.AccountName ?? "계정";
    public bool IsSignedIn => Account?.IsSignedIn ?? true;
}

/// <summary>같은 구글 계정을 두 번 추가하려 한 경우</summary>
public sealed class DuplicateAccountException : Exception
{
    public DuplicateAccountException(string email) : base($"{email} 계정은 이미 추가되어 있습니다.") { }
}

/// <summary>
/// 여러 구글 계정을 하나의 데이터 원본으로 묶음 (v0.8).
/// - 계정마다 토큰·캐시 폴더(accounts\{Key}\)와 동기화 엔진을 따로 두고, 화면에는 합쳐서 보여 줌
/// - 같은 캘린더가 여러 계정에 보이면 한 계정에만 표시 (쓰기 권한이 있는 계정 우선, 그다음 먼저 추가한 계정)
/// - 공휴일은 로그인된 첫 계정만 받음
/// - OAuth 클라이언트(client.dat)는 모든 계정이 같이 씀
/// 로그에는 계정 순번만 (이메일 없음).
/// </summary>
public sealed class AccountHub : ICalendarDataSource
{
    internal const string AccountsDirectory = "accounts";

    private readonly AccountSettings _settings;
    private readonly ProtectedFileStore _root;
    private readonly Func<LinkedAccountSettings, AccountSlot> _create;
    private readonly Action _saveSettings;
    private readonly List<AccountSlot> _slots = new();
    private readonly object _gate = new();
    private OAuthClient? _client;
    private bool _networkAvailable = true;

    public AccountHub(AccountSettings settings, ProtectedFileStore root, Func<LinkedAccountSettings, AccountSlot> create, Action saveSettings)
    {
        _settings = settings;
        _root = root;
        _create = create;
        _saveSettings = saveSettings;
        _client = root.Read<OAuthClient>(GoogleAccount.ClientFile);

        MigrateSingleAccount();
        foreach (var linked in _settings.Linked.ToList())
            Attach(_create(Prepare(linked)));
        Recompute();
        CoreLog.Info($"계정 {_slots.Count}개 (로그인 {_slots.Count(s => s.IsSignedIn)}개)");
    }

    public event EventHandler? Changed;

    public static string DirectoryOf(string key) => $"{AccountsDirectory}/{key}";

    // ------------------------------------------------------------------ 계정 목록

    public IReadOnlyList<AccountSlot> Accounts { get { lock (_gate) return _slots.ToList(); } }

    public OAuthClient? Client => _client;
    public bool HasClient => _client is not null;

    /// <summary>OAuth 클라이언트 저장. 다른 클라이언트로 바꾸면 모든 계정의 로그인이 해제됨.</summary>
    public void SetClient(OAuthClient client)
    {
        _root.Write(GoogleAccount.ClientFile, client);
        _client = client;
        foreach (var slot in Accounts) slot.Account?.SetClient(client);
        RaiseChanged();
    }

    /// <summary>새 계정 추가: 브라우저 로그인 → 기본 캘린더(이메일) 확인 → 중복이면 취소. 반환: 허용하지 않은 권한</summary>
    public async Task<(AccountSlot Slot, IReadOnlyList<string> MissingScopes)> AddAccountAsync(Action<string> openBrowser, CancellationToken ct)
    {
        if (_client is null) throw new InvalidOperationException("OAuth 클라이언트가 설정되지 않았습니다.");
        var linked = Prepare(new LinkedAccountSettings { Key = Guid.NewGuid().ToString("N")[..8] });
        var slot = _create(linked);
        try
        {
            var missing = await slot.Account!.SignInAsync(openBrowser, ct).ConfigureAwait(false);
            string? email = await PrimaryEmailAsync(slot, ct).ConfigureAwait(false);
            if (email is not null && Accounts.Any(s => SameEmail(s.Label, email)))
            {
                slot.Account.ForgetLocally();   // 취소(revoke)하면 기존 계정의 로그인까지 끊기므로 로컬만 삭제
                throw new DuplicateAccountException(email);
            }
            linked.Email = email;
            slot.Account.SetAccountName(email);
            lock (_gate) _settings.Linked.Add(linked);
            Attach(slot);
            _saveSettings();
            Recompute();
            CoreLog.Info($"계정 추가 → {_slots.Count}개");
            RaiseChanged();
            return (slot, missing);
        }
        catch
        {
            DeleteFolder(linked.Key);
            throw;
        }
    }

    /// <summary>로그인이 만료된 계정을 다시 로그인. 다른 구글 계정으로 로그인하면 그 계정으로 바뀜(캐시 비움).</summary>
    public async Task<IReadOnlyList<string>> SignInAgainAsync(AccountSlot slot, Action<string> openBrowser, CancellationToken ct)
    {
        var missing = await slot.Account!.SignInAsync(openBrowser, ct).ConfigureAwait(false);
        string? email = await PrimaryEmailAsync(slot, ct).ConfigureAwait(false);
        if (email is not null && Accounts.Any(s => s != slot && SameEmail(s.Label, email)))
        {
            slot.Account.ForgetLocally();
            throw new DuplicateAccountException(email);
        }
        if (email is not null && !SameEmail(slot.Settings.Email, email))
        {
            slot.Engine.ClearAll();   // 다른 계정의 캐시가 섞이지 않게
            slot.Settings.VisibleCalendarIds.Clear();
            slot.Settings.VisibleTaskListIds.Clear();
        }
        slot.Settings.Email = email;
        slot.Account.SetAccountName(email);
        _saveSettings();
        Recompute();
        RaiseChanged();
        return missing;
    }

    /// <summary>계정 빼기: 구글에 토큰 취소 + 그 계정의 토큰·캐시 삭제</summary>
    public async Task RemoveAccountAsync(AccountSlot slot)
    {
        if (slot.Account is { IsSignedIn: true } account) await account.SignOutAsync().ConfigureAwait(false);
        slot.Engine.Changed -= OnEngineChanged;
        lock (_gate)
        {
            _slots.Remove(slot);
            _settings.Linked.Remove(slot.Settings);
        }
        slot.Engine.ClearAll();
        DeleteFolder(slot.Key);
        _saveSettings();
        Recompute();
        CoreLog.Info($"계정 삭제 → {_slots.Count}개");
        RaiseChanged();
    }

    private static async Task<string?> PrimaryEmailAsync(AccountSlot slot, CancellationToken ct)
    {
        try
        {
            var calendars = await slot.Api.GetCalendarsAsync(ct).ConfigureAwait(false);
            return calendars.FirstOrDefault(c => c.Info.IsPrimary)?.Info.Id;
        }
        catch (GoogleApiException ex)
        {
            CoreLog.Warn($"계정 확인 실패 ({ex.StatusCode})");
            return null;
        }
    }

    private static bool SameEmail(string? a, string? b) =>
        a is not null && b is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private LinkedAccountSettings Prepare(LinkedAccountSettings linked)
    {
        linked.HolidayCalendarId = _settings.HolidayCalendarId;
        return linked;
    }

    private void Attach(AccountSlot slot)
    {
        lock (_gate) _slots.Add(slot);
        slot.Engine.SetNetworkAvailable(_networkAvailable);
        slot.Engine.Changed += OnEngineChanged;
    }

    private void DeleteFolder(string key)
    {
        try { _root.DeleteDirectory(DirectoryOf(key)); }
        catch (Exception ex) { CoreLog.Error("계정 폴더 삭제 실패", ex); }
    }

    /// <summary>
    /// v0.7까지의 한 계정 구조(token.dat, cache\ 가 맨 위 폴더) → accounts\{Key}\ 로 옮김.
    /// 암호화 파일은 그대로 옮기므로 다시 로그인할 필요 없음.
    /// </summary>
    private void MigrateSingleAccount()
    {
        if (_settings.Linked.Count > 0) return;
        string token = _root.PathOf(GoogleAccount.TokenFile);
        if (!File.Exists(token)) return;

        var old = _root.Read<OAuthToken>(GoogleAccount.TokenFile);
        var linked = new LinkedAccountSettings
        {
            Key = Guid.NewGuid().ToString("N")[..8],
            Email = old?.AccountName,
            VisibleCalendarIds = _settings.VisibleCalendarIds.ToList(),
            VisibleTaskListIds = _settings.VisibleTaskListIds.ToList(),
        };
        string dir = _root.PathOf(DirectoryOf(linked.Key));
        try
        {
            Directory.CreateDirectory(dir);
            File.Move(token, Path.Combine(dir, GoogleAccount.TokenFile));
            string cache = _root.PathOf("cache");
            if (Directory.Exists(cache)) Directory.Move(cache, Path.Combine(dir, "cache"));
        }
        catch (Exception ex)
        {
            CoreLog.Error("한 계정 → 여러 계정 구조로 옮기기 실패", ex);
            return;
        }
        _settings.Linked.Add(linked);
        _settings.VisibleCalendarIds.Clear();
        _settings.VisibleTaskListIds.Clear();
        _saveSettings();
        CoreLog.Info("기존 계정을 여러 계정 구조로 옮김");
    }

    // ------------------------------------------------------------------ 계정 간 정리

    private void OnEngineChanged(object? sender, EventArgs e)
    {
        Recompute();
        RaiseChanged();
    }

    /// <summary>같은 캘린더는 한 계정에만 (쓰기 가능한 계정 우선, 그다음 먼저 추가한 계정). 공휴일은 로그인된 첫 계정만.</summary>
    private void Recompute()
    {
        var slots = Accounts;
        var owner = new Dictionary<string, (AccountSlot Slot, bool CanWrite)>(StringComparer.Ordinal);
        foreach (var slot in slots)
        {
            foreach (var c in slot.Engine.RawCalendars)
            {
                if (!owner.TryGetValue(c.Info.Id, out var o) || (!o.CanWrite && c.Info.CanWrite))
                    owner[c.Info.Id] = (slot, c.Info.CanWrite);
            }
        }
        var holidaySlot = slots.FirstOrDefault(s => s.IsSignedIn) ?? slots.FirstOrDefault();
        foreach (var slot in slots)
        {
            slot.Engine.SetExcludedCalendars(owner.Where(kv => kv.Value.Slot != slot).Select(kv => kv.Key));
            slot.Engine.FetchHolidays = slot == holidaySlot;
        }
    }

    // ------------------------------------------------------------------ 편집 라우팅

    /// <summary>캘린더를 보여 주는 계정</summary>
    public AccountSlot? SlotForCalendar(string calendarId) =>
        Accounts.FirstOrDefault(s => s.Engine.AllCalendars.Any(c => c.Info.Id == calendarId))
        ?? Accounts.FirstOrDefault(s => s.Engine.RawCalendars.Any(c => c.Info.Id == calendarId));

    public AccountSlot? SlotForTaskList(string listId) =>
        Accounts.FirstOrDefault(s => s.Engine.AllTaskLists.Any(l => l.Id == listId));

    /// <summary>모든 계정의 쓰기 가능한 캘린더 (계정 순서대로)</summary>
    public IReadOnlyList<(AccountSlot Slot, CalendarInfo Calendar)> WritableCalendars =>
        Accounts.Where(s => s.IsSignedIn).SelectMany(s => s.Engine.WritableCalendars.Select(c => (s, c))).ToList();

    public IReadOnlyList<(AccountSlot Slot, TaskListInfo List)> AllTaskLists =>
        Accounts.Where(s => s.IsSignedIn).SelectMany(s => s.Engine.AllTaskLists.Select(l => (s, l))).ToList();

    /// <summary>편집 전 확인: 로그인된 계정이 없거나 오프라인이면 예외</summary>
    public void EnsureCanEdit()
    {
        var signedIn = Accounts.FirstOrDefault(s => s.IsSignedIn)
            ?? throw new AuthRequiredException("구글 계정에 로그인하지 않았습니다.");
        signedIn.Engine.EnsureCanEdit();
    }

    // ------------------------------------------------------------------ ICalendarDataSource

    public CalendarSnapshot GetSnapshot(DateOnly from, DateOnly to)
    {
        var calendars = new List<CalendarInfo>();
        var events = new List<CalendarEvent>();
        var holidays = new List<HolidayEntry>();
        var lists = new List<TaskListInfo>();
        var tasks = new List<TaskItem>();
        var seenEvents = new HashSet<(string, string)>();
        var seenCalendars = new HashSet<string>(StringComparer.Ordinal);
        var seenHolidays = new HashSet<(DateOnly, string)>();
        var seenLists = new HashSet<string>(StringComparer.Ordinal);

        var slots = Accounts;
        foreach (var slot in slots)
        {
            var s = slot.Engine.GetSnapshot(from, to);
            // 계정이 둘 이상이면 할 일 목록 이름 뒤에 계정 (둘 다 "내 할 일"인 경우 구분)
            string suffix = slots.Count > 1 ? " · " + slot.Label.Split('@')[0] : "";
            calendars.AddRange(s.Calendars.Where(c => seenCalendars.Add(c.Id)));
            events.AddRange(s.Events.Where(e => seenEvents.Add((e.CalendarId, e.Id))));
            holidays.AddRange(s.Holidays.Where(h => seenHolidays.Add((h.Date, h.Name))));
            foreach (var l in s.TaskLists)
                if (seenLists.Add(l.Id)) lists.Add(suffix.Length == 0 ? l : l with { Name = l.Name + suffix });
            tasks.AddRange(s.Tasks);
        }
        return new CalendarSnapshot(calendars, events, holidays, lists, tasks);
    }

    public Task SyncAsync(IReadOnlyCollection<YearMonth> months, bool full, CancellationToken ct = default) =>
        Task.WhenAll(Accounts.Where(s => s.IsSignedIn).Select(s => s.Engine.SyncAsync(months, full, ct)));

    /// <summary>계정을 차례로. 진행률은 전체를 1000으로 환산</summary>
    public async Task ImportRangeAsync(YearMonth from, YearMonth to, IProgress<(int Done, int Total)>? progress, CancellationToken ct = default)
    {
        var slots = Accounts.Where(s => s.IsSignedIn).ToList();
        if (slots.Count == 0) throw new AuthRequiredException("구글 계정에 로그인하지 않았습니다.");
        for (int i = 0; i < slots.Count; i++)
        {
            int index = i;
            var inner = progress is null ? null : new SyncProgress(p =>
            {
                double part = p.Total == 0 ? 1 : (double)p.Done / p.Total;
                progress.Report(((int)Math.Round((index + part) / slots.Count * 1000), 1000));
            });
            await slots[i].Engine.ImportRangeAsync(from, to, inner, ct).ConfigureAwait(false);
        }
    }

    public Task SetTaskCompletedAsync(TaskItem task, bool completed, CancellationToken ct = default)
    {
        var slot = SlotForTaskList(task.ListId) ?? throw new AuthRequiredException("이 할 일의 계정을 찾을 수 없습니다. 동기화 후 다시 시도하세요.");
        return slot.Engine.SetTaskCompletedAsync(task, completed, ct);
    }

    public DataSourceStatus Status
    {
        get
        {
            var slots = Accounts;
            if (slots.Count == 0)
                return new DataSourceStatus(false, false, false,
                    _client is null ? "OAuth 클라이언트(client_secret.json)가 설정되지 않았습니다" : "구글 계정을 추가하세요");

            var statuses = slots.Select(s => (Slot: s, Status: s.Engine.Status)).ToList();
            bool allSignedIn = statuses.All(x => x.Status.IsSignedIn);
            bool offline = statuses.Any(x => x.Status.IsOffline);
            bool failed = statuses.Any(x => x.Status.LastSyncFailed);
            bool syncing = statuses.Any(x => x.Status.IsSyncing);
            string description;
            if (slots.Count == 1) description = statuses[0].Status.Description;
            else
            {
                var problem = statuses.FirstOrDefault(x => !x.Status.IsSignedIn || x.Status.LastSyncFailed || x.Status.IsOffline);
                description = problem.Slot is null
                    ? statuses[0].Status.Description
                    : !problem.Status.IsSignedIn ? $"{problem.Slot.Label}: 다시 로그인이 필요합니다"
                    : $"{problem.Slot.Label}: {problem.Status.Description}";
            }
            return new DataSourceStatus(allSignedIn, offline, failed, description) { IsSyncing = syncing };
        }
    }

    public void SetNetworkAvailable(bool available)
    {
        _networkAvailable = available;
        foreach (var slot in Accounts) slot.Engine.SetNetworkAvailable(available);
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Progress&lt;T&gt;는 UI 스레드로 넘기므로 바로 호출하는 간단한 구현</summary>
    private sealed class SyncProgress : IProgress<(int Done, int Total)>
    {
        private readonly Action<(int Done, int Total)> _report;
        public SyncProgress(Action<(int Done, int Total)> report) => _report = report;
        public void Report((int Done, int Total) value) => _report(value);
    }
}
