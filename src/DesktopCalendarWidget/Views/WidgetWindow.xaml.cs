using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Infrastructure;
using DesktopCalendarWidget.Shell;
using DesktopCalendarWidget.ViewModels;
using static DesktopCalendarWidget.Native.NativeMethods;

namespace DesktopCalendarWidget.Views;

/// <summary>
/// 위젯 본체. 창 동작(클릭 통과·수정키·바탕화면 고정)은 PoC에서 검증한 Shell 클래스를 그대로 사용.
/// 위치의 기준은 "달력 부분" 사각형(_cal, 화면 물리 픽셀). 할 일 패널이 열리면 창이 그만큼 옆으로 넓어진다.
/// </summary>
public partial class WidgetWindow : Window
{
    private const double EdgeDip = 6;
    private const double MinCalWidthDip = 480;
    private const double MinCalHeightDip = 320;
    private const double RefWidthDip = 900;   // 글꼴 배율 1.0 기준 크기
    private const double RefHeightDip = 560;

    private readonly WidgetViewModel _vm;
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly DispatcherTimer _minuteTimer;

    private IntPtr _hwnd;
    private ClickThroughController? _clickThrough;
    private ModifierKeyWatcher? _watcher;
    private RECT _cal;
    private bool _panelLeft;
    private DragState? _drag;
    private double _appliedFont;

    internal DesktopPinner? Pinner { get; private set; }
    public IntPtr Handle => _hwnd;
    public bool UserHidden { get; private set; }

    public event Action? ExitRequested;

    [Flags]
    private enum Edge { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Move = 16 }

    private sealed record DragState(Edge Edge, POINT StartCursor, RECT StartCal, int StartPanelPx, bool PanelLeft);

    public WidgetWindow(WidgetViewModel vm, AppSettings settings, Action save)
    {
        _vm = vm;
        _settings = settings;
        _save = save;
        InitializeComponent();
        DataContext = vm;

        vm.TaskPanelToggled += _ => { ApplyBounds(recomputeSide: true); SavePlacement(); };
        vm.NoticeRequested += msg => MessageBox.Show(msg, "Desktop Calendar Widget");
        vm.MenuRequested += () => OpenMenu();
        vm.PropertyChanged += OnVmPropertyChanged;

        CalendarFrame.SizeChanged += (_, _) => UpdateScale();
        CellsHost.SizeChanged += (_, _) => UpdateMaxLines();

        _minuteTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
        _minuteTimer.Tick += (_, _) => _vm.Tick();
        _minuteTimer.Start();

        SourceInitialized += OnSourceInitialized;
    }

    // ------------------------------------------------------------------ 초기화

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _hwnd = new WindowInteropHelper(this).Handle;

        long ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        ex |= WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
        ex &= ~WS_EX_APPWINDOW;
        SetWindowLong(_hwnd, GWL_EXSTYLE, new IntPtr(ex));

        Pinner = new DesktopPinner(_hwnd, () => !UserHidden);
        HwndSource.FromHwnd(_hwnd).AddHook(WndProc);

        _clickThrough = new ClickThroughController(_hwnd);
        _clickThrough.ModeChanged += OnModeChanged;

