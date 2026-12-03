using System;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using DesktopCalendarWidget.Infrastructure;
using static DesktopCalendarWidget.Native.NativeMethods;

namespace DesktopCalendarWidget.Shell;

/// <summary>
/// Shell_NotifyIcon 직접 호출 트레이 아이콘 (WinForms를 불러오지 않아 메모리 절약).
/// 메시지 창은 Explorer 재시작 브로드캐스트(TaskbarCreated)도 받아서 아이콘을 다시 등록한다.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = WM_APP + 1;

    private readonly HwndSource _window;
    private readonly uint _taskbarCreatedMsg;
    private NOTIFYICONDATA _data;
    private bool _added;

    public Func<ContextMenu>? MenuFactory { get; set; }
    public event Action? DoubleClicked;
    /// <summary>Explorer 재시작(작업 표시줄 다시 생성) 감지</summary>
    public event Action? TaskbarCreated;

    public TrayIcon(string tooltip)
    {
        // 브로드캐스트를 받으려면 보이지 않는 최상위 창이 필요 (메시지 전용 창은 못 받음)
        var p = new HwndSourceParameters("DesktopCalendarWidget.Tray")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)WS_POPUP),
            ExtendedWindowStyle = (int)WS_EX_TOOLWINDOW,
        };
        _window = new HwndSource(p);
        _window.AddHook(WndProc);
        _taskbarCreatedMsg = RegisterWindowMessage("TaskbarCreated");

        _data = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _window.Handle,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
            uCallbackMessage = CallbackMessage,
            hIcon = LoadIcon(IntPtr.Zero, new IntPtr(IDI_APPLICATION)),
            szTip = tooltip,
            szInfo = "",
            szInfoTitle = "",
        };
        Add();
    }

    private void Add()
    {
        _added = Shell_NotifyIcon(NIM_ADD, ref _data);
        if (!_added)
        {
            AppLog.Warn("트레이 아이콘 등록 실패 (작업 표시줄이 아직 없을 수 있음)");
            return;
        }
        _data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref _data);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_taskbarCreatedMsg != 0 && msg == (int)_taskbarCreatedMsg)
        {
            AppLog.Warn("Explorer 재시작 감지 (TaskbarCreated) → 트레이 아이콘 다시 등록");
            Add();
            TaskbarCreated?.Invoke();
            return IntPtr.Zero;
        }

        if (msg == CallbackMessage)
        {
            // NOTIFYICON_VERSION_4: 이벤트는 lParam 하위 워드
            int evt = (int)(lParam.ToInt64() & 0xFFFF);
            switch (evt)
            {
                case WM_CONTEXTMENU: // VERSION_4에서는 우클릭 시 이것만 처리 (WM_RBUTTONUP도 오므로 중복 방지)
                    ShowMenu();
                    handled = true;
                    break;
                case WM_LBUTTONDBLCLK:
                    DoubleClicked?.Invoke();
                    handled = true;
                    break;
            }
        }
        return IntPtr.Zero;
    }

    private void ShowMenu()
    {
        var menu = MenuFactory?.Invoke();
        if (menu is null) return;
        // 메뉴 바깥을 클릭하면 닫히도록 메시지 창을 전면으로 (트레이 메뉴의 알려진 요구 사항)
        SetForegroundWindow(_window.Handle);
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>알림 풍선 (Windows 10/11에서는 알림 센터 토스트로 표시)</summary>
    public void ShowBalloon(string title, string text, bool warning)
    {
        if (!_added) return;
        var data = _data;
        data.uFlags = NIF_INFO;
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = warning ? NIIF_WARNING : NIIF_INFO;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    public void Dispose()
    {
        if (_added) Shell_NotifyIcon(NIM_DELETE, ref _data);
        _added = false;
        _window.Dispose();
    }
}
