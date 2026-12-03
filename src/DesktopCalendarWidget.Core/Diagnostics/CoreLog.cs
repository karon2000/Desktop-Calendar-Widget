namespace DesktopCalendarWidget.Core.Diagnostics;

/// <summary>
/// Core에서 쓰는 로그 출구. 앱이 시작할 때 Serilog로 연결한다.
/// 규칙: 토큰, 일정·할 일 제목·내용은 절대 넘기지 않는다 (ID와 건수, HTTP 상태만).
/// </summary>
public static class CoreLog
{
    public static Action<string>? InfoSink { get; set; }
    public static Action<string>? WarnSink { get; set; }
    public static Action<string, Exception?>? ErrorSink { get; set; }

    internal static void Info(string message) => InfoSink?.Invoke(message);
    internal static void Warn(string message) => WarnSink?.Invoke(message);
    internal static void Error(string message, Exception? ex = null) => ErrorSink?.Invoke(message, ex);
}
