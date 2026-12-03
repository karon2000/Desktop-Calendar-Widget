using System.Globalization;

namespace DesktopCalendarWidget.Core.Calendar;

public enum WeekNumberRule
{
    /// <summary>ISO 8601: 월요일 시작, 그해 첫 목요일이 있는 주가 1주</summary>
    Iso8601,
    /// <summary>1월 1일이 있는 주가 1주 (주 시작 요일은 설정값)</summary>
    FirstDay,
}

public static class WeekNumberService
{
    /// <summary>달력 한 줄(7일)의 주차. rowStart = 그 줄의 첫 날.</summary>
    public static int ForRow(DateOnly rowStart, DayOfWeek firstDayOfWeek, WeekNumberRule rule)
    {
        if (rule == WeekNumberRule.Iso8601)
        {
            // 줄 안의 목요일 기준 → 일요일 시작 달력에서도 ISO 주차와 일치 (월~일 중 목요일은 하나)
            int offset = ((int)DayOfWeek.Thursday - (int)rowStart.DayOfWeek + 7) % 7;
            return ISOWeek.GetWeekOfYear(rowStart.AddDays(offset).ToDateTime(TimeOnly.MinValue));
        }

        // 줄의 마지막 날 기준 → 12/28~1/3 같은 줄이 1주가 됨
        DateTime last = rowStart.AddDays(6).ToDateTime(TimeOnly.MinValue);
        return CultureInfo.InvariantCulture.Calendar.GetWeekOfYear(last, CalendarWeekRule.FirstDay, firstDayOfWeek);
    }
}
