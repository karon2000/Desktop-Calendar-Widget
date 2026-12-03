using System.Globalization;
using System.Text;

namespace DesktopCalendarWidget.Core.Editing;

public enum RepeatFrequency { None, Daily, Weekly, Monthly, Yearly, Custom }

/// <summary>
/// 편집 창에서 다루는 반복 규칙 (설계 §7.4: 없음/매일/매주/매월/매년 + 종료: 없음/날짜/횟수).
/// 구글에서 만든 복잡한 규칙(격주 여러 요일, 매월 둘째 화요일 등)은 Custom으로 두고 원문을 그대로 유지.
/// </summary>
public sealed record RepeatRule(RepeatFrequency Frequency, int Interval = 1, DateOnly? Until = null, int? Count = null, string? Raw = null)
{
    public static RepeatRule None { get; } = new(RepeatFrequency.None);

    private static readonly string[] Days = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

    // ------------------------------------------------------------------ 읽기

    /// <summary>구글 recurrence 줄 목록에서 RRULE을 읽음</summary>
    public static RepeatRule Parse(IReadOnlyList<string>? recurrence, DateTime start)
    {
        string? line = recurrence?.FirstOrDefault(l => l.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase));
        if (line is null) return None;

        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string p in line[6..].Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = p.IndexOf('=');
            if (eq > 0) parts[p[..eq]] = p[(eq + 1)..];
        }
        var custom = new RepeatRule(RepeatFrequency.Custom, Raw: line);

        RepeatFrequency freq = parts.GetValueOrDefault("FREQ")?.ToUpperInvariant() switch
        {
            "DAILY" => RepeatFrequency.Daily,
            "WEEKLY" => RepeatFrequency.Weekly,
            "MONTHLY" => RepeatFrequency.Monthly,
            "YEARLY" => RepeatFrequency.Yearly,
            _ => RepeatFrequency.Custom,
        };
        if (freq == RepeatFrequency.Custom) return custom;

        int interval = 1;
        if (parts.TryGetValue("INTERVAL", out var iv) && (!int.TryParse(iv, out interval) || interval < 1)) return custom;

        // 편집 창이 그대로 다시 만들 수 있는 규칙만 단순 규칙으로 취급
        foreach (var key in parts.Keys)
        {
            switch (key.ToUpperInvariant())
            {
                case "FREQ" or "INTERVAL" or "UNTIL" or "COUNT" or "WKST":
                    break;
                case "BYDAY" when freq == RepeatFrequency.Weekly && parts[key].Equals(Days[(int)start.DayOfWeek], StringComparison.OrdinalIgnoreCase):
                    break;
                case "BYMONTHDAY" when freq == RepeatFrequency.Monthly && parts[key] == start.Day.ToString(CultureInfo.InvariantCulture):
                    break;
                case "BYMONTH" when freq == RepeatFrequency.Yearly && parts[key] == start.Month.ToString(CultureInfo.InvariantCulture):
                    break;
                default:
                    return custom;
            }
        }

        DateOnly? until = null;
        if (parts.TryGetValue("UNTIL", out var u))
        {
            until = ParseUntil(u);
            if (until is null) return custom;
        }
        int? count = null;
        if (parts.TryGetValue("COUNT", out var c))
        {
            if (!int.TryParse(c, out int n) || n < 1) return custom;
            count = n;
        }
        return new RepeatRule(freq, interval, until, count);
    }

    /// <summary>"20270120" 또는 "20270120T145959Z" → 현지 날짜</summary>
    internal static DateOnly? ParseUntil(string s)
    {
        if (s.Length == 8 && DateOnly.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            return d;
        if (DateTime.TryParseExact(s, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var t))
            return DateOnly.FromDateTime(t.ToLocalTime());
        return null;
    }

    // ------------------------------------------------------------------ 쓰기

    /// <summary>"RRULE:…" 한 줄. 반복 없음이면 null</summary>
    public string? ToRRule(DateTime start, bool allDay)
    {
        if (Frequency == RepeatFrequency.None) return null;
        if (Frequency == RepeatFrequency.Custom) return Raw;

        var sb = new StringBuilder("RRULE:FREQ=");
        sb.Append(Frequency switch
        {
            RepeatFrequency.Daily => "DAILY",
            RepeatFrequency.Weekly => "WEEKLY",
            RepeatFrequency.Monthly => "MONTHLY",
            _ => "YEARLY",
        });
        if (Frequency == RepeatFrequency.Weekly) sb.Append(";BYDAY=").Append(Days[(int)start.DayOfWeek]);
        if (Interval > 1) sb.Append(";INTERVAL=").Append(Interval);
        if (Until is { } u) sb.Append(";UNTIL=").Append(FormatUntil(u, allDay));
        else if (Count is { } c) sb.Append(";COUNT=").Append(c);
        return sb.ToString();
    }

    /// <summary>종일: 날짜. 시간 일정: 그날 끝(현지 23:59:59)을 UTC로</summary>
    internal static string FormatUntil(DateOnly until, bool allDay) => allDay
        ? until.ToString("yyyyMMdd", CultureInfo.InvariantCulture)
        : until.AddDays(1).ToDateTime(TimeOnly.MinValue).AddSeconds(-1).ToUniversalTime()
            .ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    /// <summary>원본의 RRULE 줄만 바꾸고 EXDATE 등은 유지. 반복 없음이면 빈 목록 (반복 해제)</summary>
    public static IReadOnlyList<string> Merge(IReadOnlyList<string> original, string? rrule)
    {
        if (rrule is null) return Array.Empty<string>();
        var result = original.Where(l => !l.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase)).ToList();
        result.Insert(0, rrule);
        return result;
    }

    /// <summary>
    /// "이 일정 및 이후": 원본 반복을 이 회차 직전에서 끝냄.
    /// 종일 → UNTIL=전날, 시간 일정 → UNTIL=회차 시작 1초 전(UTC). COUNT는 UNTIL과 함께 쓸 수 없어 제거.
    /// </summary>
    public static IReadOnlyList<string> EndBefore(IReadOnlyList<string> recurrence, DateTime occurrenceStart, bool allDay)
    {
        string until = allDay
            ? DateOnly.FromDateTime(occurrenceStart).AddDays(-1).ToString("yyyyMMdd", CultureInfo.InvariantCulture)
            : occurrenceStart.AddSeconds(-1).ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

        return recurrence.Select(line =>
        {
            if (!line.StartsWith("RRULE:", StringComparison.OrdinalIgnoreCase)) return line;
            var parts = line[6..].Split(';', StringSplitOptions.RemoveEmptyEntries)
                .Where(p => !p.StartsWith("UNTIL=", StringComparison.OrdinalIgnoreCase) &&
                            !p.StartsWith("COUNT=", StringComparison.OrdinalIgnoreCase))
                .Append("UNTIL=" + until);
            return "RRULE:" + string.Join(';', parts);
        }).ToList();
    }

    // ------------------------------------------------------------------ 표시

    public string Describe(DateTime start)
    {
        string body = Frequency switch
        {
            RepeatFrequency.None => "반복 안 함",
            RepeatFrequency.Daily => Interval > 1 ? $"{Interval}일마다" : "매일",
            RepeatFrequency.Weekly => (Interval > 1 ? $"{Interval}주마다 " : "매주 ") + CultureInfo.GetCultureInfo("ko-KR").DateTimeFormat.GetDayName(start.DayOfWeek),
            RepeatFrequency.Monthly => (Interval > 1 ? $"{Interval}개월마다 " : "매월 ") + $"{start.Day}일",
            RepeatFrequency.Yearly => (Interval > 1 ? $"{Interval}년마다 " : "매년 ") + $"{start.Month}월 {start.Day}일",
            _ => "사용자 지정 반복",
        };
        if (Until is { } u) body += $", {u.Year}.{u.Month}.{u.Day}까지";
        else if (Count is { } c) body += $", {c}회";
        return body;
    }
}
