using System;
using System.IO;

namespace DesktopCalendarWidget.PoC.Infrastructure;

/// <summary>간단한 로그: 상태 창 표시 + %AppData%\DesktopCalendarWidget\logs\poc-yyyyMMdd.log</summary>
internal static class PocLog
{
    private static readonly object Gate = new();

    private static readonly System.Collections.Generic.Queue<string> RecentLines = new();

    public static event Action<string>? Added;

    /// <summary>최근 300줄 (상태 창을 다시 열 때 표시)</summary>
    public static string[] Recent()
    {
        lock (Gate) return RecentLines.ToArray();
    }

    public static string LogDirectory => Path.Combine(AppPaths.DataDirectory, "logs");

    public static void Info(string message) => Write("INF", message);
    public static void Warn(string message) => Write("WRN", message);
    public static void Error(string message, Exception? ex = null) =>
        Write("ERR", ex is null ? message : $"{message} — {ex.GetType().Name}: {ex.Message}");

    private static void Write(string level, string message)
    {
        string line = $"{DateTime.Now:HH:mm:ss.fff} [{level}] {message}";
        lock (Gate)
        {
            RecentLines.Enqueue(line);
            while (RecentLines.Count > 300) RecentLines.Dequeue();
            try
            {
                Directory.CreateDirectory(LogDirectory);
                File.AppendAllText(Path.Combine(LogDirectory, $"poc-{DateTime.Now:yyyyMMdd}.log"),
                    line + Environment.NewLine);
            }
            catch
            {
                // 로그 실패로 앱이 멈추면 안 됨
            }
        }
        Added?.Invoke(line);
    }
}

internal static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopCalendarWidget");
}
