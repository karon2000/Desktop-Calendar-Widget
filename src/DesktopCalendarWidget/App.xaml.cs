using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DesktopCalendarWidget.Core.Data;
using DesktopCalendarWidget.Core.Diagnostics;
using DesktopCalendarWidget.Core.Domain;
using DesktopCalendarWidget.Core.Editing;
using DesktopCalendarWidget.Core.Google;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Core.Storage;
using DesktopCalendarWidget.Core.Sync;
using DesktopCalendarWidget.Data;
using DesktopCalendarWidget.Infrastructure;
using DesktopCalendarWidget.Shell;
using DesktopCalendarWidget.Themes;
using DesktopCalendarWidget.ViewModels;
using DesktopCalendarWidget.Views;
using static DesktopCalendarWidget.Native.NativeMethods;

namespace DesktopCalendarWidget;

public partial class App : Application
{
    private const string MutexName = @"Local\DesktopCalendarWidget";
    private const string ShowEventName = @"Local\DesktopCalendarWidget.Show";

    private Mutex? _mutex;
    private EventWaitHandle? _showEvent;
    private RegisteredWaitHandle? _showWait;
    private AppSettings _settings = new();
    private WidgetViewModel? _vm;
    private WidgetWindow? _widget;
    private TrayIcon? _tray;
    private DispatcherTimer? _healthTimer;
    private DispatcherTimer? _syncTimer;
    private ICalendarDataSource? _source;
    private AccountHub? _hub;
    private AccountWindow? _accountWindow;
    private RangeImportWindow? _importWindow;
    private SettingsWindow? _settingsWindow;
    private HelpWindow? _helpWindow;
    /// <summary>열려 있는 일정·할 일 편집 창 (한 번에 하나만)</summary>
    private Window? _editorWindow;
    private bool _editorOpening;
    private bool _failureNotified;
    private bool _exiting;
    private bool _recreatePending;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 중복 실행 방지: 이미 실행 중이면 기존 인스턴스에 "보이기" 신호만 보내고 종료
        _mutex = new Mutex(true, MutexName, out bool createdNew);
        if (!createdNew)
        {
            if (EventWaitHandle.TryOpenExisting(ShowEventName, out var existing))
            {
                existing.Set();
                existing.Dispose();
            }
            Shutdown();
            return;
        }
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => Dispatcher.BeginInvoke(() => { if (_widget?.UserHidden == true) ToggleWidget(); }),
            null, Timeout.Infinite, executeOnlyOnce: false);

        AppLog.Initialize();
        DispatcherUnhandledException += (_, args) =>
        {
            AppLog.Error("처리되지 않은 예외", args.Exception);
            args.Handled = true;
        };

        _settings = SettingsStore.Load();
        AppLog.Info($"==== 시작 v{typeof(App).Assembly.GetName().Version} ====");
        ThemeResources.Apply(Resources, _settings.Appearance);

        CoreLog.InfoSink = AppLog.Info;
        CoreLog.WarnSink = AppLog.Warn;
        CoreLog.ErrorSink = AppLog.Error;

        // 실행 인수 --fake: 구글 없이 화면만 확인 (3-1 가짜 데이터)
        if (e.Args.Any(a => a.Equals("--fake", StringComparison.OrdinalIgnoreCase)))
        {
            _source = new FakeCalendarDataSource();
            AppLog.Info("가짜 데이터 모드");
        }
        else
        {
            var protector = new DpapiProtector();
            var root = new ProtectedFileStore(AppPaths.DataDirectory, protector);
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd($"DesktopCalendarWidget/{typeof(App).Assembly.GetName().Version}");
            string? tz = LocalIanaTimeZone();
            // 계정마다 토큰·캐시 폴더(accounts\{Key}\), OAuth 클라이언트는 공용
            _hub = new AccountHub(_settings.Account, root, linked =>
            {
                var store = new ProtectedFileStore(root.PathOf(AccountHub.DirectoryOf(linked.Key)), protector);
                var account = new GoogleAccount(root, store, http);
                var api = new GoogleApiClient(http, account);
                var engine = new SyncEngine(api, account, store, linked);
                account.Changed += (_, _) => Dispatcher.BeginInvoke(() => _vm?.ShowSnapshot());
                return new AccountSlot(linked, account, api, engine, new CalendarEditor(api, engine, tz));
            }, SaveSettings);
            _hub.SetNetworkAvailable(NetworkInterface.GetIsNetworkAvailable());
            _hub.Changed += (_, _) => Dispatcher.BeginInvoke(CheckSyncFailure);
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
            _source = _hub;
            AppLog.Info($"계정: 클라이언트 {(_hub.HasClient ? "있음" : "없음")}, 계정 {_hub.Accounts.Count}개 (로그인 {_hub.Accounts.Count(a => a.IsSignedIn)}개)");
        }
        _vm = new WidgetViewModel(_source, _settings, SaveSettings);
        _vm.AccountRequested += ShowAccountWindow;
        _vm.ImportRangeRequested += ShowImportWindow;
        _vm.EventEditRequested += OpenEventEditor;
        _vm.TaskEditRequested += OpenTaskEditor;
        _vm.SettingsRequested += ShowSettingsWindow;
        _vm.HelpRequested += ShowHelpWindow;
        _vm.FocusOpenEditor = FocusExistingEditor;

        CreateWidget();

        _tray = new TrayIcon("Desktop Calendar Widget") { MenuFactory = BuildTrayMenu };
        _tray.DoubleClicked += () => { if (_widget?.UserHidden == true) ToggleWidget(); };
        _tray.TaskbarCreated += () => Dispatcher.BeginInvoke(CheckHealth, DispatcherPriority.Background);

        // Explorer 재시작으로 바탕화면 창이 바뀌거나 위젯 창이 파괴된 경우를 2초마다 확인 (PoC 13번)
        _healthTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _healthTimer.Tick += (_, _) => CheckHealth();
        _healthTimer.Start();

        // 캐시로 먼저 그리고 → 동기화. 이후 주기 동기화 (기본 5분)
        _vm.ShowSnapshot();
        _ = _vm.SyncNowAsync();
        _syncTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(_settings.Behavior.SyncIntervalMinutes) };
        _syncTimer.Tick += (_, _) =>
        {
            AppLog.Info($"자동 동기화 ({_settings.Behavior.SyncIntervalMinutes}분 간격)");
            _ = _vm.SyncNowAsync();
        };
        AppLog.Info($"자동 동기화 간격: {_settings.Behavior.SyncIntervalMinutes}분");
        _syncTimer.Start();

        // 자동 실행: 설정값에 맞춰 등록·해제 (실행 파일을 옮겼으면 경로 갱신)
        if (_hub is not null) AutoStartService.Apply(_settings.System.AutoStart);

        // 처음 실행: 로그인 안내 → (닫으면) 사용법. 로그인돼 있으면 사용법만 (한 번)
        if (_hub is not null && (_hub.Accounts.Count == 0 || _hub.Accounts.Any(a => !a.IsSignedIn)))
            Dispatcher.BeginInvoke(ShowAccountWindow, DispatcherPriority.ApplicationIdle);
        else
            Dispatcher.BeginInvoke(ShowFirstHelp, DispatcherPriority.ApplicationIdle);
    }

    // ------------------------------------------------------------------ 구글

    private void ShowAccountWindow()
    {
        if (_hub is null)
        {
            MessageBox.Show("가짜 데이터 모드(--fake)입니다. 구글 연동은 인수 없이 실행하세요.", "Desktop Calendar Widget");
            return;
        }
        if (_accountWindow is not null) { _accountWindow.Activate(); return; }
        _accountWindow = new AccountWindow(_hub, SaveSettings,
            onSignedIn: () =>
            {
                _failureNotified = false;
                _ = _vm!.SyncNowAsync();
            },
            onSignedOut: () => _vm!.ShowSnapshot(),
            onVisibilityChanged: () => _ = _vm!.SyncNowAsync());
        _accountWindow.Closed += (_, _) =>
        {
            _accountWindow = null;
            ShowFirstHelp();
        };
        _accountWindow.Show();
        _accountWindow.Activate();
    }

    // ------------------------------------------------------------------ 편집 창 (3-3)

    /// <summary>반복 일정에 넣을 시간대 (Windows ID → IANA). 실패하면 캘린더 시간대를 씀</summary>
    private static string? LocalIanaTimeZone()
    {
        try
        {
            var local = TimeZoneInfo.Local;
            if (local.HasIanaId) return local.Id;
            return TimeZoneInfo.TryConvertWindowsIdToIanaId(local.Id, out var iana) ? iana : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>편집할 수 있는 상태인지 (가짜 데이터·로그인 안 됨·오프라인이면 안내)</summary>
    private bool CanEdit()
    {
        if (_hub is null)
        {
            MessageBox.Show("가짜 데이터 모드(--fake)에서는 등록·수정할 수 없습니다.", "Desktop Calendar Widget");
            return false;
        }
        try
        {
            _hub.EnsureCanEdit();
            return true;
        }
        catch (AuthRequiredException)
        {
            MessageBox.Show("먼저 구글 계정에 로그인하세요 (상단 ④ 계정 아이콘).", "Desktop Calendar Widget");
            ShowAccountWindow();
        }
        catch (OfflineException ex)
        {
            MessageBox.Show(ex.Message + "\n인터넷에 연결되면 다시 시도하세요.", "Desktop Calendar Widget");
        }
        return false;
    }

    /// <summary>
    /// 편집 창이 이미 열려 있으면(또는 여는 중이면) 새로 열지 않고 그 창을 앞으로.
    /// 쓰던 내용이 사라지지 않게, 다른 칸을 눌러도 기존 창을 유지한다.
    /// </summary>
    private bool FocusExistingEditor()
    {
        if (_editorOpening) return true;
        if (_editorWindow is null) return false;
        if (_editorWindow.WindowState == WindowState.Minimized) _editorWindow.WindowState = WindowState.Normal;
        _editorWindow.Activate();
        return true;
    }

    private void ShowEditor(Window window)
    {
        _editorWindow = window;
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(_editorWindow, window)) _editorWindow = null;
            MemoryTrimmer.TrimSoon(TimeSpan.FromSeconds(5));
        };
        window.Show();
        window.Activate();
    }

    /// <summary>계정이 둘 이상이면 이름 뒤에 계정 이메일</summary>
    private string WithAccount(string name, AccountSlot slot) =>
        _hub!.Accounts.Count <= 1 || string.Equals(name, slot.Label, StringComparison.OrdinalIgnoreCase) ? name : $"{name} ({slot.Label})";

    private async void OpenEventEditor(CalendarEvent? existing, DateOnly date)
    {
        if (FocusExistingEditor() || !CanEdit()) return;
        var hub = _hub!;
        // 이미 있는 일정은 그 계정의 캘린더 안에서만 옮길 수 있음 (계정 간 이동은 API가 지원하지 않음)
        var owner = existing is null ? null : hub.SlotForCalendar(existing.CalendarId);
        if (existing is not null && owner is null)
        {
            MessageBox.Show("이 일정의 계정을 찾을 수 없습니다. 동기화 후 다시 시도하세요.", "Desktop Calendar Widget");
            return;
        }
        var writable = hub.WritableCalendars
            .Where(x => owner is null || x.Slot == owner)
            .Select(x => x.Calendar with
            {
                Name = WithAccount(x.Calendar.Name, x.Slot),
                // 설정에서 바꾼 위젯 전용 색이 있으면 그 색 (위젯 막대와 같게)
                ColorHex = _settings.Account.CalendarColors.TryGetValue(x.Calendar.Id, out var custom) ? custom : x.Calendar.ColorHex,
            })
            .ToList();
        if (writable.Count == 0 && existing is null)
        {
            MessageBox.Show("쓸 수 있는 캘린더가 없습니다. 동기화 후 다시 시도하세요.", "Desktop Calendar Widget");
            return;
        }

        EventEditContext? ctx = null;
        EventDraft draft;
        if (existing is not null)
        {
            System.Windows.Input.Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
            _editorOpening = true;   // 불러오는 동안 또 누르면 무시
            try
            {
                ctx = await owner!.Editor.LoadEventAsync(existing);
                draft = ctx.Draft;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"일정 불러오기 실패 ({ex.GetType().Name})");
                MessageBox.Show(ex is OfflineException ? "오프라인 상태라 일정을 열 수 없습니다." : "일정을 불러오지 못했습니다. 동기화 후 다시 시도하세요.",
                    "Desktop Calendar Widget");
                return;
            }
            finally
            {
                System.Windows.Input.Mouse.OverrideCursor = null;
                _editorOpening = false;
            }
        }
        else
        {
            // 새 일정: 오늘이면 다음 정시, 다른 날이면 오전 9시부터 1시간
            DateTime start = date == DateOnly.FromDateTime(DateTime.Today)
                ? DateTime.Today.AddHours(Math.Min(23, DateTime.Now.Hour + 1))
                : date.ToDateTime(new TimeOnly(9, 0));
            string defaultCal = writable.FirstOrDefault(c => c.Id == _settings.Account.DefaultCalendarId)?.Id
                                ?? writable.FirstOrDefault(c => c.IsPrimary)?.Id ?? writable[0].Id;
            draft = new EventDraft { Title = "", CalendarId = defaultCal, Start = start, End = start.AddHours(1) };
        }

        if (_editorWindow is not null) { _editorWindow.Activate(); return; }
        // 저장할 때 고른 캘린더의 계정으로 (기존 일정은 원래 계정)
        CalendarEditor EditorFor(string calendarId) =>
            (owner ?? hub.SlotForCalendar(calendarId) ?? hub.Accounts.First(a => a.IsSignedIn)).Editor;
        ShowEditor(new EventEditorWindow(EditorFor, ctx, draft, writable));
    }

    private void OpenTaskEditor(TaskItem? task, DateOnly? due)
    {
        if (FocusExistingEditor() || !CanEdit()) return;
        var hub = _hub!;
        var owner = task is null ? null : hub.SlotForTaskList(task.ListId);
        var lists = hub.AllTaskLists
            .Where(x => owner is null || x.Slot == owner)
            .Select(x => x.List with { Name = WithAccount(x.List.Name, x.Slot) })
            .ToList();
        if (lists.Count == 0)
        {
            MessageBox.Show("할 일 목록이 없습니다. 동기화 후 다시 시도하세요.", "Desktop Calendar Widget");
            return;
        }
        // 기본 목록: 설정값 → 패널에서 고른 목록 → 첫 목록 (첫 계정의 구글 기본 목록)
        string listId = lists.Any(l => l.Id == _settings.Account.DefaultTaskListId) ? _settings.Account.DefaultTaskListId
            : lists.Any(l => l.Id == _settings.TaskPanel.SelectedListId) ? _settings.TaskPanel.SelectedListId
            : lists[0].Id;
        CalendarEditor EditorFor(string id) => (owner ?? hub.SlotForTaskList(id) ?? hub.Accounts.First(a => a.IsSignedIn)).Editor;
        ShowEditor(new TaskEditorWindow(EditorFor, task, due, lists, listId));
    }

    private void ShowImportWindow()
    {
        if (_importWindow is not null) { _importWindow.Activate(); return; }
        _importWindow = new RangeImportWindow(_source!, _vm!.ViewedMonth);
        _importWindow.Closed += (_, _) => _importWindow = null;
        _importWindow.Show();
        _importWindow.Activate();
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        _hub?.SetNetworkAvailable(e.IsAvailable);
        if (e.IsAvailable)
            Dispatcher.BeginInvoke(() => _ = _vm?.SyncNowAsync());   // 다시 연결되면 바로 동기화
    }

    /// <summary>동기화 실패(오프라인 제외)가 시작될 때 한 번만 트레이 알림</summary>
    private void CheckSyncFailure()
    {
        if (_hub is null) return;
        var s = _hub.Status;
        if (s.IsSyncing) return;
        if (s.LastSyncFailed && !s.IsOffline)
        {
            if (_failureNotified) return;
            _failureNotified = true;
            _tray?.ShowBalloon("동기화 실패", s.Description, warning: true);
        }
        else if (!s.LastSyncFailed)
        {
            _failureNotified = false;
        }
    }

    private void SaveSettings() => SettingsStore.Save(_settings);

    // ------------------------------------------------------------------ 사용법

    /// <summary>처음 한 번만 자동으로 사용법 창</summary>
    private void ShowFirstHelp()
    {
        if (_settings.Onboarding.HelpShown || _exiting) return;
        _settings.Onboarding.HelpShown = true;
        SaveSettings();
        ShowHelpWindow();
    }

    private void ShowHelpWindow()
    {
        if (_helpWindow is not null) { _helpWindow.Activate(); return; }
        _helpWindow = new HelpWindow(_settings.Behavior.Modifier);
        _helpWindow.Closed += (_, _) =>
        {
            _helpWindow = null;
            MemoryTrimmer.TrimSoon(TimeSpan.FromSeconds(5));
        };
        _helpWindow.Show();
        _helpWindow.Activate();
    }

    // ------------------------------------------------------------------ 설정 (3-4)

    private void ShowSettingsWindow()
    {
        if (_settingsWindow is not null) { _settingsWindow.Activate(); return; }
        _settingsWindow = new SettingsWindow(_settings, _hub, ApplySettings, SaveSettings);
        _settingsWindow.Closed += (_, _) =>
        {
            _settingsWindow = null;
            MemoryTrimmer.TrimSoon(TimeSpan.FromSeconds(5));
        };
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    /// <summary>설정 값을 위젯에 바로 반영 (설정 창 미리보기·취소 복원)</summary>
    private void ApplySettings()
    {
        ApplySyncInterval();
        ThemeResources.Apply(Resources, _settings.Appearance);
        _widget?.ApplySettings();
        _vm?.ReapplySettings();
    }

    private void ApplySyncInterval()
    {
        if (_syncTimer is null) return;
        var interval = TimeSpan.FromMinutes(_settings.Behavior.SyncIntervalMinutes);
        if (_syncTimer.Interval == interval) return;
        _syncTimer.Stop();
        _syncTimer.Interval = interval;
        _syncTimer.Start();
        AppLog.Info($"자동 동기화 간격: {_settings.Behavior.SyncIntervalMinutes}분");
    }

    // ------------------------------------------------------------------ 위젯

    private void CreateWidget()
    {
        _widget = new WidgetWindow(_vm!, _settings, SaveSettings);
        _widget.ExitRequested += ExitApp;
        _widget.Closed += OnWidgetClosed;
        _widget.Show();
        MemoryTrimmer.TrimSoon(TimeSpan.FromSeconds(15));
    }

    private void OnWidgetClosed(object? sender, EventArgs e)
    {
        if (_exiting || !ReferenceEquals(sender, _widget)) return;
        AppLog.Warn("위젯 창이 닫힘 (Explorer 종료로 파괴된 것으로 추정)");
        ScheduleRecreate();
    }

    private void ScheduleRecreate()
    {
        if (_recreatePending || _exiting) return;
        _recreatePending = true;
        _widget = null;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _recreatePending = false;
            if (_exiting) return;
            CreateWidget();
            AppLog.Info("위젯 다시 생성");
        };
        timer.Start();
    }

    private void CheckHealth()
    {
        if (_exiting || _recreatePending) return;
        if (_widget is null || _widget.Handle == IntPtr.Zero || !IsWindow(_widget.Handle))
        {
            AppLog.Warn("상태 점검: 위젯 창 핸들 없음");
            ScheduleRecreate();
            return;
        }
        if (_settings.Behavior.PinToDesktop) _widget.Pinner?.CheckHealth();
    }

    // ------------------------------------------------------------------ 트레이

    private ContextMenu BuildTrayMenu()
    {
        var menu = new ContextMenu();
        Add("사용법…", ShowHelpWindow);
        menu.Items.Add(new Separator());
        Add("지금 동기화", () => _vm?.RefreshCommand.Execute(null));
        Add("구글 계정…", ShowAccountWindow);
        Add("기간 불러오기…", ShowImportWindow);
        Add("데이터·로그 폴더 열기", OpenDataFolder);
        Add(_widget?.UserHidden == true ? "위젯 보이기" : "위젯 숨기기", ToggleWidget);
        Add("설정…", ShowSettingsWindow);
        menu.Items.Add(new Separator());
        Add("종료", ExitApp);
        return menu;

        MenuItem Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
    }

    /// <summary>%AppData%\DesktopCalendarWidget (설정·토큰·캐시·logs)</summary>
    private static void OpenDataFolder()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDirectory);
            System.Diagnostics.Process.Start("explorer.exe", $"\"{AppPaths.DataDirectory}\"");
        }
        catch (Exception ex)
        {
            AppLog.Error("데이터 폴더 열기 실패", ex);
        }
    }

    private void ToggleWidget() => _widget?.SetUserHidden(!_widget.UserHidden);

    // ------------------------------------------------------------------ 종료

    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        AppLog.Info("==== 종료 ====");
        _healthTimer?.Stop();
        _syncTimer?.Stop();
        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _accountWindow?.Close();
        _importWindow?.Close();
        _settingsWindow?.Close();
        _editorWindow?.Close();
        _helpWindow?.Close();
        _widget?.SavePlacement();
        _widget?.Close();
        _tray?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _showWait?.Unregister(null);
        _showEvent?.Dispose();
        _mutex?.Dispose();
        AppLog.Close();
        base.OnExit(e);
    }
}
