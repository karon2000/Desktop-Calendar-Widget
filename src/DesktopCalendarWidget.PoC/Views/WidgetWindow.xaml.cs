using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using DesktopCalendarWidget.PoC.Infrastructure;
using DesktopCalendarWidget.PoC.Shell;
using static DesktopCalendarWidget.PoC.Native.NativeMethods;

namespace DesktopCalendarWidget.PoC.Views;

public partial class WidgetWindow : Window
{
    private const double EdgeDip = 8;
    private const double MinWidthDip = 480;
    private const double MinHeightDip = 320;

    private readonly PocSettings _settings;
    private IntPtr _hwnd;
    private ClickThroughController? _clickThrough;
    private ModifierKeyWatcher? _watcher;
    private DragState? _drag;

    internal DesktopPinner? Pinner { get; private set; }
    internal ClickThroughController? ClickThrough => _clickThrough;
    internal ModifierKeyWatcher? Watcher => _watcher;

    /// <summary>사용자가 트레이에서 숨겼는지</summary>
    public bool UserHidden { get; private set; }

    public IntPtr Handle => _hwnd;

    public event Action? OpenStatusRequested;
    public event Action? ExitRequested;

    [Flags]
    private enum Edge { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, Move = 16 }

    private sealed record DragState(Edge Edge, POINT StartCursor, RECT StartRect);

