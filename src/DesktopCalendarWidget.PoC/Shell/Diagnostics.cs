using System;
using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using static DesktopCalendarWidget.PoC.Native.NativeMethods;

namespace DesktopCalendarWidget.PoC.Shell;

/// <summary>검증 결과 보고용 정보 수집</summary>
internal static class Diagnostics
{
    public static string WindowsVersion()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string product = key?.GetValue("ProductName") as string ?? "Windows";
            string display = key?.GetValue("DisplayVersion") as string ?? "";
            string build = key?.GetValue("CurrentBuildNumber") as string ?? "";
            object? ubr = key?.GetValue("UBR");
            int buildNo = int.TryParse(build, out int b) ? b : 0;
            // 레지스트리 ProductName은 Windows 11에서도 "Windows 10"으로 나옴 → 빌드 번호로 보정
            if (buildNo >= 22000) product = product.Replace("Windows 10", "Windows 11");
            return $"{product} {display} (빌드 {build}.{ubr})";
        }
        catch
        {
            return Environment.OSVersion.VersionString;
        }
    }

    /// <summary>바탕화면 관련 창 구조 (Progman, WorkerW, SHELLDLL_DefView)</summary>
    public static string DumpDesktopTree()
    {
        var sb = new StringBuilder();
        int index = 0;
        EnumWindows((top, _) =>
        {
            index++;
            string cls = ClassNameOf(top);
            if (cls is "Progman" or "WorkerW")
            {
                GetWindowRect(top, out RECT r);
                sb.AppendLine($"[z={index}] {cls} 0x{top.ToInt64():X} 보임={IsWindowVisible(top)} {r}");
                EnumChildWindows(top, (child, _) =>
                {
                    if (GetParent(child) == top)
                    {
                        GetWindowRect(child, out RECT cr);
                        sb.AppendLine($"    └ {ClassNameOf(child)} 0x{child.ToInt64():X} 보임={IsWindowVisible(child)} {cr}");
                    }
                    return true;
                }, IntPtr.Zero);
            }
            return true;
        }, IntPtr.Zero);
        return sb.Length == 0 ? "(바탕화면 창을 찾지 못함)" : sb.ToString();
    }
}

/// <summary>프로세스 CPU·메모리 측정</summary>
internal sealed class ResourceMeter
{
    private readonly Process _process = Process.GetCurrentProcess();
    private TimeSpan _lastCpu;
    private DateTime _lastAt;

    public ResourceMeter()
    {
        _lastCpu = _process.TotalProcessorTime;
        _lastAt = DateTime.UtcNow;
    }

    public (double CpuPercent, double WorkingSetMb, double PrivateMb) Sample()
    {
        _process.Refresh();
        TimeSpan cpu = _process.TotalProcessorTime;
        DateTime now = DateTime.UtcNow;
        double elapsedMs = (now - _lastAt).TotalMilliseconds;
        double cpuPercent = elapsedMs <= 0 ? 0 :
            (cpu - _lastCpu).TotalMilliseconds / (elapsedMs * Environment.ProcessorCount) * 100.0;
        _lastCpu = cpu;
        _lastAt = now;
        return (cpuPercent, _process.WorkingSet64 / 1048576.0, _process.PrivateMemorySize64 / 1048576.0);
    }
}
