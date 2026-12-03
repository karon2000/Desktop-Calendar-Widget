using System;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using DesktopCalendarWidget.Infrastructure;
using static DesktopCalendarWidget.Native.NativeMethods;

namespace DesktopCalendarWidget.Shell;

/// <summary>
/// 바탕화면 고정 (설계 문서 §5.4, PoC 결과로 전략 B 확정).
///  - 최상위 창 유지 + 소유자 = Progman
///  - 항상 "z-order상 가장 위에 있는 바탕화면 창(Progman/WorkerW) 바로 위"
///    (평소엔 모든 앱 아래, Win+D 때는 바탕화면과 함께 위)
///  - Explorer가 재시작되면 Progman이 새로 만들어지므로, 상태 점검(CheckHealth)에서 감지해 다시 고정
/// </summary>
internal sealed class DesktopPinner : IDisposable
{
    private readonly IntPtr _hwnd;
    private readonly Func<bool> _shouldBeVisible;

    private IntPtr _progman;
    private IntPtr _winEventHook;
    private WinEventDelegate? _winEventProc; // GC 방지용 참조 보관
    private bool _bypassZOrder;
    private bool _waitingLogged;
    private IntPtr _lastFloor;

    public bool IsPinned => _progman != IntPtr.Zero;
    public string Description { get; private set; } = "-";
    public int RepinCount { get; private set; }

    public DesktopPinner(IntPtr hwnd, Func<bool> shouldBeVisible)
    {
        _hwnd = hwnd;
        _shouldBeVisible = shouldBeVisible;
    }

    // ------------------------------------------------------------------ 고정

    /// <summary>고정. Progman이 아직 없으면(Explorer 재시작 중) false — CheckHealth가 나중에 다시 시도.</summary>
    public bool Pin()
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
        {
            if (!_waitingLogged) AppLog.Warn("Progman 없음 (Explorer 시작 중?) → 나타나면 고정");
            _waitingLogged = true;
            _progman = IntPtr.Zero;
            Description = "Progman 대기 중";
            return false;
        }
        _waitingLogged = false;

        SetWindowLong(_hwnd, GWLP_HWNDPARENT, progman);
        _progman = progman;

        if (_winEventHook == IntPtr.Zero)
        {
            _winEventProc = OnForegroundChanged;
            _winEventHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero,
                _winEventProc, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            if (_winEventHook == IntPtr.Zero) AppLog.Warn("SetWinEventHook 실패");
        }

        Description = $"소유자 = Progman 0x{progman.ToInt64():X}";
        AppLog.Info($"바탕화면 고정: {Description}");
        ReassertZOrder("고정");
        return true;
    }

    /// <summary>고정 해제 (설정에서 "바탕화면에 고정"을 끈 경우)</summary>
    public void Unpin()
    {
        Dispose();
        SetWindowLong(_hwnd, GWLP_HWNDPARENT, IntPtr.Zero);
        _progman = IntPtr.Zero;
        Description = "고정 안 함";
        AppLog.Info("바탕화면 고정 해제");
    }

    /// <summary>
    /// 2초마다 호출. Explorer 재시작으로 Progman이 바뀌었거나 소유자를 잃었으면 다시 고정하고,
    /// 숨겨졌으면 다시 표시한다.
    /// </summary>
    public void CheckHealth()
    {
        IntPtr progman = FindWindow("Progman", null);
        if (progman == IntPtr.Zero)
        {
            if (!_waitingLogged) AppLog.Warn("Progman 사라짐 (Explorer 종료/재시작 중)");
            _waitingLogged = true;
            _progman = IntPtr.Zero;
            Description = "Progman 대기 중";
            return;
        }

        IntPtr owner = GetWindow(_hwnd, GW_OWNER);
        if (progman != _progman || owner != progman)
        {
            RepinCount++;
            AppLog.Warn($"다시 고정 #{RepinCount}: Progman 0x{_progman.ToInt64():X} → 0x{progman.ToInt64():X}, " +
                        $"현재 소유자 0x{owner.ToInt64():X}");
            Pin();
            return;
        }

        if (_shouldBeVisible() && (!IsWindowVisible(_hwnd) || IsIconic(_hwnd)))
        {
            AppLog.Warn("위젯이 숨겨져 있음 → 다시 표시");
            ReassertZOrder("상태 점검");
        }
    }

    // ------------------------------------------------------------------ z-order 규칙

    private IntPtr ComputeInsertAfter(out bool inPlace, out IntPtr floor)
    {
        inPlace = false;
        IntPtr found = IntPtr.Zero;
        EnumWindows((top, _) =>
        {
            if (top == _hwnd) return true;
            if (IsWindowVisible(top) && ClassNameOf(top) is "Progman" or "WorkerW")
            {
                found = top;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        floor = found;

        if (found == IntPtr.Zero) return HWND_BOTTOM;

        IntPtr prev = GetWindow(found, GW_HWNDPREV);
        if (prev == _hwnd)
        {
            inPlace = true;
            return prev;
        }
        if (prev == IntPtr.Zero || (GetWindowLong(prev, GWL_EXSTYLE) & WS_EX_TOPMOST) != 0)
            return HWND_TOP;
        return prev; // prev 아래 = 바탕화면 창 바로 위
    }

    private void ReassertZOrder(string reason)
    {
        if (!_shouldBeVisible()) return;

        if (!IsWindowVisible(_hwnd) || IsIconic(_hwnd))
            ShowWindow(_hwnd, SW_SHOWNA);

        IntPtr after = ComputeInsertAfter(out bool inPlace, out IntPtr floor);
        if (floor != _lastFloor)
        {
            AppLog.Info($"{reason}: 기준 바탕화면 창 = {ClassNameOf(floor)} 0x{floor.ToInt64():X}");
            _lastFloor = floor;
        }
        if (inPlace) return;

        _bypassZOrder = true;
        try
        {
            SetWindowPos(_hwnd, after, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        }
        finally
        {
            _bypassZOrder = false;
        }
    }

    private void OnForegroundChanged(IntPtr hook, uint evt, IntPtr fg, int idObject, int idChild, uint thread, uint time)
    {
        if (fg == IntPtr.Zero || !IsPinned) return;

        ReassertZOrder("전면 창 변경");
        // Explorer가 z-order를 늦게 바꾸는 경우를 대비해 한 번 더
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            ReassertZOrder("250ms 후 재확인");
        };
        timer.Start();
    }

    /// <summary>위젯 창의 HwndSource 훅에서 호출</summary>
    public IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_WINDOWPOSCHANGING && IsPinned && !_bypassZOrder)
        {
            // 다른 누군가(Explorer, WPF 등)가 위젯의 z-order를 바꾸려 하면 규칙 위치로 바꿔 끼움
            var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((pos.flags & SWP_NOZORDER) == 0)
            {
                IntPtr after = ComputeInsertAfter(out bool inPlace, out _);
                if (inPlace) pos.flags |= SWP_NOZORDER;
                else pos.hwndInsertAfter = after;
                Marshal.StructureToPtr(pos, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    // ------------------------------------------------------------------ 위치 (화면 좌표, 물리 픽셀)

    public RECT GetScreenBounds()
    {
        GetWindowRect(_hwnd, out RECT r);
        return r;
    }

    public void SetScreenBounds(RECT r) =>
        SetWindowPos(_hwnd, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, SWP_NOACTIVATE | SWP_NOZORDER);

    public void Dispose()
    {
        if (_winEventHook != IntPtr.Zero)
        {
            UnhookWinEvent(_winEventHook);
            _winEventHook = IntPtr.Zero;
        }
    }
}
