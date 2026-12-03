using System;
using System.Diagnostics;
using System.Windows.Threading;
using static DesktopCalendarWidget.PoC.Native.NativeMethods;

namespace DesktopCalendarWidget.PoC.Infrastructure;

/// <summary>
/// 시작 직후나 창을 닫은 뒤 한 번 정리: 관리 힙 압축 + 작업 집합 반환.
/// 시작할 때만 쓰인 메모리(XAML 해석, JIT 등)를 OS에 돌려준다.
/// 다시 필요한 페이지는 OS가 필요할 때 다시 올리므로 기능에는 영향 없음.
/// </summary>
internal static class MemoryTrimmer
{
    private static DispatcherTimer? _pending;

    public static void TrimSoon(TimeSpan delay)
    {
        _pending?.Stop();
        _pending = new DispatcherTimer { Interval = delay };
        _pending.Tick += (_, _) =>
        {
            _pending?.Stop();
            _pending = null;
            Trim();
        };
        _pending.Start();
    }

    public static void Trim()
    {
        using var p = Process.GetCurrentProcess();
        long before = p.WorkingSet64;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
        p.Refresh();
        PocLog.Info($"메모리 정리: 작업 집합 {before / 1048576}MB → {p.WorkingSet64 / 1048576}MB, " +
                    $"전용 {p.PrivateMemorySize64 / 1048576}MB, 관리 힙 {GC.GetTotalMemory(false) / 1048576}MB");
    }
}
