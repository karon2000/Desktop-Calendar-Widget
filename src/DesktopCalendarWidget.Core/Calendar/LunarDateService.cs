using System.Globalization;

namespace DesktopCalendarWidget.Core.Calendar;

/// <summary>음력 날짜. Month는 1~12 (윤달이면 IsLeap = true, Month는 그 앞 달 번호).</summary>
public readonly record struct LunarDate(int Year, int Month, int Day, bool IsLeap)
{
    /// <summary>화면 표시 형식: "(음)7.18", 윤달은 "(음)윤6.1"</summary>
    public string Format() => $"(음){(IsLeap ? "윤" : "")}{Month}.{Day}";
}

/// <summary>
/// 양력 ↔ 음력 변환. .NET 내장 <see cref="KoreanLunisolarCalendar"/>(한국천문연구원 기준 표) 사용.
/// 지원 범위 밖(약 2050년 이후)이면 null.
/// </summary>
public static class LunarDateService
{
    private static readonly KoreanLunisolarCalendar Cal = new();

    public static DateOnly MinSupported { get; } = DateOnly.FromDateTime(Cal.MinSupportedDateTime);
    public static DateOnly MaxSupported { get; } = DateOnly.FromDateTime(Cal.MaxSupportedDateTime);

    public static LunarDate? ToLunar(DateOnly date)
    {
        if (date < MinSupported || date > MaxSupported) return null;

        DateTime dt = date.ToDateTime(TimeOnly.MinValue);
        int year = Cal.GetYear(dt);
        int index = Cal.GetMonth(dt);   // 윤달이 있는 해는 13개 달, 윤달 뒤 달은 번호가 1씩 밀림
        int day = Cal.GetDayOfMonth(dt);
        int leap = Cal.GetLeapMonth(year); // 윤달의 위치 (0 = 윤달 없음). 예: 7 → 7번째 달이 윤6월

        if (leap == 0 || index < leap) return new LunarDate(year, index, day, false);
        if (index == leap) return new LunarDate(year, index - 1, day, true);
        return new LunarDate(year, index - 1, day, false);
    }

    /// <summary>음력 → 양력. 해당 날이 없으면(윤달이 없는 해의 윤달 등) null.</summary>
    public static DateOnly? ToSolar(int lunarYear, int month, int day, bool isLeap = false)
    {
        try
        {
            int leap = Cal.GetLeapMonth(lunarYear);
            int index;
            if (isLeap)
            {
                if (leap == 0 || leap - 1 != month) return null;
                index = leap;
            }
            else
            {
                index = leap != 0 && month >= leap ? month + 1 : month;
            }
            if (day > Cal.GetDaysInMonth(lunarYear, index)) return null;
            return DateOnly.FromDateTime(Cal.ToDateTime(lunarYear, index, day, 0, 0, 0, 0));
        }
        catch (ArgumentOutOfRangeException)
        {
            return null;
        }
    }
}