        _watcher = new ModifierKeyWatcher(_settings.Behavior.Modifier, () =>
            IsVisible && !UserHidden ? Pinner.GetScreenBounds() : null);
        _watcher.Changed += () =>
        {
            bool active = _watcher.ModifierDown && _watcher.CursorOver;
            _clickThrough.SetModifierActive(active);
            UpdateKeyHint(active);
            // 바탕화면 고정을 끈 경우: 조작 키를 누르면 다른 창 위로 올라옴 (포커스는 가져오지 않음)
            if (active && !_settings.Behavior.PinToDesktop)
                SetWindowPos(_hwnd, HWND_TOP, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        };
        _watcher.Start();

        _cal = WindowPlacementService.Resolve(_settings.Placement, RefWidthDip, RefHeightDip);
        ApplyBounds(recomputeSide: true);
        if (_settings.Behavior.PinToDesktop) Pinner.Pin();
        // DPI가 다른 모니터로 옮겨진 경우 WPF가 크기를 바꾸므로 한 번 더 적용
        Dispatcher.BeginInvoke(() => ApplyBounds(recomputeSide: false), DispatcherPriority.Loaded);

        AppLog.Info($"위젯 시작: 달력 {_cal}, DPI {GetDpiForWindow(_hwnd)}");
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            case WM_DISPLAYCHANGE:
                AppLog.Info("디스플레이 구성 변경 → 위치 재확인");
                Dispatcher.BeginInvoke(() =>
                {
                    _cal = WindowPlacementService.Resolve(_settings.Placement, RefWidthDip, RefHeightDip);
                    ApplyBounds(recomputeSide: true);
                });
                break;
        }
        return Pinner?.WndProc(hwnd, msg, wParam, lParam, ref handled) ?? IntPtr.Zero;
    }

    // ------------------------------------------------------------------ 위치·크기 (달력 + 할 일 패널)

    private double DpiScale => _hwnd == IntPtr.Zero ? 1.0 : GetDpiForWindow(_hwnd) / 96.0;

    private int PanelPx => _vm.IsTaskPanelOpen ? (int)Math.Round(_settings.TaskPanel.Width * DpiScale) : 0;

    /// <summary>_cal과 패널 상태로 창 사각형·열 배치를 정한다.</summary>
    private void ApplyBounds(bool recomputeSide)
    {
        if (Pinner is null) return;
        int p = PanelPx;
        if (recomputeSide && p > 0)
        {
            // 오른쪽에 공간이 없으면 왼쪽에
            var center = new POINT { X = _cal.Left + _cal.Width / 2, Y = _cal.Top + _cal.Height / 2 };
            RECT work = GetMonitorInfoEx(MonitorFromPoint(center, MONITOR_DEFAULTTONEAREST)).rcWork;
            _panelLeft = _cal.Right + p > work.Right && _cal.Left - p >= work.Left;
        }

        double panelDip = p / DpiScale;
        if (p == 0)
        {
            SetColumns(calColumn: 0, panelColumn: 1, panelDip: 0);
            TaskPanel.Visibility = Visibility.Collapsed;
        }
        else
        {
            if (_panelLeft) SetColumns(calColumn: 1, panelColumn: 0, panelDip);
            else SetColumns(calColumn: 0, panelColumn: 1, panelDip);
            TaskPanel.Visibility = Visibility.Visible;
        }

        RECT win = p == 0 ? _cal
            : _panelLeft ? new RECT(_cal.Left - p, _cal.Top, _cal.Right, _cal.Bottom)
            : new RECT(_cal.Left, _cal.Top, _cal.Right + p, _cal.Bottom);
        Pinner.SetScreenBounds(win);
    }

    private void SetColumns(int calColumn, int panelColumn, double panelDip)
    {
        Grid.SetColumn(CalendarFrame, calColumn);
        Grid.SetColumn(TaskPanel, panelColumn);
        var star = new GridLength(1, GridUnitType.Star);
        var fixedWidth = new GridLength(panelDip);
        LeftColumn.Width = calColumn == 0 ? star : fixedWidth;
        RightColumn.Width = calColumn == 1 ? star : fixedWidth;
    }

    public void SavePlacement()
    {
        if (Pinner is null) return;
        _settings.Placement = WindowPlacementService.Capture(_cal);
        _save();
    }

    // ------------------------------------------------------------------ 글꼴 배율·칸 줄 수

    private void UpdateScale()
    {
        double w = CalendarFrame.ActualWidth, h = CalendarFrame.ActualHeight;
        if (w <= 0 || h <= 0) return;

        double scale = Math.Clamp(Math.Min(w / RefWidthDip, h / RefHeightDip), 0.75, 2.5);
        double font = Math.Round(_settings.Appearance.BaseFontSize * scale * 2) / 2; // 0.5pt 단위
        // 아이콘은 기본 글자 크기 설정과 관계없이 처음 값(12) 기준 — 위젯 크기에만 따라 바뀜
        double icon = Math.Round(AppearanceSettings.DefaultFontSize * scale * 2) / 2;
        Resources["IconFontSize"] = icon;
        if (Math.Abs(font - _appliedFont) < 0.01) return;
        _appliedFont = font;

        FontSize = font;
        Resources["ItemLineHeight"] = Math.Ceiling(font * 1.4);
        TopBar.Height = Math.Ceiling(Math.Max(font, icon) * 2.5);
        HeaderRow.Height = Math.Ceiling(font * 1.9);
        TitleFontSize = Math.Round(font * 1.35);
        Dispatcher.BeginInvoke(UpdateMaxLines, DispatcherPriority.Loaded);
    }

    private void UpdateMaxLines()
    {
        if (_vm.Rows <= 0 || CellsHost.ActualHeight <= 0) return;
        double line = Resources["ItemLineHeight"] is double d ? d : 16;
        double cell = CellsHost.ActualHeight / _vm.Rows;
        double available = cell - 2 /* 여백 */ - line /* 날짜 줄 */;
        _vm.MaxLines = Math.Max(0, (int)Math.Floor(available / line));
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WidgetViewModel.Rows))
            Dispatcher.BeginInvoke(UpdateMaxLines, DispatcherPriority.Loaded);
    }

    // ------------------------------------------------------------------ 상태 표시

    private void OnModeChanged(WidgetMode mode)
    {
        bool interactive = mode != WidgetMode.PassThrough;
        CalendarFrame.BorderBrush = interactive ? (System.Windows.Media.Brush)FindResource("TodayBorderBrush") : System.Windows.Media.Brushes.Transparent;
        Handles.Visibility = interactive ? Visibility.Visible : Visibility.Collapsed;
        if (!interactive) Cursor = null;
    }

    /// <summary>조작 키를 한 번도 안 써 본 사람에게: 위젯 위에 마우스를 올리면 키 안내. 한 번 쓰면 다시 안 나옴</summary>
    private void UpdateKeyHint(bool active)
    {
        if (_settings.Onboarding.ModifierUsed || _watcher is null) return;
        if (active)
        {
            _settings.Onboarding.ModifierUsed = true;
            _save();
            KeyHint.Visibility = Visibility.Collapsed;
            AppLog.Info("조작 키 처음 사용 → 키 안내 끔");
            return;
        }
        KeyHintText.Text = $"위젯을 누르려면 {ModifierKeyWatcher.Describe(_settings.Behavior.Modifier)} 키를 누른 채로 클릭하세요";
        KeyHint.Visibility = _watcher.CursorOver ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>설정 창에서 바뀐 값 반영: 글자 크기·조작 키·바탕화면 고정</summary>
    public void ApplySettings()
    {
        _appliedFont = 0;
        UpdateScale();
        if (_watcher is not null) _watcher.Combo = _settings.Behavior.Modifier;
        if (Pinner is null) return;
        if (_settings.Behavior.PinToDesktop && !Pinner.IsPinned) Pinner.Pin();
        else if (!_settings.Behavior.PinToDesktop && Pinner.IsPinned) Pinner.Unpin();
    }

    public void SetUserHidden(bool hidden)
    {
        UserHidden = hidden;
        if (hidden)
        {
            Hide();
            _watcher?.Stop();
        }
        else
        {
            Show();
            _watcher?.Start();
            if (_settings.Behavior.PinToDesktop) Pinner?.Pin();
        }
        AppLog.Info(hidden ? "위젯 숨김" : "위젯 표시");
    }

    // ------------------------------------------------------------------ 마우스 (조작 모드에서만 도달)

    private Edge HitTest(Point p)
    {
        Edge e = Edge.None;
        if (p.X <= EdgeDip) e |= Edge.Left;
        if (p.X >= ActualWidth - EdgeDip) e |= Edge.Right;
        if (p.Y <= EdgeDip) e |= Edge.Top;
        if (p.Y >= ActualHeight - EdgeDip) e |= Edge.Bottom;
        if (e != Edge.None) return e;

        // 상단 바의 빈 곳 (버튼 위가 아닌 곳) = 이동
        Point inBar = TranslatePoint(p, TopBar);
        if (inBar.X >= 0 && inBar.Y >= 0 && inBar.X <= TopBar.ActualWidth && inBar.Y <= TopBar.ActualHeight)
            return Edge.Move;
        return Edge.None;
    }

    private static Cursor? CursorFor(Edge e) => e switch
    {
        Edge.Move => Cursors.SizeAll,
        Edge.Left or Edge.Right => Cursors.SizeWE,
        Edge.Top or Edge.Bottom => Cursors.SizeNS,
        Edge.Left | Edge.Top or Edge.Right | Edge.Bottom => Cursors.SizeNWSE,
        Edge.Right | Edge.Top or Edge.Left | Edge.Bottom => Cursors.SizeNESW,
        _ => null,
    };

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag is null) Cursor = CursorFor(HitTest(e.GetPosition(this)));
        else UpdateDrag();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Pinner is null || _clickThrough is null) return;

        Edge edge = HitTest(e.GetPosition(this));
        if (edge == Edge.None) return; // 칸·할 일 클릭은 각 요소가 처리

        GetCursorPos(out POINT cursor);
        _drag = new DragState(edge, cursor, _cal, PanelPx, _panelLeft);
        _clickThrough.SetCaptured(true);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        EndDrag();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag();
    }

    private void UpdateDrag()
    {
        if (_drag is not { } d) return;
        GetCursorPos(out POINT now);
        int dx = now.X - d.StartCursor.X, dy = now.Y - d.StartCursor.Y;
        RECT s = d.StartCal;

        if (d.Edge == Edge.Move)
        {
            // 크기는 현재 값 (DPI가 다른 모니터로 넘어가며 WPF가 크기를 바꾼 경우 존중 — PoC 16번)
            RECT win = Pinner!.GetScreenBounds();
            int calW = win.Width - PanelPx, calH = win.Height;
            int x = s.Left + dx, y = s.Top + dy;
            _cal = new RECT(x, y, x + calW, y + calH);
            ApplyBounds(recomputeSide: false);
            return;
        }

        double scale = DpiScale;
        int minW = (int)(MinCalWidthDip * scale), minH = (int)(MinCalHeightDip * scale);
        bool open = d.StartPanelPx > 0;
        // 패널 바깥쪽 가장자리 = 패널 너비 조절
        bool panelEdge = open && (d.PanelLeft ? d.Edge.HasFlag(Edge.Left) : d.Edge.HasFlag(Edge.Right));

        int l = s.Left, t = s.Top, r = s.Right, b = s.Bottom;
        if (panelEdge)
        {
            int p = d.StartPanelPx + (d.PanelLeft ? -dx : dx);
            p = Math.Clamp(p, (int)(TaskPanelSettings.MinWidth * scale), (int)(600 * scale));
            _settings.TaskPanel.Width = Math.Round(p / scale);
        }
        if (d.Edge.HasFlag(Edge.Left) && !(panelEdge && d.PanelLeft)) l = Math.Min(s.Left + dx, r - minW);
        if (d.Edge.HasFlag(Edge.Right) && !(panelEdge && !d.PanelLeft)) r = Math.Max(s.Right + dx, l + minW);
        if (d.Edge.HasFlag(Edge.Top)) t = Math.Min(s.Top + dy, b - minH);
        if (d.Edge.HasFlag(Edge.Bottom)) b = Math.Max(s.Bottom + dy, t + minH);

        _cal = new RECT(l, t, r, b);
        ApplyBounds(recomputeSide: false);
    }

    private void EndDrag()
    {
        if (_drag is null) return;
        _drag = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        _clickThrough?.SetCaptured(false);
        SavePlacement();
        AppLog.Info($"위치 저장: 달력 {_cal}, 패널 {_settings.TaskPanel.Width}dip");
    }

    // ------------------------------------------------------------------ 칸·할 일 클릭

    private void OnCellClick(object sender, MouseButtonEventArgs e)
    {
        if (_drag is not null || sender is not FrameworkElement { DataContext: DayCellViewModel cell }) return;
        e.Handled = true;
        // 편집 창이 열려 있으면 칸을 눌러도 아무 창도 새로 열지 않고 편집 창만 앞으로
        if (_vm.FocusOpenEditor?.Invoke() == true) return;
        // 할 일 막대의 ☐ 부분 → 완료 전환, 그 밖 → 그날 목록
        var (item, onCheck) = Events.HitTest(e.GetPosition(Events));
        if (onCheck && item?.Item.Task is { } task)
        {
            _vm.ToggleTaskCommand.Execute(task);
            return;
        }
        if (item is not null)
        {
            _vm.EditItem(item.Item, cell.Date);   // 막대 클릭 → 편집 창
            return;
        }
        var list = new DayListWindow(cell, _vm);   // 빈 곳 클릭 → 그날 목록
        list.Closed += (_, _) => MemoryTrimmer.TrimSoon(TimeSpan.FromSeconds(5));
        list.ShowNear();
    }

    /// <summary>할 일 패널의 제목 클릭 → 편집</summary>
    private void OnTaskRowClick(object sender, MouseButtonEventArgs e)
    {
        if (_drag is not null || sender is not FrameworkElement { DataContext: TaskRowViewModel row }) return;
        e.Handled = true;
        _vm.EditTask(row.Task);
    }

    // ------------------------------------------------------------------ 연·월 선택

    public static readonly DependencyProperty TitleFontSizeProperty = DependencyProperty.Register(
        nameof(TitleFontSize), typeof(double), typeof(WidgetWindow), new PropertyMetadata(16.0));

    /// <summary>상단 "2026년 12월" 글자 크기</summary>
    public double TitleFontSize
    {
        get => (double)GetValue(TitleFontSizeProperty);
        set => SetValue(TitleFontSizeProperty, value);
    }

    private int _yearPageStart;

    private void OnYearClick(object sender, RoutedEventArgs e)
    {
        _yearPageStart = _vm.ViewedMonth.Year - 4;
        var menu = NewPickerMenu(YearButton, columns: 3);
        FillYears(menu);
        menu.IsOpen = true;
    }

    /// <summary>연도 9개(3×3) + 위아래 9년씩 넘기기</summary>
    private void FillYears(ContextMenu menu)
    {
        menu.Items.Clear();
        menu.Items.Add(PickerItem("◀", () => { _yearPageStart -= 9; FillYears(menu); }, staysOpen: true));
        menu.Items.Add(PickerItem($"{_yearPageStart}~{_yearPageStart + 8}", () => { }, staysOpen: true, enabled: false));
        menu.Items.Add(PickerItem("▶", () => { _yearPageStart += 9; FillYears(menu); }, staysOpen: true));
        int today = DateTime.Today.Year;
        for (int y = _yearPageStart; y < _yearPageStart + 9; y++)
        {
            int year = y;
            var item = PickerItem($"{year}", () => _vm.SelectYearCommand.Execute(year));
            item.IsChecked = year == _vm.ViewedMonth.Year;
            if (year == today) item.FontWeight = FontWeights.Bold;
            menu.Items.Add(item);
        }
    }

    private void OnMonthClick(object sender, RoutedEventArgs e)
    {
        var menu = NewPickerMenu(MonthButton, columns: 4);
        var today = DateTime.Today;
        for (int m = 1; m <= 12; m++)
        {
            int month = m;
            var item = PickerItem($"{month}월", () => _vm.SelectMonthCommand.Execute(month));
            item.IsChecked = month == _vm.ViewedMonth.Month;
            if (month == today.Month && _vm.ViewedMonth.Year == today.Year) item.FontWeight = FontWeights.Bold;
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    /// <summary>격자 모양 선택 메뉴 (PoC 7번에서 검증한 ContextMenu 사용)</summary>
    private ContextMenu NewPickerMenu(UIElement target, int columns)
    {
        var panel = new FrameworkElementFactory(typeof(System.Windows.Controls.Primitives.UniformGrid));
        panel.SetValue(System.Windows.Controls.Primitives.UniformGrid.ColumnsProperty, columns);
        var menu = new ContextMenu
        {
            ItemsPanel = new ItemsPanelTemplate(panel),
            PlacementTarget = target,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
            FontSize = FontSize,
        };
        menu.Opened += (_, _) => _clickThrough?.SetMenuOpen(true);
        menu.Closed += (_, _) => _clickThrough?.SetMenuOpen(false);
        return menu;
    }

    private static MenuItem PickerItem(string header, Action action, bool staysOpen = false, bool enabled = true)
    {
        var item = new MenuItem
        {
            Header = header,
            StaysOpenOnClick = staysOpen,
            IsEnabled = enabled,
            HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        item.Click += (_, _) => action();
        return item;
    }

    // ------------------------------------------------------------------ 메뉴

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        OpenMenu();
        e.Handled = true;
    }

    private void OpenMenu()
    {
        if (_clickThrough is null) return;
        var menu = new ContextMenu();
        Add("지금 동기화", () => _vm.RefreshCommand.Execute(null));
        Add("오늘로 이동", () => _vm.GoTodayCommand.Execute(null));
        Add(_vm.IsTaskPanelOpen ? "할 일 패널 닫기" : "할 일 패널 열기", () => _vm.ToggleTaskPanelCommand.Execute(null));
        menu.Items.Add(new Separator());
        Add("일정 추가", () => _vm.AddEvent(_vm.DefaultNewDate));
        Add("할 일 추가", () => _vm.AddTaskOn(null));
        menu.Items.Add(new Separator());
        Add("설정…", _vm.OpenSettings);
        Add("사용법…", _vm.OpenHelp);
        Add("위젯 숨기기", () => SetUserHidden(true));
        Add("종료", () => ExitRequested?.Invoke());

        menu.Opened += (_, _) => _clickThrough.SetMenuOpen(true);
        menu.Closed += (_, _) => _clickThrough.SetMenuOpen(false);
        menu.PlacementTarget = this;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
        menu.IsOpen = true;

        MenuItem Add(string header, Action action)
        {
            var item = new MenuItem { Header = header };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _minuteTimer.Stop();
        _watcher?.Dispose();
        Pinner?.Dispose();
        base.OnClosed(e);
    }
}
