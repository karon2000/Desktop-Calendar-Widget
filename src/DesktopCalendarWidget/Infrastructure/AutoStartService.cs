using System;
using System.IO;
using Microsoft.Win32;

namespace DesktopCalendarWidget.Infrastructure;

/// <summary>
/// Windows 시작 시 자동 실행: HKCU\Software\Microsoft\Windows\CurrentVersion\Run (관리자 권한 불필요).
/// 실행 파일을 옮기면 다음 실행 때 경로를 새로 씀. 로그에는 경로(사용자 이름 포함)를 남기지 않음.
/// </summary>
internal static class AutoStartService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string ValueName = "DesktopCalendarWidget";

    private static string? ExePath => Environment.ProcessPath;

    /// <summary>압축 파일을 풀지 않고 실행해 임시 폴더에서 돌고 있으면 등록하지 않음</summary>
    public static bool IsRunningFromTemp =>
        ExePath is { } p && p.StartsWith(Path.GetTempPath(), StringComparison.OrdinalIgnoreCase);

    /// <summary>작업 관리자 "시작 프로그램"에서 사용 안 함으로 바꿨는지</summary>
    public static bool IsDisabledInTaskManager
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(ApprovedKey);
                return key?.GetValue(ValueName) is byte[] { Length: > 0 } b && (b[0] & 1) == 1;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    public static void Apply(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            string? current = key.GetValue(ValueName) as string;
            if (enabled)
            {
                if (ExePath is null) return;
                if (IsRunningFromTemp)
                {
                    AppLog.Warn("임시 폴더에서 실행 중 → 자동 실행 등록 안 함");
                    return;
                }
                string command = $"\"{ExePath}\"";
                if (string.Equals(current, command, StringComparison.OrdinalIgnoreCase)) return;
                key.SetValue(ValueName, command);
                AppLog.Info(current is null ? "자동 실행 등록" : "자동 실행 경로 갱신");
            }
            else if (current is not null)
            {
                key.DeleteValue(ValueName, throwOnMissingValue: false);
                AppLog.Info("자동 실행 해제");
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("자동 실행 설정 실패", ex);
        }
    }
}
