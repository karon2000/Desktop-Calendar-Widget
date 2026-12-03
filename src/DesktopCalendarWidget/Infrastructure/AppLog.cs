using System;
using System.IO;
using Serilog;
using Serilog.Core;

namespace DesktopCalendarWidget.Infrastructure;

/// <summary>
/// 로그: %AppData%\DesktopCalendarWidget\logs\app-yyyyMMdd.log (일 단위, 7일 보관).
/// 일정·할 일 제목, 토큰 등 개인 정보는 기록 금지 — ID와 건수만.
/// </summary>
internal static class AppLog
{
    private static Logger? _logger;

    public static string LogDirectory => Path.Combine(AppPaths.DataDirectory, "logs");

    public static void Initialize()
    {
        _logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.File(Path.Combine(LogDirectory, "app-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 7,
                outputTemplate: "{Timestamp:HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    public static void Info(string message) => _logger?.Information(message);
    public static void Warn(string message) => _logger?.Warning(message);
    public static void Error(string message, Exception? ex = null) => _logger?.Error(ex, message);

    public static void Close() => _logger?.Dispose();
}

internal static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DesktopCalendarWidget");
}
