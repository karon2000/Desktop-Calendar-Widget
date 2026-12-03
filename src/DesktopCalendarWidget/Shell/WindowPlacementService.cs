using System;
using System.Collections.Generic;
using DesktopCalendarWidget.Core.Settings;
using DesktopCalendarWidget.Infrastructure;
using static DesktopCalendarWidget.Native.NativeMethods;

namespace DesktopCalendarWidget.Shell;

/// <summary>모니터 기준 위치 저장·복원 (설계 문서 §5.5)</summary>
internal static class WindowPlacementService
{
    public sealed record MonitorEntry(IntPtr Handle, string Device, RECT Bounds, RECT Work, bool IsPrimary, uint Dpi);

    public static List<MonitorEntry> GetMonitors()
    {
        var list = new List<MonitorEntry>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = GetMonitorInfoEx(h);
            list.Add(new MonitorEntry(h, mi.szDevice, mi.rcMonitor, mi.rcWork,
                (mi.dwFlags & MONITORINFOF_PRIMARY) != 0, GetMonitorDpi(h)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public static PlacementSettings Capture(RECT screenRect)
    {
        var center = new POINT { X = screenRect.Left + screenRect.Width / 2, Y = screenRect.Top + screenRect.Height / 2 };
        IntPtr mon = MonitorFromPoint(center, MONITOR_DEFAULTTONEAREST);
        var mi = GetMonitorInfoEx(mon);
        return new PlacementSettings
        {
            MonitorDevice = mi.szDevice,
            X = screenRect.Left - mi.rcMonitor.Left,
            Y = screenRect.Top - mi.rcMonitor.Top,
            Width = screenRect.Width,
            Height = screenRect.Height,
            Dpi = GetMonitorDpi(mon),
        };
    }

    /// <summary>저장된 모니터 → 없으면 주 모니터. 작업 영역 안으로 보정.</summary>
    public static RECT Resolve(PlacementSettings? saved, double defaultWidthDip, double defaultHeightDip)
    {
        var monitors = GetMonitors();
        MonitorEntry? target = null;
        if (saved is not null)
            target = monitors.Find(m => string.Equals(m.Device, saved.MonitorDevice, StringComparison.OrdinalIgnoreCase));

        bool fallback = target is null;
        target ??= monitors.Find(m => m.IsPrimary) ?? monitors[0];

        RECT work = target.Work;
        int x, y, w, h;
        if (saved is not null && saved.Width > 0 && saved.Height > 0)
        {
            double scale = saved.Dpi == 0 ? 1.0 : (double)target.Dpi / saved.Dpi;
            w = (int)Math.Round(saved.Width * scale);
            h = (int)Math.Round(saved.Height * scale);
            if (fallback)
            {
                x = work.Left + (work.Width - w) / 2;
                y = work.Top + (work.Height - h) / 2;
            }
            else
            {
                x = target.Bounds.Left + (int)Math.Round(saved.X * scale);
                y = target.Bounds.Top + (int)Math.Round(saved.Y * scale);
            }
        }
        else
        {
            double scale = target.Dpi / 96.0;
            w = (int)(defaultWidthDip * scale);
            h = (int)(defaultHeightDip * scale);
            x = work.Left + (work.Width - w) / 2;
            y = work.Top + (work.Height - h) / 2;
        }

        // 작업 영역 안으로 보정
        w = Math.Min(w, work.Width);
        h = Math.Min(h, work.Height);
        x = Math.Clamp(x, work.Left, work.Right - w);
        y = Math.Clamp(y, work.Top, work.Bottom - h);

        if (saved is not null && fallback)
            AppLog.Warn($"저장된 모니터 '{saved.MonitorDevice}' 없음 → 주 모니터 '{target.Device}'로 이동");

        return new RECT(x, y, x + w, y + h);
    }
}
