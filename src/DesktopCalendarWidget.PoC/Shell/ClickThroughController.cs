using System;
using DesktopCalendarWidget.PoC.Infrastructure;
using static DesktopCalendarWidget.PoC.Native.NativeMethods;

namespace DesktopCalendarWidget.PoC.Shell;

public enum WidgetMode
{
    /// <summary>클릭 통과 (WS_EX_TRANSPARENT 켬)</summary>
    PassThrough,
    /// <summary>수정키 + 커서가 위젯 위</summary>
    Interactive,
    /// <summary>이동/리사이즈 드래그 중 — 수정키를 떼도 유지</summary>
    Captured,
    /// <summary>우클릭 메뉴가 열려 있음</summary>
    MenuOpen,
}

/// <summary>설계 문서 §4 상태 머신. WS_EX_TRANSPARENT를 켜고 끈다.</summary>
internal sealed class ClickThroughController
{
    private readonly IntPtr _hwnd;
    private bool _modifierActive;
    private bool _captured;
    private bool _menuOpen;

    public WidgetMode Mode { get; private set; } = WidgetMode.PassThrough;
    public DateTime LastSwitchAt { get; private set; }
    public event Action<WidgetMode>? ModeChanged;

    public ClickThroughController(IntPtr hwnd)
    {
        _hwnd = hwnd;
        ApplyTransparent(true);
    }

    public void SetModifierActive(bool value) { _modifierActive = value; Recompute(); }
    public void SetCaptured(bool value) { _captured = value; Recompute(); }
    public void SetMenuOpen(bool value) { _menuOpen = value; Recompute(); }

    private void Recompute()
    {
        WidgetMode next =
            _captured ? WidgetMode.Captured :
            _menuOpen ? WidgetMode.MenuOpen :
            _modifierActive ? WidgetMode.Interactive :
            WidgetMode.PassThrough;

        if (next == Mode) return;

        bool wasPassThrough = Mode == WidgetMode.PassThrough;
        bool isPassThrough = next == WidgetMode.PassThrough;
        if (wasPassThrough != isPassThrough)
            ApplyTransparent(isPassThrough);

        PocLog.Info($"상태: {Mode} → {next}");
        Mode = next;
        LastSwitchAt = DateTime.Now;
        ModeChanged?.Invoke(next);
    }

    private void ApplyTransparent(bool transparent)
    {
        long ex = GetWindowLong(_hwnd, GWL_EXSTYLE);
        long updated = transparent ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        if (updated == ex) return;
        SetWindowLong(_hwnd, GWL_EXSTYLE, new IntPtr(updated));
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SWP_FRAMECHANGED | SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
    }
}