    public WidgetWindow(PocSettings settings)
    {
        _settings = settings;
        InitializeComponent();
        BuildPlaceholderCells();
        UpdateTexts();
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

        _watcher = new ModifierKeyWatcher(_settings.Modifier, () =>
            IsVisible && !UserHidden ? Pinner.GetScreenBounds() : null);
        _watcher.Changed += () => _clickThrough.SetModifierActive(_watcher.ModifierDown && _watcher.CursorOver);
        _watcher.Start();

        // 위치 복원 → 고정 → DPI 변경이 반영된 뒤 한 번 더 위치 지정
        RECT target = WindowPlacementService.Resolve(_settings.Placement, Width, Height);
        Pinner.SetScreenBounds(target);
        Pinner.Pin();
        Dispatcher.BeginInvoke(() => Pinner.SetScreenBounds(target), System.Windows.Threading.DispatcherPriority.Loaded);

        PocLog.Info($"위젯 시작: 위치 {target}, DPI {GetDpiForWindow(_hwnd)}");
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case WM_MOUSEACTIVATE:
                handled = true;
                return new IntPtr(MA_NOACTIVATE);
            case WM_DISPLAYCHANGE:
                PocLog.Info("디스플레이 구성 변경 감지 → 위치 재확인");
                Dispatcher.BeginInvoke(() =>
                {
                    if (Pinner is null) return;
                    RECT r = WindowPlacementService.Resolve(_settings.Placement, Width, Height);
                    Pinner.SetScreenBounds(r);
                });
                break;
        }
        return Pinner?.WndProc(hwnd, msg, wParam, lParam, ref handled) ?? IntPtr.Zero;
    }

    // ------------------------------------------------------------------ 표시

    private void BuildPlaceholderCells()
    {
        Cells.Children.Clear();
        double a = Math.Clamp(_settings.BackgroundOpacity, 0, 1);
        var weekday = new SolidColorBrush(Color.FromArgb((byte)(a * 255), 0x2A, 0x7F, 0xA8));
        var weekend = new SolidColorBrush(Color.FromArgb((byte)(a * 255), 0xA0, 0x60, 0x3A));
        var line = new SolidColorBrush(Color.FromArgb(0x55, 0xFF, 0xFF, 0xFF));
        TitleBar.Background = new SolidColorBrush(Color.FromArgb((byte)(Math.Min(1, a + 0.15) * 255), 0x1F, 0x5F, 0x80));

        for (int i = 0; i < 35; i++)
        {
            int col = i % 7;
            var cell = new Border
            {
                Background = col is 0 or 6 ? weekend : weekday,
                BorderBrush = line,
                BorderThickness = new Thickness(0.5),
                Child = new TextBlock { Text = $"{i + 1}", Margin = new Thickness(4, 2, 0, 0) },
            };
            Cells.Children.Add(cell);
        }
    }

    private void UpdateTexts()
    {
        string combo = ModifierKeyWatcher.Describe(_settings.Modifier);
        TitleText.Text = "Desktop Calendar Widget — PoC";
        HelpLine1.Text = _clickThrough?.Mode is null or WidgetMode.PassThrough ? "클릭 통과 중" : "조작 모드";
        HelpLine2.Text = $"{combo}를 누른 채로: 위쪽 바 드래그 = 이동, 가장자리 = 크기 조절\n" +
                         "칸 클릭 = 입력 창 열기, 우클릭 = 메뉴";
        ModeBadge.Text = $"{_clickThrough?.Mode ?? WidgetMode.PassThrough}";
    }

    private void OnModeChanged(WidgetMode mode)
    {
        bool interactive = mode != WidgetMode.PassThrough;
        Frame.BorderBrush = interactive ? new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xC0)) : Brushes.Transparent;
        Handles.Visibility = interactive ? Visibility.Visible : Visibility.Collapsed;
        if (!interactive) Cursor = null;
        UpdateTexts();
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
            Pinner?.Pin();
        }
        PocLog.Info(hidden ? "위젯 숨김" : "위젯 표시");
    }

    public void ApplyModifier(ModifierCombo combo)
    {
        if (_watcher is not null) _watcher.Combo = combo;
        UpdateTexts();
    }

    public void ApplyOpacity() => BuildPlaceholderCells();

    // ------------------------------------------------------------------ 마우스 (조작 모드에서만 도달)

    private Edge HitTest(Point p)
    {
        if (p.Y <= TitleBar.ActualHeight && p.Y > EdgeDip &&
            p.X > EdgeDip && p.X < ActualWidth - EdgeDip)
            return Edge.Move;

        Edge e = Edge.None;
        if (p.X <= EdgeDip) e |= Edge.Left;
        if (p.X >= ActualWidth - EdgeDip) e |= Edge.Right;
        if (p.Y <= EdgeDip) e |= Edge.Top;
        if (p.Y >= ActualHeight - EdgeDip) e |= Edge.Bottom;
        return e;
    }

    private static Cursor CursorFor(Edge e) => e switch
    {
        Edge.Move => Cursors.SizeAll,
        Edge.Left or Edge.Right => Cursors.SizeWE,
        Edge.Top or Edge.Bottom => Cursors.SizeNS,
        Edge.Left | Edge.Top or Edge.Right | Edge.Bottom => Cursors.SizeNWSE,
        Edge.Right | Edge.Top or Edge.Left | Edge.Bottom => Cursors.SizeNESW,
        _ => Cursors.Hand,
    };

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_drag is null)
        {
            Cursor = CursorFor(HitTest(e.GetPosition(this)));
            return;
        }
        UpdateDrag();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (Pinner is null || _clickThrough is null) return;

        Edge edge = HitTest(e.GetPosition(this));
        if (edge == Edge.None)
        {
            OpenTestEditor();
            e.Handled = true;
            return;
        }

        GetCursorPos(out POINT cursor);
        _drag = new DragState(edge, cursor, Pinner.GetScreenBounds());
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
        if (_drag is null || Pinner is null) return;
        GetCursorPos(out POINT now);
        int dx = now.X - _drag.StartCursor.X;
        int dy = now.Y - _drag.StartCursor.Y;
        RECT s = _drag.StartRect;

        if (_drag.Edge == Edge.Move)
        {
            // 크기는 현재 값 사용 (DPI가 다른 모니터로 넘어가며 WPF가 크기를 바꾼 경우 존중)
            RECT cur = Pinner.GetScreenBounds();
            int x = s.Left + dx, y = s.Top + dy;
            Pinner.SetScreenBounds(new RECT(x, y, x + cur.Width, y + cur.Height));
            return;
        }

        double scale = GetDpiForWindow(_hwnd) / 96.0;
        int minW = (int)(MinWidthDip * scale), minH = (int)(MinHeightDip * scale);
        int l = s.Left, t = s.Top, r = s.Right, b = s.Bottom;
        if (_drag.Edge.HasFlag(Edge.Left)) l = Math.Min(s.Left + dx, r - minW);
        if (_drag.Edge.HasFlag(Edge.Right)) r = Math.Max(s.Right + dx, l + minW);
        if (_drag.Edge.HasFlag(Edge.Top)) t = Math.Min(s.Top + dy, b - minH);
        if (_drag.Edge.HasFlag(Edge.Bottom)) b = Math.Max(s.Bottom + dy, t + minH);
        Pinner.SetScreenBounds(new RECT(l, t, r, b));
    }

    private void EndDrag()
    {
        if (_drag is null) return;
        _drag = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        _clickThrough?.SetCaptured(false);
        SavePlacement();
    }

    public void SavePlacement()
    {
        if (Pinner is null) return;
        _settings.Placement = WindowPlacementService.Capture(Pinner.GetScreenBounds());
        _settings.Save();
        var p = _settings.Placement;
        PocLog.Info($"위치 저장: {p.MonitorDevice} +({p.X},{p.Y}) {p.Width}x{p.Height} @ {p.Dpi}dpi");
    }

    // ------------------------------------------------------------------ 우클릭 메뉴

    protected override void OnMouseRightButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseRightButtonUp(e);
        if (_clickThrough is null) return;

        var menu = new ContextMenu();
        AddItem(menu, "상태 창 열기", () => OpenStatusRequested?.Invoke());
        AddItem(menu, "입력 창 테스트", OpenTestEditor);
        menu.Items.Add(new Separator());
        AddItem(menu, "위젯 숨기기", () => SetUserHidden(true));
        AddItem(menu, "종료", () => ExitRequested?.Invoke());

        menu.Opened += (_, _) => { _clickThrough.SetMenuOpen(true); PocLog.Info("우클릭 메뉴 열림"); };
        menu.Closed += (_, _) => { _clickThrough.SetMenuOpen(false); PocLog.Info("우클릭 메뉴 닫힘"); };
        menu.PlacementTarget = this;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static MenuItem AddItem(ContextMenu menu, string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
        return item;
    }

    // ------------------------------------------------------------------ 편집 창 (별도 창) 테스트

    private void OpenTestEditor()
    {
        PocLog.Info("입력 창 열기 (별도 활성 창)");
        var editor = new TestEditorWindow();
        editor.Closed += (_, _) => MemoryTrimmer.TrimSoon(TimeSpan.FromSeconds(5));
        editor.Show();
        editor.Activate();
    }

    protected override void OnClosed(EventArgs e)
    {
        _watcher?.Dispose();
        Pinner?.Dispose();
        base.OnClosed(e);
    }
}
