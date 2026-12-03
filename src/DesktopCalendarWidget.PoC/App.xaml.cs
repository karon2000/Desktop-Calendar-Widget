using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DesktopCalendarWidget.PoC.Infrastructure;
using DesktopCalendarWidget.PoC.Shell;
using DesktopCalendarWidget.PoC.Views;
using static DesktopCalendarWidget.PoC.Native.NativeMethods;

namespace DesktopCalendarWidget.PoC;

public partial class App : Application
{
    private Mutex? _mutex;
    private PocSettings _settings = new();
    private WidgetWindow? _widget;
    private StatusWindow? _status;
    private TrayIcon? _tray;
    private DispatcherTimer? _healthTimer;
    private bool _exiting;
    private bool _recreatePending;
    private int _recreateCount;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, @"Local\DesktopCalendarWidget.PoC", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show("Desktop Calendar Widget PoC가 이미 실행 중입니다. 트레이 아이콘을 확인하세요.", "PoC");
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            PocLog.Error("처리되지 않은 예외", args.Exception);
            args.Handled = true;
        };

        _settings = PocSettings.Load();
        PocLog.Info("==== PoC 2차 시작 ====");
        PocLog.Info($"Windows: {Diagnostics.WindowsVersion()}");

        CreateWidget();

        _tray = new TrayIcon("Desktop Calendar Widget PoC") { MenuFactory = BuildTrayMenu };
        _tray.DoubleClicked += ShowStatus;
        _tray.TaskbarCreated += () =>
        {
            // Explorer 재시작: 상태 점검을 바로 한 번 돌림 (2초 주기 점검도 계속 동작)
            Dispatcher.BeginInvoke(CheckHealth, DispatcherPriority.Background);
        };

        // Explorer 재시작으로 Progman이 바뀌거나 위젯 창이 파괴된 경우를 2초마다 확인 (FindWindow 1회 수준)
        _healthTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _healthTimer.Tick += (_, _) => CheckHealth();
        _healthTimer.Start();

        ShowStatus();
    }

    // ------------------------------------------------------------------ 위젯

    private void CreateWidget()
    {
        _widget = new WidgetWindow(_settings);
        _widget.OpenStatusRequested += ShowStatus;
        _widget.ExitRequested += ExitApp;
        _widget.Closed += OnWidgetClosed;
        _widget.Show();
        _status?.AttachWidget(_widget);
        MemoryTrimmer.TrimSoon(TimeSpan.FromSeconds(15));
    }

    private void OnWidgetClosed(object? sender, EventArgs e)
    {
        if (_exiting || !ReferenceEquals(sender, _widget)) return;
        PocLog.Warn("위젯 창이 닫힘 (Explorer 종료 때 소유자 Progman과 함께 파괴된 것으로 추정)");
        ScheduleRecreate();
    }

    private void ScheduleRecreate()
    {
        if (_recreatePending || _exiting) return;
        _recreatePending = true;
        _widget = null;
        PocLog.Info("2초 뒤 위젯 다시 생성");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            _recreatePending = false;
            if (_exiting) return;
            _recreateCount++;
            CreateWidget();
            PocLog.Info($"위젯 다시 생성 완료 (#{_recreateCount})");
        };
        timer.Start();
    }

    private void CheckHealth()
    {
        if (_exiting || _recreatePending) return;

        if (_widget is null || _widget.Handle == IntPtr.Zero || !IsWindow(_widget.Handle))
        {
            PocLog.Warn("상태 점검: 위젯 창 핸들이 없음 (파괴됨)");
            ScheduleRecreate();
            return;
        }
        _widget.Pinner?.CheckHealth();
    }

    // ------------------------------------------------------------------ 트레이

    private ContextMenu BuildTrayMenu()
    {
        var menu = new ContextMenu();
        Add(menu, "상태·점검표 열기", ShowStatus);
        Add(menu, _widget?.UserHidden == true ? "위젯 보이기" : "위젯 숨기기", ToggleWidget);
        menu.Items.Add(new Separator());
        Add(menu, "종료", ExitApp);
        return menu;

        static void Add(ContextMenu m, string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            m.Items.Add(item);
        }
    }

    private void ToggleWidget() => _widget?.SetUserHidden(!_widget.UserHidden);

    private void ShowStatus()
    {
        if (_widget is null) return;
        if (_status is null)
        {
            _status = new StatusWindow(_settings, _widget, () => _recreateCount);
            _status.ModifierRequested += combo =>
            {
                _settings.Modifier = combo;
                _settings.Save();
                _widget?.ApplyModifier(combo);
                PocLog.Info($"수정키 변경: {ModifierKeyWatcher.Describe(combo)}");
            };
            _status.OpacityChanged += () => _widget?.ApplyOpacity();
            _status.Closed += (_, _) =>
            {
                _status = null;
                MemoryTrimmer.TrimSoon(TimeSpan.FromSeconds(5));
            };
        }
        _status.Show();
        if (_status.WindowState == WindowState.Minimized) _status.WindowState = WindowState.Normal;
        _status.Activate();
        _status.Refresh();
    }

    // ------------------------------------------------------------------ 종료

    private void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        PocLog.Info("==== PoC 종료 ====");
        _healthTimer?.Stop();
        _widget?.SavePlacement();
        _widget?.Close();
        _status?.Close();
        _tray?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
